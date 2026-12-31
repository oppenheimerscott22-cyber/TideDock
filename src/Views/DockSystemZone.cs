using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using TideDock.Native;
using TideDock.Services;
using static TideDock.Native.Win32;

namespace TideDock.Views;

// The right end of the same capsule. No extra HWND, overlay, background or input hook.
internal sealed partial class DockSystemZone : IDisposable
{
    readonly Action openMenu,openTray;
    bool disposed;
    enum Part { Tray, Input, Network, Volume, Battery, Clock, Desktop }
    readonly record struct Cell(Part Kind,double Start,double End);
    readonly Cell[] cells=new Cell[6];
    int count;
    double layoutWidth=-1;
    bool compact,percent;
    long currentLayout;
    [StructLayout(LayoutKind.Sequential)]
    struct FocusInfo {
        public int size,flags;
        public nint active,focus,capture,menu,move,caret;
        public int left,top,right,bottom;
    }
    [DllImport("user32.dll")]static extern bool GetGUIThreadInfo(uint thread,ref FocusInfo info);
    [DllImport("imm32.dll")]static extern nint ImmGetDefaultIMEWnd(nint window);
    [DllImport("user32.dll")]static extern nint SendMessageTimeoutW(nint window,uint msg,nint command,nint value,uint flags,uint timeout,out nint result);
    static nint ImeWindow(uint thread,nint window){
        FocusInfo info=new(){size=Marshal.SizeOf<FocusInfo>()};
        return ImmGetDefaultIMEWnd(GetGUIThreadInfo(thread,ref info)&&info.focus!=0?info.focus:window);
    }
    static bool ControlIme(nint ime,int command,nint value,out nint result){
        result=0;
        return ime!=0 && SendMessageTimeoutW(ime,0x283,command,value,3,35,out result)!=0;
    }
    static string ReadMode(nint ime){
        if(!ControlIme(ime,5,0,out var open))return "拼";
        if(open==0)return "英";
        if(!ControlIme(ime,1,0,out var mode))return "拼";
        return (mode&1)!=0?"中":"英";
    }
    long nextMode;
    Task<(nint Window,string Mode)>? modeTask;
    string language="",languageName="",date="",time="",day="";
    int battery=-1;
    bool plugged,charging;

    // One asynchronous, read-only sample shared by all monitors.
    sealed record Status(string NetworkIcon,string NetworkName,int Volume,bool Mute);
    static Status sample=new("\uE774","网络",-1,false);
    Status state=sample;
    static long sampleAfter;
    static int inFlight;
    static readonly Typeface Symbols=new(new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),FontStyles.Normal,FontWeights.Normal,FontStretches.Normal);
    static readonly Typeface TextFace=new("Segoe UI, Microsoft YaHei UI");
    static readonly Pen Separator=MakePen(60,1);
    static readonly Pen Outline=MakePen(234,1.2);
    static readonly CultureInfo Chinese=CultureInfo.GetCultureInfo("zh-CN");
    readonly Dictionary<(string Text,double Size,bool Symbol),FormattedText> labels=new();

    static Pen MakePen(byte alpha,double width) {
        var p=new Pen(new SolidColorBrush(Color.FromArgb(alpha,255,255,255)),width);
        p.Freeze();return p;
    }
    public DockSystemZone(Action openMenu,Action openTray){
        this.openMenu=openMenu;this.openTray=openTray;
        Refresh();
    }

    [DllImport("user32.dll")] static extern nint GetKeyboardLayout(uint threadId);
    [DllImport("kernel32.dll")] static extern bool GetSystemPowerStatus(out Power power);
    [StructLayout(LayoutKind.Sequential)] struct Power {
        public byte AC,Flags,Percent,Saver;
        public uint Remaining,Full;
    }

    public bool Refresh() {
        if(disposed)return false;
        var now=DateTime.Now;
        string t=now.ToString("H:mm",CultureInfo.InvariantCulture),d=now.ToString("yyyy/M/d",CultureInfo.InvariantCulture);
        bool changed=false;
        if(t!=time || d!=date) {
            time=t;date=d;day=now.ToString("yyyy年M月d日 dddd",Chinese);changed=true;
        }
        nint hwnd=GetForegroundWindow();
        uint owner=0;
        uint tid=hwnd==0 ? 0 : GetWindowThreadProcessId(hwnd,out owner);
        if(owner==Environment.ProcessId)tid=0;
        if(tid!=0) {
            long hkl=GetKeyboardLayout(tid).ToInt64();
            if(hkl!=0 && hkl!=currentLayout) {
                currentLayout=hkl;changed=true;
                try {
                    var info=CultureInfo.GetCultureInfo((int)(hkl&0xffff));
                    languageName=info.NativeName;
                    language=info.TwoLetterISOLanguageName switch {
                        "zh"=>info.LCID is 0x404 or 0xc04 or 0x1404 ? "繁":"拼",
                        "en"=>"EN","ja"=>"日","ko"=>"韩",_=>info.TwoLetterISOLanguageName.ToUpperInvariant()
                    };
                }catch(CultureNotFoundException){language=languageName="";}
            }
            if((hkl&65535)==0x804){
                if(modeTask is {IsCompleted:true} done){
                    modeTask=null;
                    if(done.IsCompletedSuccessfully && done.Result.Window==hwnd && language!=done.Result.Mode){
                        language=done.Result.Mode;changed=true;
                    }
                }
                if(modeTask==null && Environment.TickCount64>=nextMode){
                    nextMode=Environment.TickCount64+180;
                    modeTask=Task.Run(()=>(hwnd,ReadMode(ImeWindow(tid,hwnd))));
                }
            }
        }
        if(GetSystemPowerStatus(out var power)) {
            int level=power.Flags!=255 && (power.Flags&128)==0 && power.Percent<=100 ? power.Percent : -1;
            bool ac=power.AC==1,charge=level>=0 && (power.Flags&8)!=0;
            if(level!=battery || ac!=plugged || charging!=charge) {
                battery=level;plugged=ac;charging=charge;layoutWidth=-1;changed=true;
            }
        }
        long tick=Environment.TickCount64;
        if(tick>=Volatile.Read(ref sampleAfter) && Interlocked.CompareExchange(ref inFlight,1,0)==0){
            Volatile.Write(ref sampleAfter,tick+900);
            _=Task.Run(ReadStatus);
        }
        var updated=Volatile.Read(ref sample);
        if(updated!=state){state=updated;changed=true;}
        if(changed)labels.Clear();
        return changed;
    }

    public double Width(double maxWidth)=>Math.Clamp(maxWidth,0,battery>=0?284:218);

    // A single layout is shared by the painter, hints and hit tests. Narrow
    // screens shed details before dropping controls; the tray is always accessible.
    void Arrange(double w) {
        if(layoutWidth==w)return;
        layoutWidth=w;count=0;
        compact=w<117;
        percent=battery>=0 && w>=260;
        bool power=battery>=0 && w>=222,net=w>=184,vol=w>=151,input=w>=117;
        bool clock=w>=72;
        double clockWidth=clock ? (compact?55:81) : 0;
        double powerWidth=power ? (percent?66:34) : 0;
        double pitch=(w-clockWidth-powerWidth)/(1+(input?1:0)+(net?1:0)+(vol?1:0));
        double at=0;
        void Add(Part id,double size){
            cells[count++]=new Cell(id,at,at+size);at+=size;
        }
        Add(Part.Tray,pitch);
        if(input)Add(Part.Input,pitch);
        if(net)Add(Part.Network,pitch);
        if(vol)Add(Part.Volume,pitch);
        if(power)Add(Part.Battery,powerWidth);
        if(clock)Add(Part.Clock,clockWidth);
    }
    Part? Hit(double x,double w) {
        if(disposed || x<0)return null;
        if(x>=w)return x<w+16?Part.Desktop:null;
        Arrange(w);
        for(int i=0;i<count;i++) if(x<cells[i].End)return cells[i].Kind;
        return null;
    }
    internal string ActionId(double x,double w)=>Hit(x,w)?.ToString()??"";
    internal double AnchorX(double w)=>Center(Part.Battery,w);
    internal double TrayAnchorX(double w)=>Center(Part.Tray,w);
    double Center(Part part,double w){
        Arrange(w);
        for(int i=0;i<count;i++)if(cells[i].Kind==part)return (cells[i].Start+cells[i].End)/2;
        return w/2;
    }
    public string Hint(double localX,double width)=>Hit(localX,width) switch {
        Part.Tray=>"显示隐藏的图标",
        Part.Input=>(languageName==""?"输入法":languageName)+" · 切换输入法",
        Part.Network=>state.NetworkName+" · 快速设置",
        Part.Volume=>(state.Volume<0?"声音":state.Mute?"已静音":"音量 "+state.Volume+"%")+" · 快速设置",
        Part.Battery=>$"电量 {battery}% · "+(charging?"正在充电":plugged?"已接电源":"使用电池")+" · 快速设置",
        Part.Clock=>day+" · 通知中心",
        Part.Desktop=>"显示桌面 / 恢复窗口 · Win + D",
        _=>""
    };

    double inkScale=1;
    public void Draw(DrawingContext dc,double x,double y,double width,double height,double localMouseX,double pixelsPerDip=1) {
        if(disposed || width<=0 || height<=0)return;
        if(inkScale!=pixelsPerDip){inkScale=pixelsPerDip;labels.Clear();}
        Arrange(width);
        double mid=y+height*.5;
        bool desktop=Hit(localMouseX,width)==Part.Desktop;
        dc.DrawLine(desktop?Outline:Separator,new Point(x+width+2,mid-10),new Point(x+width+2,mid+10));
        dc.PushClip(new RectangleGeometry(new Rect(x,y,width,height)));
        dc.DrawLine(Separator,new Point(x+.5,mid-10),new Point(x+.5,mid+10));
        var hovered=Hit(localMouseX,width);
        for(int i=0;i<count;i++) {
            var cell=cells[i];
            double cx=x+(cell.Start+cell.End)*.5;
            double cy=mid-(cell.Kind==hovered?1.25:0);
            switch(cell.Kind) {
                case Part.Tray:
                    // The native overflow icon's four outlined, rounded panes.
                    for(int k=0;k<4;k++) {
                        double left=cx-7.7+9.1*(k%2),top=cy-7.7+9.1*(k/2);
                        dc.DrawRoundedRectangle(null,Outline,new Rect(left,top,6.2,6.2),1.5,1.5);
                    }
                    break;
                case Part.Input:
                    if(language=="")Label(dc,"\uE765",16,cx,cy,true);
                    else Label(dc,language,language.Length==1?14:12,cx,cy);
                    break;
                case Part.Network:Label(dc,state.NetworkIcon,17,cx,cy,true);break;
                case Part.Volume:
                    string glyph=state.Mute?"\uE74F":state.Volume switch {
                        <0=>"\uE767",0=>"\uE992",<=33=>"\uE993",<=66=>"\uE994",_=>"\uE995"
                    };
                    Label(dc,glyph,17,cx,cy,true);
                    break;
                case Part.Battery:
                    double bx=cx-(percent?18:0);
                    dc.DrawRoundedRectangle(null,Outline,new Rect(bx-10.5,cy-5.5,20,11),2.5,2.5);
                    dc.DrawRoundedRectangle(Brushes.White,null,new Rect(bx+10.6,cy-2,1.5,4),.75,.75);
                    // Keep the charging bolt legible against the transparent interior.
                    if(plugged || charging)Label(dc,"\uE945",14,bx-.5,cy,true);
                    else if(battery>0)dc.DrawRoundedRectangle(Brushes.White,null,new Rect(bx-8.5,cy-3.5,16*battery/100.0,7),1.1,1.1);
                    if(percent)Label(dc,battery+"%",12.5,cx+14,cy);
                    break;
                case Part.Clock:
                    if(compact || height<39)Label(dc,time,13,cx-3,cy);
                    else {
                        Label(dc,time,13,cx-4,cy-8.5);
                        Label(dc,date,12,cx-4,cy+8.3);
                    }
                    break;
            }
        }
        dc.Pop();
    }
    void Label(DrawingContext dc,string value,double size,double cx,double cy,bool symbol=false) {
        var key=(value,size,symbol);
        if(!labels.TryGetValue(key,out var f)) {
            f=new FormattedText(value,Chinese,FlowDirection.LeftToRight,symbol?Symbols:TextFace,size,Brushes.White,inkScale);
            labels.Add(key,f);
        }
        dc.DrawText(f,new Point(cx-f.Width*.5,cy-f.Height*.5));
    }

    [DllImport("user32.dll")]static extern int GetKeyboardLayoutList(int count,[Out] nint[] layouts);
    [DllImport("user32.dll")]static extern bool PostMessageW(nint hwnd,uint message,nint key,nint param);
    System.Windows.Forms.ContextMenuStrip? languages;
    bool inputWasOpen,quickWasOpen,trayWasOpen;
    public void Pressed(string? part,Desk screen,int zoneLeft,double width,int barY){
        inputWasOpen=part=="Input" && GlassMenu.IsFor(languages);
        quickWasOpen=part is "Network" or "Volume" or "Battery" && (ShellAdapter.QuickVisible || TideQuick.Showing);
        if(!quickWasOpen && part is ("Network" or "Volume" or "Battery")){
            var hit=part=="Network"?Part.Network:part=="Volume"?Part.Volume:Part.Battery;
            TideQuick.Press(screen,zoneLeft+screen.Px(Center(hit,width)),barY);
        }
        trayWasOpen=part=="Tray" && TrayFlyout.Visible;
    }
    void ChooseInput(){
        if(inputWasOpen || GlassMenu.IsFor(languages)){if(languages!=null)GlassMenu.Dismiss(languages);return;}
        if(GlassMenu.Resume(languages))return;
        var target=GetForegroundWindow();
        uint tid=GetWindowThreadProcessId(target,out uint owner);
        if(tid==0 || owner==Environment.ProcessId)return;
        nint active=GetKeyboardLayout(tid);
        var layouts=new nint[64];
        int n=GetKeyboardLayoutList(layouts.Length,layouts);
        languages?.Dispose();
        var menu=languages=new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add(new System.Windows.Forms.ToolStripMenuItem("输入法 · 选择后切换"){Enabled=false});
        if(((long)active&65535)==0x804){
            foreach(bool chinese in new[]{true,false}){
                var item=new System.Windows.Forms.ToolStripMenuItem(chinese?"拼音 · 中文输入":"拼音 · 英文输入"){Tag=true};
                item.Click+=(_,_)=>{
                    if(GetWindowThreadProcessId(target,out uint pid)!=tid || pid!=owner || !IsWindowVisible(target))return;
                    SetForegroundWindow(target);
                    if(GetForegroundWindow()!=target || GetKeyboardLayout(tid)!=active)return;
                    var ime=ImeWindow(tid,target);
                    if(!ControlIme(ime,5,0,out var open))return;
                    if(open==0 && (!chinese || !ControlIme(ime,6,1,out _)))return;
                    if(ControlIme(ime,1,0,out var mode))
                        ControlIme(ime,2,chinese?mode|1:mode&~(nint)1,out _);
                    nextMode=0;
                };
                menu.Items.Add(item);
            }
        }
        foreach(nint h in layouts.Take(n).Distinct()){
            string caption;
            try{caption=CultureInfo.GetCultureInfo((int)((long)h&65535)).DisplayName;}
            catch(CultureNotFoundException){caption=$"键盘 {(long)h&65535:X4}";}
            var option=new System.Windows.Forms.ToolStripMenuItem(caption){Checked=h==active,Tag=true};
            option.Click+=(_,_)=>{
                if(GetWindowThreadProcessId(target,out uint pid)!=tid || owner!=pid || !IsWindowVisible(target))return;
                SetForegroundWindow(target);
                if(GetKeyboardLayout(tid)!=h)PostMessageW(target,0x0050,0,h);
            };
            menu.Items.Add(option);
        }
        GlassMenu.Show(menu);
    }
    public void Click(double localX,double width,bool rightClick,Desk screen,int zoneLeft,int barY,bool motion) {
        var part=Hit(localX,width);
        if(part==null)return;
        if(rightClick || part is not (Part.Network or Part.Volume or Part.Battery))TideQuick.Close();
        if(rightClick){openMenu();return;}
        App.DismissPanels();
        if(part!=Part.Input)GlassMenu.Dismiss();
        switch(part){
            case Part.Tray:if(!trayWasOpen || TrayFlyout.Visible)openTray();break;
            case Part.Input:ChooseInput();break;
            case Part.Network:
            case Part.Volume:
            case Part.Battery:
                int anchor=zoneLeft+screen.Px(Center(part.Value,width));
                if(TideQuick.Showing || quickWasOpen && !ShellAdapter.QuickVisible){TideQuick.Close();return;}
                if(!ShellAdapter.QuickVisible && TideQuick.TryOpen(screen,anchor,barY))return;
                ShellAdapter.ToggleQuickSettings(screen,anchor,barY,motion,()=>Shortcut(0x41));
                break;
            case Part.Clock:Shortcut(0x4e);break; // Fallback if the dock panel failed.
            case Part.Desktop:Shortcut(0x44);break;
        }
    }

    // x64 INPUT layout. A single explicit user click emits the whole system
    // chord in one batch. Do not disturb an already-held modifier.
    [StructLayout(LayoutKind.Explicit,Size=40)]
    struct Key {
        [FieldOffset(0)]public uint Type;
        [FieldOffset(8)]public ushort Code;
        [FieldOffset(12)]public uint Flags;
    }
    [DllImport("user32.dll")]static extern uint SendInput(uint n,Key[] data,int size);
    [DllImport("user32.dll")]static extern short GetAsyncKeyState(int key);
    internal static void NativeNotification(){
        if(new[]{0x5b,0x5c,0x10,0x11,0x12}.Any(v=>GetAsyncKeyState(v)<0))return;
        Key K(ushort code,uint flags)=>new(){Type=1,Code=code,Flags=flags};
        SendInput(4,[K(0x5b,1),K(0x4e,0),K(0x4e,2),K(0x5b,3)],40);
    }
    internal static void StartMenu(){
        if(App.Present(1))return;
        if(GetAsyncKeyState(0x5b)<0 || GetAsyncKeyState(0x5c)<0 || GetAsyncKeyState(0x11)<0 || GetAsyncKeyState(0x12)<0)return;
        SendInput(2,[new Key{Type=1,Code=0x5b,Flags=1},new Key{Type=1,Code=0x5b,Flags=3}],40);
    }
    bool Shortcut(ushort key){
        if(GetAsyncKeyState(0x5b)<0 || GetAsyncKeyState(0x5c)<0 || GetAsyncKeyState(0x10)<0 ||
           GetAsyncKeyState(0x11)<0 || GetAsyncKeyState(0x12)<0){openMenu();return false;}
        Key K(ushort code,uint flags)=>new(){Type=1,Code=code,Flags=flags};
        if(SendInput(4,[K(0x5b,1),K(key,0),K(key,2),K(0x5b,3)],40)==4)return true;
        openMenu();return false;
    }

    internal static string WiredStatus {
        get {
            var status=Volatile.Read(ref sample);
            return status.NetworkIcon==NetworkLink.Ethernet?status.NetworkName:"";
        }
    }
    static void ReadStatus() {
        try {
            var old=Volatile.Read(ref sample);
            var icon=old.NetworkIcon;var name=old.NetworkName;
            if(NetworkLink.Due) {
                try {
                    var link=NetworkLink.Read();
                    icon=link.Icon;name=link.Name;
                }catch{ /* Keep the last sample while adapters are changing. */ }
            }
            int volume=-1;bool mute=false;
            IDevices? devices=null;IDevice? device=null;object? endpoint=null;
            try {
                devices=(IDevices)new DeviceEnumerator();
                devices.GetDefaultAudioEndpoint(0,1,out device);
                Guid id=typeof(IVolume).GUID;
                device.Activate(ref id,1,0,out endpoint);
                var control=(IVolume)endpoint;
                control.GetMasterVolumeLevelScalar(out var value);
                control.GetMute(out mute);
                volume=(int)Math.Round(Math.Clamp(value,0,1)*100);
            }catch{mute=false;}
            finally{Release(endpoint);Release(device);Release(devices);}
            Volatile.Write(ref sample,new Status(icon,name,volume,mute));
        }finally{Volatile.Write(ref inFlight,0);}
    }
    static void Release(object? value) {
        try {if(value!=null && Marshal.IsComObject(value))Marshal.ReleaseComObject(value);}catch{}
    }
    [ComImport,Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class DeviceEnumerator{}
    [ComImport,Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDevices {
        void EnumAudioEndpoints();
        void GetDefaultAudioEndpoint(int flow,int role,out IDevice device);
        void GetDevice([MarshalAs(UnmanagedType.LPWStr)]string id,out IDevice device);
    }
    [ComImport,Guid("D666063F-1587-4E43-81F1-B948E807363F"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDevice {
        void Activate(ref Guid id,uint context,nint args,[MarshalAs(UnmanagedType.IUnknown)]out object result);
    }
    [ComImport,Guid("5CDF2C82-841E-4546-9722-0CF74078229A"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IVolume {
        void RegisterControlChangeNotify();void UnregisterControlChangeNotify();void GetChannelCount();
        void SetMasterVolumeLevel();void SetMasterVolumeLevelScalar(float value,nint context);void GetMasterVolumeLevel();
        void GetMasterVolumeLevelScalar(out float value);
        void SetChannelVolumeLevel();void SetChannelVolumeLevelScalar();void GetChannelVolumeLevel();
        void GetChannelVolumeLevelScalar();void SetMute([MarshalAs(UnmanagedType.Bool)]bool value,nint context);void GetMute([MarshalAs(UnmanagedType.Bool)]out bool mute);
    }
    public void Dispose(){disposed=true;TideQuick.Close();if(languages!=null){GlassMenu.Dismiss(languages);languages.Dispose();}labels.Clear();}
}
