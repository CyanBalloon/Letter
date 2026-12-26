"""Local evaluation bundle. Omit developer caches and the separate reference builds."""
from pathlib import Path
import argparse,hashlib,json,zipfile
from compare import OUT,SHARED

def include(folder):
    for path in sorted(folder.rglob("*")):
        if path.is_symlink() or not path.is_file():continue
        if set(path.relative_to(folder).parts)&{".git","target","__pycache__",".tools"}:continue
        if path.suffix.lower() in (".pyc",".log",".zip"):continue
        yield path

def pack(root):
    result=json.loads((root/'data/summary.json').read_text())
    exe=root/'Hybrid/Letter-Hybrid.exe'
    assert hashlib.sha256(exe.read_bytes()).hexdigest()==result['system']['sha256']['Hybrid']
    file=root/'Letter-Hybrid.zip'
    with zipfile.ZipFile(file,'w',zipfile.ZIP_DEFLATED,compresslevel=6) as z:
        z.writestr('START HERE.txt',"""Letter hybrid prototype | Windows x64

Extract the entire archive. The app is in artifacts/rust-hybrid/Hybrid/Letter-Hybrid.exe
The interactive comparison is in artifacts/rust-hybrid/index.html
The source and usage notes are in prototypes/rust-letter/hybrid/README.md

One local process uses Slint for the window and QtGui for message bodies.
All email is sample data. The app does not sign in or change your mailbox.
The build expects the Windows Microsoft Visual C++ runtime.
The Slint and Qt reference builds are part of the earlier comparison.
""")
        for folder in ["Hybrid","data","screens"]:
            for p in include(root/folder):
                z.write(p,"artifacts/rust-hybrid/"+p.relative_to(root).as_posix())
        z.write(root/'index.html','artifacts/rust-hybrid/index.html')
        for p in include(SHARED):
            z.write(p,'prototypes/rust-letter/'+p.relative_to(SHARED).as_posix())
    with zipfile.ZipFile(file) as z:
        assert z.testzip() is None
        assert z.read("artifacts/rust-hybrid/Hybrid/Letter-Hybrid.exe")==exe.read_bytes()
        assert len(set(z.namelist()))==len(z.namelist())
    print(file,round(file.stat().st_size/1048576,2),"MiB")
if __name__=='__main__':
    parser=argparse.ArgumentParser()
    parser.add_argument("--root",type=Path,default=OUT)
    pack(parser.parse_args().root)
