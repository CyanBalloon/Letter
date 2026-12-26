#pragma once
#include <QtQuick/QQuickPaintedItem>
#include <QtQml/qqmlregistration.h>
#include <QtGui/QAbstractTextDocumentLayout>
#include <QtGui/QTextDocument>
#include <QtGui/QPainter>
#include <QtCore/QDir>

// CXX-Qt lacks bindings for QTextDocument and QQuickPaintedItem. Keep the
// document inside the Qt paint adapter. All mailbox state lives in Rust.
class FixtureDocument final : public QTextDocument {
protected:
    QVariant loadResource(int type, const QUrl &name) override {
        if (type != ImageResource || !name.isLocalFile() || !baseUrl().isLocalFile())
            return {};
        const QString file = name.fileName();
        if (file != "valley.jpg" && !(file.size() == 8 && file.startsWith("day") &&
                file.endsWith(".png") && file.at(3).isDigit()))
            return {};
        return QImage(QDir(baseUrl().toLocalFile()).filePath(file));
    }
};

class MailDocument : public QQuickPaintedItem {
    Q_OBJECT
    QML_ELEMENT
    Q_PROPERTY(QString html READ html WRITE setHtml NOTIFY documentChanged)
    Q_PROPERTY(QUrl baseUrl READ baseUrl WRITE setBaseUrl NOTIFY baseUrlChanged)
public:
    explicit MailDocument(QQuickItem* parent=nullptr) : QQuickPaintedItem(parent) {
        doc.setDocumentMargin(0);
        doc.setUndoRedoEnabled(false);
        connect(this,&QQuickItem::widthChanged,this,&MailDocument::relayout);
    }
    QString html() const { return source; }
    QUrl baseUrl() const { return doc.baseUrl(); }
    void setBaseUrl(const QUrl &url) {
        if (url == doc.baseUrl()) return;
        doc.setBaseUrl(url);
        refresh();
        emit baseUrlChanged();
    }
    void setHtml(const QString &value) {
        if (value == source) return;
        source=value;
        refresh();
        emit documentChanged();
    }
    Q_INVOKABLE bool hasPreview(qreal x, qreal y) const {
        return doc.documentLayout()->anchorAt(QPointF(x, y)).endsWith("#preview");
    }
    void paint(QPainter *painter) override {
        painter->setRenderHint(QPainter::SmoothPixmapTransform);
        doc.drawContents(painter,boundingRect());
    }
signals:
    void documentChanged();
    void baseUrlChanged();
private:
    void refresh() {
        if (doc.baseUrl().isEmpty()) return;
        doc.setHtml(source);
        relayout();
    }
    void relayout() {
        if (width()<=0) return;
        doc.setTextWidth(width());
        setImplicitHeight(qCeil(doc.size().height()));
        update();
    }
    FixtureDocument doc;
    QString source;
};
