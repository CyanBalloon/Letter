"""Paired comparison of all three packaged Windows clients and a font control."""
import argparse, csv, datetime, hashlib, json, random, statistics as st
import sys, tempfile, time
from pathlib import Path
SHARED=Path(__file__).resolve().parents[2]
sys.path.insert(0,str(SHARED/"bench"))
from windows_gui import Desktop, App, frame, window, click
from measure import prepare, describe, elapsed, memory_sample, stats_for, READS, DEFAULT

OUT=DEFAULT.parent/"rust-hybrid"
LABELS=("Slint","Hybrid","Qt","System")
# Balanced four-treatment crossover. Each position and immediate predecessor
# occur equally often after a multiple of four rounds.
ORDERS=((0,1,3,2),(1,2,0,3),(2,3,1,0),(3,0,2,1))
def paths(prior,root):
    return {
        "Slint":prior/"Slint/Letter-Slint.exe",
        "Qt":prior/"Qt/Letter-Qt.exe",
        "Hybrid":root/"Hybrid/Letter-Hybrid.exe",
        "System":root/"Hybrid/Letter-Hybrid.exe"
    }

def run(desk,exe,variant,index,position,short=False):
    with tempfile.TemporaryDirectory(prefix='Letter-') as tmp:
        path=Path(tmp)/'frames.jsonl'
        args=['--bench','--size=1440x900','--case=film','--report='+tmp]
        if variant=="System":args.append('--system-fonts')
        with (Path(tmp)/'messages.log').open('wb') as log, App(desk,exe,args,log) as app:
            init=frame(app,path,0)
            if init["action"]!="init" or init["selected"]!=0 or init["total"]!=8:
                raise RuntimeError(f"Incorrect first message {init}")
            startup=elapsed(app.tick,init["tick"])
            if startup<init["main_ms"]-1:raise RuntimeError("Timer mismatch")
            hwnd=window(desk,app)
            rec={"trial":index,"order":position,"toolkit":variant,"startup_ms":startup,
                 "from_main_ms":round(init["main_ms"],5),"shell_ms":startup,"same_frame":1}
            rec.update(memory_sample(app,.1 if short else 1,.025 if short else .15))
            if variant in ('Hybrid','System'):
                shell,ready=map(int,(Path(tmp)/'shell.tick').read_text().split())
                rec["shell_ms"]=elapsed(app.tick,shell)
                rec["same_frame"]=ready
                assert 0<rec["shell_ms"]<=startup+0.1
            n=0
            for repeat in ("first","repeat"):
                for label,item,y in READS:
                    time.sleep(.12)
                    start=click(hwnd,380,y)
                    n+=1
                    row=frame(app,path,n)
                    if row["selected"]!=item or row["action"]!="open":
                        raise RuntimeError(f"Incorrect message {row}")
                    rec[f"{repeat}_{label}_ms"]=elapsed(start,row['tick'])
                    if repeat=='first':
                        rec[f"at_{label}_private_ws"]=app.memory()['private_ws']
            later=memory_sample(app,.1 if short else .6,.025 if short else .15)
            rec.update({"visited_"+key:value for key,value in later.items()})
            log.flush()
            if log.tell():
                messages=(Path(tmp)/'messages.log').read_text(errors='replace')
                raise RuntimeError(f"Unexpected output from {exe}: {messages[:600]}")
            return rec

def summary(data):
    results={}
    for arm in LABELS:
        rows=[r for r in data if r['toolkit']==arm]
        order=sorted(int(r['trial']) for r in rows)
        assert order==list(range(1,len(rows)+1)) and len(rows)*len(LABELS)==len(data)
        results[arm]={k:stats_for([float(row[k]) for row in rows]) for k in rows[0]
                      if k not in ('toolkit','trial','order')}
        results[arm]['complete_in_first_frame']=sum(int(row['same_frame']) for row in rows)
    return results

def retained(data):
    # Values in percentage points. Zero = Qt Quick, 100 = Slint. Keep the
    # paired round together when resampling the median differences.
    keys=('startup_ms','private_ws','ws','visited_private_ws','visited_ws','first_language_ms')
    results={}
    n=len(data)//4
    rng=random.Random(20261225)
    for key in keys:
        values={tool:[float(r[key]) for r in sorted(data,key=lambda r:int(r['trial'])) if r['toolkit']==tool] for tool in LABELS}
        def fraction(ids):
            s,h,q=(st.median(values[k][i] for i in ids) for k in ('Slint','Hybrid','Qt'))
            if q<=s:raise ValueError("No positive baseline gap for "+key)
            return 100*(q-h)/(q-s)
        estimate=fraction(range(n))
        boots=sorted(fraction(rng.choices(range(n),k=n)) for _ in range(4000))
        results[key]={"percent":round(estimate,2),"paired_bootstrap_p025":round(boots[99],2),"paired_bootstrap_p975":round(boots[3899],2)}
    return results

def main():
    parser=argparse.ArgumentParser()
    parser.add_argument('--root',type=Path,default=OUT)
    parser.add_argument('--prior',type=Path,default=DEFAULT)
    parser.add_argument('--runs',type=int,default=20)
    parser.add_argument('--test',action='store_true',help="Run one shortened round without recording it")
    args=parser.parse_args()
    if args.runs<4 or args.runs%4:parser.error("Use a multiple of four for balanced runs.")
    prepare()
    exes=paths(args.prior,args.root)
    sysinfo=describe(exes)
    for k in ("Slint","Qt"):
        assert sysinfo["sha256"][k]==json.loads((args.prior/'data/summary.json').read_text())['system']['sha256'][k]
    dest=args.root/"data"
    dest.mkdir(exist_ok=True,parents=True)
    rows=[]
    with Desktop() as desk:
        for arm in LABELS:
            p=run(desk,exes[arm],arm,0,0,True)
            print(f"Warmup {arm}: {p['shell_ms']:.2f} to {p['startup_ms']:.2f} ms / {p['private_ws']:.2f} / {p['visited_private_ws']:.2f} MiB",flush=True)
        if args.test:return
        with (dest/"runs.csv").open('w',newline='',encoding="utf-8") as stream:
            for i in range(args.runs):
                for pos,idx in enumerate(ORDERS[i%4],1):
                    arm=LABELS[idx]
                    p=run(desk,exes[arm],arm,i+1,pos)
                    if not rows:
                        writer=csv.DictWriter(stream,fieldnames=p.keys())
                        writer.writeheader()
                    writer.writerow(p)
                    rows.append(p)
                    stream.flush()
                print(f"Round {i+1:02d}  "+"  ".join(f"{v['toolkit']} {v['startup_ms']:.1f} ms {v['private_ws']:.1f}/{v['visited_private_ws']:.1f} MiB" for v in rows[-4:]),flush=True)
    sysinfo["finished"]=datetime.datetime.now(datetime.timezone.utc).isoformat(timespec='seconds')
    result={"system":sysinfo,"results":summary(rows),"retained":retained(rows)}
    (dest/"summary.json").write_text(json.dumps(result,indent=2)+"\n",encoding="utf-8")
    print(json.dumps(result["retained"]),flush=True)
if __name__=="__main__":main()
