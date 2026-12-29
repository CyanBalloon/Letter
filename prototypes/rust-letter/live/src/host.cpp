// The mail component runs in this process. No service, open port, tokens
// on command lines, or dependency on the running desktop client.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <shlobj.h>
#include <string>
#include <nethost.h>
#include <hostfxr.h>
#include <coreclr_delegates.h>

using emit_fn = void(__cdecl *)(const unsigned char*,int);
using mailbox_fn = int(__cdecl *)(const unsigned char*,int,emit_fn);
static mailbox_fn submit = nullptr;
extern "C" int mail_initialize(const wchar_t* folder, int test) noexcept {
    try {
        if(submit)return 0;
        wchar_t programFiles[MAX_PATH]={};
        if(FAILED(SHGetFolderPathW(nullptr,CSIDL_PROGRAM_FILES,nullptr,SHGFP_TYPE_CURRENT,programFiles)))return 1;
        std::wstring bin=std::wstring(programFiles)+L"\\dotnet";
        get_hostfxr_parameters lookup{sizeof(lookup),nullptr,bin.c_str()};
        wchar_t path[4096]={};
        size_t len=4096;
        if(get_hostfxr_path(path,&len,&lookup))return 2;
        auto fxr=LoadLibraryExW(path,nullptr,LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR|LOAD_LIBRARY_SEARCH_SYSTEM32);
        if(!fxr)return 3;
        auto initialize=reinterpret_cast<hostfxr_initialize_for_runtime_config_fn>(GetProcAddress(fxr,"hostfxr_initialize_for_runtime_config"));
        auto get=reinterpret_cast<hostfxr_get_runtime_delegate_fn>(GetProcAddress(fxr,"hostfxr_get_runtime_delegate"));
        auto close=reinterpret_cast<hostfxr_close_fn>(GetProcAddress(fxr,"hostfxr_close"));
        if(!initialize||!get||!close)return 4;
#ifdef LETTER_TESTS
        const std::wstring dll=L"Hybrid.Tests";
        auto type=L"Letter.TestHost, Hybrid.Tests";
        if(!test)return 9;
#else
        const std::wstring dll=L"Letter.Hybrid.Mail";
        auto type=L"Letter.MailHost, Letter.Hybrid.Mail";
        if(test)return 9;
#endif
        std::wstring base=std::wstring(folder)+L"\\"+dll;
        hostfxr_initialize_parameters args{sizeof(args),nullptr,bin.c_str()};
        hostfxr_handle runtime=nullptr;
        int status=initialize((base+L".runtimeconfig.json").c_str(),&args,&runtime);
        if(status<0||!runtime)return 5;
        void *loadRaw=nullptr;
        status=get(runtime,hdt_load_assembly_and_get_function_pointer,&loadRaw);
        close(runtime);
        if(status||!loadRaw)return 6;
        auto load=reinterpret_cast<load_assembly_and_get_function_pointer_fn>(loadRaw);
        void *entry=nullptr;
        status=load((base+L".dll").c_str(),type,L"Post",UNMANAGEDCALLERSONLY_METHOD,nullptr,&entry);
        if(status||!entry)return 7;
        submit=reinterpret_cast<mailbox_fn>(entry);
        return 0;
    } catch(...){return 8;}
}
extern "C" int mail_post(const unsigned char* data, int length,emit_fn sink) noexcept {
    return submit ? submit(data,length,sink) : -1;
}

#include <commdlg.h>
#include <shellapi.h>

// The Slint thread owns the window and its tray icon. Use a window subclass
// so Qt never acquires a second event loop and a file dialog remains modal.
#include <commctrl.h>
using tray_callback=void(__cdecl *)(int);
namespace {
constexpr UINT trayNotification=WM_APP+0x546;
constexpr UINT trayHide=WM_APP+0x547;
constexpr UINT_PTR trayId=0x4c48;
HWND mainWindow=nullptr;
HICON trayIcon=nullptr;
tray_callback toSlint=nullptr;
bool installed=false, maximized=false, testing=false;
UINT taskbarCreated=0;
constexpr wchar_t restoreKey[]=L"Letter.Hybrid.Restore.v2";
UINT openLetter(){static UINT value=RegisterWindowMessageW(restoreKey);return value;}
// The retired app also uses the caption "Letter". Only restore our own window.
BOOL CALLBACK findInstance(HWND h,LPARAM result){
    if(!GetPropW(h,restoreKey))return TRUE;
    *reinterpret_cast<HWND*>(result)=h;
    return FALSE;
}
BOOL CALLBACK windowSearch(HWND h,LPARAM result){
    wchar_t title[80]{};
    if(!GetWindow(h,GW_OWNER)&&GetWindowTextW(h,title,80)>0&&wcscmp(title,L"Letter")==0){
        *reinterpret_cast<HWND*>(result)=h;
        return FALSE;
    }
    return TRUE;
}
bool setIcon(DWORD operation){
    if(testing)return true;
    NOTIFYICONDATAW icon{};
    icon.cbSize=sizeof icon;
    icon.hWnd=mainWindow;
    icon.uID=trayId;
    icon.uFlags=NIF_MESSAGE|NIF_TIP|NIF_ICON;
    icon.hIcon=trayIcon;
    icon.uCallbackMessage=trayNotification;
    wcscpy_s(icon.szTip,L"Letter");
    return Shell_NotifyIconW(operation,&icon)!=FALSE;
}
void restore(){
    if(!mainWindow)return;
    if(IsIconic(mainWindow))ShowWindow(mainWindow,SW_RESTORE);
    if(!IsWindowVisible(mainWindow))ShowWindow(mainWindow,maximized?SW_SHOWMAXIMIZED:SW_SHOW);
    if(maximized&&!IsZoomed(mainWindow))ShowWindow(mainWindow,SW_SHOWMAXIMIZED);
    auto focus=GetLastActivePopup(mainWindow);
    SetForegroundWindow(focus?focus:mainWindow);
}
void hide(){
    if(!installed||!mainWindow||!IsWindowEnabled(mainWindow))return;
    if(!IsIconic(mainWindow))maximized=IsZoomed(mainWindow)!=FALSE;
    ShowWindow(mainWindow,SW_HIDE);
}
void dispatch(int command){
    if(command==1||command==2)restore();
    if(command>=2&&command<=4&&toSlint&&IsWindowEnabled(mainWindow))toSlint(command);
}
void menu(){
    POINT at{};
    if(!GetCursorPos(&at))return;
    auto h=CreatePopupMenu();
    if(!h)return;
    AppendMenuW(h,MF_STRING,1,L"Open Letter");
    AppendMenuW(h,MF_STRING,2,L"Compose");
    AppendMenuW(h,MF_STRING,3,L"Refresh");
    AppendMenuW(h,MF_SEPARATOR,0,nullptr);
    AppendMenuW(h,MF_STRING,4,L"Quit Letter");
    SetMenuDefaultItem(h,1,FALSE);
    SetForegroundWindow(mainWindow);
    int selected=TrackPopupMenuEx(h,TPM_RETURNCMD|TPM_NONOTIFY|TPM_RIGHTBUTTON|TPM_BOTTOMALIGN,at.x,at.y,mainWindow,nullptr);
    DestroyMenu(h);PostMessageW(mainWindow,WM_NULL,0,0);
    if(selected)dispatch(selected);
}
LRESULT CALLBACK trayProcedure(HWND h,UINT msg,WPARAM param,LPARAM detail,UINT_PTR id,DWORD_PTR){
    if(msg&&msg==openLetter()){dispatch(1);return 0;}
    if(msg&&msg==taskbarCreated){
        installed=setIcon(NIM_ADD);
        if(!installed)restore();
        return 0;
    }
    if(msg==WM_NCDESTROY){
        RemovePropW(h,restoreKey);
        if(installed)setIcon(NIM_DELETE);
        installed=false;mainWindow=nullptr;
        RemoveWindowSubclass(h,trayProcedure,id);
    }
    if(installed){
        if(msg==WM_CLOSE||msg==trayHide||(msg==WM_SYSCOMMAND&&(param&0xfff0)==SC_MINIMIZE)){
            hide();return 0;
        }
        if(msg==WM_SIZE){
            if(param==SIZE_MINIMIZED)PostMessageW(h,trayHide,0,0);
            else maximized=param==SIZE_MAXIMIZED;
        }
        if(msg==trayNotification&&param==trayId){
            if(detail==WM_LBUTTONUP||detail==WM_LBUTTONDBLCLK||detail==NIN_SELECT||detail==NIN_KEYSELECT)dispatch(1);
            if(detail==WM_RBUTTONUP||detail==WM_CONTEXTMENU)menu();
            return 0;
        }
    }
    return DefSubclassProc(h,msg,param,detail);
}
}

extern "C" bool letter_tray(tray_callback callback,bool hidden,bool simulate) noexcept {
    if(mainWindow)return installed;
    HWND h=nullptr;
    EnumThreadWindows(GetCurrentThreadId(),windowSearch,reinterpret_cast<LPARAM>(&h));
    if(!h)return false;
    wchar_t name[128]{};DWORD length=0;
    auto desktop=GetThreadDesktop(GetCurrentThreadId());
    bool normal=GetUserObjectInformationW(desktop,UOI_NAME,name,sizeof(name),&length)&&_wcsicmp(name,L"Default")==0;
#ifdef LETTER_TESTS
    if(!simulate||normal)return false;
    testing=true;
#else
    if(simulate||!normal)return false;
#endif
    trayIcon=reinterpret_cast<HICON>(SendMessageW(h,WM_GETICON,ICON_SMALL,0));
    if(!trayIcon)trayIcon=LoadIconW(GetModuleHandleW(nullptr),MAKEINTRESOURCEW(1));
    if(!trayIcon)trayIcon=LoadIconW(nullptr,MAKEINTRESOURCEW(32512));
    if(!SetWindowSubclass(h,trayProcedure,trayId,0))return false;
    SetPropW(h,restoreKey,h);
    taskbarCreated=RegisterWindowMessageW(L"TaskbarCreated");
    mainWindow=h;toSlint=callback;
    installed=setIcon(NIM_ADD);
    if(installed&&hidden)hide();
    return installed;
}
extern "C" bool letter_in_tray() noexcept {
    return installed&&mainWindow&&(!IsWindowVisible(mainWindow)||IsIconic(mainWindow));
}
extern "C" void letter_release_tray() noexcept {
    if(!mainWindow)return;
    if(installed)setIcon(NIM_DELETE);
    installed=false;
    RemovePropW(mainWindow,restoreKey);
    RemoveWindowSubclass(mainWindow,trayProcedure,trayId);
    mainWindow=nullptr;toSlint=nullptr;
}
#ifdef LETTER_TESTS
extern "C" int letter_tray_test(int command) noexcept {
    if(!testing||!installed||!mainWindow)return -1;
    if(command==5)SendMessageW(mainWindow,WM_CLOSE,0,0);
    else if(command==6)SendMessageW(mainWindow,WM_SYSCOMMAND,SC_MINIMIZE,0);
    else if(command==7)SendMessageW(mainWindow,openLetter(),0,0);
    else if(command==8)SendMessageW(mainWindow,taskbarCreated,0,0);
    else dispatch(command);
    return IsWindowVisible(mainWindow)?1:0;
}
#endif

static HANDLE instance=nullptr;
extern "C" int letter_instance() noexcept {
    instance=CreateMutexW(nullptr,FALSE,L"Local\\Letter.Hybrid.Live.Inbox.v2");
    if(!instance)return -1;
    if(GetLastError()!=ERROR_ALREADY_EXISTS)return 1;
    HWND window=nullptr;
    EnumWindows(findInstance,reinterpret_cast<LPARAM>(&window));
    // Older releases have the same single-instance mutex but no window marker.
    if(!window)window=FindWindowW(nullptr,L"Letter Hybrid");
    if(window){
        DWORD owner=0;
        GetWindowThreadProcessId(window,&owner);
        if(owner)AllowSetForegroundWindow(owner);
        if(!IsWindowVisible(window)||IsIconic(window))ShowWindowAsync(window,SW_RESTORE);
        if(openLetter())PostMessageW(window,openLetter(),0,0);
        SetForegroundWindow(window);
    }
    return 0;
}

extern "C" bool letter_file(wchar_t *name,DWORD capacity,bool save) noexcept {
    OPENFILENAMEW dialog{};
    dialog.lStructSize=sizeof(dialog);
    dialog.hwndOwner=GetActiveWindow();
    dialog.lpstrFile=name;
    dialog.nMaxFile=capacity;
    dialog.lpstrFilter=L"All files\0*.*\0\0";
    dialog.lpstrTitle=save?L"Save attachment as a new file":L"Attach files";
    dialog.Flags=OFN_EXPLORER|OFN_NOCHANGEDIR|OFN_PATHMUSTEXIST|OFN_HIDEREADONLY|OFN_DONTADDTORECENT;
    if(save){
        dialog.Flags|=OFN_NOREADONLYRETURN|OFN_NOTESTFILECREATE;
        return GetSaveFileNameW(&dialog)!=FALSE;
    }
    dialog.Flags|=OFN_FILEMUSTEXIST|OFN_ALLOWMULTISELECT;
    return GetOpenFileNameW(&dialog)!=FALSE;
}

extern "C" bool letter_open(const wchar_t *url) noexcept {
    // Only called after the user confirms a parsed, credential-free web URL.
    return reinterpret_cast<INT_PTR>(ShellExecuteW(GetActiveWindow(),L"open",url,nullptr,nullptr,SW_SHOWNORMAL))>32;
}
extern "C" int letter_work_area(int* width, int* height) noexcept {
    RECT area{};
    if(!SystemParametersInfoW(SPI_GETWORKAREA,0,&area,0))return 0;
    const auto dpi=GetDpiForSystem();
    if(!dpi)return 0;
    *width=MulDiv(area.right-area.left,96,dpi);
    *height=MulDiv(area.bottom-area.top,96,dpi);
    return 1;
}
