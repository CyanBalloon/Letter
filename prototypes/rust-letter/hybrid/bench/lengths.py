"""Controlled length experiment, separate from the packaged-binary benchmark.

In a temporary copy, change the shared fixture generator and log its paragraph
count. The three renderers, build profiles and user interfaces stay unchanged.
"""
import argparse
import csv
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile

from compare import DEFAULT, OUT, SHARED, ORDERS, READS, paths, prepare, memory_sample
from windows_gui import App, Desktop, frame, click, window, capture
from measure import elapsed

LENGTH_ARMS = ('Slint','Hybrid','Qt','Whole')
LENGTHS = (10, 50, 200, 500)
GENERATE = '''    let long_note = match args("paragraphs").and_then(|s| s.parse::<usize>().ok()) {
        Some(n) if (1..=500).contains(&n) => {
            let mut text = String::from("<body>");
            for i in 1..=n {
                text.push_str(&format!("<p>Stop {i:03}. The first train departs from platform four.</p>"));
            }
            text.push_str("</body>");
            text
        },
        _ => include_str!("../mail/plain.html").into(),
    };
'''

def modified_core(text):
    for old,new in (
        ('include_str!("../mail/plain.html"),','long_note.as_str(),'),
        ('fn initial_mails() -> Vec<Mail> {\n','fn initial_mails() -> Vec<Mail> {\n'+GENERATE),
        ('"action":action,"selected":s.current.id,',
         '"paragraphs":s.current.body.matches("<p>").count(), "action":action,"selected":s.current.id,')
    ):
        assert text.count(old)==1,old
        text=text.replace(old,new)
    return text

def build(tmp, prior, root):
    src=tmp/'src'
    shutil.copytree(SHARED, src, ignore=shutil.ignore_patterns("target","bench","__pycache__",".git"))
    core=src/'core/src/lib.rs'
    code=modified_core(core.read_text(encoding='utf-8'))
    core.write_text(code,encoding='utf-8')
    # A test-only switch forces the worker to paint the entire document.
    # Its only difference from the normal reader is the size of the strip.
    app=src/'hybrid/src/main.rs'
    snippet='Strip::around(ui.get_scroll_top(), ui.get_reader_height())'
    rust=app.read_text(encoding='utf-8')
    assert rust.count(snippet)==1
    app.write_text(rust.replace(snippet,'if letter_core::has("whole-page") { Strip {top:0, height:100000} } else { '+snippet+' }'),encoding='utf-8')
    env=os.environ.copy()
    env.pop('SLINT_SCALE_FACTOR',None)
    output=Path(env.get('CARGO_TARGET_DIR',tmp/'target')).resolve()
    env["CARGO_TARGET_DIR"]=str(output)
    refs=paths(prior,root)
    exes=paths(tmp/'refs',tmp/'demo')
    for folder,names in ((src,('Slint','Qt')),(src/'hybrid',('Hybrid',))):
        subprocess.run(['cargo.exe','build','--release','--locked','--workspace'],
                       cwd=folder,env=env,check=True)
        for name in names:
            shutil.copytree(refs[name].parent,exes[name].parent)
            shutil.copyfile(output/'release'/('letter-'+name.lower()+'.exe'),exes[name])
    exes['Whole']=exes.pop('System')
    meta={'core_source_sha256':hashlib.sha256(code.encode('utf-8')).hexdigest(),
          'test_binary_sha256':{k:hashlib.sha256(e.read_bytes()).hexdigest() for k,e in exes.items()}}
    return exes,meta

def measure(desk,exe,name,count,trial):
    with tempfile.TemporaryDirectory(prefix="LetterLong-") as tmp:
        path=Path(tmp)/'frames.jsonl'
        args=['--bench','--size=1440x900','--case=film','--report='+tmp,'--paragraphs='+str(count)]
        if name=='Whole':
            args.append('--whole-page')
        with (Path(tmp)/'run.log').open('wb') as log, App(desk,exe,args,log) as app:
            init=frame(app,path,0)
            assert init['action']=='init' and init['selected']==0
            hwnd=window(desk,app)
            row=dict(trial=trial,toolkit=name,paragraphs=count)
            for i,label in enumerate(('before','reading','after')):
                if i:
                    _,target,y=READS[0] if i==1 else READS[-1]
                    tick=click(hwnd,380,y)
                    record=frame(app,path,i)
                    assert record['selected']==target and record['action']=='open',record
                    if i==1:
                        assert record['paragraphs']==count,record
                    row[label+'_ms']=elapsed(tick,record['tick'])
                sample=memory_sample(app,.25,.05)
                row.update({label+'_'+k:v for k,v in sample.items()})
            log.flush()
            if log.tell():
                raise RuntimeError((Path(tmp)/'run.log').read_text(errors='replace')[:650])
            return row

def validate(desk,exes,tmp):
    from PIL import Image, ImageChops
    for name,exe in exes.items():
        frames=[]
        flags=['--whole-page'] if name=='Whole' else []
        for count in (10,500):
            target=tmp/f"{name}-{count}.png"
            capture(desk,exe,target,['--case=plain','--paragraphs='+str(count),*flags])
            assert not target.with_suffix('.log').exists()
            with Image.open(target) as image:
                assert image.size==(1440,900)
                frames.append(image.convert('RGB'))
        # Same opening lines and layout. Only the longer message fills the
        # bottom of the reading pane at this viewport.
        short,long=frames
        a=(727,268,1287,530)
        b=(727,752,1287,888)
        assert not ImageChops.difference(short.crop(a),long.crop(a)).getbbox(),name
        assert ImageChops.difference(short.crop(b),long.crop(b)).getbbox(),name

def compare_scroll(desk,exe,tmp,dest):
    # Post mouse wheel events to the prototype window on the private desktop.
    # The real pointer, foreground app and desktop settings are unchanged.
    from windows_gui import win,user,w,c,check,post
    from PIL import Image,ImageChops
    import time
    to_screen=win(user,"ClientToScreen",w.BOOL,w.HWND,c.POINTER(w.POINT))
    offsets=[('middle',[-20]*2),('end',[-200]*8),('reverse',[-200]*8+[20]*3)]
    checks={}
    for step,turns in offsets:
        images=[]
        checks[step]={}
        for complete in [False,True]:
            target=tmp/f"scrolled-{step}-{int(complete)}.png"
            opts=['--bench','--case=plain','--paragraphs=500',
                  '--capture-delay=1250',f'--capture={target}']
            if complete:opts.append('--whole-page')
            with tempfile.TemporaryDirectory(prefix="LetterWheel-") as logdir:
                opts.append('--report='+logdir)
                with (Path(logdir)/'log').open("wb") as log,App(desk,exe,opts,log) as app:
                    row=frame(app,Path(logdir)/'frames.jsonl',0)
                    assert row["paragraphs"]==500
                    hwnd=window(desk,app)
                    point=w.POINT(987,600)
                    check(to_screen(hwnd,c.byref(point)))
                    check(post(hwnd,0x200,0,987+(600<<16)))
                    time.sleep(.06)
                    for t in turns:
                        check(post(hwnd,0x20a,((t*120)&0xffff)<<16,(point.x&0xffff)+((point.y&0xffff)<<16)))
                        time.sleep(.021)
                    if not app.exited(4000) or app.code() or log.tell():
                        raise ValueError('Unable to capture scrolled sample')
            with Image.open(target) as pic:
                rgb=pic.convert("RGB")
                area=rgb.crop((719,72,1292,900))
                images.append(area)
                edge=[y for y in range(66,900) if rgb.getpixel((1436,y))!=rgb.getpixel((1417,y))]
                pixels=sum(n for n,c in area.getcolors(100000) if min(c)<128)
                if not complete:
                    assert pixels>12000,(step,pixels)
                tag='Whole' if complete else 'Hybrid'
                checks[step][tag]=dict(scrollbar=[min(edge),max(edge)],ink_pixels=pixels,
                     sha256=hashlib.sha256(target.read_bytes()).hexdigest())
                if step=='end':
                    assert max(edge)>=897
                    shutil.copyfile(target,dest.parent/'screens'/('long-'+tag.lower()+'.png'))
                if step=='reverse':
                    assert 300<max(edge)<860

        with Image.open(tmp/'Hybrid-500.png') as original:
            assert ImageChops.difference(images[0],original.convert("RGB").crop((719,72,1292,900))).getbbox(), "Expected scroll"
        changes=ImageChops.difference(*images).getbbox()
        checks[step]["match"]=changes is None
        assert checks[step]["Hybrid"]["scrollbar"]==checks[step]["Whole"]["scrollbar"]
        if step=="middle":assert changes is None,changes
        print("Compared both paint paths after scrolling",step,flush=True)
    (dest/'scroll.json').write_text(json.dumps(checks,indent=2)+'\n')

def main():
    parser=argparse.ArgumentParser()
    parser.add_argument('--root',type=Path,default=OUT)
    parser.add_argument('--prior',type=Path,default=DEFAULT)
    opts=parser.parse_args()
    dest=opts.root/'data'
    with tempfile.TemporaryDirectory(prefix='LetterLengths-') as folder:
        tmp=Path(folder)
        exes,meta=build(tmp,opts.prior,opts.root)
        study(exes,meta,tmp,dest)

def study(exes,meta,tmp,dest):
    prepare()
    (dest/'lengths.json').write_text(json.dumps(meta,indent=2)+'\n')
    with Desktop() as desk, (dest/'lengths.csv').open('w',newline='',encoding='utf-8') as stream:
        validate(desk,exes,tmp)
        compare_scroll(desk,exes['Hybrid'],tmp,dest)
        writer=None
        for trial,order in enumerate(ORDERS,1):
            for idx in order:
                count=LENGTHS[idx]
                values=[]
                for arm in ORDERS[(trial-1+idx)%len(ORDERS)]:
                    name=LENGTH_ARMS[arm]
                    row=measure(desk,exes[name],name,count,trial)
                    if writer is None:
                        writer=csv.DictWriter(stream,fieldnames=list(row))
                        writer.writeheader()
                    writer.writerow(row)
                    stream.flush()
                    values.append(f"{name} {row['reading_private_ws']:.2f} MiB / {row['reading_ms']:.1f} ms")
                print(trial,count,' / '.join(values),flush=True)


if __name__=='__main__':
    main()
