// The native composer owns one document shared by the inline and full editors.
// Only plain text and the allowlisted runs below cross the mail boundary.
// QTextDocument offsets, Qt cursors and .NET string offsets all use UTF-16.
#include <QtCore/QJsonArray>
#include <QtCore/QJsonDocument>
#include <QtCore/QJsonObject>
#include <QtCore/QMimeData>
#include <QtCore/QUrl>
#include <QtGui/QAbstractTextDocumentLayout>
#include <QtGui/QClipboard>
#include <QtGui/QGuiApplication>
#include <QtGui/QImage>
#include <QtGui/QPainter>
#include <QtGui/QTextBlock>
#include <QtGui/QTextCursor>
#include <QtGui/QTextDocument>
#include <QtGui/QTextDocumentFragment>
#include <QtGui/QTextList>
#include <cmath>
#include <QtCore/QHash>
#include <memory>

namespace {
using J = QJsonObject;
using C = QTextCursor;
enum Format { Bold = 1, Italic = 2, Underline = 4, Strike = 8 };
constexpr int MaxChars = 500000;
constexpr int MaxRuns = 20000;
constexpr int MaxClipboardHtml = 1500000;

// Even on explicit rich paste, no network, filesystem or image resources.
class TextOnlyDocument final : public QTextDocument {
    QVariant loadResource(int, const QUrl &) override { return {}; }
};
QString lines(QString text) {
    return text.replace("\r\n","\n").replace('\r','\n')
        .replace(QChar::ParagraphSeparator,'\n').replace(QChar::LineSeparator,'\n');
}
bool permitted(const QString& target) {
    if (target.isEmpty() || target.size() > 2048) return false;
    for (QChar ch : target) {
        if (ch.isSpace() || ch.category() == QChar::Other_Control ||
            ch.category() == QChar::Other_Format || ch == '"' || ch == '\\' || ch == '<' || ch == '>') return false;
    }
    const QUrl url(target,QUrl::StrictMode);
    if (!url.isValid() || !url.userInfo().isEmpty()) return false;
    if (url.scheme()=="mailto") {
        const auto parts = target.mid(7).split('@');
        return parts.size()==2 && !parts[0].isEmpty() && !parts[1].isEmpty() &&
            !target.contains('?') && !target.contains(',') && !target.contains(';') && !target.contains('/');
    }
    return (url.scheme()=="http" || url.scheme()=="https") && !url.host().isEmpty();
}
int styleOf(const QTextCharFormat& fmt) {
    return (fmt.fontWeight()>=QFont::DemiBold ? Bold : 0) | (fmt.fontItalic() ? Italic : 0) |
           (fmt.fontUnderline() ? Underline : 0) | (fmt.fontStrikeOut() ? Strike : 0);
}
QTextCharFormat character(int style, const QString& link) {
    QTextCharFormat fmt;
    if (style&Bold) fmt.setFontWeight(QFont::Bold);
    if (style&Italic) fmt.setFontItalic(true);
    if (style&Underline) fmt.setFontUnderline(true);
    if (style&Strike) fmt.setFontStrikeOut(true);
    if (!link.isEmpty()) { fmt.setAnchor(true); fmt.setAnchorHref(link); }
    return fmt;
}
QString kindOf(const QTextBlock& block) {
    const auto list = block.textList();
    if (!list) return {};
    switch (list->format().style()) {
        case QTextListFormat::ListDisc:
        case QTextListFormat::ListSquare:
        case QTextListFormat::ListCircle: return "ul";
        default: return "ol";
    }
}
void setList(QTextBlock block, const QString& kind) {
    if (!block.isValid()) return;
    C c(block);
    if (kind.isEmpty()) {
        if (auto list=block.textList()) {
            list->remove(block);
            auto f=c.blockFormat();
            f.setIndent(0);
            c.setBlockFormat(f);
        }
    } else if (kindOf(block.previous())==kind) {
        auto previous=block.previous().textList();
        if (previous!=block.textList()) previous->add(block);
    } else if (kindOf(block)!=kind) {
        QTextListFormat f;
        f.setStyle(kind=="ul" ? QTextListFormat::ListDisc : QTextListFormat::ListDecimal);
        f.setIndent(1);
        c.createList(f);
    }
}

// Convert a selected range into plain text plus compact structured spans.
// Never serialize Qt's document HTML or forward pasted markup to Graph.
J contents(const QTextDocument& doc, int from, int end, bool paste=false) {
    QJsonArray runs, lists;
    QString text;
    for (auto b=doc.findBlock(from); b.isValid() && b.position()<=end; b=b.next()) {
        if (b.position()>from) text.append('\n');
        const QString list=kindOf(b);
        if (!list.isEmpty()) lists.append(J{{"start",text.size()},{"kind",list}});
        for (auto it=b.begin();!it.atEnd();++it) {
            const auto part=it.fragment();
            if (!part.isValid() || part.position()>=end) break;
            const int i=qMax(0,from-part.position());
            const int n=qMin(part.length(),end-part.position())-i;
            if (n<=0) continue;
            auto segment=part.text().mid(i,n);
            if (paste) segment.remove(QChar::ObjectReplacementCharacter);
            if (segment.isEmpty()) continue;
            const auto f=part.charFormat();
            const int style=styleOf(f);
            auto link=f.anchorHref();
            if (paste && !permitted(link)) link.clear();
            if (style || !link.isEmpty()) {
                J run{{"start",text.size()},{"length",segment.size()},{"style",style}};
                if (!link.isEmpty()) run.insert("link",link);
                runs.append(run);
            }
            text+=segment;
        }
    }
    text.replace(QChar::LineSeparator,'\n');
    return {{"text",text},{"formatting",J{{"runs",runs},{"lists",lists}}}};
}

class Editor {
    TextOnlyDocument doc;
    C caret{&doc};
    qreal scroll=0;
    int width=0, height=0;
    J reply;
#ifdef LETTER_TESTS
    // Keep fixture clipboard actions completely separate from Windows.
    std::unique_ptr<QMimeData> clipboardFixture;
#endif
    void apply(const J& fmt, int origin, int count) {
        C c(&doc);
        for (const auto& entry:fmt["runs"].toArray()) {
            const J r=entry.toObject();
            const int p=r["start"].toInt(-1), n=r["length"].toInt(0);
            if (p<0 || n<=0 || n>count-p) continue;
            c.setPosition(origin+p);
            c.setPosition(origin+p+n,C::KeepAnchor);
            c.setCharFormat(character(r["style"].toInt(),r["link"].toString()));
        }
        for (const auto& entry:fmt["lists"].toArray()) {
            const J item=entry.toObject();
            const int p=item["start"].toInt(-1);
            if (p<0 || p>count) continue;
            auto b=doc.findBlock(origin+p);
            if (b.position()==origin+p) setList(b,item["kind"].toString());
        }
    }
    void load(const J& arg) {
        doc.setUndoRedoEnabled(false);
        doc.setLayoutEnabled(false);
        doc.setPlainText(lines(arg["text"].toString()));
        apply(arg["formatting"].toObject(),0,doc.characterCount()-1);
        doc.setLayoutEnabled(true);
        doc.setUndoRedoEnabled(true);
        caret=C(&doc);
        caret.movePosition(C::End);
        scroll=0;
    }
    void list(const QString& requested) {
        auto b=doc.findBlock(caret.selectionStart());
        int limit=qMax(caret.selectionStart(),caret.selectionEnd()-1);
        const auto kind=kindOf(b)==requested ? QString() : requested;
        for (; b.isValid() && b.position()<=limit; b=b.next()) setList(b,kind);
        // Keep the displayed numbering consistent with contiguous HTML lists.
        if (b.isValid() && !kind.isEmpty() && kindOf(b)==kind) {
            auto prev=b.previous().textList();
            auto next=b.textList();
            if (prev && next!=prev) {
                for (; b.isValid() && b.textList()==next; b=b.next()) prev->add(b);
            }
        }
    }
    // A mixed selection is not already bold just because its last word is.
    int activeStyles() const {
        if (!caret.hasSelection()) return styleOf(caret.charFormat());
        int start=caret.selectionStart(), end=caret.selectionEnd();
        int common=Bold|Italic|Underline|Strike;
        bool found=false;
        for (auto b=doc.findBlock(start); b.isValid() && b.position()<end; b=b.next()) {
            for (auto it=b.begin();!it.atEnd();++it) {
                auto part=it.fragment();
                if (part.position()>=end) break;
                if (part.position()+part.length()<=start) continue;
                found=true;
                common&=styleOf(part.charFormat());
                if (!common) return 0;
            }
        }
        return found ? common : styleOf(caret.charFormat());
    }
    void format(const QString& op) {
        const int styles=activeStyles();
        QTextCharFormat f;
        if (op=="bold") f.setFontWeight(styles&Bold ? QFont::Normal : QFont::Bold);
        else if (op=="italic") f.setFontItalic(!(styles&Italic));
        else if (op=="underline") f.setFontUnderline(!(styles&Underline));
        else if (op=="strike") f.setFontStrikeOut(!(styles&Strike));
        else {
            caret.beginEditBlock();
            if (op=="clear") {
                caret.setCharFormat(QTextCharFormat());
                if (caret.hasSelection() || caret.currentList()) list({});
            } else list(op);
            caret.endEditBlock();
            return;
        }
        caret.mergeCharFormat(f);
    }
    C linkRange() const {
        C range=caret;
        if (range.hasSelection()) return range;
        auto b=range.block();
        QString href;
        int first=-1, last=-1;
        for (auto it=b.begin();!it.atEnd();++it) {
            auto part=it.fragment();
            QString link=part.charFormat().anchorHref();
            if (link!=href) {
                if (first>=0 && first<=caret.position() && last>=caret.position()) break;
                first=-1;
                href=link;
            }
            if (!link.isEmpty()) {
                if (first<0) first=part.position();
                last=part.position()+part.length();
            }
        }
        if (first>=0 && first<=caret.position() && last>=caret.position()) {
            range.setPosition(first);
            range.setPosition(last,C::KeepAnchor);
        }
        return range;
    }
    void editLink(const QString& op, const J& arg) {
        auto range=linkRange();
        if (op=="link-dialog") {
            auto current=range.charFormat().anchorHref();
            auto label=range.selectedText();
            reply["href"]=current.isEmpty() && permitted(label) ? label : current;
            reply["existing"]=!current.isEmpty();
            reply["caption"]=lines(label);
            return;
        }
        QString url=arg["text"].toString().trimmed();
        QString title=arg["caption"].toString();
        bool remove=op=="unlink";
        if (!remove && !permitted(url)) {
            reply["linkError"]="Enter an https://, http:// or mailto: address.";
            return;
        }
        if (!remove && title.isEmpty()) title=url;
        const bool replace=!remove && lines(range.selectedText())!=title;
        if (replace && doc.characterCount()-1+title.size()-range.selectedText().size()>MaxChars) {
            reply["linkError"]="The message is too long.";
            return;
        }
        range.beginEditBlock();
        QTextCharFormat link;
        link.setAnchor(!remove);
        link.setAnchorHref(remove ? QString() : url);
        if (replace) {
            auto f=range.charFormat();
            f.merge(link);
            range.insertText(title,f);
        } else {
            range.mergeCharFormat(link);
            range.setPosition(range.selectionEnd());
        }
        range.endEditBlock();
        caret=range;
        stopLink();
    }
    void stopLink() {
        if (caret.hasSelection() || caret.charFormat().anchorHref().isEmpty()) return;
        auto fmt=caret.charFormat();
        fmt.clearProperty(QTextFormat::IsAnchor);
        fmt.clearProperty(QTextFormat::AnchorHref);
        caret.setCharFormat(fmt);
    }
    bool room(int count) {
        if (doc.characterCount()-1+count-(caret.selectionEnd()-caret.selectionStart())<=MaxChars) return true;
        reply["error"]="Messages can contain up to 500,000 characters.";
        return false;
    }
    void insert(QString text) {
        text=lines(text);
        if (text.isEmpty() || !room(int(text.size()))) return;
        // Typing a space at the end of a link must not extend its target.
        if (text.front().isSpace() && !caret.hasSelection() && !caret.charFormat().anchorHref().isEmpty()
            && linkRange().selectionEnd()==caret.position()) stopLink();
        caret.insertText(text);
    }
    void pasteRich(const QString& html, const QString& fallback) {
        if (html.isEmpty() || html.size()>MaxClipboardHtml) {insert(fallback);return;}
        TextOnlyDocument parsed;
        parsed.setUndoRedoEnabled(false);
        parsed.setLayoutEnabled(false);
        parsed.setHtml(html);
        auto data=contents(parsed,0,parsed.characterCount()-1,true);
        auto text=data["text"].toString();
        auto fmt=data["formatting"].toObject();
        if (text.trimmed().isEmpty() || fmt["runs"].toArray().size()>MaxRuns || fmt["lists"].toArray().size()>MaxRuns) {
            insert(fallback);
            return;
        }
        if (!room(int(text.size()))) return;
        const int start=caret.selectionStart();
        caret.beginEditBlock();
        caret.insertText(text,QTextCharFormat());
        apply(fmt,start,int(text.size()));
        caret.endEditBlock();
        stopLink();
    }
    void clipboard(const QString& op) {
#ifndef LETTER_TESTS
        QClipboard *system=QGuiApplication::clipboard();
        if (!system) return;
#endif
        if (op=="paste" || op=="paste-plain") {
#ifdef LETTER_TESTS
            const auto* data=clipboardFixture.get();
#else
            const auto* data=system->mimeData();
#endif
            if (!data) return;
            auto text=data->text();
            if (op=="paste" && data->hasHtml()) pasteRich(data->html(),text);
            else insert(text);
        } else if (caret.hasSelection()) {
            auto data=new QMimeData;
            data->setText(lines(caret.selectedText()));
            data->setHtml(caret.selection().toHtml());
#ifdef LETTER_TESTS
            clipboardFixture.reset(data);
#else
            system->setMimeData(data);
#endif
            if (op=="cut") caret.removeSelectedText();
        }
    }
    void navigate(const QString& op, bool extend) {
        static const QHash<QString,C::MoveOperation> steps{
            {"left",C::Left},{"right",C::Right},{"up",C::Up},{"down",C::Down},
            {"word-left",C::WordLeft},{"word-right",C::WordRight},
            {"prev-block",C::PreviousBlock},{"next-block",C::NextBlock},
            {"home",C::StartOfLine},{"end",C::EndOfLine},{"start",C::Start},{"finish",C::End}
        };
        if (op=="all") {caret.select(C::Document); return;}
        if (!extend && caret.hasSelection() && (op=="left" || op=="right")) {
            caret.setPosition(op=="left" ? caret.selectionStart() : caret.selectionEnd());
            return;
        }
        auto mode=extend ? C::KeepAnchor : C::MoveAnchor;
        if (op=="page-up" || op=="page-down") {
            caret.movePosition(op=="page-up" ? C::Up : C::Down,mode,qMax(1,height/19-1));
        } else if (steps.contains(op)) caret.movePosition(steps[op],mode);
    }
    void erase(const QString& op) {
        const bool back=op=="backspace" || op=="back-word";
        if (back && !caret.hasSelection() && caret.atBlockStart() && caret.currentList()) {
            format(kindOf(caret.block()));
            return;
        }
        if (!caret.hasSelection() && (op=="back-word" || op=="delete-word")) {
            caret.movePosition(back ? C::PreviousWord : C::NextWord,C::KeepAnchor);
        }
        if (caret.hasSelection()) caret.removeSelectedText();
        else if (back) {
            // Delete a complete grapheme, including surrogate pairs.
            caret.movePosition(C::PreviousCharacter,C::KeepAnchor);
            caret.removeSelectedText();
        } else caret.deleteChar();
    }
    QRectF cursorRect() const {
        auto b=caret.block();
        auto rect=doc.documentLayout()->blockBoundingRect(b);
        int pos=caret.positionInBlock();
        auto line=b.layout()->lineForTextPosition(pos);
        if (!line.isValid()) return QRectF(rect.left(),rect.top(),1,18);
        return QRectF(rect.left()+line.cursorToX(pos), rect.top()+line.y(),1,line.height());
    }
    void point(const QString& op, qreal x, qreal y, bool extend) {
        auto layout=doc.documentLayout();
        if (op=="drag" && (y<0 || y>height))
            scroll=qBound(0.,scroll+(y<0 ? y : y-height),qMax(0.,layout->documentSize().height()-height));
        auto hit=layout->hitTest(QPointF(x,scroll+qBound(0.,y,qreal(height))),Qt::FuzzyHit);
        if (hit<0) hit=doc.characterCount()-1;
        caret.setPosition(qMin(hit,doc.characterCount()-1),extend || op=="drag" ? C::KeepAnchor : C::MoveAnchor);
        if (op=="word") caret.select(C::WordUnderCursor);
    }
    void paint(const J& arg, uchar *pixels, int pw, int ph, float scale) {
        QImage surface(pixels,pw,ph,pw*4,QImage::Format_RGBA8888_Premultiplied);
        surface.setDevicePixelRatio(scale);
        surface.fill(Qt::transparent);
        QPainter p(&surface);
        p.setRenderHint(QPainter::TextAntialiasing);
        p.translate(0,-scroll);
        auto layout=doc.documentLayout();
        QAbstractTextDocumentLayout::PaintContext ctx;
        ctx.clip=QRectF(0,scroll,width,height);
        const QColor ink(arg["ink"].toString()), accent(arg["accent"].toString());
        ctx.palette.setColor(QPalette::Text,ink);
        ctx.palette.setColor(QPalette::WindowText,ink);
        // A link's preview tint does not belong in the outgoing formatting.
        int begin=layout->hitTest(QPointF(0,scroll),Qt::FuzzyHit);
        for (auto b=doc.findBlock(qMax(0,begin));b.isValid();b=b.next()) {
            if (layout->blockBoundingRect(b).top()>scroll+height) break;
            for (auto it=b.begin();!it.atEnd();++it) {
                auto span=it.fragment();
                if (span.charFormat().anchorHref().isEmpty()) continue;
                QAbstractTextDocumentLayout::Selection link;
                link.cursor=C(&doc);
                link.cursor.setPosition(span.position());
                link.cursor.setPosition(span.position()+span.length(),C::KeepAnchor);
                link.format.setForeground(accent);
                link.format.setFontUnderline(true);
                ctx.selections.append(link);
            }
        }
        if (caret.hasSelection()) {
            QAbstractTextDocumentLayout::Selection selection;
            selection.cursor=caret;
            selection.format.setBackground(accent);
            selection.format.setForeground(QColor(arg["contrast"].toString()));
            ctx.selections.append(selection);
        }
        layout->draw(&p,ctx);
    }
public:
    QByteArray response;
    Editor() {
        QFont font;
        font.setFamilies({"Letter Sans","Segoe UI","Segoe UI Emoji"});
        font.setPixelSize(15);
        font.setHintingPreference(QFont::PreferVerticalHinting);
        doc.setDefaultFont(font);
        doc.setDocumentMargin(2);
        doc.setIndentWidth(27);
        auto opts=doc.defaultTextOption();
        opts.setWrapMode(QTextOption::WrapAtWordBoundaryOrAnywhere);
        opts.setFlags(opts.flags()|QTextOption::IncludeTrailingSpaces);
        doc.setDefaultTextOption(opts);
    }
    void call(const J& arg, uchar *pixels, int pw, int ph, float scale) {
        reply=J();
        QString op=arg["cmd"].toString();
        qreal x=arg["x"].toDouble(), y=arg["y"].toDouble();
        const bool extend=arg["extend"].toBool();
        const int revision=doc.revision();
        int w=qMax(20,arg["width"].toInt());
        height=qMax(1,arg["height"].toInt());
        if (width!=w) {width=w;doc.setTextWidth(width);}
        if (op=="load") load(arg);
        else if (op=="insert") insert(arg["text"].toString());
        else if (op=="return") {
            if (!caret.hasSelection() && caret.currentList() && caret.block().text().isEmpty())
                format(kindOf(caret.block()));
            else if (room(1)) {stopLink();caret.insertBlock();}
        } else if (op=="undo") doc.undo(&caret);
        else if (op=="redo") doc.redo(&caret);
        else if (op=="bold" || op=="italic" || op=="underline" || op=="strike" ||
                 op=="ul" || op=="ol" || op=="clear") format(op);
        else if (op=="link-dialog" || op=="link" || op=="unlink") editLink(op,arg);
        else if (op=="copy" || op=="cut" || op=="paste" || op=="paste-plain") clipboard(op);
#ifdef LETTER_TESTS
        else if (op=="test-paste") pasteRich(arg["text"].toString(),"");
#endif
        else if (op=="backspace" || op=="delete" || op=="back-word" || op=="delete-word") erase(op);
        else if (op=="click" || op=="drag" || op=="word") point(op,x,y,extend);
        else if (op=="scroll") scroll=y;
        else if (op=="wheel") scroll-=y;
        else navigate(op,extend);
        const bool changed=revision!=doc.revision() && op!="load";
        if (changed || op=="load") {
            auto data=contents(doc,0,doc.characterCount()-1);
            reply["text"]=data["text"];
            reply["formatting"]=data["formatting"];
        }
        reply["changed"]=changed;
        reply["style"]=activeStyles();
        reply["list"]=kindOf(caret.block());
        reply["linked"]=!caret.charFormat().anchorHref().isEmpty();
        reply["selected"]=caret.hasSelection();
        reply["undo"]=doc.isUndoAvailable();
        reply["redo"]=doc.isRedoAvailable();
        const qreal extent=std::ceil(doc.documentLayout()->documentSize().height());
        const QRectF r=cursorRect();
        if (op!="wheel" && op!="scroll" && op!="drag" && op!="paint") {
            if (r.top()<scroll) scroll=r.top()-2;
            if (r.bottom()>scroll+height) scroll=r.bottom()+2-height;
        }
        scroll=qBound(0.,std::round(scroll),qMax(0.,extent-height));
        reply["extent"]=extent;
        reply["offset"]=scroll;
        reply["x"]=r.x();
        reply["y"]=r.y()-scroll;
        reply["height"]=r.height();
        if (pixels && pw>0 && ph>0) paint(arg,pixels,pw,ph,scale);
        response=QJsonDocument(reply).toJson(QJsonDocument::Compact);
    }
};
}

extern "C" void* letter_editor_create() noexcept {
    try { return new Editor(); } catch (...) { return nullptr; }
}
extern "C" void letter_editor_drop(void *value) noexcept {
    delete static_cast<Editor*>(value);
}
extern "C" const char* letter_editor_command(void *value, const char* json,
        uchar *pixels, int pw, int ph, int bytes, float scale) noexcept {
    try {
        if (!value || !json || pw<0 || ph<0 || pw>8192 || ph>8192 ||
            qint64(pw)*ph*4!=bytes || !std::isfinite(scale) || scale<=0) return nullptr;
        auto editor=static_cast<Editor*>(value);
        auto input=QJsonDocument::fromJson(QByteArray(json));
        if (!input.isObject()) return nullptr;
        editor->call(input.object(),pixels,pw,ph,scale);
        return editor->response.constData();
    } catch (...) { return nullptr; }
}
