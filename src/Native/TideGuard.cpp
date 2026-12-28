// Taskbar lease. Lives only for the duration of the parent's local pipe.
// Vanilla Explorer remains running. No plugin, injection or persistent auto-hide state.
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <shellapi.h>
#pragma comment(lib,"shell32.lib")
#include <dwmapi.h>
#pragma comment(lib,"dwmapi.lib")
#include <tlhelp32.h>
#include <string>
#include <vector>
#include <cwchar>
struct Bar{
    HWND h;
    DWORD owner;
    HMONITOR extendedOn{};
    RECT bounds{};
    LONG previousBottom{};
};
static std::vector<Bar> saved;
// Explorer clips desktop items separately from the monitor work area.
// Borrow auto-hide once per lease; don't fight manual changes on heartbeats.
static bool checkedHide=false,borrowedHide=false;
static void autoHide(bool restore){
    if(restore ? !checkedHide : checkedHide)return;
    APPBARDATA bar{sizeof(bar)};
    bar.hWnd=FindWindowW(L"Shell_TrayWnd",nullptr);
    if(!bar.hWnd && !restore)return;
    checkedHide=!restore;
    auto state=SHAppBarMessage(ABM_GETSTATE,&bar);
    if(restore){
        if(borrowedHide && (state&ABS_AUTOHIDE)){
            bar.lParam=state&~ABS_AUTOHIDE;
            SHAppBarMessage(ABM_SETSTATE,&bar);
        }
        borrowedHide=false;
    }else if(!(state&ABS_AUTOHIDE)){
        bar.lParam=state|ABS_AUTOHIDE;
        borrowedHide=SHAppBarMessage(ABM_SETSTATE,&bar)!=0;
    }
}
// Unlike GetTickCount64, only count time the computer was awake.
static ULONGLONG awakeMs(){
    ULONGLONG ticks=0;
    return QueryUnbiasedInterruptTime(&ticks) ? ticks/10000 : GetTickCount64();
}
static DWORD shellPid(){
    DWORD pid=0;GetWindowThreadProcessId(GetShellWindow(),&pid);return pid;
}
static bool isBar(HWND h,DWORD owner){
    DWORD pid=0;GetWindowThreadProcessId(h,&pid);
    if(pid!=owner || !pid)return false;
    wchar_t s[64]={};GetClassNameW(h,s,64);
    return !wcscmp(s,L"Shell_TrayWnd") || !wcscmp(s,L"Shell_SecondaryTrayWnd");
}
static BOOL CALLBACK check(HWND h, LPARAM param){
    DWORD pid=(DWORD)param;
    if(!IsWindowVisible(h)||!isBar(h,pid))return TRUE;
    bool known=false;
    for(auto b:saved)if(b.h==h && b.owner==pid)known=true;
    if(!known)saved.push_back({h,pid});
    ShowWindowAsync(h,SW_HIDE);
    return TRUE;
}
// Windows work areas are rectangles: even a short AppBar reserves a whole
// row. Lend back only the exact bottom strip of a tray hidden by this guard.
// Preserve the other edges, other AppBars and the user's auto-hide setting.
static void workArea(bool restore){
    for(auto& bar:saved){
        if(!isBar(bar.h,bar.owner) || (!restore && IsWindowVisible(bar.h)))continue;
        HMONITOR screen=MonitorFromWindow(bar.h,MONITOR_DEFAULTTONULL);
        MONITORINFO info{sizeof(info)};
        RECT tray{};
        if(!screen || !GetMonitorInfoW(screen,&info) || !GetWindowRect(bar.h,&tray))continue;
        const RECT& bounds=info.rcMonitor;
        RECT work=info.rcWork;
        if(tray.bottom!=bounds.bottom || tray.top<=bounds.top || tray.top>=bounds.bottom ||
           tray.left>work.left || tray.right<work.right || tray.top<=work.top)continue;
        if(restore){
            // Never replay old coordinates onto a rearranged monitor or undo
            // another program's more recent reservation.
            if(bar.extendedOn!=screen || !EqualRect(&bounds,&bar.bounds) ||
               work.bottom!=bounds.bottom || tray.top!=bar.previousBottom)continue;
            work.bottom=bar.previousBottom;
        }else{
            if(work.bottom!=tray.top)continue;
            if(bar.extendedOn==screen && EqualRect(&bounds,&bar.bounds) && bar.previousBottom==tray.top)continue;
            work.bottom=bounds.bottom;
        }
        // Session only. A broadcast would cause Explorer to re-reserve the
        // entire hidden strip and start a work-area notification loop.
        if(!SystemParametersInfoW(SPI_SETWORKAREA,0,&work,0))continue;
        bar.extendedOn=restore?nullptr:screen;
        bar.bounds=bounds;
        bar.previousBottom=info.rcWork.bottom;
    }
}
// Explorer can restore its tray while a browser updates its taskbar state.
// Receive only SHOW notifications from this desktop's Explorer. The callback
// runs on this guard's message thread; it is disabled before any hand-back.
static HWINEVENTHOOK trayWatch=nullptr;
static DWORD watchedShell=0;
static void CALLBACK onShow(HWINEVENTHOOK hook,DWORD event,HWND h,LONG object,LONG child,DWORD,DWORD){
    if(!trayWatch || hook!=trayWatch || event!=EVENT_OBJECT_SHOW || !h ||
       object!=OBJID_WINDOW || child!=CHILDID_SELF || !watchedShell)return;
    if(!isBar(h,watchedShell) || watchedShell!=shellPid())return;
    check(h,(LPARAM)watchedShell);
}
static void watchShell(DWORD owner){
    if(owner==watchedShell && (trayWatch||!owner))return;
    auto old=trayWatch;
    trayWatch=nullptr;
    watchedShell=0;
    if(old)UnhookWinEvent(old);
    if(owner){
        watchedShell=owner;
        trayWatch=SetWinEventHook(EVENT_OBJECT_SHOW,EVENT_OBJECT_SHOW,nullptr,onShow,
                                 owner,0,WINEVENT_OUTOFCONTEXT|WINEVENT_SKIPOWNPROCESS);
    }
}
// A normal shutdown returns the two native frames in ShellLiquid.Dispose.
// If the parent dies, remove only its own still-matching temporary mix.
static BOOL CALLBACK restoreMix(HWND h,LPARAM owner){
    constexpr auto background=L"TideDock.ShellBackdrop";
    const auto lease=reinterpret_cast<ULONG_PTR>(GetPropW(h,background));
    if(lease && (lease>>8)==static_cast<ULONG_PTR>(owner)){
        const int prior=int(lease&255)-1;
        int current=0;
        if(prior>=0 && prior<=4 && SUCCEEDED(DwmGetWindowAttribute(h,38,&current,sizeof(current))) && current==1)
            DwmSetWindowAttribute(h,38,&prior,sizeof(prior));
        RemovePropW(h,background);
    }
    constexpr auto tag=L"TideDock.ShellLiquid";
    const auto stamp=reinterpret_cast<ULONG_PTR>(GetPropW(h,tag));
    if(!stamp || (stamp>>8)!=static_cast<ULONG_PTR>(owner))return TRUE;
    wchar_t cls[96]={};
    GetClassNameW(h,cls,96);
    if(wcscmp(cls,L"CabinetWClass") && wcscmp(cls,L"ControlCenterWindow") && wcscmp(cls,L"ApplicationFrameWindow") &&
       wcscmp(cls,L"Windows.UI.Core.CoreWindow") && wcscmp(cls,L"WinUIDesktopWin32WindowClass"))return TRUE;
    BYTE alpha=0;DWORD mode=0;COLORREF key=0;
    auto style=GetWindowLongPtrW(h,GWL_EXSTYLE);
    if((style&WS_EX_LAYERED) && GetLayeredWindowAttributes(h,&key,&alpha,&mode) &&
       mode==LWA_ALPHA && alpha==static_cast<BYTE>(stamp)){
        SetLayeredWindowAttributes(h,0,255,LWA_ALPHA);
        SetWindowLongPtrW(h,GWL_EXSTYLE,style&~WS_EX_LAYERED);
    }
    RemovePropW(h,tag);
    return TRUE;
}
static void reveal(){
    watchShell(0);
    // Release only a transient tray cutout marked by this dock.
    auto tray=FindWindowW(L"TopLevelWindowForOverflowXamlIsland",nullptr);
    DWORD pid=0;
    if(tray && GetWindowThreadProcessId(tray,&pid) && pid==shellPid() &&
        GetPropW(tray,L"TideDock.TrayTiles") && SetWindowRgn(tray,nullptr,TRUE))
        RemovePropW(tray,L"TideDock.TrayTiles");
    if(saved.empty()){autoHide(true);return;}
    workArea(true);
    for(auto b:saved)if(isBar(b.h,b.owner))ShowWindowAsync(b.h,SW_SHOWNOACTIVATE);
    Sleep(70);
    for(auto b:saved)if(isBar(b.h,b.owner)&&!IsWindowVisible(b.h))ShowWindowAsync(b.h,SW_SHOWNOACTIVATE);
    saved.clear();
    autoHide(true);
}
static bool correctParent(DWORD pid,HANDLE process){
    auto snap=CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS,0);
    if(snap==INVALID_HANDLE_VALUE)return false;
    PROCESSENTRY32W e{sizeof(e)};bool ok=false;
    for(BOOL more=Process32FirstW(snap,&e);more;more=Process32NextW(snap,&e))
        if(e.th32ProcessID==GetCurrentProcessId()){ok=e.th32ParentProcessID==pid;break;}
    CloseHandle(snap);
    wchar_t a[4096],b[4096];DWORD len=4096;
    if(!ok || !GetModuleFileNameW(nullptr,a,4096) || !QueryFullProcessImageNameW(process,0,b,&len))return false;
    std::wstring me(a);
    return !_wcsicmp((me.substr(0,me.rfind(L'\\')+1)+L"TideDock.exe").c_str(),b);
}
int WINAPI wWinMain(HINSTANCE,HINSTANCE,PWSTR args,int){
    SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    DWORD pid=wcstoul(args,nullptr,10);
    HANDLE proc=OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION|SYNCHRONIZE,FALSE,pid);
    HANDLE pipe=GetStdHandle(STD_INPUT_HANDLE),out=GetStdHandle(STD_OUTPUT_HANDLE);
    if(!proc||!correctParent(pid,proc)||GetFileType(pipe)!=FILE_TYPE_PIPE||GetFileType(out)!=FILE_TYPE_PIPE)return 1;
    DWORD n=0;
    if(!WriteFile(out,"READY\n",6,&n,nullptr)||n!=6)return 2;
    auto last=awakeMs();
    bool run=true;
    MSG msg{};
    PeekMessageW(&msg,nullptr,0,0,PM_NOREMOVE);
    while(run && awakeMs()-last<6000){
        DWORD wake=MsgWaitForMultipleObjectsEx(1,&proc,50,QS_ALLINPUT,MWMO_INPUTAVAILABLE);
        if(wake==WAIT_OBJECT_0 || wake==WAIT_FAILED)break;
        if(wake==WAIT_OBJECT_0+1){
            for(unsigned j=0;j<64 && PeekMessageW(&msg,nullptr,0,0,PM_REMOVE);++j){
                if(msg.message==WM_QUIT){run=false;break;}
                DispatchMessageW(&msg);
            }
            if(!run)break;
        }
        DWORD count=0;
        if(!PeekNamedPipe(pipe,nullptr,0,nullptr,&count,nullptr))break;
        if(!count)continue;
        char data[64];if(!ReadFile(pipe,data,min(count,64UL),&n,nullptr)||!n)break;
        for(DWORD i=0;i<n;i++){
            if(data[i]=='Q'){run=false;break;}
            if(data[i]=='S'){last=awakeMs();reveal();}
            if(data[i]=='H'){
                last=awakeMs();
                const DWORD owner=shellPid();
                watchShell(owner);
                // Heartbeat doubles as recovery for Explorer restarts or missed events.
                if(owner){
                    autoHide(false);
                    EnumWindows(check,owner);
                    workArea(false);
                }
            }
        }
    }
    EnumWindows(restoreMix,pid);
    reveal();CloseHandle(proc);return 0;
}
