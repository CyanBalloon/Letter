"""Produce a portable, offline HTML comparison with embedded assets and data."""
import argparse,base64,csv,hashlib,json,os,statistics as st
from pathlib import Path
from lengths import LENGTHS, LENGTH_ARMS, modified_core
from cycles import CHECKPOINTS, ROUNDS
from compare import OUT,DEFAULT,SHARED,summary,retained,paths,LABELS,ORDERS

def uri(path,mime="image/png"):
    return "data:"+mime+";base64,"+base64.b64encode(path.read_bytes()).decode("ascii")

def build(root=OUT,prior=DEFAULT):
    data=root/"data"
    stats=json.loads((data/"summary.json").read_text())
    checks=json.loads((data/"checks.json").read_text())
    refs=json.loads((prior/"data/screens.json").read_text())
    with (data/"runs.csv").open(newline="",encoding="utf-8") as file:
        rows=[{k:(v if k=='toolkit' else int(v) if k in ('order','trial','same_frame') else float(v)) for k,v in r.items()}
              for r in csv.DictReader(file)]
    assert summary(rows)==stats['results']
    assert retained(rows)==stats['retained']
    for i,r in enumerate(rows):
        assert r['trial']==i//4+1 and r['order']==i%4+1
        assert LABELS[ORDERS[(i//4)%4][i%4]]==r['toolkit']
    for label,exe in paths(prior,root).items():
        assert hashlib.sha256(exe.read_bytes()).hexdigest()==stats['system']['sha256'][label]
        assert sum(f.stat().st_size for f in exe.parent.rglob('*') if f.is_file())==stats['system']['bytes'][label]
    with (data/"cycles.csv").open(newline="",encoding="utf-8") as stream:
        samples=list(csv.DictReader(stream))
    expected=[(i,LABELS[arm],n) for i,order in enumerate(ORDERS,1) for arm in order for n in CHECKPOINTS]
    assert [(int(r['trial']),r['toolkit'],int(r['selections'])) for r in samples]==expected
    assert all(0<float(r['private_ws'])<=float(r['ws'])<=float(r['peak_ws']) for r in samples)
    medians={}
    for n in CHECKPOINTS:
        medians[n]={}
        for name in LABELS:
            hits=[r for r in samples if int(r['selections'])==n and r['toolkit']==name]
            assert len(hits)==ROUNDS
            medians[n][name]={key:st.median(float(r[key]) for r in hits) for key in ('private_ws','ws','commit','peak_ws')}
    tests=json.loads((data/'lengths.json').read_text())
    fixture=modified_core((SHARED/'core/src/lib.rs').read_text(encoding='utf-8'))
    assert hashlib.sha256(fixture.encode('utf-8')).hexdigest()==tests['core_source_sha256']
    assert tests['test_binary_sha256']['Hybrid']==tests['test_binary_sha256']['Whole']
    with (data/'lengths.csv').open(newline="",encoding="utf-8") as stream:
        messages=list(csv.DictReader(stream))
    assert len(messages)==len(ORDERS)*len(LENGTHS)*len(LENGTH_ARMS)
    lengths={}
    for n in LENGTHS:
        lengths[n]={}
        for name in LENGTH_ARMS:
            hits=[r for r in messages if int(r['paragraphs'])==n and r['toolkit']==name]
            assert [int(r['trial']) for r in hits]==list(range(1,len(ORDERS)+1))
            for hit in hits:
                assert 0<float(hit["reading_private_ws"])<=float(hit["reading_ws"])
                assert 0<float(hit["reading_ms"])
                hit["added"]=float(hit["reading_private_ws"])-float(hit["before_private_ws"])
            lengths[n][name]={key:st.median(float(r[key]) for r in hits) for key in
                              ('added','reading_private_ws','reading_ws','reading_ms','after_private_ws')}
    pictures={}
    for name in LABELS:
        hybrid=name in ('Hybrid','System')
        if hybrid:assert checks[name]['rapid']['final_ticket_matches_direct_open']
        for case in ("film","ticket","language","weekly","plain","compact"):
            tag=name.lower()+'-'+case
            img=(root if hybrid else prior)/'screens'/(tag+'.png')
            check=checks[name][case] if hybrid else refs[img.name]
            assert hashlib.sha256(img.read_bytes()).hexdigest()==check["sha256"]
            pictures[tag]=uri(img)
    scroll=json.loads((data/'scroll.json').read_text())
    for step in ('middle','end','reverse'):
        assert scroll[step]['Hybrid']['ink_pixels']>12000
        assert scroll[step]['Hybrid']['scrollbar']==scroll[step]['Whole']['scrollbar']
    assert scroll['middle']['match']
    for name in ('Hybrid','Whole'):
        img=root/'screens'/('long-'+name.lower()+'.png')
        assert hashlib.sha256(img.read_bytes()).hexdigest()==scroll['end'][name]['sha256']
        pictures['long-'+name.lower()]=uri(img)
    page=Path(__file__).with_name('report.html').read_text(encoding="utf-8")
    fonts=root/"Hybrid/assets/fonts"
    for placeholder,path in [("SANS","inter-400"),("SEMI","inter-600"),("SERIF","newsreader-500")]:
        page=page.replace('__'+placeholder+'__',uri(fonts/(path+'.ttf'),'font/ttf'))
    page=page.replace('__LOGO__',uri(root/'Hybrid/assets/icons/green/logo.svg','image/svg+xml'))
    page=page.replace('__SUMMARY__',json.dumps(stats)).replace('__RUNS__',json.dumps(rows))
    page=page.replace('__CSV__',uri(data/'runs.csv','text/csv')).replace('__JSON__',uri(data/'summary.json','application/json'))
    page=page.replace('__CYCLES__',json.dumps(medians)).replace('__READS__',uri(data/'cycles.csv','text/csv'))
    page=page.replace('__LENGTHDATA__',json.dumps(lengths)).replace('__LENGTHFILE__',uri(data/'lengths.csv','text/csv'))
    page=page.replace('__SCROLL__',json.dumps(scroll))
    page=page.replace('__IMAGES__',json.dumps(pictures))
    (root/"index.html").write_text(page,encoding='utf-8')
    print(f"Verified {len(rows)} launches, {len(samples)} memory checkpoints, {len(messages)} length runs and {len(pictures)} gallery captures")
    print(root/"index.html")

if __name__=="__main__":
    parser=argparse.ArgumentParser()
    parser.add_argument("--root",type=Path,default=OUT)
    parser.add_argument("--prior",type=Path,default=DEFAULT)
    cfg=parser.parse_args()
    build(cfg.root,cfg.prior)
