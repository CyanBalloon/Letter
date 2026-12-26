"""Offline conversion and capture. Only sanitized tags, presentation and in-memory rasters go into the test process."""
import html,json,os,re,sys,subprocess,struct,hashlib,datetime
from pathlib import Path
from collections import Counter
ROOT=Path(os.environ["LETTER_REPO_PATH"])
CLIENT=Path(os.environ["LETTER_CHECK_ROOT"])/"client"
DEST=Path(os.environ["LETTER_REPORT_ROOT"])
sys.path.insert(0,str(ROOT/"prototypes"/"rust-letter"/"bench"))
from windows_gui import Desktop

def tree(node,depth=0):
    if isinstance(node,dict):
        yield depth,node
        for x in node.get("c",[]):yield from tree(x,depth+1)

def outline(root,layer,detail=False):
    print("Original rasters",layer["imgs"],[pic[:20].split(";")[0] for pic in layer["rasters"]])
    print("Tags",Counter(n["t"] for _,n in tree(root)))
    print("Attributes",Counter(k for _,n in tree(root) for k in n["a"]))
    print("Styles",Counter(k for _,n in tree(root) for k in n["s"]).most_common(40))
    print("Fonts",Counter(re.sub("[^a-zA-Z '\\-,]", "",n["s"].get("font-family",""))[:96] for _,n in tree(root)))
    if detail:
        for d,n in tree(root):
            s=n["s"]
            if n["t"] in ("tbody","tr"):continue
            a={**n["a"],**s}
            def val(k):
                v=a.get(k,"").replace("px","")
                return v if re.fullmatch(r"[a-z0-9.%\-]{1,18}",v) else ""
            outline=" ".join(v for v in (
                val('width'),val('height') and "h"+val('height'),val('max-width') and "<"+val('max-width'),
                val('display'),val('text-align') or val("align"), val("vertical-align") or val("valign"),
                val('font-size') and "F"+val('font-size'),val("font-weight"),val("line-height") and "L"+val("line-height"),
                *(p+''.join([k+v for k,v in zip("trbl",[val(name+'-'+side+("-width" if name=="border" else "")) for side in ("top","right","bottom","left")]) if v and v!="0"]) if any(val(name+"-"+j+("-width" if name=="border" else "")) not in ("","0") for j in ("top","right","bottom","left")) else "" for p,name in (('p','padding'),('m','margin'),('B','border'))),
                val("border-top-left-radius") and "r"+val("border-top-left-radius"),
                "bg" if "background-color" in s else "",
                "txt"+str(sum(len(c.strip()) for c in n.get("c",[]) if isinstance(c,str))) if any(isinstance(c,str) and c.strip() for c in n.get("c",[])) else "") if v)
            print(" "*d+n["t"],outline)
        return
    unique=set()
    for d,n in tree(root):
        s=n["s"]
        tag=n["t"]
        if not detail and tag in ("tbody","tr","span","b","strong","br","p","div") and not any(k in s for k in ("width","font-size","background-color","display","color","margin-top","padding-top","height")):continue
        def safe(x):
            return x if re.fullmatch(r"[a-zA-Z0-9, '.%#()/\-]{0,120}",x or "") else "?"
        params=("width","height","max-width","font-size","color","background-color","display","text-align","font-weight","line-height","padding-top","padding-right","padding-bottom","padding-left","margin-top","margin-bottom")
        keys=("w","h","mw","f","ink","bg","d","a","b","lh","pt","pr","pb","pl","mt","mb")
        text=" ".join(k+"="+safe(s[p]) for p,k in zip(params,keys) if p in s and s[p] not in ("0px","transparent","inherit","normal"))
        att=" ".join(k+"="+safe(v) for k,v in n["a"].items() if k not in ("cellpadding","cellspacing","border") or v!="0")
        text=tag+" "+(str(n["ref"]) if tag=="img" else "")+" "+att+" "+text
        if text not in unique or detail:
            print(" "*d+text)
            unique.add(text)


PRESENTATION=set('align valign width height color bgcolor colspan rowspan cellspacing cellpadding border size start type lang dir face nowrap'.split())
TAGS=set("a b blockquote body br caption center cite code dd div dl dt em font h1 h2 h3 h4 h5 h6 hr i img kbd li nobr ol p pre s small span strike strong sub sup table tbody td tfoot th thead tr tt u ul var".split())
VOID={"img","hr","br"}
def visible(n):
    return not (isinstance(n,dict) and (n['s'].get('display')=='none' or n['s'].get('visibility') in ('hidden','collapse') or n['s'].get("opacity")=="0"))

def clean(v):
    return bool(v and re.fullmatch(r"""[a-zA-Z0-9#, '"/+.()%-]{1,320}""",v) and not re.search(r"\b(?:url|image|expression|attr|var|env|paint|src)\s*\(|//",v,re.I))

def markup(tag,children="",props=None,attrs=None):
    assert tag in TAGS
    atts=dict(attrs or {})
    css=";".join(k+":"+str(v) for k,v in (props or {}).items() if re.fullmatch(r"[a-z-]{1,36}",k) and clean(str(v)))
    if css:atts["style"]=css
    text="".join(' '+k+'="'+html.escape(str(v),quote=True)+'"' for k,v in atts.items() if k in PRESENTATION|{"style","src"})
    return "<"+tag+text+(" />" if tag in VOID else ">"+children+"</"+tag+">")

def plain(n):
    if isinstance(n,str):return html.escape(n)
    if not visible(n):return ""
    atts={k:v for k,v in n["a"].items() if k in PRESENTATION and clean(v)}
    tag=n["t"]
    inner="".join(plain(x) for x in n.get("c",[]))
    if tag not in TAGS:return inner
    if tag=="img":
        atts["src"]="mailpic:%d"%n["ref"]
        if atts.get("height")=="auto":del atts["height"]
    css=n["s"].copy()
    if "font-family" in css:css["font-family"]="'Letter Sans'"
    return markup(tag,inner,css,atts)

def flow(root,mode):
    def sanitize(n):
        if isinstance(n,str):return n
        if not visible(n) or n["t"] not in TAGS:return None
        obj={"t":n["t"],"a":{k:v for k,v in n["a"].items() if k in PRESENTATION and clean(v)},
             "s":{k:v for k,v in n["s"].items() if re.fullmatch(r"[a-z-]{1,36}",k) and clean(v)}}
        if n['t']=='img':
            assert isinstance(n["ref"],int) and 0<=n["ref"]<32
            obj["ref"]=n["ref"]
        else:obj["c"]=[p for child in n.get("c",[]) if (p:=sanitize(child)) is not None]
        return obj
    return json.dumps(sanitize(root),ensure_ascii=False,separators=(",",":"))


def dimensions(path):
    with path.open("rb") as f:
        header=f.read(24)
    assert header[:8]==b"\x89PNG\r\n\x1a\n"
    return struct.unpack(">II",header[16:24])

def capture(packet,code,variant):
    layer=packet['layer']
    assert not re.search(r"""<[^>]*\s(?:style|src|href)\s*=\s*["'][^"']*(?:\b(?:file|ftp|https?|data|qrc):|[uU][rR][lL]\s*\()""",code)
    assert not re.search(r"""<(?:link|style|script|frame|object|embed|meta|base|svg)\b""",code,re.I)
    assert code.count("src=")==code.count('src="mailpic:')
    inserted=code.count('src="mailpic:') if variant=="raw" else code.count('"ref":')
    images=[]
    for data in layer['rasters']:
        match=re.fullmatch(r'data:image/(?:gif|png|jpeg|webp);base64,([a-zA-Z0-9+/]+={0,2})',data,re.I)
        assert match
        images.append(match.group(1))
    rows=packet["items"]
    rows[packet["active"]]["body"]=code
    payload={"items":rows,"active":packet["active"],"images":images}
    prefix=packet["mode"]+"-"+variant
    body=DEST/(prefix+".png")
    window=DEST/(prefix+"-window.png")
    env={**os.environ,"SLINT_SCALE_FACTOR":"1","LETTER_BODY_CAPTURE":str(body)}
    if variant=="flow":env["LETTER_CHECK_WIDTHS"]="1"
    w,h=(1200,800) if prefix.startswith("compact-") else (1440,900)
    argv=[str(CLIENT/"InboxCheck.exe"),"--compact",f"--size={w}x{h}","--capture-delay=200","--capture="+str(window)]
    if variant=="flow":argv.extend(["--system-fonts","--flow-labels"])
    if "dark-" in prefix:argv.append("--dark")
    with Desktop() as d:
        startup=subprocess.STARTUPINFO()
        startup.lpDesktop=d.name
        import time
        start=time.time_ns()
        proc=subprocess.run(argv,env=env,input=json.dumps(payload,ensure_ascii=False).encode(),cwd=CLIENT,capture_output=True,
                            startupinfo=startup,creationflags=subprocess.CREATE_NO_WINDOW,timeout=20)
    log=proc.stderr.decode("utf-8","replace")
    results=re.findall(r"layout width=(\d+) height=(\d+) images=(\d+) chars=(\d+)",log)
    failed=log.count("could not decode")
    if proc.returncode or not results or not body.exists() or not window.exists():
        print(prefix,"capture failed",proc.returncode,len(log),"logged bytes",failed,"decode failures",results)
        sys.exit(1)
    assert min(body.stat().st_mtime_ns,window.stat().st_mtime_ns)>start-100000000
    assert dimensions(window)==(w,h)
    width,height,decoded,chars=map(int,results[-1])
    assert dimensions(body)==(layer["width"],height)
    print(prefix,"calculated width",width,"height",height,"decoded",decoded,"of",len(images),"included",inserted,"chars",chars)
    meta=dict(width=width,height=height,received=len(images),decoded=decoded,used=inserted,failed=failed,layoutCalls=len(results),chars=chars)
    if variant=="flow":
        lines,drawn,outside,overlaps=map(int,re.findall(r"checks lines=(\d+) pictures=(\d+) outside=(\d+) overlaps=(\d+)",log)[-1])
        print("Text lines",lines,"drawn",drawn,"outside",outside,"overlaps",overlaps)
        sizes=[dict(zip(("lines","images","outside","overlaps","width","height"),map(int,series))) for series in re.findall(r"checks lines=(\d+) pictures=(\d+) outside=(\d+) overlaps=(\d+) width=(\d+) height=(\d+)",log)]
        if sizes:print("Widths",[(size["width"],size["height"],size["outside"],size["overlaps"]) for size in sizes[:6]])
        meta.update(sizes=sizes[:6],lines=lines,drawn=drawn,outside=outside,overlaps=overlaps)
    (DEST/(prefix+".json")).write_text(json.dumps(meta),encoding="utf-8")
    assert not failed and decoded==len(images)

if __name__=="__main__":
    variant=sys.argv[1]
    packet=json.load(sys.stdin.buffer)
    mode=packet["mode"]
    assert re.fullmatch(r"(?:compact-)?(dark|light)-\d{1,3}",mode)
    layer=packet["layer"]
    root=layer["nodes"]
    if variant=="check":
        print(Counter((n["t"],n['s'].get('font-size'),n['s'].get('letter-spacing'),n["s"].get('text-decoration-line'),n["s"].get("line-height")) for _,n in tree(root) if n["t"] in ("h1","h2","a","h4","p","span") or "letter-spacing" in n['s']))
        for _,n in tree(root):
            if n["t"] in ("br","p") or (n["t"]=="span" and n["s"].get("display")=="block"):
                print(n["t"],n["s"].get("margin-top"),n["s"].get("margin-bottom"),[c["t"] if isinstance(c,dict) else "s:"+str(len(c.strip())) for c in n["c"]])
        sys.exit(0)
    if variant in ("outline","geometry"):
        outline(root,layer,variant=="geometry")
        sys.exit()
    code="<html>"+plain(root)+"</html>" if variant=="raw" else flow(root,mode)
    capture(packet,code,variant)
