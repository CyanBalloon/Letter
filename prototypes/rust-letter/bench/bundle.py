"""Collect only the offline prototypes, comparison, raw data and their source."""
from pathlib import Path
import zipfile, hashlib, csv, statistics, json, sys
from measure import DEFAULT,report

def verify(root):
    summary=json.loads((root/'data'/'summary.json').read_text())
    assert not summary['system']['quick']
    with (root/'data'/'runs.csv').open(newline='',encoding='utf-8') as file:
        rows=[{k:(v if k in ("toolkit","case") else float(v)) for k,v in r.items() if v!=""}
              for r in csv.DictReader(file)]
    assert report(rows)==summary['results']
    for ui in ('Slint','Qt'):
        exe=root/ui/f'Letter-{ui}.exe'
        assert hashlib.sha256(exe.read_bytes()).hexdigest()==summary["system"]["sha256"][ui]
        assert sum(f.stat().st_size for f in (root/ui).rglob("*") if f.is_file())==summary["system"]["bytes"][ui]
    screenshots=json.loads((root/'data'/'screens.json').read_text())
    for name,entry in screenshots.items():
        assert entry['sha256']==hashlib.sha256((root/'screens'/name).read_bytes()).hexdigest()
    print(f"Verified {len(rows)} trials, two deployed apps and {len(screenshots)} captures.")

def main():
    root=Path(sys.argv[1]).resolve() if len(sys.argv)>1 else DEFAULT
    verify(root)
    src=Path(__file__).resolve().parents[1]
    bundle=root/'Letter-Rust-Comparison.zip'
    def files(folder):
        for p in sorted(folder.rglob("*")):
            if p.is_file() and not p.is_symlink() and not {"target","__pycache__",".git",".tools"}.intersection(p.parts):
                yield p
    with zipfile.ZipFile(bundle,'w',zipfile.ZIP_DEFLATED,compresslevel=6) as z:
        z.writestr('START HERE.txt',"""Letter in Rust | Local Windows x64 prototypes

Extract this whole archive to a folder.

Open artifacts/rust-comparison/index.html to compare the two apps and measurements.
Open artifacts/rust-comparison/Slint/Letter-Slint.exe or
     artifacts/rust-comparison/Qt/Letter-Qt.exe to try the real desktop windows.

Each app opens a sample mailbox and keeps changes only in memory. No sign-in.
The Windows builds use the Microsoft Visual C++ runtime.
See prototypes/rust-letter/README.md for controls, build instructions and methodology.
""")
        for sub in ('Slint','Qt','screens','data'):
            for path in files(root/sub):
                z.write(path,"artifacts/rust-comparison/"+path.relative_to(root).as_posix())
        z.write(root/'index.html',"artifacts/rust-comparison/index.html")
        for path in files(src):
            z.write(path,"prototypes/rust-letter/"+path.relative_to(src).as_posix())
    with zipfile.ZipFile(bundle) as z:
        assert z.testzip() is None and not any('..' in Path(k).parts for k in z.namelist())
        print(f"{bundle.name}, {len(z.namelist())} files, {bundle.stat().st_size/1048576:.2f} MiB")
if __name__=='__main__':main()
