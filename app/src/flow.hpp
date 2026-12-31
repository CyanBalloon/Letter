// Limited, non-navigating box and text layout for sanitized mail.
// Pictures are owned by a single message. Link targets stay in Rust.
#include <QtCore/QJsonArray>
#include <QtCore/QJsonDocument>
#include <QtCore/QJsonObject>
#include <QtCore/QRegularExpression>
#include <QtGui/QTextLayout>
#include <QtGui/QPainterPath>
#include <QtGui/QFontMetricsF>
#include <functional>
#include <memory>
#include <map>
#include <stdexcept>
#include <vector>

namespace MailFlow {
using J=QJsonObject;
using Num=qreal;
using Layers=std::vector<struct Layer>;
static Num px(QString value, Num ref=0,Num em=16,Num fallback=-1){
    Num scale=1;
    if(value.endsWith("px")) value.chop(2);
    else if(value.endsWith("%")) {value.chop(1); scale=ref/100;}
    else if(value.endsWith("rem")){value.chop(3);scale=16;}
    else if(value.endsWith("em")){value.chop(2);scale=em;}
    else if(value.endsWith("ex")){value.chop(2);scale=em*.52;}
    else if(value.endsWith("ch")){value.chop(2);scale=em*.56;}
    else if(value.endsWith("pt")){value.chop(2);scale=96.0/72;}
    else if(value.endsWith("pc")){value.chop(2);scale=16;}
    else if(value.endsWith("in")){value.chop(2);scale=96;}
    else if(value.endsWith("cm")){value.chop(2);scale=96./2.54;}
    else if(value.endsWith("mm")){value.chop(2);scale=96./25.4;}
    bool ok=false;
    Num raw=value.toDouble(&ok);
    return ok && std::isfinite(raw)?qBound(0.,raw*scale,4096.):fallback;
}
static QColor color(const QString &s,QColor alt=Qt::transparent){
    if(s=="transparent")return QColor(Qt::transparent);
    if(s.startsWith('#')){
        QColor c=QColor::fromString(s);
        if(c.isValid())return c;
    }
    if(s.startsWith("rgb(")||s.startsWith("rgba(")){
        auto parts=s.sliced(s.indexOf('(')+1).chopped(1).split(',');
        if(parts.size()==3||parts.size()==4)
            return QColor(qBound(0,parts[0].toInt(),255),qBound(0,parts[1].toInt(),255),qBound(0,parts[2].toInt(),255),
                parts.size()>3?qBound(0,qRound(parts[3].toDouble()*255),255):255);
    }
    return alt;
}
struct Insets {
    Num t=0,r=0,b=0,l=0;
    Num x()const{return l+r;}
    Num y()const{return t+b;}
    Insets operator+(const Insets&o)const{return {t+o.t,r+o.r,b+o.b,l+o.l};}
    void fit(Num width,Num reserve){
        Num limit=qMax(0.,width-reserve);
        if(x()>limit){Num scale=limit/x();l*=scale;r*=scale;}
    }
};
struct Face {
    Num size=15,leading=0,tracking=0,multiplier=0,baseline=0;
    QString family="Segoe UI",alignment="left",blocks="left";
    QColor ink=Qt::black,paper=Qt::white;
    bool adaptive=false;
    int weight=400,quotes=0;
    bool italic=false,underline=false,strike=false,pre=false,rtl=false;
    QFont::Capitalization caps=QFont::MixedCase;
    Num height()const{
        if(multiplier>0)return qMin(256.,size*multiplier);
        if(leading>0)return leading;
        return qRound(size*(family=="Segoe UI"?1.33:family=="Arial"?1.16:1.2));
    }
    QFont font()const{
        QFont f;
        f.setFamilies({family,"Segoe UI Emoji","Segoe UI Symbol","Arial","Letter Sans"});
        f.setPixelSize(qMax(1,qRound(size)));
        f.setWeight(QFont::Weight(qBound(100,weight,900)));
        if(tracking!=0)f.setLetterSpacing(QFont::AbsoluteSpacing,tracking);
        f.setItalic(italic);
        f.setUnderline(underline);
        f.setStrikeOut(strike);
        f.setCapitalization(caps);
        f.setHintingPreference(QFont::PreferVerticalHinting);
        return f;
    }
    QTextCharFormat format()const{
        QTextCharFormat fmt;fmt.setFont(font());fmt.setForeground(ink);
        if(baseline!=0)fmt.setBaselineOffset(baseline);
        return fmt;
    }
};
struct Node {
    QString tag,text,outer,blockAlign;
    J css,attr;
    int slot=-1,link=-1;
    QImage picture;
    Face face;
    Num minBox=0,gridMin=0;
    bool inlineStyle=false,inlineBox=false,atom=false,alternate=false;
    bool space()const{return tag=="#"&&(face.size<1||(!face.pre&&text.trimmed().isEmpty()&&!text.contains(QChar(0xa0))));}
    QString floatSide()const{
        auto side=get("float");
        if(side.isEmpty()&&tag=="table")side=get("align");
        return side=="left"||side=="right"?side:QString();
    }
    std::vector<Node> children;
    QString get(const QString &key)const{
        auto value=css.value(key).toString();
        return value.isEmpty()?attr.value(key).toString():value;
    }
    QImage bitmap()const {return picture;}
    Num length(const QString& key,Num ref=0,Num fallback=0)const{return px(get(key),ref,face.size,fallback);}
    Num border(const QString &side)const{
        auto key="border-"+side+"-";
        auto style=get(key+"style");
        if(style.isEmpty()||style=="none"||style=="hidden")return 0;
        return qMin(32.,length(key+"width"));
    }
    Insets edges()const{return {border("top"),border("right"),border("bottom"),border("left")};}
    Insets sides(const QString &type, Num ref)const{
        Insets box{length(type+"-top",ref),length(type+"-right",ref),length(type+"-bottom",ref),length(type+"-left",ref)};
        // Keep the first reply levels distinct without letting a long
        // exchange squeeze the quoted text down to a single character.
        if(tag=="blockquote"&&(face.quotes>3||(face.quotes>1&&ref>0&&ref<256))){
            box.l=box.r=0;
        }
        if(type=="margin"){
            if(ref>0)box.fit(ref,qMin(180.,ref*.75));
            // Bound extreme off-screen spacing while retaining the content.
            box.t=qMin(box.t,192.);box.b=qMin(box.b,192.);
        }
        return box;
    }
    Num wide(Num ref,Num fallback)const{
        return qMin(length("max-width",ref,ref),length("width",ref,fallback));
    }
    // A percentage height needs a definite containing height. A scrolling
    // document, and table rows sized by their contents, have no such height.
    Num vertical(const QString& key,Num basis,Num fallback)const{
        auto value=get(key);
        if(basis<0&&value.endsWith('%'))return fallback;
        return px(value,basis,face.size,fallback);
    }
    QSizeF imageSize(Num available,Num basis=-1)const{
        Num w=length("width",available,-1),h=vertical("height",basis,-1);
        if(picture.isNull()){
            // Keep small icon slots stable. A missing banner gets a compact,
            // non-clickable placeholder instead of an empty screen.
            if(w>=140.&&(h<=0||h>100.))h=40.;
            if(w>0&&w<48&&h<=0)h=qMin(w,32.);
            // A height-only icon still fixes its row's height before decode.
            // Use a square until the aspect ratio is known. Respect width=0.
            if(slot>=0&&w<0&&h>0&&h<=28)w=h;
            if(w<=0||h<=0)return {0,0};
        }else{
            const auto ratio=Num(picture.width())/Num(picture.height());
            if(w<=0)w=h>0?h*ratio:picture.width();
            if(h<=0)h=w/ratio;
        }
        Num fit=std::min({1.,available/w,length("max-width",available,available)/w,vertical("max-height",basis,4096.)/h});
        return {qMax(0.,w*fit),qMax(0.,h*fit)};
    }
    bool center()const{
        return (get("margin-left")=="auto"&&get("margin-right")=="auto")||
            (tag=="table"&&get("align")=="center");
    }
    bool stacks()const{
        // Full-width floated cells are a common mobile substitute for
        // display:block. Percentage cells below 100% still share the row.
        if((get("float")=="left"||get("float")=="right")&&get("width")=="100%")return true;
        if(get("display")!="block")return false;
        // Some templates use a pair of empty, block-styled table cells
        // for gutters. They still occupy columns on either side of the mail.
        if(length("width")<=0)return true;
        return std::any_of(children.begin(),children.end(),[](const Node& c){
            return c.tag!="#"||!c.text.trimmed().isEmpty();
        });
    }
    // CSS can give ordinary divs table semantics. Reuse the same column
    // planner for explicit rows and for an implicit row of sibling cells.
    Node(const Face& base,int id,std::vector<Node>&& cells)
        :tag("tr"),outer(base.alignment),blockAlign(base.blocks),link(id),face(base),children(std::move(cells)){}
    void cssTable(const QString& display){
        if((tag!="div"&&tag!="span")||(display!="table"&&display!="inline-table"&&display!="table-row"))return;
        bool cells=false,rows=false;
        for(auto& child:children){
            if(child.space())continue;
            if((child.tag=="div"||child.tag=="span")&&child.get("display")=="table-cell")cells=true;
            else if(child.tag=="tr")rows=true;
            else return;
        }
        if(cells==rows||(rows&&display=="table-row"))return;
        if(cells){
            for(auto& child:children)if(!child.space()){
                child.tag="td";
                child.inlineStyle=child.inlineBox=false;
            }
            if(display!="table-row"){
                auto content=std::move(children);
                children.clear();
                children.emplace_back(face,link,std::move(content));
            }
        }
        atom=false;
        tag=display=="table-row"?"tr":"table";
    }
    Node(const QJsonValue &v,Face parent,int depth,int &budget,const QList<QImage> &images,int id=-1,Num cellPad=0,Num cellSpace=0):outer(parent.alignment),blockAlign(parent.blocks),face(parent){
        link=id;
        if(--budget<0||depth>136)throw std::runtime_error("layout bound");
        if(v.isString()){
            tag="#"; text=v.toString(); inlineStyle=atom=true;return;
        }
        auto o=v.toObject();tag=o.value("t").toString();
        css=o.value("s").toObject();attr=o.value("a").toObject();
        if(tag=="a")link=o.value("link").toInt(link);
        if(tag=="blockquote")++face.quotes;
        if(tag=="table"){
            cellPad=qMin(160.,length("cellpadding"));
            cellSpace=get("border-collapse")=="collapse"?0:qMin(80.,length("border-spacing",0,length("cellspacing")));
        }
        if(tag=="td"||tag=="th"||tag=="table"){
            for(auto side:{"top","bottom","left","right"}){
                auto key=QString("padding-")+side;
                if(tag!="table"&&cellPad>0&&!css.contains(key))css.insert(key,QString::number(cellPad));
                if(cellSpace>0){
                    if(tag=="table")css.insert(key,QString::number(length(key)+cellSpace/2));
                    else css.insert(QString("margin-")+side,QString::number(cellSpace/2));
                }
            }
            if(tag!="table")cellPad=cellSpace=0;
        }
        // Select the first locally supported family. A sender cannot
        // name an arbitrary system file or supply a font source.
        const auto families=get("font-family").toLower().split(',');
        const auto supplied=get("font-family").toLower();
        if(!supplied.isEmpty()&&supplied!="inherit"&&supplied!="unset")face.family="Times New Roman";
        for(auto family:families){
            family=family.trimmed().remove('\'').remove('"');
            if(family=="system-ui"||family=="-apple-system"||family=="segoe ui")face.family="Segoe UI";
            else if(family=="segoe ui light"||family=="segoe ui light west european"){face.family="Segoe UI";face.weight=300;}
            else if(family=="segoe ui semibold"){face.family="Segoe UI";face.weight=600;}
            else if(family=="segoe ui symbol")face.family="Segoe UI Symbol";
            else if(family=="segoe ui emoji")face.family="Segoe UI Emoji";
            else if(family=="arial"||family.startsWith("helvetica")||family=="sans-serif")face.family="Arial";
            else if(family=="times new roman"||family=="times"||family=="serif")face.family="Times New Roman";
            else if(family=="georgia")face.family="Georgia";
            else if(family=="calibri")face.family="Calibri";
            else if(family=="aptos")face.family="Aptos";
            else if(family=="verdana")face.family="Verdana";
            else if(family=="tahoma")face.family="Tahoma";
            else if(family=="trebuchet ms")face.family="Trebuchet MS";
            else if(family=="courier new"||family=="courier")face.family="Courier New";
            else if(family=="monospace"||family=="consolas")face.family="Consolas";
            else if(family=="letter serif")face.family="Letter Serif";
            else if(family=="letter sans"||family=="inter")face.family="Letter Sans";
            else continue;
            break;
        }
        face.size=qMin(96.,px(get("font-size"),parent.size,parent.size,parent.size));
        auto spacing=get("letter-spacing");
        if(spacing.endsWith("px"))face.tracking=qBound(-face.size*0.1,spacing.chopped(2).toDouble(),face.size*0.4);
        else if(spacing=="normal")face.tracking=0;
        auto lh=get("line-height");
        if(!lh.isEmpty()&&lh!="inherit"){
            // Unitless leading scales with the font of each descendant.
            bool scalar=false;
            Num ratio=lh.toDouble(&scalar);
            face.multiplier=scalar&&std::isfinite(ratio)?qBound(0.,ratio,10.):0;
            face.leading=scalar?0:qMin(256.,px(lh,face.size,face.size,0));
        }
        auto weight=get("font-weight");
        if(weight=="bold"||weight=="bolder"||(weight.isEmpty()&&(tag=="strong"||tag=="b"||tag=="th")))face.weight=700;
        else if(weight=="lighter")face.weight=300;
        else if(weight=="normal")face.weight=400;
        else if(weight.toInt()>=100)face.weight=weight.toInt();
        if(get("font-style")=="italic"||get("font-style")=="oblique"||tag=="em"||tag=="i")face.italic=true;
        if(get("font-style")=="normal")face.italic=false;
        if(tag=="s"||tag=="del"||tag=="strike"||get("text-decoration-line").contains("line-through"))face.strike=true;
        if(get("text-transform")=="uppercase")face.caps=QFont::AllUppercase;
        else if(get("text-transform")=="lowercase")face.caps=QFont::AllLowercase;
        else if(get("text-transform")=="capitalize")face.caps=QFont::Capitalize;
        else if(get("text-transform")=="none")face.caps=QFont::MixedCase;
        if(auto ws=get("white-space");!ws.isEmpty())face.pre=ws=="pre"||ws=="pre-wrap"||ws=="break-spaces";
        auto direction=get("direction");if(direction.isEmpty())direction=get("dir");
        if(direction=="rtl"||direction=="ltr"){face.rtl=direction=="rtl";face.alignment=face.rtl?"right":"left";}
        // Newsletters often draw a text link's underline with just a
        // bottom border. Keep the link in its paragraph, even over wraps.
        if(tag=="a"&&(get("display").isEmpty()||get("display")=="inline")&&
           border("bottom")>0&&border("bottom")<=2&&edges().x()+border("top")==0&&
           get("width").isEmpty()&&sides("padding",0).x()+sides("padding",0).y()==0){
            face.underline=true;
            css.remove("border-bottom-style");
        }
        if(tag=="u"||get("text-decoration-line").contains("underline"))face.underline=true;
        if(get("vertical-align")=="super")face.baseline=32;
        else if(get("vertical-align")=="sub")face.baseline=-18;
        else if(get("vertical-align")=="baseline")face.baseline=0;
        face.ink=color(get("color"),face.ink);
        face.paper=color(get("background-color"),face.paper);
        if(tag=="img"){
            slot=o.value("ref").toInt(-1);
            if(slot>=0&&slot<images.size())picture=images[slot];
            auto alt=o.value("alt").toString().trimmed();
            if(alt=="/"||alt.compare("image",Qt::CaseInsensitive)==0)alt.clear();
            Num iconWidth=length("width",0,0);
            if(iconWidth<=0)iconWidth=length("max-width",0,px(attr.value("width").toString(),0));
            Num iconHeight=vertical("height",-1,px(attr.value("height").toString(),0));
            bool icon=(iconWidth>0&&iconWidth<48)||(iconWidth<=0&&iconHeight>0&&iconHeight<=28);
            if(picture.isNull()&&!alt.isEmpty()&&!icon){
                // Image wrappers often set their own font size to zero to
                // remove baseline gaps. Honor the label's style instead.
                tag="#";text=alt;inlineStyle=atom=alternate=true;
                face.size=face.size>=8?qMin(face.size,15.):13.;
                face.multiplier=0;face.leading=face.size+5;
                return;
            }
        }
        // A legacy align on a cell positions the nested table as a box.
        // The nested table establishes its own default text alignment.
        if(tag=="table")face.blocks=face.alignment=face.rtl?"right":"left";
        if(tag=="center")face.blocks="center";
        if(tag!="table"&&tag!="img"&&!get("align").isEmpty())face.blocks=get("align");
        auto align=get("text-align");
        if(align.isEmpty()&&tag!="table"&&tag!="img")align=get("align").toLower();
        if(align=="start"||align=="end")align=(face.rtl==(align=="start"))?"right":"left";
        if(align=="left"||align=="center"||align=="right")face.alignment=align;
        atom=true;
        const auto list=o.value("c").toArray();
        for(auto child:list) {
            children.emplace_back(child,face,depth+1,budget,images,link,cellPad,cellSpace);
            if(!children.back().inlineStyle)atom=false;
        }
        // A nested button's explicit minimum includes its padding and
        // borders. Let it enlarge a narrow ancestor table when space allows.
        Num inner=0;
        for(auto& child:children)if(child.minBox>0)
            inner=qMax(inner,child.minBox+child.sides("margin",0).x());
        const Num own=length("min-width");
        if(inner>0||own>0){
            const Num extra=(sides("padding",0)+edges()).x();
            minBox=qMax(inner+extra,own+(get("box-sizing")=="border-box"?0:extra));
        }
        auto display=get("display");
        if(tag=="span"&&display=="block"&&atom&&!children.empty()&&
           std::all_of(children.begin(),children.end(),[](const Node& c){return c.tag=="br"||c.space();}))
            display.clear();
        cssTable(display);
        const bool phrase=tag=="br"||tag=="wbr"||tag=="span"||tag=="a"||tag=="b"||tag=="em"||tag=="i"||
            tag=="u"||tag=="strong"||tag=="font"||tag=="small"||tag=="sup"||tag=="sub"||
            tag=="s"||tag=="del"||tag=="strike"||tag=="code"||display=="inline";
        inlineBox=display=="inline-block"||display=="inline-table"||
            ((tag=="table"||tag=="p"||tag=="div"||tag=="span"||tag=="a")&&!floatSide().isEmpty())||
            (display!="block"&&(tag=="img"||(phrase&&!atom)))||
            (phrase&&display!="block"&&tag!="br"&&
                (sides("padding",0).x()>0||edges().x()>0||edges().y()>0));
        // A floated child positions itself against the containing line.
        // A bare link around it must not shrink the available space.
        if(phrase&&display.isEmpty()&&children.size()==1){
            auto &child=children[0];
            if(!child.floatSide().isEmpty()||child.tag=="p"||child.tag=="div"||
               (child.tag.size()==2&&child.tag[0]=='h'&&child.tag[1].isDigit()))inlineBox=false;
        }
        // A full-size divider is its own row, even if a desktop max-width
        // leaves enough spare space for the following icon.
        if(tag=="table"&&get("width")=="100%"&&get("height")=="100%")inlineBox=false;
        inlineStyle=atom&&phrase&&!inlineBox&&display!="block";
    }
};
struct Layer {
    QRectF rect;
    std::function<void(QPainter&,QRectF)> draw;
    bool content=false;
    int link=-1;
    bool cellFrame=false;
    std::shared_ptr<QTextLayout> text;
};
static Num alignX(QString align,Num space){
    if(align=="center")return space/2;
    return align=="right"?space:0;
}

struct Paragraph {
    QString text;
    QList<QTextLayout::FormatRange> runs;
    Num leading=0;
    bool pending=false,alternate=false;
    int breaks=0;
    void push(const QString&s,const Face& f,int link=-1,QColor highlight=Qt::transparent){
        if(s.isEmpty())return;
        auto format=f.format();
        if(highlight.alpha())format.setBackground(highlight);
        if(link>=0)format.setProperty(QTextFormat::UserProperty+1,link);
        format.setProperty(QTextFormat::UserProperty+2,qMax(f.size,f.height()));
        runs.append({int(text.size()),int(s.size()),format});
        text+=s;
        leading=qMax(leading,qMax(f.height(),f.size));
    }
    void fitTitle(Num width){
        // A large, single-word heading may be wider than a mobile card.
        // Shrink its type and leading together, keeping body text intact.
        if(width<68)return;
        for(auto& run:runs){
            auto font=run.format.font();
            auto size=font.pixelSize();
            if(size<28||run.length>512)continue;
            QFontMetricsF metrics(font);
            Num longest=0;
            for(auto& word:text.mid(run.start,run.length).simplified().split(' ',Qt::SkipEmptyParts))
                longest=qMax(longest,metrics.horizontalAdvance(word));
            if(longest<=width)continue;
            int smaller=qMax(18,qFloor(size*qMax(.55,(width-1)/longest)));
            font.setPixelSize(smaller);
            run.format.setFont(font);
            constexpr auto key=QTextFormat::UserProperty+2;
            run.format.setProperty(key,run.format.property(key).toDouble()*smaller/size);
        }
    }
    void fitSpaces(Num width){
        // Office uses runs of nonbreaking spaces to pad centered labels.
        // Relax only a group which cannot fit on a single line. Keep all
        // string offsets stable for formatting and link hit testing.
        const auto nbsp=QChar(0xa0);
        if(!text.contains(nbsp))return;
        for(const auto& run:runs){
            auto slice=QStringView(text).mid(run.start,run.length);
            if(!slice.contains(nbsp)||slice.trimmed().isEmpty())continue;
            QFontMetricsF metrics(run.format.font());
            for(int at=run.start;at<run.start+run.length;){
                int start=at;
                while(at<run.start+run.length&&(text[at]==nbsp||!text[at].isSpace()))++at;
                int end=at++;
                if(end<=start)continue;
                auto group=QStringView(text).mid(start,end-start);
                if(!group.contains(nbsp)||group.trimmed().isEmpty()||
                   metrics.horizontalAdvance(group.toString())<=width)continue;
                if(start==0||text[start-1]==QChar::LineSeparator)
                    while(start<end&&text[start]==nbsp)text[start++]=QChar(0x2060);
                if(end==text.size()||text[end]==QChar::LineSeparator)
                    while(end>start&&text[end-1]==nbsp)text[--end]=QChar(0x2060);
                for(int i=start;i<end;++i)if(text[i]==nbsp)text[i]=' ';
            }
        }
    }
    void append(const Node& n,QColor highlight=Qt::transparent){
        // An optional break in an address is not a paragraph boundary.
        if(n.tag=="wbr"){
            if(!text.isEmpty())push(QString(QChar(0x200b)),n.face);
            return;
        }
        if(n.tag=="br"){
            pending=false;
            // Keep normal intentional spacing. Runs of hundreds of empty
            // lines should not separate the remaining text from the mail.
            if(n.face.pre||++breaks<=8)push(QString(QChar::LineSeparator),n.face);
            return;
        }
        if(n.tag=="#"){
            if(n.face.size<1)return;
            if(n.face.pre){push(n.text,n.face,n.link,highlight);return;}
            QString out;
            for(const auto c:n.text){
                if(c=='\t'||c=='\r'||c=='\n'||c==' '||c=='\f'){pending=true;continue;}
                if(pending&&(!out.isEmpty()||(!text.isEmpty()&&!text.endsWith(QChar::LineSeparator))))out+=' ';
                pending=false;
                out+=c;
            }
            if(!out.trimmed().isEmpty())breaks=0;
            if(!out.isEmpty())alternate=n.alternate&&text.isEmpty();
            push(out,n.face,n.link,highlight);
            return;
        }
        if(n.length("padding-left")>0 && !text.isEmpty()){
            auto s=n.face;s.size=qBound(1.,n.length("padding-left"),72.);
            push(QString(QChar(0x2003)),s);
        }
        // Highlighted spans still participate in the same paragraph.
        highlight=color(n.get("background-color"),highlight);
        for(auto &child:n.children)append(child,highlight);
    }
};
struct Page {
    Layers layers;
    int chars=0,drawn=0,lineCount=0;
    Num h=0,width=0,zoom=1;
    // Simplified text is generated from bounded runs with no sender CSS.
    // Long conversations can exceed the HTML height limit, especially
    // with a large reading font. Only the viewport is rasterized.
    const int heightLimit,lineLimit;
    // A single record can have eight or ten labeled fields. If even
    // the unpadded words cannot share a row, lay it out in consecutive
    // bands. Keep each value under its own header. Never reorder a
    // multi-record table, a caption or a grid with spanning cells.
    static void wrapRecord(Node& table,Num limit){
        std::vector<Node*> rows;
        for(auto& part:table.children){
            if(part.space())continue;
            if(part.tag=="tr")rows.push_back(&part);
            else if((part.tag=="thead"||part.tag=="tbody")&&part.get("background-color").isEmpty()){
                for(auto& row:part.children)if(!row.space()){
                    if(row.tag!="tr")return;
                    rows.push_back(&row);
                }
            }else return;
            if(rows.size()>2)return;
        }
        if(rows.size()!=2)return;
        std::vector<Node*> fields[2];
        for(int i=0;i<2;++i){
            for(auto& cell:rows[i]->children)if(!cell.space()){
                if(cell.tag!=(i==0?"th":"td")||!cell.atom||cell.stacks()||
                   span(cell)!=1||cell.get("rowspan").toInt()>1)return;
                fields[i].push_back(&cell);
            }
        }
        int count=int(fields[0].size());
        if(count<6||count>20||fields[0].size()!=fields[1].size())return;
        Num need=0;
        for(int i=0;i<count;++i){
            Num longest=0;
            for(auto& group:fields){
                auto& cell=*group[i];
                longest=qMax(longest,wordFloor(cell,false,false,true)+cell.edges().x());
            }
            need+=longest+4;
        }
        if(need<=limit/.66)return;
        int bands=qBound(2,qCeil(need/(limit*1.2)),count/2);
        std::vector<Node> parts;
        for(int b=0;b<bands;++b){
            Node group(table.face,table.link,{});
            group.tag="table";
            group.css.insert("width","100%");
            if(b>0)group.css.insert("margin-top","8px");
            for(int i=0;i<2;++i){
                Node row(rows[i]->face,rows[i]->link,{});
                row.css=rows[i]->css;
                row.attr=rows[i]->attr;
                for(int j=b*count/bands;j<(b+1)*count/bands;++j)
                    row.children.push_back(std::move(*fields[i][j]));
                group.children.push_back(std::move(row));
            }
            parts.push_back(std::move(group));
        }
        table.children=std::move(parts);
    }
    static Num designWidth(Node& n,Num limit){
        // Responsive CSS has already been resolved for the actual pane.
        // Only a remaining rigid table or explicit minimum widens the canvas.
        Num need=n.get("min-width").endsWith('%')?0:n.length("min-width",limit,0);
        if(n.tag=="table"&&!n.get("width").endsWith('%')){
            Num fixed=n.length("width",limit,0);
            if(fixed>0)need=qMax(need,qMin(n.length("max-width",limit,4096.),fixed));
        }
        if(n.tag=="table"){
            if(limit<680)wrapRecord(n,limit);
            // Use all data rows for intrinsic sizing. A long word in the
            // header and an identifier below it can be in different columns.
            std::vector<const Node*> rows;
            collectRows(n,rows);
            std::vector<Num> floors;
            int widest=0;
            Num rowFloor=0;
            for(auto row:rows){
                if(row->children.size()<2)continue;
                int i=0,textCells=0;
                Num total=0;
                for(auto& cell:row->children)if(cell.tag=="td"||cell.tag=="th"){
                    if(cell.stacks()||i>=80){textCells=0;break;}
                    Num word=wordFloor(cell);
                    if(word>0){
                        ++textCells;
                        Num inset=(cell.edges()+cell.sides("padding",limit)+cell.sides("margin",limit)).x();
                        Num needed=qMax(cell.minBox,word+inset+4);
                        total+=needed;
                        if(span(cell)==1){
                            if(int(floors.size())<=i)floors.resize(i+1);
                            floors[i]=qMax(floors[i],needed);
                        }
                    }
                    i+=span(cell);
                }
                if(textCells>=3)rowFloor=qMax(rowFloor,total);
                widest=qMax(widest,textCells);
            }
            if(widest>=3){
                Num data=0;
                for(auto size:floors)data+=size;
                n.gridMin=qMin(qMax(data,rowFloor),960.);
                need=qMax(need,n.gridMin);
            }
        }
        Num child=0;
        // Retain a data table's minimum through the containing wrappers.
        // A pair of large margins or a nested percentage column shouldn't
        // cancel out the room reserved for its headers and numbers.
        for(auto& c:n.children){
            child=qMax(child,designWidth(c,limit));
            n.gridMin=qMax(n.gridMin,c.gridMin);
        }
        if(child>0){
            if(n.tag=="div"&&n.get("max-width").endsWith("%")){
                const auto fraction=n.length("max-width",1.);
                if(fraction>=.5&&fraction<1&&child<640)child/=fraction;
            }
            need=qMax(need,child+n.sides("padding",limit).x()+n.sides("margin",limit).x());
        }
        return qMin(4096.,need);
    }

    // Reply editors often append a blank line at every nesting level.
    // Strip only that final run. Preserve breaks inside the conversation,
    // explicit spacers, preformatted text and the final visible line.
    static bool trimTail(Node& n,int& trailing){
        if(n.tag=="br"){
            if(++trailing>1)n.tag="#";
            return false;
        }
        if(n.tag=="#")return !n.text.trimmed().isEmpty();
        if(n.tag=="img"||n.tag=="hr"||n.tag=="pre"||n.face.pre)return true;
        for(auto it=n.children.rbegin();it!=n.children.rend();++it)
            if(trimTail(*it,trailing))return true;
        return n.length("height")>0;
    }
    Page(const J &source,const QList<QImage>& images,int w,const QString& empty,const QString& paper):width(w),
        heightLimit(source["plainText"].toBool()?320000:60000),
        lineLimit(source["plainText"].toBool()?8192:4500) {
        int remaining=14000;
        Face defaults;
        defaults.adaptive=!paper.isEmpty();
        defaults.paper=color(paper,defaults.paper);
        Node root(source,defaults,0,remaining,images);
        int trailing=0;
        trimTail(root,trailing);
        // Reflow fixed-width mail, including 1200px desktop templates, at
        // a readable scale. Preserve horizontal pan for larger data sheets.
        auto design=qMax(Num(w),designWidth(root,w));
        if(design<=1600.)design=qMin(design,Num(w)/.66);
        zoom=qBound(.66,Num(w)/design,1.);
        width=qMax(Num(w),Num(qCeil(design*zoom-.00001)));
        h=qMax(1.,layout(root,0,0,design,false)*zoom);
        if(!chars&&!drawn&&!empty.isEmpty()){
            // Never show a blank pane or expose an invisible hit target.
            layers.clear();width=w;zoom=1;
            Face face;
            face.ink=color(source["s"].toObject()["color"].toString(),Qt::gray);
            Paragraph text;
            text.push(empty,face);
            h=typeset(root,text,0,0,w);
        }
        if(h>heightLimit||!std::isfinite(h))throw std::runtime_error("size");
    }
    void draw(QPainter& p,QRectF viewport)const{
        p.setRenderHint(QPainter::Antialiasing,true);
        p.setRenderHint(QPainter::TextAntialiasing,true);
        p.save();p.scale(zoom,zoom);
        QRectF logical(viewport.left()/zoom,viewport.top()/zoom,viewport.width()/zoom,viewport.height()/zoom);
        for(const auto &layer:layers)if(layer.draw&&logical.intersects(layer.rect))layer.draw(p,layer.rect);
        p.restore();
    }
    Num typeset(const Node& n, Paragraph &text,Num x,Num y,Num w){
        if(text.text.isEmpty())return 0;
        if(text.alternate&&text.runs.size()==1&&w<120){
            // Missing social icons may have a full sentence as their alt
            // text. Do not stack a character per line or create a phantom
            // link. The simplified message still has the complete label.
            if(w<36)return qMin(24.,text.leading);
            auto& run=text.runs.front();
            auto metrics=QFontMetricsF(run.format.font());
            if(metrics.horizontalAdvance(text.text)>w*2.5){
                text.text=metrics.elidedText(text.text,Qt::ElideRight,qFloor(w)-1);
                run.length=int(text.text.size());
            }
        }
        if(text.text.size()==1&&text.text.front()==QChar::LineSeparator)return text.leading;
        if(text.text.size()>1 && text.text.endsWith(QChar::LineSeparator)){
            text.text.chop(1);
            if(!text.runs.isEmpty() && --text.runs.back().length==0)text.runs.removeLast();
        }
        if(!n.face.pre){
            if(text.leading>=28)text.fitTitle(w);
            text.fitSpaces(w);
        }
        auto lines=std::make_shared<QTextLayout>(text.text,n.face.font());
        lines->setFormats(text.runs);
        lines->setCacheEnabled(true);
        QTextOption options;
        options.setWrapMode(QTextOption::WrapAtWordBoundaryOrAnywhere);
        options.setUseDesignMetrics(true);
        if(n.face.rtl)options.setTextDirection(Qt::RightToLeft);
        lines->setTextOption(options);
        lines->beginLayout();
        Num used=0;
        int firstRun=0;
        while(true){
            auto line=lines->createLine();
            if(!line.isValid())break;
            Num indent=0;
            if(line.textStart()==0&&n.tag=="p"&&!n.face.rtl){
                // Word uses a negative first-line indent for list markers.
                // Only borrow space from this paragraph's own left margin.
                auto raw=n.get("text-indent");
                indent=raw.startsWith('-')?-std::min({x,n.length("margin-left",w),px(raw.mid(1),w,n.face.size,0)}):
                    qMin(w*.35,n.length("text-indent",w));
            }
            line.setLineWidth(qMax(1.,w-indent));
            const Num width=line.naturalTextWidth();
            const int from=line.textStart(),end=from+line.textLength();
            while(firstRun<text.runs.size()&&text.runs[firstRun].start+text.runs[firstRun].length<=from)++firstRun;
            // A large heading or inline icon should only increase leading
            // on its own line, not on every line of the paragraph.
            Num h=0;
            for(int k=firstRun;k<text.runs.size()&&text.runs[k].start<end;++k)
                h=qMax(h,text.runs[k].format.property(QTextFormat::UserProperty+2).toDouble());
            if(h<=0)h=line.height();
            Num left=indent+alignX(n.face.alignment,qMax(0.,w-indent-width));
            line.setPosition({left,used+(h-line.height())/2});
            const auto glyphs=QStringView(text.text).mid(from,end-from).trimmed();
            if(!glyphs.isEmpty()){
                chars+=int(glyphs.size());
                layers.push_back({{x+left,y+used,width,h},nullptr,true});
            }
            for(int k=firstRun;k<text.runs.size()&&text.runs[k].start<end;++k){
                const auto &r=text.runs[k];
                const auto id=r.format.property(QTextFormat::UserProperty+1);
                if(!id.isValid())continue;
                // QTextLine includes the trailing wrap space in textLength,
                // but excludes it from naturalTextWidth. It isn't clickable.
                int begin=qMax(r.start,from),stop=qMin(r.start+r.length,end);
                while(stop>begin&&text.text[stop-1].isSpace())--stop;
                if(begin==stop)continue;
                auto a=qBound(qMin(0.,indent),line.cursorToX(begin),w);
                auto b=qBound(qMin(0.,indent),line.cursorToX(stop),w);
                layers.push_back({{x+qMin(a,b),y+used,qAbs(b-a),h},nullptr,false,id.toInt()});
            }
            if(used>heightLimit||lineCount>=lineLimit)throw std::runtime_error("line limit");
            ++lineCount;
            used+=h;
        }
        lines->endLayout();
        layers.push_back({{x,y,w,used},[lines](QPainter&p,QRectF at){lines->draw(&p,at.topLeft());},false,-1,false,lines});
        return used;
    }
    static Num naturalText(const Node &n){
        if(n.tag=="br"||n.face.size<1||n.text.trimmed().isEmpty())return 0;
        return QFontMetricsF(n.face.font()).horizontalAdvance(n.text.simplified());
    }
    Num natural(const Node &n, Num cap)const{
        if(n.tag=="#"){
            Num text=naturalText(n);
            if(text>0){
                // Keep a small shaping allowance, and preserve spaces
                // either side of inline elements with different fonts.
                if(n.text.front().isSpace()||n.text.back().isSpace())
                    text+=QFontMetricsF(n.face.font()).horizontalAdvance(' ');
                text+=1;
            }
            return qMin(cap,text);
        }
        const auto surround=n.sides("padding",cap)+n.edges()+n.sides("margin",cap);
        Num avail=qMax(1.,cap-surround.x());
        if(n.tag=="img")return qMin(cap,qCeil(n.imageSize(avail).width())+surround.x());
        // A horizontal rule inside an auto-sized table spans its column.
        if((n.tag=="p"||n.tag=="hr")&&n.edges().y()>0&&n.length("width",avail,avail)==avail)
            return cap;
        // During intrinsic sizing a percentage depends on the very table
        // being measured. Resolve it later, once its parent has a width.
        Num fixed=n.get("width").endsWith('%')?-1:n.wide(avail,-1);
        // A one-pixel table cell is an old way to request the smallest
        // size that fits its children. A nested 100% table still needs its
        // full intrinsic width here. Empty spacer cells retain their hint.
        bool shrink=fixed>=0&&fixed<=3&&(n.tag=="td"||n.tag=="th"||n.tag=="table");
        if(fixed>=0&&!shrink)return qMin(cap,qMax(fixed+surround.x(),n.minBox+n.sides("margin",cap).x()));
        // An auto-width report with percentage headers can expand beyond
        // the width of its longest row to satisfy those percentages.
        if(n.tag=="tr"){
            Num percent=0;
            for(auto& c:n.children)if(c.tag=="th"&&c.get("width").endsWith("%"))percent+=c.length("width",100);
            if(percent>=99)return cap;
        }
        Num best=0,run=0,gap=0;
        for(auto& c:n.children){
            if(n.tag=="tr"||c.inlineStyle||c.inlineBox){
                if(c.tag=="br"){best=qMax(best,run);run=gap=0;continue;}
                if(c.space()){
                    if(run>0&&c.face.size>0)gap=QFontMetricsF(c.face.font()).horizontalAdvance(' ');
                    continue;
                }
                run+=gap+natural(c,avail);gap=0;
            }else{
                best=qMax(qMax(best,run),natural(c,avail));run=gap=0;
            }
        }
        Num value=qMin(n.length("max-width",avail,avail),qMax(fixed,Num(qCeil(qMax(best,run)))));
        if(n.tag=="td"&&n.get("white-space")=="nowrap"&&value>0)value+=2;
        return qMin(cap,qMax(value+surround.x(),n.minBox+n.sides("margin",cap).x()));
    }
    // Narrow width hints are common on prices and column labels. In a
    // browser those hints yield to the longest unbroken word in the cell.
    static Num wordFloor(const Node& n,bool noBreak=false,bool nested=false,bool compact=false){
        // A missing thumbnail should leave room for its abbreviated
        // caption without claiming the adjacent price column. Unbounded
        // alternative text still participates in normal word sizing.
        if(n.alternate&&n.length("width")>0&&n.length("width")<=96&&
           naturalText(n)>n.length("width")*2.5)
            return qMin(36.,n.length("width"));
        if(n.tag=="#"){
            if(n.face.size<1)return 0;
            if(noBreak)return qMin(naturalText(n)+1,n.face.size*18);
            auto metrics=QFontMetricsF(n.face.font());
            Num value=n.text.size()>2048?n.face.size*8:0;
            auto words=n.text.left(2048).simplified();
            if(compact)words.replace("-", "- ");
            for(auto& word:words.split(' ',Qt::SkipEmptyParts))
                value=qMax(value,metrics.horizontalAdvance(word));
            return qMin(qCeil(value)*1.,n.face.size*12);
        }
        if((n.tag=="table"&&!nested)||n.tag=="img")return 0;
        bool nowrap=!compact&&(noBreak||n.get("white-space")=="nowrap"||n.get("white-space")=="no-wrap");
        Num value=0;
        for(const auto& child:n.children){
            Num part=wordFloor(child,nowrap,nested,compact);
            value=nowrap?value+part:qMax(value,part);
        }
        if(n.tag=="a"&&n.inlineBox&&value>0){
            auto surround=n.sides("padding",0)+n.sides("margin",0)+n.edges();
            value+=qMin(64.,surround.x());
        }
        return nowrap?qMin(value,n.face.size*18):value;
    }
    Num hint(const Node& n,Num available)const{
        Num width=n.wide(available,-1);
        if(width<=0)return width;
        if(width<=3&&!n.get("width").endsWith('%'))return qMax(width,natural(n,available));
        if(!n.get("width").endsWith('%')&&width<112.)width=qMax(width,wordFloor(n));
        auto extra=n.sides("padding",available)+n.edges();
        return qMin(available,width+(n.get("box-sizing")=="border-box"?0:extra.x())+n.sides("margin",available).x());
    }
    Num readable(const Node& n,Num cap)const{
        // Reserve enough room for ordinary words. A narrow reader may
        // need a new row even if Qt could force every word to break.
        if(n.tag=="#")return qMin(naturalText(n),n.face.size*8);
        if(n.tag=="img"){
            // A percentage-sized image fills the column it is given.
            // It must not reserve the entire row as its minimum width.
            auto w=n.imageSize(cap).width();
            return n.get("width").endsWith('%')?qMin(w,32.):w;
        }
        auto pad=n.sides("padding",cap)+n.edges();
        auto val=n.get("width");
        if(!val.endsWith('%')&&n.length("width",cap)>0) {
            return qMin(cap,n.wide(cap,cap)+pad.x());
        }
        Num total=0;
        for(auto &child:n.children){
            Num required=readable(child,cap);
            if(n.tag=="tr")total+=required;
            else total=qMax(total,required);
        }
        return qMin(cap,total+pad.x());
    }
    // Compute one grid for the rows of a report. Independent per-row sizing
    // can put the values under the wrong column headings. Nested layout tables
    // have their own grids, and explicit mobile stacking wins over the grid.
    std::map<const Node*,std::vector<Num>> grid;
    static int span(const Node& cell){
        return qBound(1,cell.get("colspan").toInt(),40);
    }
    static void collectRows(const Node& root,std::vector<const Node*>& rows){
        for(const auto& child:root.children){
            if(child.tag=="tr")rows.push_back(&child);
            else if(child.tag=="tbody"||child.tag=="thead"||child.tag=="tfoot")collectRows(child,rows);
        }
    }
    // A 100% text cell next to an intrinsic-size picture is a request to
    // fill the remaining space. Reduce percentage requests first, keeping
    // room for the minimum content of automatic columns and fixed widths.
    static void reserveColumns(std::vector<Num>& widths,const std::vector<Num>& minimum,
                               const std::vector<bool>& relative,Num available){
        Num wanted=0,flex=0;
        for(size_t i=0;i<widths.size();++i){
            wanted+=widths[i]>0?widths[i]:minimum[i];
            if(relative[i])flex+=qMax(0.,widths[i]-minimum[i]);
        }
        if(wanted<=available||flex<=0)return;
        Num shrink=qMin(1.,(wanted-available)/flex);
        for(size_t i=0;i<widths.size();++i)if(relative[i])
            widths[i]-=shrink*qMax(0.,widths[i]-minimum[i]);
    }
    // A nested table can hold the only visible text of a column, for
    // example a stack of links next to a postal address.
    static Num columnFloor(const Node& cell){
        Num word=wordFloor(cell);
        if(word==0)word=qMin(110.,wordFloor(cell,false,true));
        return word;
    }
    static void protectLabels(std::vector<Num>& fixed,std::vector<Num>& unbroken,Num available){
        int count=int(fixed.size());
        // A few pixels of rounding can break a heading, amount or link.
        // Share spare room with shorter columns only if the whole row fits.
        Num deficit=0,spare=0;
        for(int i=0;i<count;++i){
            deficit+=qMax(0.,unbroken[i]-fixed[i]);
            spare+=qMax(0.,fixed[i]-unbroken[i]);
        }
        if(deficit>spare+.01){
            // No combination of columns can fit all unbroken words. Share
            // the compression across the entire grid, including colspans.
            // Keep icon-only columns from disappearing in a narrow pane.
            Num total=0;
            for(int i=0;i<count;++i){
                if(unbroken[i]<1)unbroken[i]=qMin(fixed[i],32.);
                total+=unbroken[i];
            }
            for(int i=0;i<count;++i)fixed[i]=available*unbroken[i]/total;
        }else if(deficit>0&&spare>0){
            auto share=qMin(spare,deficit);
            for(int i=0;i<count;++i){
                const Num delta=unbroken[i]-fixed[i];
                fixed[i]+=delta*(delta>0?share/deficit:share/spare);
            }
        }
    }
    struct Cell {
        const Node* box;
        int col, row=0, end=1;
    };
    std::vector<Num> columns(const std::vector<Cell>& cells,int count,Num available){
        std::vector<Num> preferred(count),fixed(count),minimum(count),unbroken(count);
        std::vector<bool> relative(count);
        // Size individual columns before satisfying wider spanning cells. A
        // colspan must not force every column underneath it to the same size.
        for(auto slot:cells){
            auto& cell=*slot.box;
            if(span(cell)!=1)continue;
            int i=slot.col;
            preferred[i]=qMax(preferred[i],natural(cell,available));
            minimum[i]=qMax(minimum[i],readable(cell,available));
            const Num word=columnFloor(cell);
            Num inset=(cell.sides("padding",available)+cell.edges()+cell.sides("margin",available)).x();
            unbroken[i]=qMax(unbroken[i],qMax(qMax(cell.minBox,cell.gridMin),word>0?word+inset+1:inset));
            Num requested=hint(cell,available);
            if(requested<=0)continue;
            if(cell.get("width").endsWith('%')&&cell.length("width",100)<=5)
                requested=qMax(requested,qMin(preferred[i],available*.45));
            if(requested>fixed[i]){
                fixed[i]=requested;
                relative[i]=cell.get("width").endsWith('%');
            }
        }
        for(auto slot:cells){
            int n=span(*slot.box);
            if(n==1)continue;
            Num need=natural(*slot.box,available);
            for(int i=slot.col;i<slot.col+n;i++)need-=preferred[i];
            if(need>0)for(int i=slot.col;i<slot.col+n;i++)preferred[i]+=need/n;
            // A multi-column address or signature can be the only content
            // constraining its tracks. Give that text a minimum too.
            const auto& cell=*slot.box;
            const Num word=wordFloor(cell);
            if(word>0||cell.gridMin>0){
                Num required=qMax(word+2,qMin(natural(cell,available),cell.face.size*10))+
                    (cell.sides("padding",available)+cell.edges()).x();
                required=qMax(required,cell.gridMin);
                auto relativeHint=cell.attr.value("width").toString();
                if(relativeHint.endsWith('%'))required=qMax(required,qMin(available*.7,px(relativeHint,available)));
                for(int i=slot.col;i<slot.col+n;i++)required-=unbroken[i];
                if(required>0)for(int i=slot.col;i<slot.col+n;i++)unbroken[i]+=required/n;
            }
        }
        reserveColumns(fixed,minimum,relative,available);
        Num rigid=0,flex=0,floor=0;int flexible=0;
        for(int i=0;i<count;++i){
            if(fixed[i]>0)rigid+=fixed[i];
            else{
                flex+=preferred[i];
                minimum[i]=qMin(minimum[i],preferred[i]);
                floor+=minimum[i];++flexible;
            }
        }
        Num remaining=qMax(0.,available-rigid);
        if(!flexible||rigid+floor>available){
            Num ratio=available/qMax(1.,rigid+floor);
            for(int i=0;i<count;++i)fixed[i]=(fixed[i]>0?fixed[i]:minimum[i])*ratio;
        }else if(remaining<flex){
            Num ratio=(remaining-floor)/qMax(.001,flex-floor);
            for(int i=0;i<count;++i)if(fixed[i]<=0)
                fixed[i]=minimum[i]+(preferred[i]-minimum[i])*ratio;
        }else{
            auto minmax=std::minmax_element(preferred.begin(),preferred.end());
            bool even=flexible==count&&*minmax.second<=1.7*(*minmax.first);
            for(int i=0;i<count;++i)if(fixed[i]<=0)
                fixed[i]=even?available/count:preferred[i]+(remaining-flex)/flexible;
        }
        Num full=0;
        for(auto size:unbroken)full+=size;
        if(full>available&&count>=3){
            // A no-wrap heading can consume half a narrow table, breaking
            // every neighboring amount. Relax padding and allow breaks at
            // spaces and hyphens before dividing any word or number.
            std::vector<Num> compact(count);
            for(auto slot:cells){
                auto& cell=*slot.box;
                if(span(cell)!=1)continue;
                Num word=wordFloor(cell,false,false,true);
                if(word<=0)continue;
                auto edge=cell.edges()+cell.sides("margin",available);
                auto pad=qMin(1.,cell.sides("padding",available).x());
                Num need=qMax(cell.gridMin,word+edge.x()+pad+1);
                compact[slot.col]=qMax(compact[slot.col],need);
            }
            Num minimumSum=0;
            for(int i=0;i<count;++i){
                if(compact[i]<=0)compact[i]=unbroken[i];
                compact[i]=qMin(compact[i],unbroken[i]);
                minimumSum+=compact[i];
            }
            if(minimumSum<full){
                Num share=qMax(0.,(available-minimumSum)/(full-minimumSum));
                for(int i=0;i<count;++i)unbroken[i]=compact[i]+share*(unbroken[i]-compact[i]);
            }
        }
        protectLabels(fixed,unbroken,available);
        return fixed;
    }
    void planTable(const Node& table,Num available){
        std::vector<const Node*> rows;
        collectRows(table,rows);
        std::map<int,std::vector<const Node*>> groups;
        int header=0;
        for(auto row:rows){
            bool heading=false;
            int count=0;
            for(auto& cell:row->children)if(cell.tag=="td"||cell.tag=="th"){
                if(cell.stacks()||cell.get("rowspan").toInt()>1){count=0;break;}
                heading|=cell.tag=="th";
                count+=span(cell);
            }
            if(count>=2&&count<=80){
                groups[count].push_back(row);
                if(heading)header=qMax(header,count);
            }
        }
        // Summary rows in a data table often omit the final cells. Use
        // the header grid even if a row contains only the first two fields.
        if(header>0&&header==groups.rbegin()->first){
            auto& group=groups[header];
            for(auto it=groups.begin();it->first<header;++it){
                group.insert(group.end(),it->second.begin(),it->second.end());
                it->second.clear();
            }
        }
        for(const auto &[count,group]:groups){
            if(group.empty())continue;
            if(group.size()<2&&count<4)continue;
            std::vector<Cell> cells;
            for(auto row:group){
                int i=0;
                for(auto& cell:row->children)if(cell.tag=="td"||cell.tag=="th"){
                    cells.push_back({&cell,i});
                    i+=span(cell);
                }
            }
            const auto widths=columns(cells,count,available);
            for(auto row:group){
                int i=0;auto& rowWidths=grid[row];
                for(auto& cell:row->children)if(cell.tag=="td"||cell.tag=="th"){
                    Num total=0;
                    for(int x=0;x<span(cell);++x)total+=widths[i++];
                    rowWidths.push_back(total);
                }
            }
        }
    }
    static Num offsetY(const Node& cell,Num extra){
        auto align=cell.get("vertical-align");
        if(align.isEmpty())align=cell.get("valign");
        return align=="top"?0:align=="bottom"?extra:extra/2;
    }
    void finishCell(const Node& cell,size_t begin,size_t end,Num top,Num extra){
        // Only the cell's own border and fill stretch to the common row
        // height. Descendants and their hit targets move together inside it.
        if(begin<end&&layers[begin].cellFrame){
            auto& frame=layers[begin++].rect;
            frame.translate(0,top);
            frame.setHeight(frame.height()+extra);
        }
        Num delta=top+offsetY(cell,extra);
        if(delta!=0)for(auto i=begin;i<end;++i)layers[i].rect.translate(0,delta);
    }
    // Cells spanning rows share a single grid within their row group. Measure
    // each cell once, then position its paint and hit rectangles together.
    Num spanningRows(const Node& section,Num x,Num y,Num available){
        std::vector<const Node*> rows;
        collectRows(section,rows);
        if(rows.size()<2)return -1;
        bool spans=false;
        for(auto row:rows)for(auto& c:row->children)if(c.tag=="td"||c.tag=="th"){
            if(c.stacks())return -1;
            if(c.get("rowspan").toInt()>1)spans=true;
        }
        if(!spans)return -1;
        const int count=int(rows.size());
        int cols=0;
        std::vector<int> occupied(80);
        std::vector<Cell> cells;
        for(int r=0;r<count;r++){
            int col=0;
            for(auto& c:rows[r]->children)if(c.tag=="td"||c.tag=="th"){
                while(col<80&&occupied[col]>r)++col;
                int next=col+span(c);
                if(next>80)return -1;
                int end=r+qBound(1,c.get("rowspan").toInt(),count-r);
                cells.push_back({&c,col,r,end});
                for(;col<next;++col)occupied[col]=qMax(end,occupied[col]);
            }
            cols=qMax(cols,col);
        }
        auto xPos=columns(cells,cols,available);
        xPos.insert(xPos.begin(),0.);
        for(int i=0;i<cols;++i)xPos[i+1]+=xPos[i];
        std::vector<Num> heights(count),sizes;
        for(int r=0;r<count;r++)heights[r]=rows[r]->vertical("height",-1,0);
        std::vector<size_t> starts;
        for(auto c:cells){
            starts.push_back(layers.size());
            Num w=xPos[c.col+span(*c.box)]-xPos[c.col];
            Num h=layout(*c.box,x+xPos[c.col],y,w,true);
            sizes.push_back(h);
            if(c.end==c.row+1)heights[c.row]=qMax(heights[c.row],h);
        }
        starts.push_back(layers.size());
        // Prefix sums let each spanning cell constrain the end of its final
        // row without walking every covered row, even for a long rowspan.
        std::vector<Num> tops(count+1);
        size_t at=0;
        for(int r=0;r<count;r++){
            tops[r+1]=qMax(tops[r+1],tops[r]+heights[r]);
            for(;at<cells.size()&&cells[at].row==r;++at){
                auto end=cells[at].end;
                tops[end]=qMax(tops[end],tops[r]+sizes[at]);
            }
        }
        for(size_t i=0;i<cells.size();++i){
            const auto& c=cells[i];
            finishCell(*c.box,starts[i],starts[i+1],tops[c.row],qMax(0.,tops[c.end]-tops[c.row]-sizes[i]));
        }
        return tops.back();
    }
    Num row(const Node &n,Num x,Num y,Num w){
        std::vector<const Node*> cells;
        for(auto& c:n.children)if(c.tag=="td"||c.tag=="th")cells.push_back(&c);
        if(cells.empty())return 0;
        std::vector<Num> widths(cells.size(),0),pref(cells.size(),0),heights(cells.size(),0);
        std::vector<size_t> begin;
        std::vector<size_t> pending;
        Num minLine=0;
        std::vector<Num> minimum;
        for (auto cell:cells){
            auto needed=readable(*cell,w);
            // A fluid picture can be wrapped in a legacy cell naming its
            // full-resolution width inside a half-width CSS table cell.
            // Size that column from the CSS and any actual text instead.
            if(cell->get("display")=="table-cell"&&cell->get("width").endsWith('%'))
                needed=qMin(needed,qMax(cell->wide(w,0),columnFloor(*cell)));
            minimum.push_back(qMax(1.,needed));
            minLine+=needed;
        }
        const bool block=std::any_of(cells.begin(),cells.end(),[](const Node* cell){return cell->stacks();});
        auto planned=grid.find(&n);
        // Rows of independent cards, separated by small empty gutters,
        // wrap as cards when their combined width exceeds the pane.
        if(!block&&cells.size()>=2&&(minLine>w*1.2||(w<315&&minLine>w*.75)||
            (w<390&&cells.size()==2&&cells.front()->get("width")=="50%"&&cells.back()->get("width")=="50%"))){
            std::vector<const Node*> panels;
            for(auto cell:cells){
                if(std::any_of(cell->children.begin(),cell->children.end(),[](const Node& c){
                    return c.tag=="table"||((c.tag=="img"||c.alternate)&&c.get("width")=="100%"&&
                        px(c.attr.value("width").toString())>128);
                })&&cell->wide(w,w)>=qMin(96.,w*.3))panels.push_back(cell);
                else if(cell->wide(w,w)>32||std::any_of(cell->children.begin(),cell->children.end(),[](const Node& c){
                    return c.tag!="img"&&c.tag!="br"&&(c.tag!="#"||!c.text.trimmed().isEmpty());
                })){panels.clear();break;}
            }
            if(panels.size()>1){
                size_t tracks=panels.size()==2?1:qBound(1,int((w+12)/164),int(panels.size())-1);
                Num used=0, column=(w-12*(tracks-1))/tracks;
                for(size_t start=0;start<panels.size();start+=tracks){
                    if(start>0)used+=12;
                    auto count=qMin(tracks,panels.size()-start);
                    Num left=x+(tracks-count)*(column+12)/2, high=0;
                    for(size_t j=0;j<count;++j){
                        auto& cell=*panels[start+j];
                        Num size=cell.get("width").endsWith('%')?column:qBound(1.,cell.wide(column,column),column);
                        high=qMax(high,layout(cell,left+(column-size)/2,y+used,size,true,true));
                        left+=column+12;
                    }
                    used+=high;
                }
                return used;
            }
        }
        // A small product card often contains its own two-column table
        // for a label and a price. Keep the price intact below the label
        // when the paired cells no longer fit, retaining their alignment.
        if(!block&&w<144&&cells.size()==2&&planned!=grid.end()&&
           cells.front()->face.alignment=="left"&&cells.back()->face.alignment=="right"&&
           (minLine>w||columnFloor(*cells.back())>planned->second.back()+.5)){
            Num used=0;
            for(auto cell:cells)used+=layout(*cell,x,y+used,w,true,true);
            return used;
        }
        if(cells.size()>1&&(block||(planned==grid.end()&&cells.size()<4&&minLine>w+.5))){
            Num used=0;
            for(auto cell:cells){
                if(used>0)used+=12;
                // A 1% cell beside a 99% cell is a shrink-to-fit hint.
                // Once stacked, both occupy their own full-width line.
                Num size=cell->get("width").endsWith('%')?w:qBound(1.,cell->wide(w,w),w);
                used+=layout(*cell,x+(w-size)/2,y+used,size,true,true);
            }
            return used;
        }
        if(planned!=grid.end()){
            widths=planned->second;
            Num total=0;
            for(auto width:widths)total+=width;
            if(total>w)for(auto& width:widths)width*=w/total;
        }
        else{
            std::vector<bool> relative(cells.size(),false);
            for(size_t i=0;i<cells.size();i++){
                auto &cell=*cells[i];
                pref[i]=natural(cell,w);
                Num fixed=hint(cell,w);
                if(fixed>=0){
                    widths[i]=fixed;
                    relative[i]=cell.get("width").endsWith('%');
                    if(relative[i]&&cell.length("width",100)<=5)
                        widths[i]=qMax(widths[i],qMin(pref[i],w*.45));
                }else pending.push_back(i);
            }
            reserveColumns(widths,minimum,relative,w);
            Num free=w;
            for(auto value:widths)free-=value;
            if(free<0 || (!pending.empty()&&free<Num(pending.size()))){
                Num factor=qMax(0.,w-Num(pending.size()))/qMax(1.,w-free);
                free=w;
                for(auto &v:widths){v*=factor;free-=v;}
            }
            while(!pending.empty()){
                auto it=std::min_element(pending.begin(),pending.end(),[&](auto i,auto j){return pref[i]<pref[j];});
                Num average=free/pending.size();
                bool gutters=pref[*it]<=.1&&std::all_of(pending.begin(),pending.end(),[&](auto i){return pref[i]<=.1;});
                if(gutters||pref[*it]>=average||pending.size()==1){
                    for(auto i:pending)widths[i]=average;
                    free=0;break;
                }
                widths[*it]=pref[*it];free-=widths[*it];pending.erase(it);
            }
            if(free>0)widths.back()+=free;
            if(cells.size()>1){
                std::vector<Num> floor;
                for(auto cell:cells){
                    Num word=columnFloor(*cell);
                    Num inset=(cell->sides("padding",w)+cell->edges()).x();
                    floor.push_back(word>0?word+inset+1:0);
                }
                protectLabels(widths,floor,w);
            }
        }
        Num height=qMax(n.vertical("min-height",-1,0),n.vertical("height",-1,0));
        for(size_t i=0;i<cells.size();i++){
            begin.push_back(layers.size());
            Num width=widths[i];
            if(cells[i]->get("float")=="right")width=qMin(width,qMax(1.,natural(*cells[i],width)));
            heights[i]=layout(*cells[i],x+widths[i]-width,y,width,true);
            height=qMax(height,heights[i]);x+=widths[i];
        }
        begin.push_back(layers.size());
        for(size_t i=0;i<cells.size();i++){
            finishCell(*cells[i],begin[i],begin[i+1],0,height-heights[i]);
        }
        return height;
    }
    struct Corners {
        Num tl,tr,br,bl;
        bool rounded()const{return tl>0||tr>0||br>0||bl>0;}
        QPainterPath shape(QRectF r,Num inset=0)const{
            QPainterPath path;
            if(r.isEmpty())return path;
            // Scale all radii together when adjacent arcs would overlap.
            Num scale=std::min({1.,r.width()/std::max({tl+tr,bl+br,1.}),
                r.height()/std::max({tl+bl,tr+br,1.})});
            auto size=[&](Num a){return qMax(0.,a*scale-inset);};
            Num a=size(tl),b=size(tr),c=size(br),d=size(bl);
            r.adjust(inset,inset,-inset,-inset);
            if(r.isEmpty())return path;
            if(a==b&&a==c&&a==d){path.addRoundedRect(r,a,a);return path;}
            const auto l=r.left(),t=r.top(),x=r.right(),y=r.bottom();
            path.moveTo(l+a,t);path.lineTo(x-b,t);
            if(b>0)path.arcTo(x-2*b,t,2*b,2*b,90,-90);
            path.lineTo(x,y-c);
            if(c>0)path.arcTo(x-2*c,y-2*c,2*c,2*c,0,-90);
            path.lineTo(l+d,y);
            if(d>0)path.arcTo(l,y-2*d,2*d,2*d,-90,-90);
            path.lineTo(l,t+a);
            if(a>0)path.arcTo(l,t,2*a,2*a,180,-90);
            path.closeSubpath();
            return path;
        }
    };
    static Corners corners(const Node& n,Num basis){
        return {n.length("border-top-left-radius",basis),n.length("border-top-right-radius",basis),
                n.length("border-bottom-right-radius",basis),n.length("border-bottom-left-radius",basis)};
    }
    static auto paintBox(const Node& n,Insets border,QColor fill,Corners radii){
        auto pen=[&](const QString& edge,Num size){
            auto key="border-"+edge+"-";
            auto style=n.get(key+"style");
            auto pattern=style=="dashed"?Qt::DashLine:style=="dotted"?Qt::DotLine:Qt::SolidLine;
            return QPen(color(n.get(key+"color"),n.face.ink),size,pattern,Qt::FlatCap);
        };
        auto top=pen("top",border.t),right=pen("right",border.r);
        auto left=pen("left",border.l),bottom=pen("bottom",border.b);
        return [=](QPainter &p,QRectF r){
            if(fill.alpha()>0){
                if(radii.rounded())p.fillPath(radii.shape(r),fill);
                else p.fillRect(r,fill);
            }
            if(border.t>0&&top==bottom&&top==right&&top==left&&radii.rounded()){
                p.strokePath(radii.shape(r,border.t/2),top);
            }else if(border.x()+border.y()>0){
                p.save();
                if(radii.rounded())p.setClipPath(radii.shape(r),Qt::IntersectClip);
                auto side=[&](const QPen& stroke,QRectF box,bool horizontal){
                    if(stroke.style()==Qt::SolidLine)p.fillRect(box,stroke.color());
                    else{
                        p.setPen(stroke);
                        if(horizontal)p.drawLine(QLineF(box.left(),box.center().y(),box.right(),box.center().y()));
                        else p.drawLine(QLineF(box.center().x(),box.top(),box.center().x(),box.bottom()));
                    }
                };
                if(border.t)side(top,{r.left(),r.top(),r.width(),border.t},true);
                if(border.r)side(right,{r.right()-border.r,r.top(),border.r,r.height()},false);
                if(border.b)side(bottom,{r.left(),r.bottom()-border.b,r.width(),border.b},true);
                if(border.l)side(left,{r.left(),r.top(),border.l,r.height()},false);
                p.restore();
            }
        };
    }
    // Adjacent inline formatting contexts share a line. This covers a
    // linked image beside text, matching percentage columns, and legacy
    // aligned tables. Measure against the containing width exactly once,
    // then translate the paint layers and the link areas as a unit.
    Num outerWidth(const Node& n,Num cap,Num basis)const{
        auto margin=n.sides("margin",cap);
        auto inside=n.sides("padding",cap)+n.edges();
        Num avail=qMax(1.,cap-margin.x());
        Num w=n.tag=="img"?n.imageSize(avail,basis).width():n.wide(avail,-1);
        if((n.tag=="div"||n.tag=="dt"||n.tag=="dd")&&n.inlineBox&&w>0&&w<146&&n.get("width").endsWith('%')){
            // Let a narrow percentage column wrap to the following line
            // as a unit when its label would break every few letters.
            auto needed=readable(n,avail);
            if(needed>w*1.35)w=qMax(w,needed-inside.x());
        }
        if(n.tag=="table"&&w>=0&&w<qMin(220.,avail)){
            // Very small width hints request a shrink-to-fit table. Honor
            // non-wrapping captions and keep at least one word per line.
            std::vector<const Node*> rows;
            collectRows(n,rows);
            for(auto row:rows){
                Num minimum=0;
                for(auto& cell:row->children)if(cell.tag=="td"||cell.tag=="th"){
                    Num word=wordFloor(cell);
                    if(word>0){
                        Num floor=word+(cell.sides("padding",avail)+cell.edges()+cell.sides("margin",avail)).x()+2;
                        if(cell.get("white-space")=="nowrap")floor=qMax(floor,natural(cell,avail));
                        else floor=qMax(floor,qMin(natural(cell,avail),cell.face.size*8));
                        minimum+=floor;
                    }else{
                        // A nested report can be wider than the wrapper's
                        // hint (e.g. width="100" around a 600px table).
                        Num nested=0;
                        for(auto& child:cell.children)if(child.tag=="table"){
                            if(w<=48||child.length("width")>w)nested=qMax(nested,natural(child,avail));
                            // A short floating order summary still needs
                            // enough space for its nested identifier.
                            else if(!n.floatSide().isEmpty()&&n.get("width").endsWith('%')&&
                                    child.get("width")=="100%"&&cell.children.size()<=3)
                                nested=qMax(nested,qMin(avail*.85,natural(child,avail)));
                        }
                        minimum+=nested;
                    }
                }
                w=qMax(w,qMin(avail,minimum+inside.x()));
            }
        }
        if(w<0){
            if((n.tag=="table"&&n.get("display")!="block")||n.inlineBox)w=qMax(0.,natural(n,cap)-margin.x());
            else w=qMin(avail,n.length("max-width",avail,avail)+(n.get("box-sizing")=="border-box"?0:inside.x()));
        }else if(n.tag!="table"&&n.tag!="img"&&n.get("box-sizing")!="border-box")w+=inside.x();
        if(n.tag=="div"&&n.get("display")=="flex"&&w<=48&&w<avail)
            for(auto& c:n.children)w=qMax(w,natural(c,avail));
        w=qMax(w,qMax(n.minBox,n.gridMin));
        return qMin(cap,margin.x()+qBound(0.,qMax(w,n.length("min-width",avail)),avail));
    }
    Num inlineFlow(const Node& n,size_t first,size_t last,Num x,Num y,Num room,Num basis){
        // Keep a pair of fixed-width floated panels together if the reader
        // is slightly narrower than their desktop widths. The common case
        // is two addresses under a single heading.
        auto a=first,b=last;
        while(a<b&&n.children[a].space())++a;
        while(b>a&&n.children[b-1].space())--b;
        if(b>a+1&&room>=250){
            auto& start=n.children[a];
            auto& end=n.children[b-1];
            if(start.tag=="div"&&end.tag=="div"&&!start.floatSide().isEmpty()&&
               !end.floatSide().isEmpty()&&start.floatSide()!=end.floatSide()&&
               std::all_of(n.children.begin()+a+1,n.children.begin()+b-1,[](const Node& c){return c.space();})){
                const bool leftFirst=start.floatSide()=="left";
                auto& left=leftFirst?start:end;
                auto& right=leftFirst?end:start;
                auto l=left.length("width"),r=right.length("width");
                if(l>=115&&r>=115&&l+r>room&&l+r<room*1.35){
                    auto w=(room-8)*l/(l+r);
                    auto h=layout(left,x,y,w,true);
                    return qMax(h,layout(right,x+w+8,y,room-w-8,true));
                }
            }
        }
        struct Piece{
            size_t begin,end;
            Num width,height,space;
            const Node* box;
        };
        std::vector<Piece> row;
        Num used=0,advance=0,high=0;
        auto commit=[&](){
            if(row.empty())return;
            Num extra=qMax(0.,room-advance);
            bool floats=false;
            for(auto& p:row)if(p.box&&!p.box->floatSide().isEmpty())floats=true;
            Num start=floats?0:alignX(n.face.alignment,extra),end=room;
            bool rtl=n.face.rtl&&!floats;
            if(rtl)end=start+advance;
            for(auto& p:row){
                bool right=rtl||(p.box&&p.box->floatSide()=="right");
                Num left;
                if(right){end-=p.width+p.space;left=end;}
                else{start+=p.space;left=start;start+=p.width;}
                Num dy=p.box?offsetY(*p.box,high-p.height):(high-p.height)/2;
                for(size_t j=p.begin;j<p.end;j++)layers[j].rect.translate(left,dy);
            }
            used+=high;row.clear();high=advance=0;
        };
        Num gap=0;
        for(size_t i=first;i<last;){
            const auto& c=n.children[i];
            if(c.space()){
                gap=c.face.size>0?QFontMetricsF(c.face.font()).horizontalAdvance(' '):0;
                ++i;continue;
            }
            if(c.tag=="br"){
                if(row.empty())used+=c.face.height();
                else commit();
                gap=0;++i;continue;
            }
            const Node* box=c.inlineBox?&c:nullptr;
            Num width=0;
            Paragraph text;
            if(box){
                ++i;
                width=outerWidth(c,room,basis);
            }else{
                while(i<last&&n.children[i].inlineStyle&&n.children[i].tag!="br")text.append(n.children[i++]);
                if(text.text.isEmpty())continue;
                if(!c.text.isEmpty()&&c.text.front().isSpace()&&gap==0)
                    gap=QFontMetricsF(c.face.font()).horizontalAdvance(' ');
                for(auto& run:text.runs){
                    width+=QFontMetricsF(run.format.font()).horizontalAdvance(text.text.mid(run.start,run.length));
                    if(width>=room)break;
                }
                // Leave room for a final glyph's right bearing, e.g. an
                // italic capital or the crossbar of a lowercase f.
                width=qMin(room,Num(qCeil(width+1.25)));
            }
            if(width<.1)continue;
            if(advance+width<=room+.5)gap=qMin(gap,qMax(0.,room-advance-width));
            if(!row.empty()&&advance+gap+width>room+.5){
                // A natural text run after a small icon may wrap beside it.
                if(!box&&room-advance-gap>qMax(48.,room*.5))width=room-advance-gap;
                else commit();
            }
            if(row.empty())gap=0;
            size_t begin=layers.size();
            Num height=box?layout(c,x,y+used,room,false,false,basis,true):
                typeset(n,text,x,y+used,width);
            row.push_back({begin,layers.size(),width,height,gap,box});
            advance+=width+gap;high=qMax(height,high);
            gap=!box&&text.pending?QFontMetricsF(c.face.font()).horizontalAdvance(' '):0;
        }
        commit();
        return used;
    }
    std::map<qint64,QImage> lightIcons;
    bool styleLogo(QImage& image,const Face& face,Num w,Num h){
        // Small transparent black glyphs vanish on dark paper. Only
        // recolor a monochrome mask. Keep the colors in other artwork.
        if(!face.adaptive||face.paper.lightness()>112||!image.hasAlphaChannel())return false;
        const bool icon=w>=12&&w<=68&&h>=12&&h<=68&&w>=.7*h&&w<=1.4*h&&
                        image.width()<=192&&image.height()<=192;
        const bool logo=w>=36&&h<=128&&w>=1.2*h;
        if(!icon&&!logo)return false;
        if(auto it=lightIcons.find(image.cacheKey());icon&&it!=lightIcons.end()){
            image=it->second;return false;
        }
        int total=0,clear=0,solid=0,dark=0,ink=0,light=0;
        bool mono=icon;
        int dx=icon?1:qMax(1,image.width()/48),dy=icon?1:qMax(1,image.height()/32);
        for(int y=0;y<image.height();y+=dy)for(int x=0;x<image.width();x+=dx){
            const auto pixel=image.pixelColor(x,y);
            ++total;
            if(pixel.alpha()<20)++clear;
            else if(mono&&(pixel.value()>72||pixel.value()-std::min({pixel.red(),pixel.blue(),pixel.green()})>12))mono=false;
            if(pixel.alpha()>145){
                ++solid;
                int gray=qGray(pixel.rgb());
                if(gray<91)++dark;
                if(pixel.value()<64)++ink;
                if(gray>192)++light;
            }
        }
        if(mono&&clear*5>total&&solid*40>total){
            auto &lit=lightIcons[image.cacheKey()];
            lit=image.convertToFormat(QImage::Format_ARGB32_Premultiplied);
            QPainter mask(&lit);
            mask.setCompositionMode(QPainter::CompositionMode_SourceIn);
            mask.fillRect(lit.rect(),QColor(230,232,234));
            mask.end();
            image=lit;
            return false;
        }
        // A colored emblem can account for half of a wordmark while
        // all its lettering is black. Keep the original pixels over a
        // neutral backing unless that would wash out pale lettering.
        bool wordmark=w>=2*h&&ink*5>=solid*2&&light*12<solid;
        return logo&&clear*5>total&&solid*25>total&&(dark*5>=solid*3||wordmark);
    }
    Num layout(const Node &n,Num x, Num y,Num cap,bool allocated,bool stacked=false,Num heightBasis=-1,bool inLine=false){
        if(cap<=0)return 0;
        auto margin=n.sides("margin",cap);
        auto border=n.edges();
        auto inside=n.sides("padding",cap)+border;
        if(stacked){inside.l=border.l;inside.r=border.r;}
        if(margin.x()>0&&cap<200&&(n.tag=="p"||n.tag=="div")){
            auto word=wordFloor(n);
            if(word>0)margin.fit(cap,word+1);
        }
        auto avail=qMax(1.,cap-margin.x());
        // Empty paragraphs in mail-editor markup should not accumulate
        // vertical margins. Keep any intentional spacer or divider.
        if(n.tag=="p"&&n.children.empty()&&inside.y()==0&&n.length("height")==0)
            return qMin(margin.t,margin.b);
        // A normal row follows the column grid. Legacy width attributes
        // on tr/tbody must not collapse the whole row to a few pixels.
        const bool gridBox=n.tag=="tr"||n.tag=="tbody"||n.tag=="thead"||n.tag=="tfoot";
        Num w=allocated||gridBox?avail:outerWidth(n,cap,heightBasis)-margin.x();
        // Broken Office exports sometimes wrap an entire table in a
        // one-pixel paragraph. A non-clipping wrapper permits overflow.
        if((n.tag=="p"||n.tag=="div")&&w<=2&&avail>2&&n.get("overflow").isEmpty()&&
            std::any_of(n.children.begin(),n.children.end(),[](const Node& c){return c.tag=="table";}))w=avail;
        if(w<.1)return 0;
        // Rigid desktop padding cannot be allowed to displace a complete
        // paragraph outside a narrow pane. Keep an inner column for text.
        inside.fit(w,qMin(160.,w*(w>=120 ? .72 : .54)));
        if(n.gridMin>0)inside.fit(w,qMin(w-border.x()-2,n.gridMin));
        if((allocated||n.tag=="p"||n.tag=="a")&&inside.x()>border.x()+2&&w<256){
            // Reduce the gutters before breaking a price or short label.
            Num needed=wordFloor(n);
            if(needed>0)inside.fit(w,qMin(w-border.x()-1,needed+1));
        }
        QString align=(n.tag=="table"||n.tag=="img"||n.inlineBox)?n.outer:n.blockAlign;
        if(n.center())align="center";
        if(!n.floatSide().isEmpty())align=n.floatSide();
        if(n.get("margin-left")=="auto"&&n.get("margin-right")!="auto")align="right";
        const Num offset=(inLine||allocated)?0:alignX(align,avail-w);
        x+=margin.l+offset;
        y+=margin.t;
        if(n.tag=="img"){
            QImage image=n.bitmap();
            Num height=n.imageSize(avail,heightBasis).height();
            if(image.isNull()){
                if(w>=140&&height>=28){
                    auto ink=n.face.ink;
                    layers.push_back({{x,y,w,height},[ink](QPainter&p,QRectF r){
                        p.save();
                        QColor wash=ink;wash.setAlpha(14);
                        p.setBrush(wash);p.setPen(Qt::NoPen);
                        p.drawRoundedRect(r,4,4);
                        QFont label("Segoe UI");label.setPixelSize(12);
                        p.setFont(label);p.setPen(ink);
                        p.drawText(r,Qt::AlignCenter,"Image not loaded");
                        p.restore();
                    }});
                }
                return height+margin.y();
            }
            auto fit=n.get("object-fit");
            auto radii=corners(n,qMin(w,height));
            bool backdrop=styleLogo(image,n.face,w,height);
            layers.push_back({{x,y,w,height},[image,radii,fit,backdrop](QPainter&p,QRectF r){
                p.save();
                if(radii.rounded())p.setClipPath(radii.shape(r),Qt::IntersectClip);
                if(backdrop)p.fillRect(r,QColor(230,232,234));
                if(fit=="cover"||fit=="contain"){
                    auto size=QSizeF(image.size()).scaled(r.size(),fit=="cover"?Qt::KeepAspectRatioByExpanding:Qt::KeepAspectRatio);
                    p.setClipRect(r,Qt::IntersectClip);
                    r=QRectF(r.center().x()-size.width()/2,r.center().y()-size.height()/2,size.width(),size.height());
                }
                p.drawImage(r,image);p.restore();
            },true,n.link});
            ++drawn;
            return height+margin.y();
        }
        QColor bg=color(n.get("background-color"),color(n.get("bgcolor")));
        auto index=layers.size();
        bool background=bg.alpha()||border.x()||border.y();
        if(background)layers.push_back({{x,y,w,0},paintBox(n,border,bg,corners(n,w)),false,-1,allocated});
        if(n.tag=="tr"){
            Num height=row(n,x+inside.l,y+inside.t,qMax(1.,w-inside.x()))+inside.y();
            if(background)layers[index].rect.setHeight(height);
            return height+margin.y();
        }
        Num left=x+inside.l, top=y+inside.t, room=qMax(1.,w-inside.x()), used=0;
        // A percentage bar can carry a caption extending past its fill.
        // Honor visible overflow only up to the containing cell's edge.
        if(n.tag=="div"&&!inLine&&n.get("overflow")=="visible")
            room=qMax(room,avail-offset-inside.x());
        Num specified=n.vertical("height",heightBasis,-1);
        // Decorative backgrounds can be unavailable when external images
        // are blocked. Avoid a screen of empty space or a blank link.
        if((n.tag=="div"||n.tag=="a")&&specified>160&&
            std::all_of(n.children.begin(),n.children.end(),[](const Node& c){return c.space();}))
            specified=24;
        Num markerHeight=0;
        if(n.tag=="li"&&n.face.size>=1&&!n.get("marker").isEmpty()&&!n.children.empty()){
            Paragraph marker;
            marker.push(n.get("marker"),n.face);
            auto indent=QFontMetricsF(n.face.font()).horizontalAdvance(marker.text)+2;
            if(left<indent+6){
                Num dx=qMin(indent+6-left,qMax(0.,room-1.));
                left+=dx;room-=dx;
            }
            markerHeight=typeset(n,marker,left-indent-6,top,indent);
        }
        if(n.tag=="table")planTable(n,room);
        Paragraph para;
        auto flush=[&](){
            if(para.text.isEmpty())return;
            used+=typeset(n,para,left,top+used,room);para=Paragraph{};
        };
        const size_t firstChild=layers.size();
        const bool section=n.tag=="tbody"||n.tag=="thead"||n.tag=="tfoot";
        const Num group=section?spanningRows(n,left,top,room):-1;
        Num previousMargin=0;
        int blanks=0;
        if(group>=0)used=group;
        else for(size_t i=0;i<n.children.size();){
            size_t j=i,boxes=0,items=0,only=i;
            while(j<n.children.size()){
                auto& child=n.children[j];
                if(!child.inlineBox&&!child.inlineStyle)break;
                if(child.inlineBox){++boxes;only=j;}
                if(!child.space())++items;
                ++j;
            }
            if(j==i){
                auto& block=n.children[i++];
                if(block.tag=="p"&&!block.face.pre&&block.get("height").isEmpty()&&
                   std::all_of(block.children.begin(),block.children.end(),[](const Node& c){
                       return c.tag=="br"||(c.tag=="#"&&c.text.trimmed().isEmpty());
                   })){
                    if(++blanks>3)continue;
                }else blanks=0;
                // Collapse adjoining positive margins across whitespace-only
                // text nodes. Table rows and inline blocks never collapse.
                bool collapse=block.tag=="p"||block.tag=="div"||block.tag=="blockquote"||
                    block.tag=="ul"||block.tag=="ol"||block.tag=="pre"||
                    (block.tag.size()==2&&block.tag[0]=='h'&&block.tag[1].isDigit());
                if(collapse)used-=qMin(previousMargin,block.length("margin-top",room));
                Num extent=layout(block,left,top+used,room,false,false,specified);
                previousMargin=collapse?qMin(extent,block.length("margin-bottom",room)):0;
                used+=extent;
            }else{
                if(items>0){previousMargin=0;blanks=0;}
                if(!boxes){
                    for(size_t k=i;k<j;++k)para.append(n.children[k]);
                    flush();
                }else if(items==1)used+=layout(n.children[only],left,top+used,room,false,false,specified);
                else used+=inlineFlow(n,i,j,left,top+used,room,specified);
                i=j;
            }
            if(used>heightLimit)throw std::runtime_error("height bound");
        }
        used=qMax(used,markerHeight);
        // min-height doesn't force the height of a normal table cell.
        const bool cell=n.tag=="td"||n.tag=="th";
        const Num minimum=cell&&n.get("display")!="block"?0:n.vertical("min-height",heightBasis,0);
        auto height=qMax(qMax(minimum,specified)+border.y(),used+inside.y());
        if(n.tag=="p"&&height==0)return qMin(margin.t,margin.b);
        if((n.tag=="td"||n.tag=="th")&&height>used+inside.y()){
            Num dy=offsetY(n,height-used-inside.y());
            for(size_t i=firstChild;i<layers.size();++i)layers[i].rect.translate(0,dy);
        }
        if(background)layers[index].rect.setHeight(height);
        if(n.tag=="a"&&n.link>=0&&n.inlineBox&&height>0&&inside.x()+inside.y()>0){
            // Include button padding only if a visible label or image exists.
            for(size_t i=firstChild;i<layers.size();++i)if(layers[i].link==n.link&&!layers[i].rect.isEmpty()){
                layers.push_back({{x,y,w,height},nullptr,false,n.link});break;
            }
        }
        return height+margin.y();
    }
};
} // namespace MailFlow
