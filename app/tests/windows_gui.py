"""Run real Windows GUI processes without switching the user's desktop."""
import ctypes as c
from ctypes import wintypes as w
from pathlib import Path
import sys, os, time, subprocess, uuid
from contextlib import contextmanager

user = c.WinDLL("user32", use_last_error=True)
kernel = c.WinDLL("kernel32", use_last_error=True)
P = c.c_void_p
U = w.DWORD
SZ = c.c_size_t

def win(lib, name, result, *args):
    fn = getattr(lib, name)
    fn.argtypes, fn.restype = args, result
    return fn

class Startup(c.Structure):
    _fields_ = [("cb",U), ("reserved",P), ("desktop",w.LPWSTR), ("title",w.LPWSTR),
                ("x",U), ("y",U), ("sx",U), ("sy",U), ("cx",U), ("cy",U), ("fill",U),
                ("flags",U), ("show",w.WORD), ("padding",w.WORD), ("data",P),
                ("stdin",P), ("stdout",P), ("stderr",P)]
class Info(c.Structure):
    _fields_ = [("proc",P), ("thread",P), ("pid",U), ("tid",U)]
class Memory(c.Structure):
    _fields_ = [("cb",U), ("faults",U), ("peak_ws",SZ), ("ws",SZ),
                ("peak_pool",SZ),("pool",SZ),("peak_np",SZ),("np",SZ),
                ("pagefile",SZ),("peak_pagefile",SZ),("commit",SZ),
                ("private_ws",SZ),("shared_commit",c.c_ulonglong)]

create_desktop = win(user,"CreateDesktopW",P,w.LPCWSTR,P,P,U,U,P)
close_desktop = win(user,"CloseDesktop",w.BOOL,P)
create_process = win(kernel, "CreateProcessW", w.BOOL, w.LPCWSTR,w.LPWSTR,P,P,w.BOOL,U,P,w.LPCWSTR,c.POINTER(Startup),c.POINTER(Info))
close = win(kernel,"CloseHandle",w.BOOL,P)
wait = win(kernel,"WaitForSingleObject",U,P,U)
get_exit_code = win(kernel,"GetExitCodeProcess",w.BOOL,P,c.POINTER(U))
stop = win(kernel,"TerminateProcess",w.BOOL,P,U)
get_memory = win(kernel,"K32GetProcessMemoryInfo",w.BOOL,P,c.POINTER(Memory),U)

def check(ok):
    if not ok: raise c.WinError(c.get_last_error())


i64 = c.c_longlong
read_counter=win(kernel,"QueryPerformanceCounter",w.BOOL,c.POINTER(i64))
read_frequency=win(kernel,"QueryPerformanceFrequency",w.BOOL,c.POINTER(i64))
hz=i64()
check(read_frequency(c.byref(hz)))
def qpc():
    value=i64()
    check(read_counter(c.byref(value)))
    return value.value

Callback=c.WINFUNCTYPE(w.BOOL,w.HWND,w.LPARAM)
enum_windows=win(user,"EnumDesktopWindows",w.BOOL,P,Callback,w.LPARAM)
get_pid=win(user,"GetWindowThreadProcessId",U,w.HWND,c.POINTER(U))
visible=win(user,"IsWindowVisible",w.BOOL,w.HWND)
client_rect=win(user,"GetClientRect",w.BOOL,w.HWND,c.POINTER(w.RECT))
post=win(user,"PostMessageW",w.BOOL,w.HWND,w.UINT,w.WPARAM,w.LPARAM)
def window(desk,app,width=1440,height=900):
    found=[]
    @Callback
    def handle(hwnd,unused):
        pid=U()
        get_pid(hwnd,c.byref(pid))
        if pid.value==app.info.pid and visible(hwnd):
            rect=w.RECT()
            if client_rect(hwnd,c.byref(rect)) and (rect.right,rect.bottom)==(width,height):
                found.append(hwnd)
        return True
    check(enum_windows(desk.handle,handle,0))
    if len(found)!=1: raise RuntimeError(f"Expected one window sized {width} by {height}, got {len(found)}")
    return found[0]

def click(hwnd,x,y):
    pos=x+(y<<16)
    check(post(hwnd,0x200,0,pos))
    start=qpc()
    check(post(hwnd,0x201,1,pos))
    check(post(hwnd,0x202,0,pos))
    return start

def frame(app,path,num,timeout=10):
    import json
    end=time.perf_counter()+timeout
    while time.perf_counter() < end:
        if app.exited():
            raise RuntimeError(f"Exit {app.code():#x} waiting for frame {num} of {app.exe.name}")
        try:
            data=path.read_bytes().splitlines()
            if len(data)>num: return json.loads(data[num])
        except (FileNotFoundError,PermissionError,json.JSONDecodeError):
            pass
        time.sleep(0.004)
    raise TimeoutError(f"No frame {num} for {app.exe.name}")

class Desktop:
    def __enter__(self):
        self.name = "LetterTest"+uuid.uuid4().hex
        self.handle = create_desktop(self.name,None,None,0,0x01FF,None)
        check(self.handle)
        return self
    def __exit__(self,*args):
        check(close_desktop(self.handle))

class App:
    def __init__(self, desk, exe, args, log=None):
        import msvcrt
        self.info = Info()
        self.exe = Path(exe).resolve()
        start = Startup()
        start.cb = c.sizeof(start)
        start.desktop = desk.name
        cmd = c.create_unicode_buffer(subprocess.list2cmdline([str(self.exe),*args]))
        if log:
            start.flags = 0x100
            start.stderr = start.stdout = msvcrt.get_osfhandle(log.fileno())
            os.set_handle_inheritable(start.stderr,True)
        try:
            self.start = time.perf_counter_ns()
            self.tick=qpc()
            check(create_process(str(self.exe),cmd,None,None,bool(log),0,None,str(self.exe.parent),
                                 c.byref(start),c.byref(self.info)))
        finally:
            if log: os.set_handle_inheritable(start.stderr,False)
        close(self.info.thread)
    def elapsed(self):
        return (time.perf_counter_ns()-self.start)*1e-6
    def exited(self, ms=0):
        return wait(self.info.proc,ms)==0
    def memory(self):
        item = Memory()
        item.cb = c.sizeof(item)
        check(get_memory(self.info.proc,c.byref(item),item.cb))
        return {k:round(getattr(item,k)/1048576,4) for k in ("private_ws","ws","commit","peak_ws")}
    def code(self):
        code = U()
        check(get_exit_code(self.info.proc,c.byref(code)))
        return code.value
    def __enter__(self):
        return self
    def __exit__(self,*args):
        if not self.exited():
            check(stop(self.info.proc,0))
            check(self.exited(5000))
        close(self.info.proc)

def capture(desk,exe,out,args=()):
    out = Path(out).resolve()
    out.parent.mkdir(parents=True,exist_ok=True)
    log = out.with_suffix(".log")
    tmp = out.with_name(out.stem+"-"+uuid.uuid4().hex+".png")
    with log.open('wb') as file, App(desk,exe,[f"--capture={tmp}",*args],file) as app:
        if not app.exited(12000): raise TimeoutError(f"{exe} timed out. See {log}")
        if app.code() or not tmp.exists():
            raise RuntimeError(f"Capture failed {app.code():#x}, see {log}")
    tmp.replace(out)
    if log.stat().st_size>0: print(log.read_text(errors="replace")[:1300])
    else: log.unlink()
    print(out.name, out.stat().st_size)
if __name__=="__main__":
    with Desktop() as desktop:
        capture(desktop,sys.argv[1],sys.argv[2],sys.argv[3:])
