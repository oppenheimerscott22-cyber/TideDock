// Desktop Shell folder view, in the caller's apartment. No process memory or registry edits.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <shlobj.h>
#include <shlguid.h>
#include <exdisp.h>
#include <wrl/client.h>
#include <vector>
#include <memory>

using Microsoft::WRL::ComPtr;
namespace {
struct Row { PCWSTR identity; LONG x, y; };
using Plan = int (WINAPI *)(Row*, int, int, int, int);
struct Free { void operator()(void* p) const { CoTaskMemFree(p); } };
struct Apartment {
    HRESULT hr=CoInitializeEx(nullptr,COINIT_APARTMENTTHREADED);
    ~Apartment(){if(SUCCEEDED(hr))CoUninitialize();}
};
#define OK(call) do { HRESULT e=(call); if(e!=S_OK) return FAILED(e)?e:E_UNEXPECTED; } while(false)
HRESULT Execute(Plan plan, bool restore) {
    Apartment apartment;
    if(FAILED(apartment.hr))return apartment.hr;
    ComPtr<IShellWindows> windows;
    OK(CoCreateInstance(CLSID_ShellWindows,nullptr,CLSCTX_LOCAL_SERVER,IID_PPV_ARGS(&windows)));
    VARIANT empty{},desktop{};
    desktop.vt=VT_I4;desktop.lVal=CSIDL_DESKTOP;
    long hwnd=0;
    ComPtr<IDispatch> dispatch;
    OK(windows->FindWindowSW(&desktop,&empty,SWC_DESKTOP,&hwnd,SWFO_NEEDDISPATCH,&dispatch));
    if(!dispatch)return E_NOINTERFACE;
    ComPtr<IServiceProvider> service;
    ComPtr<IShellBrowser> browser;
    ComPtr<IShellView> view;
    ComPtr<IFolderView> folder;
    OK(dispatch.As(&service));
    OK(service->QueryService(SID_STopLevelBrowser,IID_PPV_ARGS(&browser)));
    OK(browser->QueryActiveShellView(&view));
    OK(view.As(&folder));
    int n=0;
    OK(folder->ItemCount(SVGIO_ALLVIEW,&n));
    if(n<1 || n>8192)return E_PENDING;
    POINT step{};
    if(FAILED(folder->GetSpacing(&step)))step={0,0};
    const auto automatic=folder->GetAutoArrange();
    // Treat unknown layout modes as read-only.
    std::vector<std::unique_ptr<ITEMIDLIST,Free>> ids;
    std::vector<std::unique_ptr<wchar_t,Free>> names;
    std::vector<Row> rows;
    ids.reserve(n);names.reserve(n);rows.reserve(n);
    for(int i=0;i<n;++i){
        PITEMID_CHILD item=nullptr;
        OK(folder->Item(i,&item));
        ids.emplace_back(item);
        if(!item)return E_PENDING;
        POINT pt{};
        OK(folder->GetItemPosition(item,&pt));
        PWSTR identity=nullptr;
        // The desktop is the shell namespace root, not just the user's Desktop folder.
        OK(SHGetNameFromIDList(item,SIGDN_DESKTOPABSOLUTEPARSING,&identity));
        names.emplace_back(identity);
        if(!identity || !*identity)return E_PENDING;
        rows.push_back({identity,pt.x,pt.y});
    }
    auto original=rows;
    int count=0;
    OK(folder->ItemCount(SVGIO_ALLVIEW,&count));
    if(count!=n)return E_PENDING;
    const auto action=plan(rows.data(),n,automatic==S_FALSE?0:1,step.x,step.y);
    if(action<0)return E_ABORT;
    if(!action || !restore || automatic!=S_FALSE)return S_OK;
    std::vector<PCUITEMID_CHILD> targets;
    std::vector<POINT> positions;
    for(int i=0;i<n;++i){
        if(rows[i].x==original[i].x && rows[i].y==original[i].y)continue;
        targets.push_back(ids[i].get());
        positions.push_back({rows[i].x,rows[i].y});
    }
    if(targets.empty())return S_OK;
    if(folder->GetAutoArrange()!=S_FALSE || (GetAsyncKeyState(VK_LBUTTON)&0x8000) ||
       (GetAsyncKeyState(VK_RBUTTON)&0x8000))return E_PENDING;
    // A single Shell request. Do not select, launch, rename, hide or recreate items.
    OK(folder->SelectAndPositionItems(static_cast<UINT>(targets.size()),targets.data(),positions.data(),SVSI_POSITIONITEM));
    return S_OK;
}
}
extern "C" __declspec(dllexport) HRESULT WINAPI TideDesktopIcons(Plan plan,int restore) noexcept {
    if(!plan)return E_INVALIDARG;
    try{return Execute(plan,restore!=0);}
    catch(...){return E_FAIL;}
}
