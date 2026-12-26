// Taskbar lease. Lives only for the duration of the parent's local pipe.
// Vanilla Explorer remains running. No plugin, injection or persistent auto-hide state.
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <tlhelp32.h>
#include <string>
#include <vector>
#include <cwchar>
struct Bar{HWND h;DWORD owner;};
static std::vector<Bar> saved;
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
static void reveal(){
    // Release only a transient tray cutout marked by this dock.
    auto tray=FindWindowW(L"TopLevelWindowForOverflowXamlIsland",nullptr);
    DWORD pid=0;
    if(tray && GetWindowThreadProcessId(tray,&pid) && pid==shellPid() &&
        GetPropW(tray,L"TideDock.TrayTiles") && SetWindowRgn(tray,nullptr,TRUE))
        RemovePropW(tray,L"TideDock.TrayTiles");
    if(saved.empty())return;
    for(auto b:saved)if(isBar(b.h,b.owner))ShowWindowAsync(b.h,SW_SHOWNOACTIVATE);
    Sleep(70);
    for(auto b:saved)if(isBar(b.h,b.owner)&&!IsWindowVisible(b.h))ShowWindowAsync(b.h,SW_SHOWNOACTIVATE);
    saved.clear();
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
    DWORD pid=wcstoul(args,nullptr,10);
    HANDLE proc=OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION|SYNCHRONIZE,FALSE,pid);
    HANDLE pipe=GetStdHandle(STD_INPUT_HANDLE),out=GetStdHandle(STD_OUTPUT_HANDLE);
    if(!proc||!correctParent(pid,proc)||GetFileType(pipe)!=FILE_TYPE_PIPE||GetFileType(out)!=FILE_TYPE_PIPE)return 1;
    DWORD n=0;
    if(!WriteFile(out,"READY\n",6,&n,nullptr)||n!=6)return 2;
    auto last=awakeMs();
    bool run=true;
    while(run && awakeMs()-last<6000 && WaitForSingleObject(proc,50)==WAIT_TIMEOUT){
        DWORD count=0;
        if(!PeekNamedPipe(pipe,nullptr,0,nullptr,&count,nullptr))break;
        if(!count)continue;
        char data[64];if(!ReadFile(pipe,data,min(count,64UL),&n,nullptr)||!n)break;
        for(DWORD i=0;i<n;i++){
            if(data[i]=='Q'){run=false;break;}
            if(data[i]=='S'){last=awakeMs();reveal();}
            if(data[i]=='H'){last=awakeMs();if(auto pid=shellPid())EnumWindows(check,pid);}
        }
    }
    reveal();CloseHandle(proc);return 0;
}
