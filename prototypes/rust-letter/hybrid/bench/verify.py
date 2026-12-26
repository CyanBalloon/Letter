"""Functional, visual and superseded-work checks for the packaged hybrid."""
import argparse, hashlib, json, os, tempfile, time
from pathlib import Path
from compare import prepare,paths,DEFAULT,OUT,Desktop,App,frame,click,window
from capture import CASES,inspect
from windows_gui import capture
from smoke import smoke
from PIL import Image, ImageChops

def rgb(path):
    with Image.open(path) as im:return im.convert("RGB")
def diff(a,b):
    return ImageChops.difference(a,b).getbbox()
def colors(pic,target,rect):
    return sum(n for n,c in pic.crop(rect).getcolors(1000000) if c==target)
def same_ui(reference,image):
    # Letter-Slint may scroll the list on startup before setting the window
    # size. Hybrid sets it first. Compare all fixed controls and then compare
    # the exact overlapping rows after aligning the vertical scroll offset.
    for rect in ((0,0,220,900),(220,0,574,138),(574,0,1440,235)):
        assert not diff(image.crop(rect),reference.crop(rect)),rect
    candidates=(0,140)
    for offset in candidates:
        old=reference.crop((220,138,569,900-offset))
        new=image.crop((220,138+offset,569,900))
        if not diff(old,new):return offset
    raise AssertionError("List rows differ beyond scroll position")
def check_chart(pic,case):
    start,w=(727,560) if case=="weekly" else (428,488)
    palette=[(41,125,104),(226,141,69),(223,235,232)]
    def near(c,ref,tol=9):return max(abs(a-b) for a,b in zip(c,ref))<=tol
    measurements=[]
    for n in range(7):
        a,b=round(start+n*w/7),round(start+(n+1)*w/7)
        # Follow the circular band only. An antialiased text pixel can share
        # the pale ring color, so don't include disconnected rows in its height.
        band=[]
        for y in range(375,490):
            points=[x for x in range(a,b) if any(near(pic.getpixel((x,y)),p) for p in palette)]
            if len(points)>1:band.extend((x,y) for x in points)
            elif len(band)>90:break
            else:band.clear()
        x,y=zip(*band)
        cx=(min(x)+max(x)+1)/2
        assert len(band)>330 and 45<=max(y)-min(y)+1<=54 and abs(cx-(a+b)/2)<=2
        label=[(u,v) for u in range(a,b) for v in range(max(y)+3,max(y)+32)
               if not near(pic.getpixel((u,v)),pic.getpixel((a,270)),35)]
        xs,ys=zip(*label)
        label_x=(min(xs)+max(xs)+1)/2
        assert len(label)>25 and abs(label_x-cx)<=2 and max(ys)-min(ys)>=7,(n,cx,label_x)
        measurements.append([cx,label_x])
    return measurements

def check_languages(pic):
    # The supplementary font test also has a visual check for the colored emoji.
    crop=pic.crop((724,296,1287,380))
    green=red=blue=0
    for n,(r,g,b) in crop.getcolors(200000):
        if max(r,g,b)-min(r,g,b)<55: continue
        green+=n*(g>r and g>b)
        red+=n*(r>g and r>b)
        blue+=n*(b>r and b>g)
    assert min(green,red,blue)>3,(green,red,blue)
    return [green,red,blue]

def rapid(desk,exe,reference,system):
    with tempfile.TemporaryDirectory(prefix="Letter switching ") as temp:
        folder=Path(temp)
        target=folder/"after.png"
        args=["--bench","--capture-delay=1800","--report="+temp,"--capture="+str(target)]
        if system:args.append("--system-fonts")
        times=[832]+[318,412,218,832]*8+[744]
        with (folder/"render.log").open("wb") as log, App(desk,exe,args,log) as app:
            file=folder/"frames.jsonl"
            frame(app,file,0)
            hwnd=window(desk,app)
            for y in times:
                click(hwnd,380,y)
                time.sleep(.009)
            if not app.exited(10000) or app.code()!=0:raise RuntimeError("Worker did not finish")
            assert log.tell()==0
            observations=[json.loads(line) for line in file.read_text().splitlines()]
            assert observations[-1]["selected"]==5,observations[-1]
        crop=(723,251,1291,802)
        mismatch=diff(rgb(target).crop(crop),rgb(reference).crop(crop))
        assert not mismatch,("stale content after quick clicks",mismatch)
        return {"requests":len(times),"recorded_frames":len(observations)-1,
                "final_ticket_matches_direct_open":True}

def check_scale(desk,exe,flags):
    # Simulate the scale Slint receives from a monitor without changing desktop settings.
    # Confirm both the Slint navigation width and the Qt-rendered date band.
    previous=os.environ["SLINT_SCALE_FACTOR"]
    measurements={}
    try:
        with tempfile.TemporaryDirectory(prefix="Letter DPI ") as tmp:
            for scale in (1,1.25,1.5,2):
                os.environ["SLINT_SCALE_FACTOR"]=str(scale)
                out=Path(tmp)/f"ticket-{int(100*scale)}.png"
                capture(desk,exe,out,["--case=ticket",*flags])
                assert not out.with_suffix(".log").exists()
                pic=rgb(out)
                assert pic.size==(round(1440*scale),round(900*scale)),pic.size
                border=next(x for x in range(100,605) if pic.getpixel((x,2))!=pic.getpixel((1,2)))
                assert abs(border/scale-219)<=1.2,(scale,border)
                left,top,right,bottom=(round(v*scale) for v in (670,365,1345,470))
                band=pic.crop((left,top,right,bottom))
                hits=[]
                for y in range(band.height):
                    row=[x for x in range(band.width) if band.getpixel((x,y))==(38,78,69)]
                    if len(row)>400*scale:hits.append((min(row),max(row)+1,y))
                assert hits,("Date missing at scale",scale)
                bounds=[round(v/scale,2) for v in (left+min(r[0] for r in hits),top+min(r[2] for r in hits),
                       left+max(r[1] for r in hits),top+max(r[2] for r in hits)+1)]
                assert all(abs(x-y)<=2 for x,y in zip(bounds,(727,394,1287,446))),(scale,bounds)
                measurements[str(scale)]={"image_size":list(pic.size),"nav_edge":border,"ticket_logical_bounds":bounds}
    finally:
        os.environ["SLINT_SCALE_FACTOR"]=previous
    return measurements

def validate(root,base,again=False):
    prepare()
    paths_by_name=paths(base,root)
    out=root/"screens"
    out.mkdir(parents=True,exist_ok=True)
    (root/"data").mkdir(exist_ok=True)
    reference_checks=json.loads((base/"data/screens.json").read_text())
    report={}
    with Desktop() as desk:
        if not again:smoke(desk,paths_by_name["Hybrid"])
        for kind in ("Hybrid","System"):
            exe=paths_by_name[kind]
            suffix=["--system-fonts"] if kind=="System" else []
            results={}
            for name,flags in CASES.items():
                if kind=="System" and name not in ("film","ticket","language","plain","weekly","compact"):continue
                path=out/(kind.lower()+"-"+name+".png")
                if not again:
                    capture(desk,exe,path,[*flags,*suffix])
                    assert not path.with_suffix(".log").exists()
                check=inspect(path,"document" if name in ("ticket","weekly","narrow") else name,flags)
                pic=rgb(path)
                original=base/"screens"/("slint-"+name+".png")
                assert hashlib.sha256(original.read_bytes()).hexdigest()==reference_checks[original.name]["sha256"]
                if name in ("film","plain","weekly","ticket","language","dark"):
                    check["reference_scroll_offset_px"]=same_ui(rgb(original),pic)
                    check["matches_slint_chrome"]=True
                if name in ("weekly","narrow"):
                    check["ring_and_label_centers"]=check_chart(pic,name)
                if name=="ticket":
                    green=(38,78,69)
                    band=(726,353,1288,561)
                    ink=colors(pic,green,band)
                    qt=colors(rgb(base/"screens/qt-ticket.png"),green,band)
                    assert ink>24000 and abs(ink-qt)<1200,(ink,qt)
                    assert colors(pic,(232,238,232),band)>30000
                    check.update(green_header_pixels=ink,qt_header_pixels=qt)
                if name=="language":
                    check["emoji_colors"]=check_languages(pic)
                results[name]=check
            results["display_scale"]=check_scale(desk,exe,suffix)
            results["rapid"]=rapid(desk,exe,out/(kind.lower()+"-ticket.png"),kind=="System")
            report[kind]=results
            print(kind,"confirmed",results["rapid"],flush=True)
    (root/"data/checks.json").write_text(json.dumps(report,indent=2)+"\n")

if __name__=="__main__":
    parser=argparse.ArgumentParser()
    parser.add_argument("--root",type=Path,default=OUT)
    parser.add_argument("--prior",type=Path,default=DEFAULT)
    parser.add_argument("--inspect-only",action="store_true")
    opts=parser.parse_args()
    validate(opts.root,opts.prior,opts.inspect_only)
