// QtGui only. There is no Qt Quick window, QML runtime or browser.
#include <QtCore/QDir>
#include <QtCore/QFile>
#include <QtCore/QEventLoop>
#include <QtCore/QUrl>
#include <QtCore/QList>
#include <QtGui/QFontDatabase>
#include <QtGui/QGuiApplication>
#include <QtGui/QImage>
#include <QtGui/QPainter>
#include <QtCore/QBuffer>
#include <QtGui/QImageReader>
#include <QtGui/QTextLayout>
#include <algorithm>
#include <cmath>
#include <memory>

#include "flow.hpp"

struct Runtime {
    int argc=3;
    char name[24]="Letter-Hybrid";
    char platformArg[16]="-platform";
    char option[20]="offscreen";
    char *argv[4]={name,platformArg,option,nullptr};
    std::unique_ptr<QGuiApplication> app;
    Runtime(const QString& assets,bool system) {
        const QDir fonts(assets+"/fonts");
        if (system) {
            qstrncpy(option,"windows",sizeof(option));
        } else {
            qputenv("QT_QPA_FONTDIR",QFile::encodeName(fonts.absolutePath()));
        }
        app=std::make_unique<QGuiApplication>(argc,argv);
        if (system) {
            for (auto name:{"inter-400.ttf","inter-600.ttf","newsreader-500.ttf"})
                QFontDatabase::addApplicationFont(fonts.filePath(name));
        }
    }
};

struct Dimensions {
    int width,height,logicalHeight;
    int drawn,logicalWidth;
};
struct Area {float x,y,w,h; int id;};
extern "C" bool decode_webp(const char* data,int bytes,void* image,int budget);
extern "C" bool fill_picture(void *target, const uchar* rgba,int w,int h,int count) noexcept {
    try{
        if(w<=0||h<=0||w>8192||h>8192||qint64(w)*h*4!=count)return false;
        auto img=QImage(rgba,w,h,w*4,QImage::Format_RGBA8888).copy();
        if(img.isNull())return false;
        *static_cast<QImage*>(target)=std::move(img);return true;
    }catch(...){return false;}
}
static QImage decode(const QJsonValue &v,int &budget){
    if(budget<1||!v.isString())return {};
    auto raw=v.toString();
    if(raw.size()>9000000)return {};
    auto data=QByteArray::fromBase64(raw.toLatin1(),QByteArray::AbortOnBase64DecodingErrors);
    QByteArray type;
    if(data.startsWith("\x89PNG\r\n\x1a\n"))type="png";
    else if(data.startsWith("\xff\xd8\xff"))type="jpeg";
    else if(data.startsWith("GIF89a")||data.startsWith("GIF87a"))type="gif";
    else if(data.startsWith("RIFF")&&data.mid(8,4)=="WEBP"){
        QImage result;
        if(!decode_webp(data.constData(),int(data.size()),&result,qMin(budget,12000000)))return {};
        budget-=result.width()*result.height();
        return result;
    }else return {};
    QBuffer in(&data);in.open(QIODevice::ReadOnly);
    QImageReader reader(&in,type);reader.setAutoDetectImageFormat(false);
    auto d=reader.size();
    if(d.width()<1||d.height()<1||d.width()>8192||d.height()>8192||
       qint64(d.width())*d.height()>qMin(budget,12000000))return {};
    auto img=reader.read();
    if(img.isNull()||img.size()!=d)return {};
    budget-=d.width()*d.height();
    return img;
}
struct LaidOut {
    QEventLoop events;
    std::unique_ptr<MailFlow::Page> page;
    double scale;
    LaidOut(const char* source,int width,double dpr,Dimensions *result):scale(dpr){
        QJsonDocument input=QJsonDocument::fromJson(QByteArray(source));
        auto root=input.object()["root"].toObject();
        if(root.isEmpty()||width<1||width>940||dpr<.25||dpr>8.)throw std::runtime_error("invalid scene");
        QList<QImage> pictures;
        int budget=32000000;
        for(const auto &v:input.object()["images"].toArray()){
            if(pictures.size()>=36)throw std::runtime_error("picture limit");
            pictures.append(decode(v,budget));
        }
        page=std::make_unique<MailFlow::Page>(root,pictures,width,input.object()["empty"].toString(),input.object()["paper"].toString());
        result->logicalWidth=qRound(page->width);result->width=qRound(width*dpr);result->logicalHeight=qCeil(page->h);
        result->height=qRound(result->logicalHeight*dpr);result->drawn=page->drawn;
        events.processEvents(QEventLoop::ExcludeUserInputEvents|QEventLoop::ExcludeSocketNotifiers);
    }
};

// Export caret stops from the exact layout used to paint the mail. Qt objects
// stay on the rendering thread. Coordinates are logical, before viewport pan.
struct CaretSpan { float start,stop; int end; };
using LineSink=bool (*)(void*,const char16_t*,int,const CaretSpan*,int,float,float,bool);
extern "C" {
bool letter_text(LaidOut* layout,void* target,LineSink sink) noexcept {
    if(!layout||!target||!sink)return false;
    try {
        const auto zoom=layout->page->zoom;
        std::vector<CaretSpan> spans;
        for(const auto& layer:layout->page->layers){
            if(!layer.text)continue;
            const auto& paragraph=*layer.text;
            const auto text=paragraph.text();
            for(int k=0;k<paragraph.lineCount();++k){
                const auto line=paragraph.lineAt(k);
                const int start=line.textStart(),end=start+line.textLength();
                if(start==end)continue;
                if(start<0||end>text.size()||end-start>32768)return false;
                spans.clear();
                const auto screenX=[&](qreal x){return float((layer.rect.x()+x)*zoom);};
                auto a=line.cursorToX(start);
                for(int i=start;i<end;){
                    int next=i+1;
                    while(next<end&&!paragraph.isValidCursorPosition(next))++next;
                    const auto leading=line.cursorToX(next);
                    auto b=leading;
                    // At a bidi boundary the next leading caret can be on the
                    // other side of an entire run. Keep the nearer trailing edge.
                    auto trail=line.cursorToX(i,QTextLine::Trailing);
                    if(qAbs(trail-a)<qAbs(b-a)&&trail!=a)b=trail;
                    spans.push_back({screenX(a),screenX(b),next-start});
                    i=next;
                    a=leading;
                }
                const auto y=layer.rect.y()+line.y();
                if(!sink(target,reinterpret_cast<const char16_t*>(text.utf16()+start),end-start,
                         spans.data(),int(spans.size()),float(y*zoom),float((y+line.height())*zoom),k==0))return false;
            }
        }
        return true;
    } catch(...) {return false;}
}

int letter_links(LaidOut* layout,Area* out,int count,int top,int height) noexcept {
    int n=0;
    if(!layout||!out)return 0;
    for(auto& l:layout->page->layers){
        if(n>=count)break;
        if(l.link<0||l.rect.isEmpty())continue;
        const auto &r=l.rect;
        const auto z=layout->page->zoom;
        // A lengthy thread can have hundreds of wrapped link fragments.
        // Earlier pages must not consume the hit boxes for this viewport.
        if(r.bottom()*z<=top||r.top()*z>=top+height)continue;
        out[n++]={float(r.left()*z),float(r.top()*z),float(r.width()*z),float(r.height()*z),l.link};
    }
    return n;
}
Runtime *letter_create_app(const char *assets,bool system) noexcept {
    try {return new Runtime(QString::fromUtf8(assets),system);} catch(...) {return nullptr;}
}
void letter_drop_app(Runtime *app) noexcept {delete app;}

void letter_more_fonts(bool emoji) noexcept {
    // Fonts from the machine, never redistributed. Bring them in only when
    // a message needs glyphs beyond the embedded Latin UI fonts.
    const QDir dir(qEnvironmentVariable("WINDIR")+"/Fonts");
    const auto path=dir.filePath(emoji ? "seguiemj.ttf" : "segoeui.ttf");
    if (QFile::exists(path)) QFontDatabase::addApplicationFont(path);
}

LaidOut *letter_layout(const char *assets,const char *html,int width,double scale,Dimensions *result) noexcept {
    try {
        *result={};
        return new LaidOut(html,width,scale,result);
    } catch(...) {return nullptr;}
}
bool letter_draw(LaidOut *layout, unsigned char *target, int width,int height,int byteCount,int top,int left) noexcept {
    if (!layout || !target || width<=0 || height<=0 || qint64(width)*height*4!=byteCount) return false;
    try {
        QImage image(target,width,height,width*4,QImage::Format_RGBA8888_Premultiplied);
        image.setDevicePixelRatio(layout->scale);
        image.fill(Qt::transparent);
        QPainter p(&image);
        p.setRenderHint(QPainter::SmoothPixmapTransform,true);
        p.translate(-left,-top);
        layout->page->draw(p,QRectF(left,top,width/layout->scale+1,height/layout->scale+1));
        return p.end();
    } catch(...) {return false;}
}
void letter_drop_layout(LaidOut *layout) noexcept {delete layout;}
}
