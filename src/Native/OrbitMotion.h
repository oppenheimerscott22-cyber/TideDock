// The labels are the same WPF glyphs as at rest. Upload each once per turn;
// the Windows compositor interpolates the arc at the output's presentation
// cadence even if the managed dispatcher is occupied with shell icons.
namespace orbit {
namespace abiC=ABI::Windows::UI::Composition;
namespace dx=winrt::Windows::Graphics::DirectX;
using namespace winrt::Windows::Foundation::Numerics;
void ensureDevice(Glass* p){
    if(p->atlasDevice)return;
    com_ptr<ID3D11Device> gpu;
    check_hresult(D3D11CreateDevice(nullptr,D3D_DRIVER_TYPE_HARDWARE,nullptr,
        D3D11_CREATE_DEVICE_BGRA_SUPPORT,nullptr,0,D3D11_SDK_VERSION,gpu.put(),nullptr,nullptr));
    auto dxgi=gpu.as<IDXGIDevice>();
    com_ptr<ID2D1Device> device;
    check_hresult(D2D1CreateDevice(dxgi.get(),nullptr,device.put()));
    auto compositor=p->compositor.as<abiC::ICompositorInterop>();
    check_hresult(compositor->CreateGraphicsDevice(device.get(),
        reinterpret_cast<abiC::ICompositionGraphicsDevice**>(put_abi(p->atlasDevice))));
}
CompositionDrawingSurface upload(Glass* p,BYTE const* pixels,unsigned w,unsigned h){
    auto surface=p->atlasDevice.CreateDrawingSurface({float(w),float(h)},
        dx::DirectXPixelFormat::B8G8R8A8UIntNormalized,dx::DirectXAlphaMode::Premultiplied);
    auto update=surface.as<abiC::ICompositionDrawingSurfaceInterop>();
    com_ptr<ID2D1DeviceContext> context;
    POINT pt{};
    check_hresult(update->BeginDraw(nullptr,__uuidof(ID2D1DeviceContext),context.put_void(),&pt));
    try{
        context->SetDpi(96.f,96.f);
        com_ptr<ID2D1Bitmap1> bitmap;
        D2D1_BITMAP_PROPERTIES1 props{};
        props.dpiX=props.dpiY=96.f;
        props.pixelFormat={DXGI_FORMAT_B8G8R8A8_UNORM,D2D1_ALPHA_MODE_PREMULTIPLIED};
        check_hresult(context->CreateBitmap({w,h},pixels,w*4,&props,bitmap.put()));
        context->Clear(D2D1::ColorF(0,0.f));
        D2D1_RECT_F bounds{float(pt.x),float(pt.y),float(pt.x+w),float(pt.y+h)};
        context->DrawBitmap(bitmap.get(),bounds,1.f,D2D1_INTERPOLATION_MODE_NEAREST_NEIGHBOR,nullptr,nullptr);
    }catch(...){update->EndDraw();throw;}
    check_hresult(update->EndDraw());
    return surface;
}
auto color(unsigned a){
    return winrt::Windows::UI::Color{BYTE(a>>24),BYTE(a>>16),BYTE(a>>8),BYTE(a)};
}
void stop(Glass* p){
    if(p->movingLabels){p->base.Children().Remove(p->movingLabels);p->movingLabels=nullptr;}
}
}
// Keep both windows the same size during a pull. This extra clip is outside
// the geometric glass mask, so crossing a display edge never rebuilds it.
extern "C" __declspec(dllexport) HRESULT GlassOrbitBounds(Glass* p,int l,int t,int r,int b) noexcept {
    if(!p||l<0||t<0||r<0||b<0)return E_INVALIDARG;
    try{
        if(!p->orbitFrame){
            if(!(l|t|r|b))return S_OK;
            auto frame=p->compositor.CreateContainerVisual();
            auto clip=p->compositor.CreateInsetClip();
            frame.Clip(clip);
            p->target.Root(frame);
            try{frame.Children().InsertAtTop(p->base);}
            catch(...){p->target.Root(p->base);throw;}
            p->orbitFrame=frame;p->orbitBounds=clip;
        }
        p->orbitFrame.Size(p->base.Size());
        p->orbitBounds.LeftInset(float(l));p->orbitBounds.TopInset(float(t));
        p->orbitBounds.RightInset(float(r));p->orbitBounds.BottomInset(float(b));
        return S_OK;
    }catch(...){return to_hresult();}
}
extern "C" __declspec(dllexport) HRESULT GlassOrbitStop(Glass* p,bool release) noexcept {
    if(!p)return E_INVALIDARG;
    try{
        orbit::stop(p);
        if(release)p->atlasDevice=nullptr;
        return S_OK;
    }catch(...){return to_hresult();}
}
// Animate the masked backdrop from the same hinge as the foreground tiles.
// The mask and blur effect graph remain constant during the whole transition.
extern "C" __declspec(dllexport) HRESULT GlassOrbitFan(Glass* p,float x,float y,
        int duration,int power,float shrink,bool exit) noexcept {
    if(!p||duration<0||duration>600||!(shrink>=.8f&&shrink<=1.f)||power<1||power>6)return E_INVALIDARG;
    try{
        auto v=p->base;
        v.StopAnimation(L"Opacity");v.StopAnimation(L"Scale");
        v.CenterPoint({x,y,0.f});v.Opacity(1.f);v.Scale({1.f,1.f,1.f});
        if(!duration)return S_OK;
        auto c=p->compositor;
        auto linear=c.CreateLinearEasingFunction();
        auto fade=c.CreateScalarKeyFrameAnimation();
        auto zoom=c.CreateVector3KeyFrameAnimation();
        for(int i=0;i<=12;i++){
            float t=i/12.f;
            float a=static_cast<float>(std::pow(1.f-t,power));
            if(!exit)a=1.f-a;
            float s=shrink+(1.f-shrink)*a;
            fade.InsertKeyFrame(t,exit?a:.16f+.84f*a,linear);
            zoom.InsertKeyFrame(t,{s,s,1.f},linear);
        }
        fade.Duration(std::chrono::milliseconds(duration));zoom.Duration(std::chrono::milliseconds(duration));
        v.StartAnimation(L"Opacity",fade);v.StartAnimation(L"Scale",zoom);
        return S_OK;
    }catch(...){return to_hresult();}
}
extern "C" __declspec(dllexport) HRESULT GlassOrbitSlide(Glass* p,BYTE const* pixels,unsigned bytes,
    unsigned w,unsigned h,float const* angles,unsigned count,float radius,int duration,int power,
    unsigned top,unsigned bottom) noexcept {
    if(!p||!pixels||!angles||w==0||h==0||w>1024||h>768||count==0||count>10||
        bytes!=w*h*count*4||duration<75||duration>600||power<1||power>6||!(radius>0))return E_INVALIDARG;
    try{
        orbit::ensureDevice(p);
        auto c=p->compositor;
        auto scene=c.CreateContainerVisual();
        scene.Size(p->base.Size());
        auto wash=c.CreateSpriteVisual();
        wash.Size(scene.Size());
        auto paint=c.CreateLinearGradientBrush();
        paint.StartPoint({0,0});paint.EndPoint({0,1});
        paint.ColorStops().Append(c.CreateColorGradientStop(0,orbit::color(top)));
        paint.ColorStops().Append(c.CreateColorGradientStop(1,orbit::color(bottom)));
        wash.Brush(paint);
        scene.Children().InsertAtBottom(wash);
        auto linear=c.CreateLinearEasingFunction();
        for(unsigned i=0;i<count;i++){
            auto label=c.CreateSpriteVisual();
            auto src=orbit::upload(p,pixels+i*w*h*4,w,h);
            label.Brush(c.CreateSurfaceBrush(src));
            label.Size({float(w),float(h)});
            scene.Children().InsertAtTop(label);
            float to=angles[3*i],delta=angles[3*i+1];
            auto path=c.CreateVector3KeyFrameAnimation();
            path.Duration(std::chrono::milliseconds(duration));
            for(int k=0;k<=16;k++){
                float t=k/16.f;
                float angle=(to+delta*float(std::pow(1.f-t,power)))*.01745329252f;
                orbit::float3 pt{(scene.Size().x-w)*.5f+radius*std::cos(angle),
                    (scene.Size().y-h)*.5f+radius*std::sin(angle),0};
                if(k==16)label.Offset(pt);
                path.InsertKeyFrame(t,pt,linear);
            }
            label.StartAnimation(L"Offset",path);
            if(angles[3*i+2]>0){
                auto fade=c.CreateScalarKeyFrameAnimation();
                fade.InsertKeyFrame(0,0);fade.InsertKeyFrame(1,1);
                fade.Duration(std::chrono::milliseconds(duration*2/3));
                label.StartAnimation(L"Opacity",fade);
            }
        }
        orbit::stop(p);
        p->base.Children().InsertAtTop(scene);
        p->movingLabels=scene;
        return S_OK;
    }catch(...){p->atlasDevice=nullptr;return to_hresult();}
}
