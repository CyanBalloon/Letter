// Test variant of the native reader. Sources are a restricted style tree and
// indexed, already decoded pictures. No HTML, live URLs, browser coordinates
// or font files from senders reach this layout path.
#include <QtCore/QJsonArray>
#include <QtCore/QJsonDocument>
#include <QtCore/QJsonObject>
#include <QtCore/QRegularExpression>
#include <QtGui/QTextLayout>
#include <QtGui/QPainterPath>
#include <QtGui/QFontMetricsF>
#include <functional>
#include <memory>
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
    else if(value.endsWith("em")){value.chop(2);scale=em;}
    else if(value.endsWith("pt")){value.chop(2);scale=96.0/72;}
    bool ok=false;
    Num raw=value.toDouble(&ok);
    return ok && std::isfinite(raw)?qBound(0.,raw*scale,2048.):fallback;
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
};
struct Face {
    Num size=15,leading=0,tracking=0;
    QString family="Segoe UI",alignment="left";
    QColor ink=Qt::black;
    int weight=400;
    bool italic=false,underline=false;
    Num height()const{return leading>0?leading:qRound(size*1.36);}
    QFont font()const{
        QFont f;
        f.setFamilies({family,"Segoe UI Emoji","Segoe UI Symbol","Arial","Letter Sans"});
        f.setPixelSize(qMax(1,qRound(size)));
        f.setWeight(QFont::Weight(qBound(100,weight,900)));
        if(tracking!=0)f.setLetterSpacing(QFont::AbsoluteSpacing,tracking);
        f.setItalic(italic);
        f.setUnderline(underline);
        f.setHintingPreference(QFont::PreferVerticalHinting);
        return f;
    }
    QTextCharFormat format()const{
        QTextCharFormat fmt;fmt.setFont(font());fmt.setForeground(ink);return fmt;
    }
};
struct Node {
    QString tag,text;
    J css,attr;
    int slot=-1;
    Face face;
    bool inlineStyle=false,atom=false;
    std::vector<Node> children;
    QString get(const QString &key)const{
        auto value=css.value(key).toString();
        return value.isEmpty()?attr.value(key).toString():value;
    }
    QImage bitmap()const {return pictures.value("mailpic:"+QString::number(slot));}
    Num length(const QString& key,Num ref=0,Num fallback=0)const{return px(get(key),ref,face.size,fallback);}
    Num border(const QString &side)const{
        auto key="border-"+side+"-";
        auto style=get(key+"style");
        if(style.isEmpty()||style=="none"||style=="hidden")return 0;
        return qMin(32.,length(key+"width"));
    }
    Insets edges()const{return {border("top"),border("right"),border("bottom"),border("left")};}
    Insets sides(const QString &type, Num ref)const{
        return {length(type+"-top",ref),length(type+"-right",ref),length(type+"-bottom",ref),length(type+"-left",ref)};
    }
    Num wide(Num ref,Num fallback)const{
        return qMin(length("max-width",ref,ref),length("width",ref,fallback));
    }
    bool center()const{
        return (get("margin-left")=="auto"&&get("margin-right")=="auto")||
            (tag=="table"&&get("align")=="center");
    }
    Node(const QJsonValue &v,Face parent,int depth,int &budget):face(parent){
        if(--budget<0||depth>80)throw std::runtime_error("layout bound");
        if(v.isString()){
            tag="#"; text=v.toString(); inlineStyle=atom=true;return;
        }
        auto o=v.toObject();tag=o.value("t").toString();
        css=o.value("s").toObject();attr=o.value("a").toObject();
        if(tag=="img")slot=o.value("ref").toInt(-1);
        auto family=get("font-family").toLower();
        if(family.contains("system-ui")||family.contains("segoe ui,"))face.family="Segoe UI";
        else if(family.contains("segoe ui symbol"))face.family="Segoe UI Symbol";
        else if(family.contains("arial")||family.contains("helvetica"))face.family="Arial";
        else if(family.contains("times"))face.family="Times New Roman";
        else if(!family.isEmpty())face.family="Letter Sans";
        face.size=qMin(96.,px(get("font-size"),parent.size,parent.size,parent.size));
        auto spacing=get("letter-spacing");
        if(spacing.endsWith("px"))face.tracking=qBound(-face.size*0.1,spacing.chopped(2).toDouble(),face.size*0.4);
        else if(spacing=="normal")face.tracking=0;
        auto lh=get("line-height");
        if(lh=="normal")face.leading=0;
        else if(!lh.isEmpty()){
            face.leading=px(lh,face.size,face.size,0);
            if(face.leading>0 && face.leading<8 && lh.back().isDigit())face.leading*=face.size;
            face.leading=qMin(256.,face.leading);
        }
        auto weight=get("font-weight");
        if(weight=="bold"||tag=="strong"||tag=="b")face.weight=700;
        else if(weight=="normal")face.weight=400;
        else if(weight.toInt()>=100)face.weight=weight.toInt();
        if(get("font-style")=="italic"||tag=="em"||tag=="i")face.italic=true;
        if(tag=="u"||get("text-decoration-line").contains("underline"))face.underline=true;
        face.ink=color(get("color"),face.ink);
        auto align=get("text-align");
        if(align.isEmpty()&&(tag=="td"||tag=="th"||tag=="p"))align=get("align");
        if(align=="left"||align=="center"||align=="right")face.alignment=align;
        atom=true;
        const auto list=o.value("c").toArray();
        for(auto child:list) {
            children.emplace_back(child,face,depth+1,budget);
            if(!children.back().inlineStyle)atom=false;
        }
        inlineStyle=atom&&(tag=="br"||tag=="span"||tag=="a"||tag=="b"||tag=="em"||tag=="i"||
                    tag=="u"||tag=="strong"||tag=="font"||tag=="small"||tag=="sup"||tag=="sub")
               && get("display")!="block"&&get("display")!="inline-block";
    }
};
struct Layer {
    QRectF rect;
    std::function<void(QPainter&,QRectF)> draw;
    bool content=false;
};
static Num alignX(QString align,Num space){
    if(align=="center")return space/2;
    return align=="right"?space:0;
}

struct Paragraph {
    QString text;
    QList<QTextLayout::FormatRange> runs;
    Num leading=0;
    bool pending=false;
    void push(const QString&s,const Face& f){
        if(s.isEmpty())return;
        runs.append({int(text.size()),int(s.size()),f.format()});
        text+=s;
        leading=qMax(leading,qMax(f.height(),f.size));
    }
    void append(const Node& n){
        if(n.tag=="br"){
            pending=false; push(QString(QChar::LineSeparator),n.face);return;
        }
        if(n.tag=="#"){
            if(n.face.size<1)return;
            QString out;
            for(const auto c:n.text){
                if(c=='\t'||c=='\r'||c=='\n'||c==' '||c=='\f'){pending=true;continue;}
                if(pending&&(!out.isEmpty()||(!text.isEmpty()&&!text.endsWith(QChar::LineSeparator))))out+=' ';
                pending=false;
                out+=c;
            }
            push(out,n.face);
            return;
        }
        if(n.length("padding-left")>0 && !text.isEmpty()){
            auto s=n.face;s.size=qBound(1.,n.length("padding-left"),72.);
            push(QString(QChar(0x2003)),s);
        }
        for(auto &child:n.children)append(child);
    }
};
struct Page {
    Layers layers;
    int chars=0,drawn=0,lineCount=0;
    Num h=0,width=0,furthest=0;
    int collisions=0,clipCount=0;
    Page(const QString& encoded,int w):width(w) {
        auto source=QJsonDocument::fromJson(encoded.toUtf8());
        int remaining=12000;
        if(!source.isObject())throw std::runtime_error("input");
        Node root(source.object(),Face{},0,remaining);
        h=layout(root,0,0,w,false);
        for(auto a=layers.cbegin();a!=layers.cend();++a){
            if(!a->content)continue;
            furthest=qMax(furthest,a->rect.right());
            if(a->rect.left() < -0.6 || a->rect.right()>w+0.6||a->rect.top() < -0.6 ||a->rect.bottom()>h+0.6)++clipCount;
            if(layers.size()>1200)continue;
            for(auto b=a+1;b!=layers.cend();++b){
                if(!b->content)continue;
                auto area=a->rect.intersected(b->rect);
                if(area.width()>1.0&&area.height()>1.0)++collisions;
            }
        }
        std::fprintf(stderr,"checks lines=%d pictures=%d outside=%d overlaps=%d width=%d height=%d\n",lineCount,drawn,clipCount,collisions,w,qCeil(h));
    }
    void draw(QPainter& p,QRectF viewport)const{
        p.setRenderHint(QPainter::Antialiasing,true);
        p.setRenderHint(QPainter::TextAntialiasing,true);
        for(const auto &layer:layers)if(layer.draw&&viewport.intersects(layer.rect))layer.draw(p,layer.rect);
    }
    Num typeset(const Node& n, Paragraph &text,Num x,Num y,Num w){
        if(text.text.isEmpty())return 0;
        if(text.text.size()>1 && text.text.endsWith(QChar::LineSeparator)){
            text.text.chop(1);
            if(!text.runs.isEmpty() && --text.runs.back().length==0)text.runs.removeLast();
        }
        auto lines=std::make_shared<QTextLayout>(text.text,n.face.font());
        lines->setFormats(text.runs);
        lines->setCacheEnabled(true);
        QTextOption options;
        options.setWrapMode(QTextOption::WrapAtWordBoundaryOrAnywhere);
        options.setUseDesignMetrics(true);
        lines->setTextOption(options);
        lines->beginLayout();
        Num used=0;
        chars+=text.text.size();
        while(true){
            auto line=lines->createLine();
            if(!line.isValid())break;
            line.setLineWidth(qMax(1.,w));
            const Num width=line.naturalTextWidth();
            Num h=qMax(text.leading,qMax(n.face.size,n.face.leading));
            if(h<=0)h=line.height();
            Num left=alignX(n.face.alignment,qMax(0.,w-width));
            line.setPosition({left,used+(h-line.height())/2});
            layers.push_back({{x+left,y+used,width,h},nullptr,true});
            ++lineCount;
            used+=h;
        }
        lines->endLayout();
        layers.push_back({{x,y,w,used},[lines](QPainter&p,QRectF at){lines->draw(&p,at.topLeft());}});
        return used;
    }
    static Num naturalText(const Node &n){
        if(n.tag=="br"||n.face.size<1||n.text.trimmed().isEmpty())return 0;
        return QFontMetricsF(n.face.font()).horizontalAdvance(n.text.simplified());
    }
    Num natural(const Node &n, Num cap)const{
        if(n.tag=="#")return qMin(cap,naturalText(n));
        const auto surround=n.sides("padding",cap)+n.edges()+n.sides("margin",cap);
        Num avail=qMax(1.,cap-surround.x());
        Num fixed=n.wide(avail,-1);
        if(fixed>=0)return qMin(cap,fixed+surround.x());
        if(n.tag=="img")return qMin(cap,qreal(n.bitmap().width())+surround.x());
        Num best=0,run=0;
        for(auto& c:n.children){
            if(n.tag=="tr"||c.inlineStyle){
                if(c.tag=="br"){best=qMax(best,run);run=0;continue;}
                run+=natural(c,avail);
            }else{
                best=qMax(qMax(best,run),natural(c,avail));run=0;
            }
        }
        Num value=qMin(n.length("max-width",avail,avail),qCeil(qMax(best,run))*1.);
        return qMin(cap,value+surround.x());
    }
    Num readable(const Node& n,Num cap)const{
        // Reserve enough room for ordinary words. A narrow reader may
        // need a new row even if Qt could force every word to break.
        if(n.tag=="#")return qMin(naturalText(n),n.face.size*8);
        if(n.tag=="img")return qMin(Num(n.bitmap().width()),n.wide(cap,cap));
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
    // Size each row from its own containing block. Reserve fixed icon and
    // control cells first, then divide the rest among wrapping text cells.
    Num row(const Node &n,Num x,Num y,Num w){
        std::vector<const Node*> cells;
        for(auto& c:n.children)if(c.tag=="td"||c.tag=="th")cells.push_back(&c);
        if(cells.empty())return 0;
        std::vector<Num> widths(cells.size(),0),pref(cells.size(),0),heights(cells.size(),0);
        std::vector<size_t> begin;
        std::vector<size_t> pending;
        Num minLine=0;
        for (auto cell:cells)minLine+=readable(*cell,w);
        if(cells.size()>1&&minLine>w+.5){
            Num used=0;
            for(auto cell:cells){
                if(used>0)used+=12;
                Num block=qBound(1.,cell->wide(w,w),w);
                used+=layout(*cell,x+(w-block)/2,y+used,block,true,true);
            }
            return used;
        }
        Num free=w;
        for(size_t i=0;i<cells.size();i++){
            auto &cell=*cells[i];
            pref[i]=natural(cell,w);
            Num fixed=cell.wide(w,-1);
            if(fixed>=0){
                widths[i]=qMin(w,fixed+(cell.sides("padding",w)+cell.edges()).x());
                free-=widths[i];
            }else pending.push_back(i);
        }
        if(free<0 || (!pending.empty()&&free<Num(pending.size()))){
            Num factor=qMax(0.,w-Num(pending.size()))/qMax(1.,w-free);
            free=w;
            for(auto &v:widths){v*=factor;free-=v;}
        }
        while(!pending.empty()){
            auto it=std::min_element(pending.begin(),pending.end(),[&](auto i,auto j){return pref[i]<pref[j];});
            Num average=free/pending.size();
            if(pref[*it]>=average||pending.size()==1){
                for(auto i:pending)widths[i]=average;
                free=0;break;
            }
            widths[*it]=pref[*it];free-=widths[*it];pending.erase(it);
        }
        if(free>0)widths.back()+=free;
        Num height=0;
        for(size_t i=0;i<cells.size();i++){
            begin.push_back(layers.size());
            heights[i]=layout(*cells[i],x,y,widths[i],true);
            height=qMax(height,heights[i]);x+=widths[i];
        }
        begin.push_back(layers.size());
        for(size_t i=0;i<cells.size();i++){
            auto align=cells[i]->get("vertical-align");
            if(align.isEmpty())align=cells[i]->get("valign");
            auto extra=height-heights[i];
            Num dy=align=="top"?0:align=="bottom"?extra:extra/2;
            if(dy>0)for(auto j=begin[i];j<begin[i+1];++j)layers[j].rect.translate(0,dy);
        }
        return height;
    }
    static auto paintBox(const Node& n,Insets border,QColor fill,Num radius){
        QColor top=color(n.get("border-top-color"),n.face.ink);
        QColor right=color(n.get("border-right-color"),n.face.ink);
        QColor left=color(n.get("border-left-color"),n.face.ink);
        QColor bottom=color(n.get("border-bottom-color"),n.face.ink);
        return [=](QPainter &p,QRectF r){
            Num rad=qMin(radius,qMin(r.width(),r.height())/2);
            if(fill.alpha()>0){
                QPainterPath path;path.addRoundedRect(r,rad,rad);p.fillPath(path,fill);
            }
            if(border.t>0 && border.l==border.t&&border.r==border.t&&border.b==border.t&&rad>0){
                Num half=border.t/2;
                p.save();p.setBrush(Qt::NoBrush);p.setPen(QPen(top,border.t));
                p.drawRoundedRect(r.adjusted(half,half,-half,-half),qMax(0.,rad-half),qMax(0.,rad-half));p.restore();
            }else{
                if(border.t)p.fillRect(QRectF(r.left(),r.top(),r.width(),border.t),top);
                if(border.r)p.fillRect(QRectF(r.right()-border.r,r.top(),border.r,r.height()),right);
                if(border.b)p.fillRect(QRectF(r.left(),r.bottom()-border.b,r.width(),border.b),bottom);
                if(border.l)p.fillRect(QRectF(r.left(),r.top(),border.l,r.height()),left);
            }
        };
    }
    Num layout(const Node &n,Num x, Num y,Num cap,bool allocated,bool stacked=false){
        if(cap<=0)return 0;
        auto margin=n.sides("margin",cap);
        auto border=n.edges();
        auto inside=n.sides("padding",cap)+border;
        if(stacked){inside.l=border.l;inside.r=border.r;}
        auto avail=qMax(1.,cap-margin.x());
        // Empty paragraphs in mail-editor markup should not accumulate
        // vertical margins. Keep any intentional spacer or divider.
        if(n.tag=="p"&&n.children.empty()&&inside.y()==0&&n.length("height")==0)
            return qMax(margin.t,margin.b)*(margin.t>0&&margin.b>0?1:0);
        Num w=avail;
        if(!allocated){
            w=n.wide(avail,-1);
            if(w<0) {
                if(n.tag=="img")w=qMin(avail,qreal(n.bitmap().width()));
                else if(n.tag=="table"||n.get("display")=="inline-block")w=natural(n,avail);
                else w=avail;
            }
            w=qBound(0.,w,avail);
        }
        if(w<.1)return 0;
        QString align=n.center()?"center":"left";
        if(n.tag=="img"||n.get("display")=="inline-block")align=n.face.alignment;
        x+=margin.l+alignX(align,avail-w);
        y+=margin.t;
        Num radius=n.length("border-top-left-radius",w);
        if(n.tag=="img"){
            QImage image=n.bitmap();
            if(image.isNull())return 0;
            Num height=n.length("height",w,qRound(w*image.height()/image.width()));
            layers.push_back({{x,y,w,height},[image,radius](QPainter&p,QRectF r){
                p.save();
                if(radius>0){
                    QPainterPath path;
                    auto rad=qMin(radius,qMin(r.width(),r.height())/2);
                    path.addRoundedRect(r,rad,rad);p.setClipPath(path,Qt::IntersectClip);
                }
                p.drawImage(r,image);p.restore();
            },true});
            ++drawn;
            return height+margin.y();
        }
        if(n.tag=="tr")return row(n,x,y,w);
        QColor bg=color(n.get("background-color"),color(n.get("bgcolor")));
        auto index=layers.size();
        bool background=bg.alpha()||border.x()||border.y();
        if(background)layers.push_back({{x,y,w,0},paintBox(n,border,bg,radius)});
        Num left=x+inside.l, top=y+inside.t, room=qMax(1.,w-inside.x()), used=0;
        Paragraph para;
        auto flush=[&](){
            if(para.text.isEmpty())return;
            used+=typeset(n,para,left,top+used,room);para=Paragraph{};
        };
        for(auto &child:n.children){
            if(child.inlineStyle)para.append(child);
            else {
                flush();
                used+=layout(child,left,top+used,room,false);
            }
            if(used>40000)throw std::runtime_error("height bound");
        }
        flush();
        auto height=qMax(n.length("height",cap,0)+border.y(),used+inside.y());
        if(background)layers[index].rect.setHeight(height);
        return height+margin.y();
    }
};
} // namespace MailFlow
