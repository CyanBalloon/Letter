"""Run the native fixture application on an isolated Windows desktop."""
import argparse, os, sys, time
from pathlib import Path
sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "bench"))
from windows_gui import Desktop, App, window, click

def test(executable, output, width, height, scale):
    assert (executable.parent / "mail" / "Hybrid.Tests.dll").is_file()
    os.environ.pop("LETTER_READONLY_UI", None)
    os.environ.pop("LETTER_TEST_SUBJECT", None)
    output.mkdir(exist_ok=True, parents=True)
    for name in ("click","passed","pause-vpn"):
        (output/name).unlink(missing_ok=True)
    os.environ.update(LETTER_TEST_DIR=str(output),
        SLINT_SCALE_FACTOR=str(scale),LETTER_TEST_WIDTH=str(width),LETTER_TEST_HEIGHT=str(height))
    with Desktop() as desk, (output/"run.log").open("wb") as log, App(desk,executable,[],log) as app:
        clicked=False
        while not app.exited(45):
            if not clicked and (output/"click").is_file():
                h=window(desk,app,round(width*scale),round(height*scale))
                click(h,round(336*scale),round(193*scale))
                clicked=True
            if app.elapsed()>70000: raise TimeoutError("UI test timed out")
        code=app.code()
    log=(output/"run.log").read_text(errors="replace").strip().splitlines()
    print(f"{width}x{height} @ {scale}, app exit {code:#x}")
    print("\n".join(log[-3:]))
    warnings=[line for line in log if not line.startswith("Step ")]
    if warnings: print("\n".join(warnings[:10]))
    if code or not (output / "passed").exists() or not clicked or warnings:
        raise SystemExit(1)

if __name__=="__main__":
    p=argparse.ArgumentParser()
    p.add_argument("directory",type=Path)
    p.add_argument("output",type=Path)
    p.add_argument("width",type=int,nargs="?",default=1440)
    p.add_argument("height",type=int,nargs="?",default=900)
    p.add_argument("scale",type=float,nargs="?",default=1)
    a=p.parse_args()
    test(a.directory.resolve()/"Letter-Hybrid.exe",a.output.resolve(),a.width,a.height,a.scale)
