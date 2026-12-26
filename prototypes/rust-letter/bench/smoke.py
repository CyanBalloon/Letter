"""Click real controls with Win32 messages on a private desktop. No user input or mail."""
from windows_gui import *
import tempfile

def smoke(d,exe):
    with tempfile.TemporaryDirectory() as tmp, (Path(tmp)/'stderr.txt').open('wb') as log, App(d,exe,['--bench','--report='+tmp],log) as a:
        path=Path(tmp)/'frames.jsonl'
        print(a.exe.name,flush=True)
        n=0
        r=frame(a,path,n)
        assert r['selected']==0 and r['total']==8
        hwnd=window(d,a)
        def key(ch):
            code=ord(ch.upper())
            scan=win(user,"MapVirtualKeyW",w.UINT,w.UINT,w.UINT)(code,0)
            check(post(hwnd,0x100,code,1+(scan<<16)))
            time.sleep(.03)
            check(post(hwnd,0x101,code,0xc0000001+(scan<<16)))
        def expect(event,**attributes):
            nonlocal n
            n+=1
            row=frame(a,path,n,3)
            assert row['action']==event and all(row[k]==v for k,v in attributes.items()),(event,attributes,row)
        def press(x,y,event,**attributes):
            time.sleep(.07)
            click(hwnd,x,y)
            expect(event,**attributes)
        time.sleep(.28)
        for char,action,selection in (('j','next',1),('k','prev',0),('s','star',0),('s','star',0),('c','compact',0),('c','compact',0)):
            key(char)
            expect(action,selected=selection)
        press(385,320,'open',selected=1)
        press(1395,33,'next',selected=2)
        press(1355,33,'prev',selected=1)
        press(759,33,'star',starred=False)
        press(718,33,'read',unread=True)
        press(541,38,'unread',unread_only=True,total=2)
        press(541,38,'unread',unread_only=False)
        press(500,38,'compact',compact=True)
        press(625,38,'compact',compact=False)
        press(186,859,'dark',dark=True)
        press(186,859,'dark',dark=False)
        press(798,33,'focus',focus=True)
        press(444,33,'focus',focus=False)
        press(622,33,'archive',total=7)
        press(109,367,'folder',folder=4,total=2)
        press(660,33,'trash',total=1)
        press(100,412,'folder',folder=5,total=1)
        press(660,33,'trash',total=0)
        press(100,565,'folder',folder=7)
        press(100,525,'folder',folder=6)
        press(100,246,'folder',folder=1)
        press(100,201,'folder',folder=0,total=8,selected=0)
        press(1380,175,'reply',editor=True,reply=True)
        press(982,239,'cancel',editor=False)
        press(90,105,'compose',editor=True,reply=False)
        click(hwnd,580,291)
        time.sleep(.1)
        for ch in "demo": key(ch)
        time.sleep(.1)
        press(940,658,'save',folder=3,total=2)
        press(96,201,'folder',folder=0)
        click(hwnd,370,106)
        time.sleep(.1)
        for ch in 'stride':
            key(ch)
            expect('search')
        press(540,105,'search',total=8)
        press(360,221,'open',selected=0)
        press(798,770 if 'Qt' in str(exe) else 766,'zoom',zoom=True)
        press(1399,32,'cancel',zoom=False)
        log.flush()
        assert log.tell()==0, (Path(tmp)/'stderr.txt').read_text(errors='replace')[:600]
        print(a.exe.name, n, 'actions OK')
if __name__=="__main__":
    with Desktop() as d:
        for exe in sys.argv[1:]: smoke(d,exe)
