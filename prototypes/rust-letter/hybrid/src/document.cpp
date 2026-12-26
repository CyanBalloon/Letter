// QtGui only. There is no Qt Quick window, QML runtime or browser.
#include <QtCore/QDir>
#include <QtCore/QFile>
#include <QtCore/QEventLoop>
#include <QtCore/QUrl>
#include <QtGui/QAbstractTextDocumentLayout>
#include <QtGui/QFontDatabase>
#include <QtGui/QGuiApplication>
#include <QtGui/QImage>
#include <QtGui/QPainter>
#include <QtGui/QTextBlock>
#include <QtGui/QTextDocument>
#include <QtGui/QTextLayout>
#include <algorithm>
#include <cmath>
#include <memory>

// Only local, trusted fixtures are supported. Resolve known basenames against
// our packaged assets. Never fall back to QTextDocument's file/URL loader.
class LocalDocument final : public QTextDocument {
public:
    explicit LocalDocument(QString root): assets(std::move(root)) {
        setUndoRedoEnabled(false);
        setDocumentMargin(0);
        setBaseUrl(QUrl::fromLocalFile(assets.absolutePath()+"/"));
    }
protected:
    QVariant loadResource(int type,const QUrl& url) override {
        if (type!=ImageResource || !url.isLocalFile() || !url.host().isEmpty()) return {};
        const QString name=url.fileName();
        if (name!="valley.jpg" && !(name.size()==8 && name.startsWith("day") &&
            name.endsWith(".png") && name[3]>='0' && name[3]<='6')) return {};
        return QImage(assets.filePath(name));
    }
private:
    QDir assets;
};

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
    float x,y,w,h;
};

struct LaidOut {
    // The Rust worker has no Qt dispatcher by default. Qt may use timers
    // during layout of long documents. The event loop supplies a dispatcher
    // on this same thread, without entering a second application loop.
    QEventLoop events;
    LocalDocument doc;
    double scale;
    LaidOut(const QString &root,const QString &html,int width,double dpr,Dimensions *dims)
        : doc(root),scale(dpr) {
        doc.setHtml(html);
        doc.setTextWidth(width);
        // Asking for the document size finishes layout synchronously.
        dims->logicalHeight=qCeil(doc.size().height());
        events.processEvents(QEventLoop::ExcludeUserInputEvents | QEventLoop::ExcludeSocketNotifiers);
        dims->width=qRound(width*scale);
        dims->height=qRound(dims->logicalHeight*scale);
        // This offline sample supports just the local poster action.
        for (QTextBlock block=doc.begin();block.isValid();block=block.next()) {
            for(auto it=block.begin();!it.atEnd();++it){
                const auto f=it.fragment();
                if(!f.isValid() || !f.charFormat().anchorHref().endsWith("#preview")) continue;
                const int pos=f.position()-block.position();
                const auto line=block.layout()->lineForTextPosition(pos);
                if (!line.isValid()) continue;
                const auto origin=doc.documentLayout()->blockBoundingRect(block).topLeft();
                const auto start=line.cursorToX(pos);
                dims->x=float(origin.x()+start);
                dims->y=float(origin.y()+line.y());
                dims->w=float(line.cursorToX(pos+f.length())-start);
                dims->h=float(line.height());
                return;
            }
        }
    }
};

extern "C" {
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
        return new LaidOut(QString::fromUtf8(assets),QString::fromUtf8(html),width,scale,result);
    } catch(...) {return nullptr;}
}
bool letter_draw(LaidOut *layout, unsigned char *target, int width,int height,int byteCount,int top) noexcept {
    if (!layout || !target || width<=0 || height<=0 || qint64(width)*height*4!=byteCount) return false;
    try {
        QImage image(target,width,height,width*4,QImage::Format_RGBA8888_Premultiplied);
        image.setDevicePixelRatio(layout->scale);
        image.fill(Qt::transparent);
        QPainter p(&image);
        p.setRenderHint(QPainter::SmoothPixmapTransform,true);
        p.translate(0,-top);
        layout->doc.drawContents(&p,QRectF(0,top,width/layout->scale+1,height/layout->scale+1));
        return p.end();
    } catch(...) {return false;}
}
void letter_drop_layout(LaidOut *layout) noexcept {delete layout;}
}
