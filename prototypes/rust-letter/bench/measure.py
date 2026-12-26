"""Windows release-build comparison. Run from any folder after build-windows.ps1."""
import argparse, csv, datetime, hashlib, json, math, os, platform
from pathlib import Path
import statistics as stats
import sys, tempfile, time, winreg
from windows_gui import Desktop,App,frame,window,click,hz,qpc

DEFAULT=Path(__file__).resolve().parents[3]/"artifacts"/"rust-comparison"
READS=[("plain",1,318),("weekly",2,412),("ticket",5,744),("language",6,832),("film",0,218)]
CASES=["film","plain","weekly","ticket","language"]

def prepare():
    # Do not inherit development Qt paths, rendering flags or external font settings.
    for key in list(os.environ):
        if key.upper().startswith(("QT_","QML_","SLINT_","QSG_")): del os.environ[key]
    win=os.environ["SystemRoot"]
    os.environ["PATH"]=win+"\\system32;"+win
    os.environ.update(QT_ENABLE_HIGHDPI_SCALING="0",QT_SCALE_FACTOR="1",SLINT_SCALE_FACTOR="1",
                      QT_FORCE_STDERR_LOGGING="1")

def stats_for(values):
    v=sorted(values)
    if not v: raise ValueError("No data")
    return {"n":len(v),"min":round(v[0],3),"median":round(stats.median(v),3),
            "p90":round(v[math.ceil(.9*len(v))-1],3),"max":round(v[-1],3)}

def elapsed(begin,end):
    return round((end-begin)*1000/hz.value,5)

def memory_sample(app,pause,interval):
    time.sleep(pause)
    series=[]
    for i in range(5):
        if i: time.sleep(interval)
        if app.exited(): raise RuntimeError(f"{app.exe} exited before memory sampling")
        m=app.memory()
        if not 0 < m['private_ws'] <= m['ws']: raise RuntimeError(f"Invalid Windows memory counter {m}")
        series.append(m)
    return {k:stats.median(m[k] for m in series) for k in series[0]}

def measure(desk,exe,variant,index,case,short=False):
    with tempfile.TemporaryDirectory(prefix="Letter-") as tmp:
        path=Path(tmp)/'frames.jsonl'
        with (Path(tmp)/'messages.log').open('wb') as log, App(desk,exe,['--bench','--size=1440x900',
                '--case='+case,'--report='+tmp],log) as app:
            init=frame(app,path,0)
            if init["action"]!="init" or init["selected"]!={"plain":1,"film":0,"weekly":2,"ticket":5,"language":6}[case]:
                raise RuntimeError(f"Incorrect initial message: {init}")
            rec={"toolkit":variant,"trial":index,"case":case,
                 "startup_ms":elapsed(app.tick,init["tick"]),"from_main_ms":round(init["main_ms"],4)}
            if rec["startup_ms"]<=0 or rec["startup_ms"]<rec["from_main_ms"]-1:
                raise RuntimeError(f"Counter mismatch {rec}")
            hwnd=window(desk,app)
            rec.update(memory_sample(app,.10 if short else 1,.025 if short else .15))
            if case=="film":
                n=0
                for repeat in ("first","repeat"):
                    for label,item,y in READS:
                        time.sleep(.12)
                        start=click(hwnd,380,y)
                        n+=1
                        row=frame(app,path,n)
                        if row['selected']!=item or row['action']!='open':
                            raise RuntimeError(f"Unexpected message for {label}: {row}")
                        rec[f"{repeat}_{label}_ms"]=elapsed(start,row['tick'])
                visit=memory_sample(app,.1 if short else .6,.025 if short else .15)
                rec.update({"visited_"+name:value for name,value in visit.items()})
            log.flush()
            if log.tell():
                messages=(Path(tmp)/'messages.log').read_text(errors='replace')
                raise RuntimeError(f"Unexpected output from {exe}: {messages[:600]}")
            return rec

def report(data):
    result={}
    for variant in ['Slint','Qt']:
        item={}
        for case in CASES:
            hits=[d for d in data if d['toolkit']==variant and d['case']==case]
            if hits:
                item[case]={key:stats_for([r[key] for r in hits]) for key in hits[0]
                            if key not in ("trial","toolkit","case")}
        result[variant]=item
    return result

def describe(exes):
    with winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE,r"HARDWARE\DESCRIPTION\System\CentralProcessor\0") as cpu:
        name=winreg.QueryValueEx(cpu,"ProcessorNameString")[0].strip()
    return {"started":datetime.datetime.now(datetime.timezone.utc).isoformat(timespec='seconds'),
            "windows":platform.version(),"cpu":name,"arch":platform.machine(),"counter_hz":hz.value,
            "sha256":{kind:hashlib.sha256(exe.read_bytes()).hexdigest() for kind,exe in exes.items()},
            "bytes":{kind:sum(p.stat().st_size for p in exe.parent.rglob("*") if p.is_file()) for kind,exe in exes.items()}}

def main():
    parser=argparse.ArgumentParser()
    parser.add_argument("--root",type=Path,default=DEFAULT)
    parser.add_argument("--out",type=Path)
    parser.add_argument("--runs",type=int,default=20)
    parser.add_argument("--other",type=int,default=6)
    parser.add_argument("--quick",action="store_true",help="Smoke test only. Shortened settling delays.")
    args=parser.parse_args()
    prepare()
    if args.runs<1 or args.other<0: raise ValueError("Specify a positive launch count.")
    out=args.out or args.root/"data"
    out.mkdir(parents=True,exist_ok=True)
    exes={v:args.root/v/f"Letter-{v}.exe" for v in ("Slint","Qt")}
    machine=describe(exes)
    machine["quick"]=args.quick
    data=[]
    with Desktop() as desk, (out/"runs.csv").open("w",newline="",encoding="utf-8") as file:
        for kind,exe in exes.items():
            measure(desk,exe,kind,0,'film',True)
        pair=0
        for i in range(1,max(args.runs,args.other)+1):
            cases=[]
            if i<=args.runs:cases.append("film")
            if i<=args.other:
                types=CASES[1:]
                r=(i-1)%len(types)
                cases.extend(types[r:]+types[:r])
            for case in cases:
                order=["Slint","Qt"]
                if (i+CASES.index(case))%2==0: order.reverse()
                for variant in order:
                    rec=measure(desk,exes[variant],variant,i,case,args.quick)
                    if not data:
                        writer=csv.DictWriter(file,fieldnames=rec.keys())
                        writer.writeheader()
                    writer.writerow(rec)
                    file.flush()
                    data.append(rec)
                pair+=1
                print(f"{pair:02} {case:<10} "+"  ".join(f"{d['toolkit']} {d['startup_ms']:.1f} ms / {d['private_ws']:.1f} MiB" for d in data[-2:]),flush=True)
    machine["finished"]=datetime.datetime.now(datetime.timezone.utc).isoformat(timespec='seconds')
    summary={"system":machine,"results":report(data)}
    (out/"summary.json").write_text(json.dumps(summary,indent=2)+"\n",encoding="utf-8")
    for kind,row in summary['results'].items():
        print(kind, {k:round(val["median"],2) for k,val in row["film"].items()})

if __name__=="__main__":main()
