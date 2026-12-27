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
    else if(value.endsWith("em")){value.chop(2);scale=em;}
    else if(value.endsWith("pt")){value.chop(2);scale=96.0/72;}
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
    int slot=-1,link=-1;
    QImage picture;
    Face face;
    Num minBox=0;
    bool inlineStyle=false,atom=false;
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
        return {length(type+"-top",ref),length(type+"-right",ref),length(type+"-bottom",ref),length(type+"-left",ref)};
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
            // Reserve a known box while images load, without inventing an
            // aspect ratio or giving a blank image a clickable surface.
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
        if(get("display")!="block")return false;
        // Some templates use a pair of empty, block-styled table cells
        // for gutters. They still occupy columns on either side of the mail.
        if(length("width")<=0)return true;
        return std::any_of(children.begin(),children.end(),[](const Node& c){
            return c.tag!="#"||!c.text.trimmed().isEmpty();
        });
    }
    Node(const QJsonValue &v,Face parent,int depth,int &budget,const QList<QImage> &images,int id=-1):face(parent){
        link=id;
        if(--budget<0||depth>80)throw std::runtime_error("layout bound");
        if(v.isString()){
            tag="#"; text=v.toString(); inlineStyle=atom=true;return;
        }
        auto o=v.toObject();tag=o.value("t").toString();
        css=o.value("s").toObject();attr=o.value("a").toObject();
        if(tag=="a")link=o.value("link").toInt(link);
        if(tag=="img"){
            slot=o.value("ref").toInt(-1);
            if(slot>=0&&slot<images.size())picture=images[slot];
            if(picture.isNull()){
                const auto alt=o.value("alt").toString();
                if(!alt.isEmpty()&&face.size>0) {
                    tag="#";text=alt;inlineStyle=atom=true;
                    face.size=qMin(face.size,15.);face.leading=21;
                    return;
                }
            }
        }
        auto family=get("font-family").toLower();
        if(family.contains("letter serif")||family.contains("georgia"))face.family="Letter Serif";
        else if(family.contains("system-ui")||family.contains("segoe ui,"))face.family="Segoe UI";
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
            children.emplace_back(child,face,depth+1,budget,images,link);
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
        inlineStyle=atom&&(tag=="br"||tag=="span"||tag=="a"||tag=="b"||tag=="em"||tag=="i"||
                    tag=="u"||tag=="strong"||tag=="font"||tag=="small"||tag=="sup"||tag=="sub")
               && get("display")!="block"&&get("display")!="inline-block";
    }
};
struct Layer {
    QRectF rect;
    std::function<void(QPainter&,QRectF)> draw;
    bool content=false;
    int link=-1;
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
    void push(const QString&s,const Face& f,int link=-1){
        if(s.isEmpty())return;
        auto format=f.format();
        if(link>=0)format.setProperty(QTextFormat::UserProperty+1,link);
        runs.append({int(text.size()),int(s.size()),format});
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
            push(out,n.face,n.link);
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
    Num h=0,width=0,zoom=1;
    static Num designWidth(const Node& n,Num limit){
        // Responsive CSS has already been resolved for the actual pane.
        // Only a remaining rigid table or explicit minimum widens the canvas.
        Num need=n.get("min-width").endsWith('%')?0:n.length("min-width",limit,0);
        if(n.tag=="table"&&!n.get("width").endsWith('%')){
            Num fixed=n.length("width",limit,0);
            if(fixed>0)need=qMax(need,qMin(n.length("max-width",limit,4096.),fixed));
        }
        Num child=0;
        for(const auto& c:n.children)child=qMax(child,designWidth(c,limit));
        if(child>0)need=qMax(need,child+n.sides("padding",limit).x()+n.sides("margin",limit).x());
        return qMin(4096.,need);
    }

    Page(const J &source,const QList<QImage>& images,int w):width(w) {
        int remaining=14000;
        Node root(source,Face{},0,remaining,images);
        auto design=qMax(Num(w),designWidth(root,w));
        zoom=qBound(.66,Num(w)/design,1.);
        width=qMax(Num(w),Num(qCeil(design*zoom-.00001)));
        h=qMax(1.,layout(root,0,0,design,false)*zoom);
        if(h>60000||!std::isfinite(h))throw std::runtime_error("size");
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
        int firstRun=0;
        chars+=text.text.size();
        while(true){
            auto line=lines->createLine();
            if(!line.isValid())break;
            line.setLineWidth(qMax(1.,w));
            const Num width=line.naturalTextWidth();
            // An explicit line height on all the inline runs can be tighter
            // than the reader's default inherited by the surrounding cell.
            Num h=qMax(text.leading,qMax(n.face.size,qMin(line.height(),n.face.leading)));
            if(h<=0)h=line.height();
            Num left=alignX(n.face.alignment,qMax(0.,w-width));
            line.setPosition({left,used+(h-line.height())/2});
            layers.push_back({{x+left,y+used,width,h},nullptr,true});
            const int from=line.textStart(),end=from+line.textLength();
            while(firstRun<text.runs.size()&&text.runs[firstRun].start+text.runs[firstRun].length<=from)++firstRun;
            for(int k=firstRun;k<text.runs.size()&&text.runs[k].start<end;++k){
                const auto &r=text.runs[k];
                const auto id=r.format.property(QTextFormat::UserProperty+1);
                if(!id.isValid())continue;
                auto a=line.cursorToX(qMax(r.start,from)),b=line.cursorToX(qMin(r.start+r.length,end));
                layers.push_back({{x+qMin(a,b),y+used,qAbs(b-a),h},nullptr,false,id.toInt()});
            }
            if(used>60000||lineCount>4500)throw std::runtime_error("line limit");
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
        if(n.tag=="img")return qMin(cap,n.imageSize(avail).width()+surround.x());
        // During intrinsic sizing a percentage depends on the very table
        // being measured. Resolve it later, once its parent has a width.
        Num fixed=n.get("width").endsWith('%')?-1:n.wide(avail,-1);
        if(fixed>=0)return qMin(cap,qMax(fixed+surround.x(),n.minBox+n.sides("margin",cap).x()));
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
        return qMin(cap,qMax(value+surround.x(),n.minBox+n.sides("margin",cap).x()));
    }
    Num readable(const Node& n,Num cap)const{
        // Reserve enough room for ordinary words. A narrow reader may
        // need a new row even if Qt could force every word to break.
        if(n.tag=="#")return qMin(naturalText(n),n.face.size*8);
        if(n.tag=="img")return n.imageSize(cap).width();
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
    struct Cell {
        const Node* box;
        int col, row=0, end=1;
    };
    std::vector<Num> columns(const std::vector<Cell>& cells,int count,Num available){
        std::vector<Num> preferred(count),fixed(count),minimum(count);
        std::vector<bool> relative(count);
        // Size individual columns before satisfying wider spanning cells. A
        // colspan must not force every column underneath it to the same size.
        for(auto slot:cells){
            auto& cell=*slot.box;
            if(span(cell)!=1)continue;
            int i=slot.col;
            preferred[i]=qMax(preferred[i],natural(cell,available));
            minimum[i]=qMax(minimum[i],readable(cell,available));
            Num limit=cell.wide(available,-1);
            if(limit<=0)continue;
            Num requested=qMin(available,limit+(cell.sides("padding",available)+cell.edges()).x());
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
        return fixed;
    }
    void planTable(const Node& table,Num available){
        std::vector<const Node*> rows;
        collectRows(table,rows);
        std::map<int,std::vector<const Node*>> groups;
        for(auto row:rows){
            int count=0;
            for(auto& cell:row->children)if(cell.tag=="td"||cell.tag=="th"){
                if(cell.stacks()||cell.get("rowspan").toInt()>1){count=0;break;}
                count+=span(cell);
            }
            if(count>=2&&count<=80)groups[count].push_back(row);
        }
        for(const auto &[count,group]:groups){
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
            auto delta=tops[c.row]+offsetY(*c.box,tops[c.end]-tops[c.row]-sizes[i]);
            for(size_t j=starts[i];j<starts[i+1];++j)layers[j].rect.translate(0,delta);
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
            minimum.push_back(qMax(1.,needed));
            minLine+=needed;
        }
        const bool block=std::any_of(cells.begin(),cells.end(),[](const Node* cell){return cell->stacks();});
        auto planned=grid.find(&n);
        if(cells.size()>1&&(block||(planned==grid.end()&&cells.size()<4&&minLine>w+.5))){
            Num used=0;
            for(auto cell:cells){
                if(used>0)used+=12;
                Num block=qBound(1.,cell->wide(w,w),w);
                used+=layout(*cell,x+(w-block)/2,y+used,block,true,true);
            }
            return used;
        }
        if(planned!=grid.end())widths=planned->second;
        else{
        std::vector<bool> relative(cells.size(),false);
        for(size_t i=0;i<cells.size();i++){
            auto &cell=*cells[i];
            pref[i]=natural(cell,w);
            Num fixed=cell.wide(w,-1);
            if(fixed>=0){
                widths[i]=qMin(w,fixed+(cell.sides("padding",w)+cell.edges()).x());
                relative[i]=cell.get("width").endsWith('%');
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
            if(pref[*it]>=average||pending.size()==1){
                for(auto i:pending)widths[i]=average;
                free=0;break;
            }
            widths[*it]=pref[*it];free-=widths[*it];pending.erase(it);
        }
        if(free>0)widths.back()+=free;
        }
        Num height=0;
        for(size_t i=0;i<cells.size();i++){
            begin.push_back(layers.size());
            Num width=widths[i];
            if(cells[i]->get("float")=="right")width=qMin(width,qMax(1.,natural(*cells[i],width)));
            heights[i]=layout(*cells[i],x+widths[i]-width,y,width,true);
            height=qMax(height,heights[i]);x+=widths[i];
        }
        begin.push_back(layers.size());
        for(size_t i=0;i<cells.size();i++){
            Num dy=offsetY(*cells[i],height-heights[i]);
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
    Num layout(const Node &n,Num x, Num y,Num cap,bool allocated,bool stacked=false,Num heightBasis=-1){
        if(cap<=0)return 0;
        auto margin=n.sides("margin",cap);
        auto border=n.edges();
        auto inside=n.sides("padding",cap)+border;
        if(stacked){inside.l=border.l;inside.r=border.r;}
        auto avail=qMax(1.,cap-margin.x());
        // Empty paragraphs in mail-editor markup should not accumulate
        // vertical margins. Keep any intentional spacer or divider.
        if(n.tag=="p"&&n.children.empty()&&inside.y()==0&&n.length("height")==0)
            return qMin(margin.t,margin.b);
        Num w=avail;
        if(!allocated){
            w=n.tag=="img"?n.imageSize(avail,heightBasis).width():n.wide(avail,-1);
            if(w<0) {
                if(n.tag=="table"||n.get("display")=="inline-block")w=natural(n,avail);
                else w=avail;
            }else if(n.tag=="div"&&n.get("box-sizing")!="border-box")w+=inside.x();
            w=qBound(0.,qMax(qMax(w,n.minBox),n.length("min-width",avail)),avail);
        }
        if(w<.1)return 0;
        QString align=n.center()?"center":"left";
        if(n.tag=="img"||n.get("display")=="inline-block")align=n.face.alignment;
        if(!allocated&&(n.get("float")=="right"||(n.get("margin-left")=="auto"&&n.get("margin-right")!="auto")))align="right";
        x+=margin.l+alignX(align,avail-w);
        y+=margin.t;
        Num radius=n.length("border-top-left-radius",w);
        if(n.tag=="img"){
            QImage image=n.bitmap();
            Num height=n.imageSize(avail,heightBasis).height();
            if(image.isNull())return height+margin.y();
            auto fit=n.get("object-fit");
            if(n.get("border-top-left-radius").endsWith('%'))radius=n.length("border-top-left-radius",qMin(w,height));
            layers.push_back({{x,y,w,height},[image,radius,fit](QPainter&p,QRectF r){
                p.save();
                if(radius>0){
                    QPainterPath path;
                    auto rad=qMin(radius,qMin(r.width(),r.height())/2);
                    path.addRoundedRect(r,rad,rad);p.setClipPath(path,Qt::IntersectClip);
                }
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
        if(n.tag=="tr")return row(n,x,y,w);
        QColor bg=color(n.get("background-color"),color(n.get("bgcolor")));
        auto index=layers.size();
        bool background=bg.alpha()||border.x()||border.y();
        if(background)layers.push_back({{x,y,w,0},paintBox(n,border,bg,radius)});
        Num left=x+inside.l, top=y+inside.t, room=qMax(1.,w-inside.x()), used=0;
        const Num specified=n.vertical("height",heightBasis,-1);
        if(n.tag=="table")planTable(n,room);
        Paragraph para;
        auto flush=[&](){
            if(para.text.isEmpty())return;
            used+=typeset(n,para,left,top+used,room);para=Paragraph{};
        };
        const size_t firstChild=layers.size();
        const bool section=n.tag=="tbody"||n.tag=="thead"||n.tag=="tfoot";
        const Num group=section?spanningRows(n,left,top,room):-1;
        if(group>=0)used=group;
        else for(auto &child:n.children){
            if(child.inlineStyle)para.append(child);
            else {
                flush();
                used+=layout(child,left,top+used,room,false,false,specified);
            }
            if(used>40000)throw std::runtime_error("height bound");
        }
        flush();
        auto height=qMax(qMax(0.,specified)+border.y(),used+inside.y());
        if((n.tag=="td"||n.tag=="th")&&height>used+inside.y()){
            Num dy=offsetY(n,height-used-inside.y());
            for(size_t i=firstChild;i<layers.size();++i)layers[i].rect.translate(0,dy);
        }
        if(background)layers[index].rect.setHeight(height);
        return height+margin.y();
    }
};
} // namespace MailFlow
