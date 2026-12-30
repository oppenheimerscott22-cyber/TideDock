// GPU backdrop for the dock's own surface. No shell extension, XAML or third party themes.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <unknwn.h>
#include <dwmapi.h>
#include <initguid.h>
#include <d2d1effects.h>
#include <d2d1.h>
#include <d2d1_1.h>
#include <d3d11.h>
#include <winrt/Windows.Graphics.DirectX.h>
#include <winrt/Windows.Foundation.Collections.h>
#include <cmath>
#pragma comment(lib,"d3d11.lib")
#include <windows.graphics.interop.h>
#include <winrt/Windows.Graphics.h>
#include <windows.graphics.effects.interop.h>
#include <windows.ui.composition.interop.h>
#include <DispatcherQueue.h>
#include <winrt/base.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.System.h>
#include <winrt/Windows.Graphics.Effects.h>
#include <winrt/Windows.UI.h>
#include <winrt/Windows.UI.Composition.h>
#include <winrt/Windows.UI.Composition.Desktop.h>
#include <memory>
#include <algorithm>
using namespace winrt;
using namespace winrt::Windows::UI::Composition;
using namespace winrt::Windows::Graphics::Effects;
namespace abiFx=ABI::Windows::Graphics::Effects;
namespace wf=winrt::Windows::Foundation;
namespace ws=winrt::Windows::System;
using FxInterface=abiFx::IGraphicsEffectD2D1Interop;

// D2D Gaussian blur (hard border) and saturation as Windows Composition effects.
struct Filter : implements<Filter, IGraphicsEffect, IGraphicsEffectSource, FxInterface> {
    bool gaussian;
    float value;
    IGraphicsEffectSource input;
    hstring name;
    Filter(bool blur,float v,IGraphicsEffectSource const& src):gaussian(blur),value(v),input(src) {}
    hstring Name() const {return name;}
    void Name(hstring const& n){name=n;}
    HRESULT __stdcall GetEffectId(GUID* out) noexcept override {
        *out=gaussian?CLSID_D2D1GaussianBlur:CLSID_D2D1Saturation;return S_OK;
    }
    HRESULT __stdcall GetNamedPropertyMapping(LPCWSTR,UINT*,abiFx::GRAPHICS_EFFECT_PROPERTY_MAPPING*) noexcept override {return E_NOTIMPL;}
    HRESULT __stdcall GetPropertyCount(UINT* n) noexcept override {*n=gaussian?3:1;return S_OK;}
    HRESULT __stdcall GetProperty(UINT i,ABI::Windows::Foundation::IPropertyValue** result) noexcept override {
        *result=nullptr;
        try {
            if(i>2 || (!gaussian && i))return E_BOUNDS;
            auto v=i==0?wf::PropertyValue::CreateSingle(value):wf::PropertyValue::CreateUInt32(
                i==1?static_cast<UINT>(D2D1_GAUSSIANBLUR_OPTIMIZATION_BALANCED):static_cast<UINT>(D2D1_BORDER_MODE_HARD));
            *result=reinterpret_cast<ABI::Windows::Foundation::IPropertyValue*>(detach_abi(v.as<wf::IPropertyValue>()));
            return S_OK;
        }catch(...){return to_hresult();}
    }
    HRESULT __stdcall GetSourceCount(UINT* n) noexcept override {*n=1;return S_OK;}
    HRESULT __stdcall GetSource(UINT i,abiFx::IGraphicsEffectSource** v) noexcept override {
        if(i)return E_BOUNDS;
        copy_to_abi(input,*reinterpret_cast<void**>(v));return S_OK;
    }
};
struct Glass {
    ws::DispatcherQueueController queue{nullptr};
    Compositor compositor{nullptr};
    Desktop::DesktopWindowTarget target{nullptr};
    ContainerVisual base{nullptr};
    SpriteVisual main{nullptr},edge{nullptr},wash{nullptr};
    CompositionRoundedRectangleGeometry whole{nullptr},inside{nullptr};
    com_ptr<ID2D1Factory> paths;
    CompositionGraphicsDevice atlasDevice{nullptr};
    ContainerVisual movingLabels{nullptr};
    ContainerVisual orbitFrame{nullptr};
    InsetClip orbitBounds{nullptr};
    ID2D1Factory* pathFactory(){
        if(!paths)check_hresult(D2D1CreateFactory(D2D1_FACTORY_TYPE_MULTI_THREADED,paths.put()));
        return paths.get();
    }
    SpriteVisual pane(float blur,float saturation,CompositionRoundedRectangleGeometry& shape){
        auto c=compositor;
        auto input=c.CreateHostBackdropBrush();
        auto fx=make_self<Filter>(true,blur,CompositionEffectSourceParameter(L"Scene"));
        auto sat=make_self<Filter>(false,saturation,fx.as<IGraphicsEffectSource>());
        auto b=c.CreateEffectFactory(sat.as<IGraphicsEffect>()).CreateBrush();
        b.SetSourceParameter(L"Scene",input);
        auto pane=c.CreateSpriteVisual();
        pane.Brush(b);
        shape=c.CreateRoundedRectangleGeometry();
        pane.Clip(c.CreateGeometricClip(shape));
        base.Children().InsertAtTop(pane);
        return pane;
    }
    void resize(int width,int height,float scale,float corner=0) {
        float w=float(width),h=float(height);
        base.Size({w,h});
        auto place=[w,h,corner](auto& pane,auto& geom,float margin){
            float r=std::max(0.f,std::min(std::min(w,h)*.5f,corner>0?corner:h*.5f)-margin);
            pane.Size({w,h});geom.Offset({margin,margin});
            geom.Size({w-margin*2,h-margin*2});geom.CornerRadius({r,r});
        };
        place(edge,whole,0);
        if(main)place(main,inside,3.f*scale);
        if(wash)wash.Size({w,h});
    }
    void init(HWND hwnd,int w,int h,float scale,float blur=3.f,float border=25.f,float saturation=1.2f,bool single=false){
        if(!ws::DispatcherQueue::GetForCurrentThread()){
            DispatcherQueueOptions opts{sizeof(DispatcherQueueOptions),DQTYPE_THREAD_CURRENT,DQTAT_COM_STA};
            check_hresult(CreateDispatcherQueueController(opts,reinterpret_cast<ABI::Windows::System::IDispatcherQueueController**>(put_abi(queue))));
        }
        BOOL yes=TRUE;check_hresult(DwmSetWindowAttribute(hwnd,DWMWA_USE_HOSTBACKDROPBRUSH,&yes,sizeof(yes)));
        compositor=Compositor();
        auto desktop=compositor.as<ABI::Windows::UI::Composition::Desktop::ICompositorDesktopInterop>();
        check_hresult(desktop->CreateDesktopWindowTarget(hwnd,TRUE,reinterpret_cast<ABI::Windows::UI::Composition::Desktop::IDesktopWindowTarget**>(put_abi(target))));
        base=compositor.CreateContainerVisual();
        edge=pane(single?blur:border*scale,1.f,whole);
        if(!single)main=pane(blur*scale,saturation,inside);
        resize(w,h,scale);
        target.Root(base);
    }
    void tint(unsigned argb){
        if(!wash){
            wash=compositor.CreateSpriteVisual();
            wash.Size(base.Size());
            wash.Clip(compositor.CreateGeometricClip(whole));
            base.Children().InsertAtTop(wash);
        }
        wash.Brush(compositor.CreateColorBrush(winrt::Windows::UI::Color{
            BYTE(argb>>24),BYTE(argb>>16),BYTE(argb>>8),BYTE(argb)}));
    }
    ~Glass(){
        try{if(target){target.Root(nullptr);target.Close();}}catch(...){}
    }
};
extern "C" __declspec(dllexport) HRESULT GlassCreate(HWND hwnd,int w,int h,float scale,Glass** result) noexcept {
    *result=nullptr;
    try{
        auto p=std::make_unique<Glass>();
        p->init(hwnd,w,h,scale);
        *result=p.release();return S_OK;
    }catch(...){return to_hresult();}
}
extern "C" __declspec(dllexport) HRESULT GlassCard(HWND hwnd,int w,int h,float scale,float blur,float edge,Glass** result) noexcept {
    *result=nullptr;
    try{
        auto p=std::make_unique<Glass>();
        p->init(hwnd,w,h,scale,blur,edge,1.f);
        *result=p.release();return S_OK;
    }catch(...){return to_hresult();}
}
extern "C" __declspec(dllexport) HRESULT GlassShell(HWND hwnd,int w,int h,float scale,float blur,Glass** result) noexcept {
    if(!result || !(blur>0.f && blur<=60.f))return E_INVALIDARG;
    *result=nullptr;
    try{
        auto p=std::make_unique<Glass>();
        p->init(hwnd,w,h,scale,blur,blur,1.f,true);
        *result=p.release();return S_OK;
    }catch(...){return to_hresult();}
}
extern "C" __declspec(dllexport) HRESULT GlassTint(Glass* p,unsigned argb) noexcept {
    if(!p)return E_INVALIDARG;
    try{p->tint(argb);return S_OK;}catch(...){return to_hresult();}
}
extern "C" __declspec(dllexport) HRESULT GlassResize(Glass* p,int w,int h,float scale) noexcept {
    try{p->resize(w,h,scale);return S_OK;}catch(...){return to_hresult();}
}
// Animate only the two clips. Keep the backdrop sampling, HWNDs, blur radii,
// and compositor surfaces at their final size throughout the entrance.
extern "C" __declspec(dllexport) HRESULT GlassReveal(Glass* p,float x,float y,float w,float h,float scale) noexcept {
    if(!p || !p->whole || !p->inside || !(scale>0 && x>=0 && y>=0 && w>=h && h>6*scale))return E_INVALIDARG;
    try{
        auto frame=[=](CompositionRoundedRectangleGeometry const& shape,float inset){
            float radius=h*.5f-inset;
            shape.Offset({x+inset,y+inset});
            shape.Size({w-2*inset,h-2*inset});
            shape.CornerRadius({radius,radius});
        };
        frame(p->whole,0);
        frame(p->inside,3.f*scale);
        return S_OK;
    }catch(...){return to_hresult();}
}
extern "C" __declspec(dllexport) void GlassClose(Glass* p) noexcept {delete p;}
extern "C" __declspec(dllexport) HRESULT GlassFrame(Glass* p,int w,int h,float scale,float radius) noexcept {
    if(!p || w<8 || h<8 || scale<=0)return E_INVALIDARG;
    try{p->resize(w,h,scale,radius);return S_OK;}catch(...){return to_hresult();}
}

// Arbitrary popup outline with the dock's live backdrop. A second, inset
// path can follow the inner edge of a curved sector instead of its bounds.
struct FanSource : implements<FanSource,winrt::Windows::Graphics::IGeometrySource2D,
                                    ABI::Windows::Graphics::IGeometrySource2DInterop> {
    com_ptr<ID2D1PathGeometry> path;
    FanSource(ID2D1Factory* factory,const D2D1_POINT_2F* points,UINT count){
        check_hresult(factory->CreatePathGeometry(path.put()));
        com_ptr<ID2D1GeometrySink> sink;
        check_hresult(path->Open(sink.put()));
        sink->BeginFigure(points[0],D2D1_FIGURE_BEGIN_FILLED);
        sink->AddLines(points+1,count-1);
        sink->EndFigure(D2D1_FIGURE_END_CLOSED);
        check_hresult(sink->Close());
    }
    HRESULT __stdcall GetGeometry(ID2D1Geometry** value) noexcept override {
        if(!value)return E_POINTER;
        path->AddRef();*value=path.get();return S_OK;
    }
    HRESULT __stdcall TryGetGeometryUsingFactory(ID2D1Factory* factory,ID2D1Geometry** value) noexcept override {
        if(!value)return E_POINTER;
        *value=nullptr;
        com_ptr<ID2D1Factory> original;path->GetFactory(original.put());
        return factory==original.get()?GetGeometry(value):S_OK;
    }
};
extern "C" __declspec(dllexport) HRESULT GlassFanRim(Glass* p,D2D1_POINT_2F const* points,UINT count) noexcept {
    if(!p||!points||count<3||count>2048)return E_INVALIDARG;
    if(!p->main)return S_FALSE;
    try{
        auto c=p->compositor;
        auto shape=c.CreatePathGeometry(CompositionPath(make<FanSource>(p->pathFactory(),points,count)));
        p->main.Clip(c.CreateGeometricClip(shape));
        return S_OK;
    }catch(...){return to_hresult();}
}
extern "C" __declspec(dllexport) HRESULT GlassFan(Glass* p,D2D1_POINT_2F const* points,UINT count,bool animate) noexcept {
    if(!p||!points||count<3||count>2048)return E_INVALIDARG;
    try{
        auto c=p->compositor;
        auto source=make<FanSource>(p->pathFactory(),points,count);
        auto shape=c.CreatePathGeometry(CompositionPath(source));
        p->base.Clip(c.CreateGeometricClip(shape));
        p->base.StopAnimation(L"Opacity");
        p->base.Opacity(1.0f);
        if(animate){
            auto fade=c.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(0.0f,0.05f);fade.InsertKeyFrame(1.0f,1.0f);
            fade.Duration(std::chrono::milliseconds(165));
            p->base.StartAnimation(L"Opacity",fade);
        }
        return S_OK;
    }catch(...){return to_hresult();}
}
#include "OrbitMotion.h"
