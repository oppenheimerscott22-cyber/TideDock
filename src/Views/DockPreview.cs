using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using TideDock.Native;
using TideDock.Services;
using static TideDock.Native.Win32;

namespace TideDock.Views;

// Non-activating, separately owned preview strip. No Explorer modification,
// screenshot capture, bitmap cache or polling when the strip is closed.
internal sealed class DockPreview : IDisposable
{
    [StructLayout(LayoutKind.Sequential, Pack=1)] // dwmapi.h uses pshpack1.h
    struct Thumbnail {
        public uint Flags;
        public RECT Destination,Source;
        public byte Opacity;
        public int Visible, ClientOnly;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct MonitorInfo { public int Size; public RECT Screen,Work; public uint Flags; }
    [StructLayout(LayoutKind.Sequential)]
    struct Margins { public int Left,Right,Top,Bottom; }

    [DllImport("dwmapi.dll")] static extern int DwmRegisterThumbnail(nint dst,nint src,out nint id);
    [DllImport("dwmapi.dll")] static extern int DwmQueryThumbnailSourceSize(nint id,out POINT size);
    [DllImport("dwmapi.dll")] static extern int DwmUpdateThumbnailProperties(nint id,ref Thumbnail props);
    [DllImport("dwmapi.dll")] static extern int DwmUnregisterThumbnail(nint id);
    [DllImport("dwmapi.dll")] static extern int DwmExtendFrameIntoClientArea(nint hwnd,ref Margins margins);
    [DllImport("user32.dll")] static extern bool GetMonitorInfoW(nint monitor,ref MonitorInfo info);
    [DllImport("user32.dll")] static extern nint MonitorFromWindow(nint hwnd,uint flags);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT point);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] static extern bool IsZoomed(nint hwnd);
    [DllImport("user32.dll")] static extern bool SetWindowPlacement(nint hwnd,ref WINDOWPLACEMENT placement);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    [DllImport("gdi32.dll")] static extern int CombineRgn(nint dst,nint a,nint b,int mode);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(nint obj);

    readonly record struct Target(nint Handle,uint Pid) {
        public bool Alive => Pid!=0 && GetWindowThreadProcessId(Handle,out uint current)!=0 && current==Pid;
    }
    readonly record struct Tile(int Index,string Label,nint Thumbnail);
    readonly record struct Strip(int X,int Y,int Count,int Width,int Height,int Gap,int Bottom,double Scale) {
        public int Step => Width+Gap;
        public int Total => Count*Step-Gap;
        public int Px(double value) => (int)Math.Round(value*Scale);
    }

    HwndSource? _source;
    FileHover? _files;
    readonly DrawingVisual _visual=new();
    readonly List<Tile> _tiles=new();
    Target[] _windows=[];
    Strip _strip;
    int _first,_current,_wheel,_pressedIndex;
    double _start;
    int _riseOffset;
    bool _closePress;
    int _hotClose=-1;
    bool _glass,_animating,_disposed,_pressed,_drag;
    readonly List<GlassPane> _panes=new();
    POINT _press,_last;
    nint _pressOwner;
    int _button;
    long _lastTick;
    // A single bounded correction for targets that apply their own restored
    // position or DPI scaling after an asynchronous cross-monitor move.
    readonly DispatcherTimer _settle=new(){Interval=TimeSpan.FromMilliseconds(165)};
    Target _settling;
    nint _destMonitor;
    RECT _destination;
    long _dropped;
    // Background windows cannot reliably capture a release outside their client
    // area. Observe only the pressed button for the duration of the gesture.
    readonly DispatcherTimer _gesture=new(){Interval=TimeSpan.FromMilliseconds(16)};
    public bool IsOpen { get; private set; }
    public bool IsDragging => _pressed;
    internal bool FileOver=>_files?.Active==true;
    public bool Stale => IsOpen && (_windows.Length==0 || _windows.Any(t=>!t.Alive || !DockCatalog.TaskSurface(t.Handle)));
    public nint SelectedWindow => IsOpen && _windows[_current].Alive ? _windows[_current].Handle : 0;
    nint Handle => _source?.Handle??0;

    public DockPreview() {
        _gesture.Tick+=OnGesture;
        _settle.Tick+=OnSettled;
    }

    static double Dpi(nint monitor) =>
        monitor!=0 && GetDpiForMonitor(monitor,0,out uint dpi,out _)==0 && dpi>0 ? dpi/96d : 1;

    static Strip Layout(int n,int cx,int bar,int left,int right,int top,double scale) {
        int Px(double v)=>(int)Math.Round(v*scale);
        int width=right-left-2*Px(10);
        int gap=Px(8);
        int slots=Math.Clamp((width+gap)/(Px(190)+gap),1,Math.Min(7,n));
        int w=Math.Min(Px(220),(width+gap)/slots-gap);
        int h=Math.Min(Px(155),bar-top-Px(18));
        int full=slots*(w+gap)-gap;
        int x=Math.Clamp(cx-full/2,left+Px(10),right-Px(10)-full);
        return new Strip(x,bar-h-Px(9),slots,w,h,gap,bar,scale);
    }

    public void Show(nint[] windows,int centerX,int barTop,int left,int right) {
        if(_disposed || _pressed)return;
        var targets=windows.Where(h=>h!=Handle && DockCatalog.TaskSurface(h)).Distinct().Select(h=>{
            GetWindowThreadProcessId(h,out uint pid);return new Target(h,pid);
        }).Where(t=>t.Pid!=0).ToArray();
        nint monitor=MonitorFromPoint(new POINT{X=centerX,Y=barTop},2);
        MonitorInfo mi=new(){Size=Marshal.SizeOf<MonitorInfo>()};
        if(targets.Length==0 || monitor==0 || !GetMonitorInfoW(monitor,ref mi)){Hide();return;}
        left=Math.Max(left,mi.Work.Left);right=Math.Min(right,mi.Work.Right);
        double s=Dpi(monitor);
        if(right-left<145*s || barTop-mi.Work.Top<115*s){Hide();return;}
        Strip position=Layout(targets.Length,centerX,barTop,left,right,mi.Work.Top,s);
        if(IsOpen && _strip==position && targets.SequenceEqual(_windows))return;
        Hide();
        _strip=position; _windows=targets;
        _wheel=_first=_current=0;
        if(_source==null){
            var args=new HwndSourceParameters("潮汐坞 · 窗口预览",_strip.Total,_strip.Height){
                PositionX=_strip.X,PositionY=_strip.Y,WindowStyle=unchecked((int)0x80000000),
                ExtendedWindowStyle=(int)(WS_EX_TOOLWINDOW|WS_EX_NOACTIVATE)|8,
                UsesPerPixelOpacity=true
            };
            _source=new HwndSource(args){SizeToContent=SizeToContent.Manual,RootVisual=_visual};
            _source.AddHook(WindowMessage);
            _files=new FileHover(_source);
            TideDock.Panels.CapsuleGlass.ClearSystemBackdrop(_source.Handle);
            _source.CompositionTarget.BackgroundColor=Colors.Transparent;
        }
        IsOpen=true;
        _animating=SystemParameters.ClientAreaAnimation;
        _riseOffset=_animating?_strip.Px(9):0;
        Place(_strip.X,_strip.Y+_riseOffset);
        ClipCards();
        BindPage();
        ShowWindow(Handle,SW_SHOWNOACTIVATE);
        if(_animating){_start=DockMotionClock.Milliseconds;CompositionTarget.Rendering+=Rise;}
    }

    void Place(int x,int y) {
        SetWindowPos(Handle,-1,x,y,_strip.Total,_strip.Height,SWP_NOACTIVATE);
        while(_panes.Count<_strip.Count)_panes.Add(new GlassPane(3.5f,30));
        _glass=true;
        for(int i=0;i<_panes.Count;i++){
            if(i>=_strip.Count || _drag && Index(i)!=_current){_panes[i].Hide();continue;}
            _glass&=_panes[i].Place(Handle,x+i*_strip.Step,y,_strip.Width,_strip.Height,_strip.Scale,34*_strip.Scale);
        }
    }
    void Rise(object? sender,EventArgs args) {
        if(!IsOpen || !_animating || _disposed)return;
        double t=Math.Clamp((DockMotionClock.Milliseconds-_start)/165d,0,1);
        int offset=_strip.Px(9*Math.Pow(1-t,3));
        if(offset!=_riseOffset){_riseOffset=offset;Place(_strip.X,_strip.Y+offset);}
        if(t>=1)EndRise();
    }
    void EndRise(){
        if(!_animating)return;
        _animating=false;
        CompositionTarget.Rendering-=Rise;
    }

    // The card gaps are real holes. They let the desktop show through rather
    // than introducing a rectangular fill behind the individual previews.
    void ClipCards() {
        nint all=0;
        int diameter=_strip.Px(42);
        try {
            for(int i=0;i<_strip.Count;i++){
                if(_drag && Index(i)!=_current)continue;
                int x=i*_strip.Step;
                nint part=CreateRoundRectRgn(x,0,x+_strip.Width+1,_strip.Height+1,diameter,diameter);
                if(part==0)continue;
                if(all==0){all=part;continue;}
                CombineRgn(all,all,part,2); // RGN_OR
                DeleteObject(part);
            }
            if(all!=0 && SetWindowRgn(Handle,all,true)!=0)all=0; // Windows owns this HRGN now.
        } finally {if(all!=0)DeleteObject(all);}
    }

    void Unbind(){
        foreach(var tile in _tiles)if(tile.Thumbnail!=0)DwmUnregisterThumbnail(tile.Thumbnail);
        _tiles.Clear();
    }
    void BindPage(){
        Unbind();
        var label=new char[256];
        for(int i=0;i<_strip.Count;i++){
            int index=Index(i);
            var target=_windows[index];
            int chars=target.Alive?GetWindowTextW(target.Handle,label,label.Length):0;
            string title=chars>0?new string(label,0,chars):$"窗口 {index+1}";
            nint id=0;
            if(target.Alive && DwmRegisterThumbnail(Handle,target.Handle,out var handle)==0){
                if(DwmQueryThumbnailSourceSize(handle,out var size)==0 && size.X>0 && size.Y>0){
                    int innerW=_strip.Width-2*_strip.Px(14),innerH=_strip.Height-_strip.Px(48);
                    double fit=Math.Min((double)innerW/size.X,(double)innerH/size.Y);
                    int width=Math.Max(1,(int)(size.X*fit)),height=Math.Max(1,(int)(size.Y*fit));
                    int x=i*_strip.Step+(_strip.Width-width)/2,y=_strip.Px(35)+(innerH-height)/2;
                    Thumbnail props=new(){
                        Flags=1|4|8,Opacity=255,Visible=1,
                        Destination=new RECT{Left=x,Top=y,Right=x+width,Bottom=y+height}
                    };
                    if(DwmUpdateThumbnailProperties(handle,ref props)==0)id=handle;
                }
                if(id==0)DwmUnregisterThumbnail(handle);
            }
            _tiles.Add(new Tile(index,title,id));
        }
        Draw();
    }

    static readonly Typeface Face=new(CardSkin.Face,FontStyles.Normal,FontWeights.Medium,FontStretches.Normal);
    void Draw(){
        if(_source==null)return;
        using var g=_visual.RenderOpen();
        g.PushTransform(new MatrixTransform(_source.CompositionTarget.TransformFromDevice));
        double s=_strip.Scale;
        void Text(string text,double x,double y,double size,double limit,Brush color){
            var ft=new FormattedText(text,CultureInfo.CurrentUICulture,FlowDirection.LeftToRight,
                Face,size*s,color,1){MaxTextWidth=Math.Max(1,limit),MaxLineCount=1,Trimming=TextTrimming.CharacterEllipsis};
            g.DrawText(ft,new Point(x,y));
        }
        foreach(var t in _tiles){
            bool active=t.Index==_current;
            int x=Slot(t.Index)*_strip.Step,h=_strip.Height,w=_strip.Width;
            var fill=_glass?CardSkin.Preview:CardSkin.Flat;
            var edge=new Pen(CardSkin.PreviewEdge,s);
            g.DrawRoundedRectangle(fill,edge,new Rect(x+s/2,s/2,w-s,h-s),34*s,34*s);
            if(active)g.DrawRoundedRectangle(CardSkin.Glow,null,new Rect(x+s,s,w-2*s,h-2*s),33*s,33*s);
            if(t.Thumbnail==0)Text("预览暂不可用",x+15*s,h*.4,13,w-30*s,Brushes.Gainsboro);
            Text(t.Label,x+17*s,10*s,12,w-92*s,active?Brushes.White:Brushes.Gainsboro);
            if(_windows.Length>1)Text($"{t.Index+1}/{_windows.Length}",x+w-73*s,11*s,10.5,36*s,Brushes.Gainsboro);
            var box=CloseBox(t.Index);
            double cx=box.X+box.Width/2,cy=box.Y+box.Height/2,r=4*s;
            g.DrawEllipse(t.Index==_hotClose?Brushes.Firebrick:CardSkin.Glow,null,new Point(cx,cy),11*s,11*s);
            var pen=new Pen(Brushes.White,1.5*s);
            g.DrawLine(pen,new Point(cx-r,cy-r),new Point(cx+r,cy+r));
            g.DrawLine(pen,new Point(cx-r,cy+r),new Point(cx+r,cy-r));
            if(active)g.DrawRoundedRectangle(CardSkin.Ice,null,
                new Rect(x+w*.5-11*s,h-6*s,22*s,2*s),s,s);
        }
        g.Pop();
    }

    public bool Contains(int x,int y) => IsOpen && (_pressed ||
        x>=_strip.X && x<_strip.X+_strip.Total && y>=_strip.Y && y<=_strip.Bottom);

    int Index(int slot)=>(_first+slot)%_windows.Length;
    int Slot(int index)=>(index-_first+_windows.Length)%_windows.Length;
    int Hit(POINT p) {
        int x=p.X-_strip.X;
        if(p.Y<_strip.Y || p.Y>_strip.Bottom || x<0 || x>=_strip.Total || x%_strip.Step>=_strip.Width)return -1;
        return Index(x/_strip.Step);
    }
    Rect CloseBox(int index)=>new(Slot(index)*_strip.Step+_strip.Width-36*_strip.Scale,5*_strip.Scale,26*_strip.Scale,26*_strip.Scale);
    bool OnClose(POINT p,int index)=>index>=0 && CloseBox(index).Contains(p.X-_strip.X,p.Y-_strip.Y-_riseOffset);
    void Select(int index) {
        if(index<0 || index>=_windows.Length || index==_current)return;
        _current=index;
        Draw();
    }
    internal nint FilePick(POINT point,double now){
        if(!IsOpen || _pressed || _files is not {Active:true} files)return 0;
        files.CheckHeld();
        if(!files.Active)return 0;
        int index=Hit(point);
        // The gap from the dock to a card keeps the strip open, but is not a card.
        if(index<0 || point.Y>=_strip.Y+_riseOffset+_strip.Height || !_windows[index].Alive){
            files.Reset();return 0;
        }
        Select(index);
        nint hwnd=_windows[index].Handle;
        return files.Advance(index,hwnd,now,FileHover.TileDelay)?hwnd:0;
    }
    public void Wheel(int delta){
        if(!IsOpen || _pressed || _windows.Length<2)return;
        _wheel+=delta;
        int steps=_wheel/120;
        _wheel%=120;
        if(steps==0)return;
        // Rotate actual cards under the pointer instead of selecting a distant
        // tile. Both click and drag now target exactly the preview being shown.
        int hit=GetCursorPos(out var p)?Hit(p):-1;
        int slot=Slot(hit<0?_current:hit);
        _first=((_first-steps)%_windows.Length+_windows.Length)%_windows.Length;
        _current=Index(slot);
        BindPage();
    }

    nint WindowMessage(nint hwnd,int msg,nint w,nint l,ref bool handled){
        if(msg==0x21){handled=true;return 3;} // MA_NOACTIVATE
        if(!IsOpen)return 0;
        switch(msg){
            case 0x20: // WM_SETCURSOR
                Mouse.SetCursor(_drag?Cursors.SizeAll:Cursors.Hand);handled=true;return 1;
            case 0x20A: // WM_MOUSEWHEEL
                Wheel(unchecked((short)((long)w>>16)));handled=true;break;
            case 0x200 when !_pressed:
                if(GetCursorPos(out var pointer)){
                    int hit=Hit(pointer),hot=OnClose(pointer,hit)?hit:-1;
                    bool repaint=hot!=_hotClose;
                    _hotClose=hot;
                    if(hit>=0 && hit!=_current)Select(hit);
                    else if(repaint)Draw();
                }
                break;
            case 0x201 when !_pressed: // WM_LBUTTONDOWN
                if(!GetCursorPos(out _press))break;
                int n=Hit(_press);if(n<0)break;
                _settle.Stop();
                _pressedIndex=n;
                _closePress=OnClose(_press,n);
                Select(n);
                _pressOwner=GetForegroundWindow();
                _button=GetSystemMetrics(23)!=0?2:1; // SM_SWAPBUTTON: async state is physical.
                _lastTick=Environment.TickCount64;
                _pressed=true; _last=_press; _gesture.Start();handled=true;
                break;
            case 0x202 when _pressed:
                if(GetCursorPos(out var at))Release(at);else Hide();
                handled=true;break;
            case 0x204: Hide();handled=true;break;
            case 0x1F: // WM_CANCELMODE
            case 0x7E: // WM_DISPLAYCHANGE
                Hide();break;
        }
        return 0;
    }

    bool Moved(POINT p)=>Math.Max(Math.Abs(p.X-_press.X),Math.Abs(p.Y-_press.Y))>_strip.Px(7);
    bool Cancelled()=>!_pressed || GetAsyncKeyState(0x1B)<0 ||
        Environment.TickCount64-_lastTick>650 || GetForegroundWindow()!=_pressOwner ||
        !_windows[_pressedIndex].Alive || !IsWindowVisible(_windows[_pressedIndex].Handle);
    void OnGesture(object? sender,EventArgs e){
        if(Cancelled() || !GetCursorPos(out var p)){Hide();return;}
        _lastTick=Environment.TickCount64;
        if(GetAsyncKeyState(_button)>=0){Release(p);return;}
        if(_closePress)return;
        if(!_drag && Moved(p)){
            _drag=true;EndRise();ClipCards();
            foreach(var t in _tiles.Where(t=>t.Index!=_current && t.Thumbnail!=0)){
                Thumbnail hide=new(){Flags=8,Visible=0};DwmUpdateThumbnailProperties(t.Thumbnail,ref hide);
            }
        }
        if(!_drag || p.X==_last.X && p.Y==_last.Y)return;
        _last=p;
        Place(p.X-Slot(_current)*_strip.Step-_strip.Width/2,p.Y-_strip.Height/2);
    }

    // WINDOWPLACEMENT uses workspace coordinates except for tool windows.
    // Restoring directly into the drop rect avoids a frame on the old monitor.
    static bool RestoreAt(nint hwnd,WINDOWPLACEMENT placement,RECT screenRect,MonitorInfo monitor){
        int dx=0,dy=0;
        if(((long)GetWindowLongPtrW(hwnd,-20)&WS_EX_TOOLWINDOW)==0){
            dx=monitor.Work.Left-monitor.Screen.Left;
            dy=monitor.Work.Top-monitor.Screen.Top;
        }
        placement.flags=4; // WPF_ASYNCWINDOWPLACEMENT; clear RESTORETOMAXIMIZED
        placement.showCmd=1; // SW_SHOWNORMAL
        placement.rcNormalPosition=new RECT{
            Left=screenRect.Left-dx,Right=screenRect.Right-dx,
            Top=screenRect.Top-dy,Bottom=screenRect.Bottom-dy
        };
        return SetWindowPlacement(hwnd,ref placement);
    }

    static bool Position(nint hwnd,RECT rect)=>SetWindowPos(hwnd,0,rect.Left,rect.Top,
        rect.Right-rect.Left,rect.Bottom-rect.Top,SWP_NOACTIVATE|SWP_NOZORDER|0x4000);

    static RECT DropBounds(POINT p,RECT work,RECT restored,double ratio){
        int w=Math.Min(work.Right-work.Left,(int)Math.Round((restored.Right-restored.Left)*ratio));
        int h=Math.Min(work.Bottom-work.Top,(int)Math.Round((restored.Bottom-restored.Top)*ratio));
        if(w<=0 || h<=0)return default;
        int x=Math.Clamp(p.X-w/2,work.Left,work.Right-w);
        int y=Math.Clamp(p.Y-h/2,work.Top,work.Bottom-h);
        return new RECT{Left=x,Top=y,Right=x+w,Bottom=y+h};
    }
    void OnSettled(object? sender,EventArgs args){
        _settle.Stop();
        nint hwnd=_settling.Handle;
        if(_disposed || _pressed || Environment.TickCount64-_dropped>450 ||
           !_settling.Alive || hwnd!=GetForegroundWindow() || !IsWindowVisible(hwnd) ||
           IsIconic(hwnd) || IsZoomed(hwnd) || GetAsyncKeyState(1)<0 || GetAsyncKeyState(2)<0 ||
           GetAsyncKeyState(0x1B)<0 || !GetWindowRect(hwnd,out var now))return;
        MonitorInfo monitor=new(){Size=Marshal.SizeOf<MonitorInfo>()};
        if(!GetMonitorInfoW(_destMonitor,ref monitor))return;
        var r=_destination;
        if(r.Left<monitor.Work.Left || r.Top<monitor.Work.Top ||
           r.Right>monitor.Work.Right || r.Bottom>monitor.Work.Bottom)return;
        // Do not chase a program's own minimum size or a small change in frame.
        if(MonitorFromWindow(hwnd,0)!=_destMonitor ||
           Math.Abs(now.Left-r.Left)>Math.Max(48,(r.Right-r.Left)/3) ||
           Math.Abs(now.Top-r.Top)>Math.Max(48,(r.Bottom-r.Top)/3))
            Position(hwnd,r);
    }

    void Release(POINT p){
        if(Cancelled()){Hide();return;}
        if(_closePress){
            var closing=_windows[_pressedIndex];
            bool confirm=Hit(p)==_pressedIndex && OnClose(p,_pressedIndex);
            Hide();
            if(confirm && closing.Alive && DockCatalog.TaskSurface(closing.Handle))
                TideBar.RequestClose(closing.Handle,closing.Pid);
            return;
        }
        bool move=_drag || Moved(p);
        if(!move && Hit(p)!=_pressedIndex){Hide();return;}
        Target target=_windows[_pressedIndex];
        Hide();
        if(!target.Alive || !DockCatalog.TaskSurface(target.Handle))return;
        nint hwnd=target.Handle;
        if(move){
            var monitor=MonitorFromPoint(p,0);
            MonitorInfo info=new(){Size=Marshal.SizeOf<MonitorInfo>()};
            if(monitor==0 || !GetMonitorInfoW(monitor,ref info))return;
            var placement=new WINDOWPLACEMENT{length=Marshal.SizeOf<WINDOWPLACEMENT>()};
            if(!GetWindowPlacement(hwnd,ref placement))return;
            nint origin=MonitorFromWindow(hwnd,2);
            bool restoring=IsIconic(hwnd) || IsZoomed(hwnd);
            RECT previous=placement.rcNormalPosition;
            if(!restoring && GetWindowRect(hwnd,out var current))previous=current;
            RECT bounds=DropBounds(p,info.Work,previous,Dpi(monitor)/Dpi(origin));
            if(bounds.Right<=bounds.Left || bounds.Bottom<=bounds.Top)return;
            if(restoring){
                if(!RestoreAt(hwnd,placement,bounds,info))return;
            }else if(!Position(hwnd,bounds))return;
            if(restoring || origin!=monitor){
                _settling=target;_destMonitor=monitor;_destination=bounds;
                _dropped=Environment.TickCount64;
                _settle.Start();
            }
            SetForegroundWindow(hwnd);
        }else TaskWindow.Switch(hwnd,false);
    }
    public void Hide(){
        _files?.Cancel();
        _gesture.Stop();EndRise();
        _drag=_pressed=false;
        _closePress=false;_hotClose=-1;
        foreach(var pane in _panes)pane.Hide();
        if(!IsOpen)return;
        IsOpen=false;
        if(Handle!=0)ShowWindow(Handle,SW_HIDE);
        Unbind();
        _windows=[];
        using var clear=_visual.RenderOpen();
    }
    public void Dispose(){
        if(_disposed)return;
        _disposed=true;Hide();
        foreach(var pane in _panes)pane.Dispose();
        _panes.Clear();
        _settle.Stop();_settle.Tick-=OnSettled;
        _gesture.Tick-=OnGesture;
        _files?.Dispose();
        _source?.RemoveHook(WindowMessage);
        _source?.Dispose();_source=null;
    }
}
