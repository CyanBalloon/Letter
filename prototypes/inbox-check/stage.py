"""Build a test-only stdin adapter around the unmodified Letter sources in a staging folder."""
import os,shutil
from pathlib import Path
BASE=Path(os.environ['LETTER_REPO_PATH'])/'prototypes'/'rust-letter'
HERE=Path(os.environ['LETTER_CHECK_ROOT'])/'stage'
HERE.mkdir(exist_ok=True)
for part in ('core','hybrid','assets'):
    shutil.copytree(BASE/part,HERE/part,dirs_exist_ok=True,ignore=shutil.ignore_patterns('target','bench','__pycache__'))
for part in ('windows_icon.rs','Cargo.toml','Cargo.lock'):
    shutil.copyfile(BASE/part,HERE/part)

def update(path,edits):
    file=HERE/path
    text=file.read_text(encoding="utf-8")
    for a,b in edits:
        assert text.count(a)==1,(file,a)
        text=text.replace(a,b)
    file.write_text(text,encoding='utf-8')

update('core/src/lib.rs',[('impl Default for Controller {',r'''
impl Controller {
    // The harness supplies a single bounded JSON document over an anonymous
    // pipe. No file names, accounts, access tokens or live URLs are passed.
    pub fn from_session(mut image: impl FnMut(i32,&str)->bool) -> Self {
        use std::io::Read;
        let mut input=Vec::new();
        std::io::stdin().lock().take(40_000_001).read_to_end(&mut input).unwrap();
        assert!(input.len()<40_000_001);
        let value:serde_json::Value=serde_json::from_slice(&input).unwrap();
        let mut ui=Self::default();
        ui.mails.clear();
        ui.selected=value["active"].as_i64().unwrap() as i32;
        let rows=value["items"].as_array().unwrap();
        assert!((1..=10).contains(&rows.len())&&(ui.selected as usize)<rows.len());
        for (i,v) in rows.iter().enumerate(){
            let field=|key:&str| v[key].as_str().unwrap_or("").to_owned();
            let sender=field("sender");
            let initials=sender.split_whitespace().take(2).filter_map(|s|s.chars().next()).collect();
            let body=field("body");
            assert!(body.len()<2_000_000);
            ui.mails.push(Mail{id:i as i32,subject:field("subject"),date:field("date"),
                stamp:field("stamp"),sender,initials,group:field("group"),body,
                ..Mail::default()});
        }
        let images=value["images"].as_array().unwrap();
        assert!(images.len()<=32);
        for (i,v) in images.iter().enumerate() {
            let data=v.as_str().unwrap();
            if !image(i as i32,data){eprintln!("image {} could not decode",i);}
        }
        ui
    }
}
impl Default for Controller {''')])

update('hybrid/ui/letter.slint',[
    ('text:"Alex Morgan"','text:"Personal"'),
    ('text:"Personal"; font-size:12px','text:"Local preview"; font-size:12px'),
    ('text:"AM"','text:"P"')])
cpp=HERE/'hybrid/src/document.cpp'
orig=cpp.read_text(encoding="utf-8")
start=orig.index('// Only local, trusted')
stop=orig.index('struct Runtime')
cpp.write_text(orig[:start]+r'''
#include <QtCore/QBuffer>
#include <QtCore/QHash>
#include <QtGui/QImageReader>
#include <cstdio>
static QHash<QString,QImage> pictures;
extern "C" bool install_picture(int slot,const char *bytes,int n) noexcept {
    if(slot<0||slot>=32||n<=0||n>9000000||!bytes)return false;
    try{
        QByteArray data=QByteArray::fromBase64(QByteArray::fromRawData(bytes,n),QByteArray::AbortOnBase64DecodingErrors);
        QByteArray format;
        if(data.startsWith("\x89PNG\r\n\x1a\n"))format="png";
        else if(data.startsWith("\xff\xd8\xff"))format="jpeg";
        else if(data.startsWith("GIF89a")||data.startsWith("GIF87a"))format="gif";
        else if(data.startsWith("RIFF")&&data.mid(8,4)=="WEBP")format="webp";
        else return false;
        QBuffer in(&data); in.open(QIODevice::ReadOnly);
        QImageReader reader(&in,format); reader.setAutoDetectImageFormat(false);
        const auto d=reader.size();
        static qint64 budget=48000000;
        if(d.width()<1||d.height()<1||d.width()>8192||d.height()>8192||
           qint64(d.width())*d.height()>qMin<qint64>(budget,16000000))return false;
        auto img=reader.read();
        if(img.isNull()||img.size()!=d)return false;
        budget-=qint64(d.width())*d.height();
        pictures.insert(QStringLiteral("mailpic:")+QString::number(slot),img);
        return true;
    }catch(...){return false;}
}
class LocalDocument final : public QTextDocument {
public:
    explicit LocalDocument(const QString&) {
        setUndoRedoEnabled(false); setDocumentMargin(0);
        setDefaultFont(QFont(QStringLiteral("Letter Sans")));
    }
protected:
    QVariant loadResource(int type,const QUrl& url) override {
        // A typed empty image is a result, so there is no default loader.
        if(type==ImageResource && url.scheme()=="mailpic")return pictures.value(url.toString());
        return QImage();
    }
};

'''+orig[stop:],encoding='utf-8')
update('hybrid/src/document.cpp',[('dims->logicalHeight=qCeil(doc.size().height());','''dims->logicalHeight=qCeil(doc.size().height());
        std::fprintf(stderr,"layout width=%d height=%d images=%d chars=%d\\n",
            qCeil(doc.size().width()),dims->logicalHeight,int(pictures.size()),doc.characterCount());''')])

update('hybrid/src/document.rs',[
('pub struct Job {','''#[derive(Clone)]
pub struct Job {'''),
('unsafe extern "C" {','''pub fn add_image(n:i32,source:&str)->bool{
    let Ok(size)=i32::try_from(source.len()) else{return false;};
    // The C++ decoder uses the borrowed bytes only for this call.
    unsafe{install_picture(n,source.as_ptr(),size)}
}
unsafe extern "C" {
    fn install_picture(n:i32,encoded:*const u8,len:i32)->bool;'''),
('fn html(job: &Job) -> String {','''fn html(job: &Job) -> String {
    // The capture harness supplies already sanitized and themed markup.
    if job.body.starts_with("<html>") { return job.body.to_string(); }'''),
('    pub fn draw(&mut self, job: &Job) -> Option<Output> {',r'''    // Collect the exact layer used by the Slint Image, over the same paper.
    // Long bodies go through the normal strip renderer, retaining one layout.
    pub fn capture(&mut self,first:&Output,original:&Job) -> Option<()> {
        let path=std::env::var_os("LETTER_BODY_CAPTURE")?;
        if first.strip.top!=0 || first.pixels.width()!=original.width as u32 || original.scale!=1.0 {return None;}
        let w=first.pixels.width() as usize;
        let h=usize::try_from(first.size.logical_height).ok()?.min(40000);
        let mut rgb=vec![0u8;w*h*3];
        let mut job=original.clone();
        let mut written=0usize;
        let mut next=None;
        let bg:[u32;3]=if job.dark {[32,36,33]}else{[255,254,250]};
        while written<h{
            let part=next.as_ref().unwrap_or(first);
            let start=part.strip.top as usize;
            let y0=written.checked_sub(start)?;
            let y1=(part.strip.height as usize).min(h-start);
            if y1<=y0{return None;}
            let input=&part.pixels.as_bytes()[y0*w*4..y1*w*4];
            let output=&mut rgb[written*w*3..(start+y1)*w*3];
            for (s,d) in input.chunks_exact(4).zip(output.chunks_exact_mut(3)){
                for c in 0..3 {
                    d[c]=(s[c] as u32+((255-s[3] as u32)*bg[c]+127)/255).min(255) as u8;
                }
            }
            written=start+y1;
            if written<h{
                job.strip=Strip::around(written as i32,834);
                next=Some(self.draw(&job)?);
            }
        }
        let mut enc=png::Encoder::new(std::fs::File::create(path).ok()?,w as u32,h as u32);
        enc.set_color(png::ColorType::Rgb);
        enc.set_depth(png::BitDepth::Eight);
        enc.write_header().ok()?.write_image_data(&rgb).ok()?;
        Some(())
    }
    pub fn draw(&mut self, job: &Job) -> Option<Output> {''')])
update('hybrid/src/main.rs',[
('#![cfg_attr(target_os = "windows", windows_subsystem = "windows")]','// Noninteractive capture harness with anonymous stdin.'),
('let mut controller = Controller::default();','let mut controller = Controller::from_session(document::add_image);'),
('let result = renderer.draw(&job);','''let result = renderer.draw(&job);
                if let Some(output)=&result && (job.width==560||job.width==488) && job.strip.top==0 && renderer.capture(output,&job).is_none(){
                    eprintln!("Could not capture a layer");
                }''')])
print('Prepared the hybrid test adapter.')

# Inline the test-only flow engine so cargo reruns the C++ build on changes.
flow=Path(__file__).with_name("mail_flow.hpp").read_text(encoding="utf-8")
update('hybrid/src/document.cpp',[
    ("struct LaidOut {",flow+"\nstruct LaidOut {\n    std::unique_ptr<MailFlow::Page> page;"),
    ("        doc.setHtml(html);",r'''        if(html.startsWith('{')){
            if(qEnvironmentVariableIsSet("LETTER_CHECK_WIDTHS")){
                for(int narrow:{320,360,400,460,520})MailFlow::Page sample(html,narrow);
            }
            page=std::make_unique<MailFlow::Page>(html,width);
            dims->logicalHeight=qCeil(page->h);
            dims->width=qRound(width*scale);
            dims->height=qRound(dims->logicalHeight*scale);
            std::fprintf(stderr,"layout width=%d height=%d images=%d chars=%d\n",
                qCeil(qMax<qreal>(width,page->furthest)),dims->logicalHeight,int(pictures.size()),page->chars);
            return;
        }
        doc.setHtml(html);'''),
    ('layout->doc.drawContents(&p,QRectF(0,top,width/layout->scale+1,height/layout->scale+1));', '''QRectF viewport(0,top,width/layout->scale+1,height/layout->scale+1);
        if(layout->page)layout->page->draw(p,viewport);
        else layout->doc.drawContents(&p,viewport);''')])
update("hybrid/src/document.rs",[
    ('if job.body.starts_with("<html>")', '''if job.body.starts_with('{')||job.body.starts_with("<html>")''')])

# Make long subjects wrap in the experimental run. The baseline keeps
# the exact previous one-line header so the difference is visible.
update("hybrid/src/main.rs",[
    ("let ui = LetterWindow::new()?;", """let ui = LetterWindow::new()?;
    ui.set_adapted(letter_core::has("flow-labels"));""")])
update("hybrid/ui/letter.slint",[
    ("    in property <bool> compact;", "    in property <bool> adapted;\n    in property <bool> compact;"),
    ('''                height:166px;
                Label { x:0; width:parent.width; y:28px; height:49px; text:root.mail.subject; font-family:"Letter Serif"; font-size:pane.width < 580px ? 30px : 36px; }''',
    '''                property <length> extra: root.adapted ? max(0px,title.preferred-height - 49px) : 0px;
                height:166px + self.extra;
                title := Label { x:0; width:parent.width; y:28px; height:49px + head.extra;
                    text:root.mail.subject; font-family:"Letter Serif";
                    wrap:root.adapted ? word-wrap : no-wrap;
                    font-size:pane.width < 580px ? 30px : 36px; }'''),
    *[(f"{s}y:{y}px; {e}",f"{s}y:{y}px + head.extra; {e}") for s,y,e in [
         ("Rectangle { x:0; ",91,"width:42px;"),
         ("Label { x:55px; ",88,"width:parent.width - 240px;"),
         ("Label { x:55px; ",112,"width:parent.width - 240px;"),
         ("Label { x:parent.width - 202px; ",91,"width:148px;"),
         ("Tool { x:parent.width - 34px; ",95,'glyph:"reply";'),
         ("Rule { x:0; width:parent.width; ",164,"}")]]])
