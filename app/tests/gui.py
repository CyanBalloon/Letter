"""Run the native fixture application on an isolated Windows desktop."""
import argparse, os, re, sys, time
from pathlib import Path
from windows_gui import Desktop, App, window, click, post, check, win, user, c, w

def check_caption(hwnd, width, caption, scale):
    # Query the actual frame on the fixture desktop without moving the pointer.
    to_screen=win(user,"ClientToScreen",w.BOOL,w.HWND,c.POINTER(w.POINT))
    send=win(user,"SendMessageW",w.LPARAM,w.HWND,w.UINT,w.WPARAM,w.LPARAM)
    def hit(x,y):
        p=w.POINT(round(x*scale),round(y*scale))
        check(to_screen(hwnd,c.byref(p)))
        return send(hwnd,0x84,0,(p.x&65535)|((p.y&65535)<<16))  # WM_NCHITTEST
    assert hit(width/2,2)==12                       # HTTOP
    assert hit(60 if width>=940 else width/2,caption/2)==2  # HTCAPTION
    assert hit(width-160,caption/2)==1 or width>=1080  # Refresh in list mode
    assert hit(width/2,caption+2)==1                # HTCLIENT
    assert hit(width-62,caption/2)==9               # HTMAXBUTTON for Snap
    assert all(hit(width-x,caption/2)==1 for x in (26,98))  # Slint controls

def unexpected_output(log):
    # The Slint interpreter prints informational diagnostics and source excerpts.
    # Preserve warnings, errors, reloads during a test, and other app output.
    in_info = False
    for line in log:
        if line.startswith(("info: No edition is set,", "info: Property '")):
            in_info = True
            continue
        if in_info and re.match(r"^\s*(?:\d*\s*\||--> .+\.slint:\d+:\d+$)", line):
            continue
        in_info = False
        if not line.startswith("Step "):
            yield line

def test(executable, output, width, height, scale):
    assert (executable.parent / "mail" / "Letter.Tests.dll").is_file()
    os.environ.pop("LETTER_READONLY_UI", None)
    os.environ.pop("LETTER_TEST_SUBJECT", None)
    output.mkdir(exist_ok=True, parents=True)
    for name in ("click","passed","pause-vpn","menu","wheel"):
        (output/name).unlink(missing_ok=True)
    os.environ.update(LETTER_TEST_DIR=str(output),
        SLINT_SCALE_FACTOR=str(scale),LETTER_TEST_WIDTH=str(width),LETTER_TEST_HEIGHT=str(height))
    with Desktop() as desk, (output/"run.log").open("wb") as log, App(desk,executable,[],log) as app:
        clicked=False
        menu_started=None
        while not app.exited(45):
            if not clicked and (output/"click").is_file():
                caption=float((output/"click").read_text())
                assert caption>0, "Letter's custom title bar did not initialize"
                # Winit rounds half pixels up for positive dimensions.
                h=window(desk,app,int(width*scale+0.5),int(height*scale+0.5))
                check_caption(h,width,caption,scale)
                click(h,round(336*scale),round(173*scale))
                clicked=True
            if clicked and (output/"wheel").is_file():
                action,x,y=(output/"wheel").read_text().split()
                (output/"wheel").unlink()
                def point(dy):
                    return round(float(x)*scale)+(round((float(y)+dy)*scale)<<16)
                if action in ("click","drag"):
                    check(post(h,0x200,0,point(0)))
                    check(post(h,0x207,0x10,point(0)))  # WM_MBUTTONDOWN
                    if action=="click":
                        check(post(h,0x208,0,point(0)))
                    else:
                        check(post(h,0x200,0x10,point(96)))
                elif action=="release":
                    check(post(h,0x208,0,point(96)))
                elif action in ("up","down"):
                    check(post(h,0x200,0,point(-110 if action=="up" else 96)))
                elif action=="escape":
                    check(post(h,0x100,0x1b,0x10001))
                    check(post(h,0x101,0x1b,0xc0010001))
                else:
                    raise ValueError(action)
            # The Windows popup runs its own modal loop. Target only our
            # fixture window on the isolated desktop while the menu is up.
            if clicked and (output/"menu").is_file():
                command=(output/"menu").read_text()
                if command=="done":
                    menu_started=None
                    (output/"menu").unlink()
                elif command in ("copy","all"):
                    menu_started=app.elapsed()
                    (output/"menu").unlink()
                    if app.exited(100): break
                    for key in ([0x28] if command=="copy" else [0x28,0x28])+[0x0d]:
                        check(post(h,0x100,key,1))
                        check(post(h,0x101,key,0xc0000001))
            if menu_started is not None and app.elapsed()-menu_started>10000:
                raise TimeoutError("Fixture context menu did not finish")
            if app.elapsed()>70000: raise TimeoutError("UI test timed out")
        code=app.code()
    log=(output/"run.log").read_text(errors="replace").strip().splitlines()
    print(f"{width}x{height} @ {scale}, app exit {code:#x}")
    print("\n".join(log[-3:]))
    warnings=list(unexpected_output(log))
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
    p.add_argument("--features",action="store_true",help="Exercise cross-account search and compose features on a fresh mailbox")
    p.add_argument("--reader",action="store_true",help="Check reader layout, image menu and junk reporting with synthetic messages")
    p.add_argument("--reading-pane",action="store_true",help="Exercise the framed reader at every palette and brightness")
    p.add_argument("--activity",action="store_true",help="Pause reports, reads and images to check the loading transition and background actions")
    p.add_argument("--toolbar",action="store_true",help="Check reader toolbar customization, overflow and saved preferences")
    p.add_argument("--multi",action="store_true",help="Check message selection, batch actions, group undo and subject hover")
    p.add_argument("--selection",action="store_true",help="Check native text selection, clipboard routing and link gestures")
    p.add_argument("--format",action="store_true",help="Check rich composing, recipient hints and appearance themes")
    a=p.parse_args()
    os.environ.pop("LETTER_FEATURE_CHECK", None)
    if a.features: os.environ["LETTER_FEATURE_CHECK"]="1"
    os.environ.pop("LETTER_READER_CHECK", None)
    if a.reader: os.environ["LETTER_READER_CHECK"]="1"
    os.environ.pop("LETTER_PANE_CHECK", None)
    if a.reading_pane: os.environ["LETTER_PANE_CHECK"]="1"
    os.environ.pop("LETTER_ACTIVITY_CHECK", None)
    if a.activity: os.environ["LETTER_ACTIVITY_CHECK"]="1"
    os.environ.pop("LETTER_TOOLBAR_CHECK", None)
    if a.toolbar: os.environ["LETTER_TOOLBAR_CHECK"]="1"
    os.environ.pop("LETTER_MULTI_CHECK", None)
    if a.multi: os.environ["LETTER_MULTI_CHECK"]="1"
    os.environ.pop("LETTER_SELECTION_CHECK", None)
    if a.selection: os.environ["LETTER_SELECTION_CHECK"]="1"
    os.environ.pop("LETTER_FORMAT_CHECK", None)
    if a.format: os.environ["LETTER_FORMAT_CHECK"]="1"
    test(a.directory.resolve()/"Letter.exe",a.output.resolve(),a.width,a.height,a.scale)
