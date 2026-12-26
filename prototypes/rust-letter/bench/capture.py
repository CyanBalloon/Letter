"""Capture the two GUI renderers. Screenshots never run during the timed trials."""
import argparse, json, sys, hashlib
from pathlib import Path
from windows_gui import Desktop,capture
from measure import DEFAULT,prepare

# The flags exercise application layout code, without loading any personal mail.
CASES = {
    "film": [], "plain":["--case=plain"], "weekly":["--case=weekly"],
    "ticket":["--case=ticket"], "language":["--case=language"],
    "compact":["--compact","--dark"], "narrow":["--case=weekly","--dark","--compact","--size=940x760"],
    "focus":["--focus","--dark","--case=ticket"],
    "small":["--size=840x632"], "dark":["--dark"]
}

def close_to(rgb,ref,tol=16):
    return max(abs(v-w) for v,w in zip(rgb,ref))<=tol

def inspect(path,case,args):
    from PIL import Image
    image=Image.open(path).convert("RGB")
    size=next((p.split("=")[-1] for p in args if p.startswith("--size=")),"1440x900")
    assert image.size==tuple(map(int,size.split("x"))), (path,image.size)
    w,h=image.size
    dark="--dark" in args
    bg=(32,36,33) if dark else (255,254,250)
    assert close_to(image.getpixel((w-15,160)),bg,2),path
    def count(box,palette,tol):
        return sum(n for n,p in image.crop(box).getcolors(1000000) if any(close_to(p,ref,tol) for ref in palette))
    out={"size":size,"sha256":hashlib.sha256(path.read_bytes()).hexdigest()}
    # A real poster has both a large pale sun and a substantial orange ridge.
    if case in ('film','compact','small','dark'):
        box=(max(0,w-735),330,w-10,min(h,695))
        sun=count(box,[(255,240,188)],13)
        mountain=count(box,[(193,134,94)],14)
        assert sun>1200 and mountain>3000, (path,sun,mountain)
        out.update(sun_pixels=sun,ridge_pixels=mountain)
    # Each seventh of the report must contain an independent colored arc and
    # a label. Determine the disc centers from the combined colored and grey ring.
    if case in ('weekly','narrow'):
        start,length=(727,560) if case=='weekly' else (428,488)
        centers=[]
        for i in range(7):
            a,b=round(start+i*length/7),round(start+(i+1)*length/7)
            rows=[]
            for y in range(379,468):
                for x in range(a,b):
                    p=image.getpixel((x,y))
                    if any(close_to(p,c,8) for c in ((41,125,104),(226,141,69),(223,235,232))):
                        rows.append((x,y))
            assert len(rows)>330,(path,i,len(rows))
            x,y=zip(*rows)
            mid=(min(x)+max(x)+1)/2
            assert abs(mid-(a+b)/2)<=2, (path,mid,a,b)
            centers.append(mid)
            label=image.crop((a,max(y)+1,b,max(y)+33)).getcolors(50000)
            assert sum(n for n,p in label if not close_to(p,bg,28))>25,(path,"label",i)
        out["chart_centers"]=centers
    if case=="compact":
        # Inspect the first row's glyphs, independently of each toolkit's layout boxes.
        midpoints=[]
        for left,right in [(246,376),(380,589),(609,680)]:
            ys=[y for y in range(174,217) for x in range(left,right)
                if max(image.getpixel((x,y)))>122]
            assert ys,(path,"empty compact field")
            midpoints.append((min(ys)+max(ys)+1)/2)
        assert max(abs(m-195.5) for m in midpoints)<=1.0,(path,midpoints)
        out['sender_subject_time_centers']=midpoints
    if case=='ticket':
        pixels=count((727,360,1287,585),[(38,78,69)],3)
        assert (pixels>20000 if path.stem.startswith("qt-") else pixels<500), (path,pixels)
        out["ticket_header_pixels"]=pixels
    return out

def main():
    parser=argparse.ArgumentParser()
    parser.add_argument("--root",type=Path,default=DEFAULT)
    parser.add_argument("--inspect-only",action="store_true")
    args=parser.parse_args()
    prepare()
    folder=args.root/"screens"
    checks={}
    with Desktop() as desk:
        for kind in ("Slint","Qt"):
            for name,flags in CASES.items():
                path=folder/(kind.lower()+"-"+name+".png")
                if not args.inspect_only:
                    capture(desk,args.root/kind/f"Letter-{kind}.exe",path,flags)
                    if path.with_suffix(".log").exists():
                        raise RuntimeError(f"GUI warning during {path.name}")
    for kind in ("Slint","Qt"):
        for name,flags in CASES.items():
            path=folder/(kind.lower()+"-"+name+".png")
            checks[path.name]=inspect(path,name,flags)
    (args.root/"data").mkdir(exist_ok=True)
    (args.root/"data"/"screens.json").write_text(json.dumps(checks,indent=2)+"\n")
    print(len(checks),"window captures verified")

if __name__=="__main__":main()
