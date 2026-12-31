using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using TideDock.Native;
using TideDock.Views;
using static TideDock.Native.Win32;

namespace TideDock.Space;

internal sealed partial class SpaceWindow {
    [DllImport("user32.dll",EntryPoint="GetWindow")]static extern nint NextWindow(nint window,uint cmd);
    readonly SolidColorBrush rule=new();
    (string Name,double Scale,SpaceFinish? Finish,bool Contrast) hubKey;
    bool hubFallback,checkingContrast;
    long nextRetry,contrastDue;
    nint lastBehind;
    Action? refreshSearchInk;
    [DllImport("user32.dll")]static extern nint WindowFromPoint(POINT point);
    bool Exposed(int x,int y)=>WindowFromPoint(new POINT{X=x,Y=y})==hwnd;
    FrameworkElement? changingContent;
    bool Configuring=>page is "intake" or "prefs" or "look" or "individual" or "organize" or "journal" or "motion" or "linked" or "clipboard" or "repairs";
    void SyncHubGlass(){
        using var dpi=new SpaceHost.PhysicalPixels();
        var name=Model.Look.HubSurface;
        var key=(name,Display.Scale,name=="跟随"?Model.Finish:null,SystemParameters.HighContrast);
        if(glass!=null&&glass.Handle!=0&&hubKey==key){
            if(IsVisible)CheckHubStack();
            return;
        }
        // Do not tear down a live host when a font, size or animation changes.
        // A material change stages its replacement before retiring the old HWND.
        var previous=glass;
        bool light=BackgroundMaterial.Light(Box.X,Box.Y,Box.W,Box.H);
        var next=BackgroundMaterial.Pane(Display.Scale,light);
        if(IsVisible&&WindowState!=WindowState.Minimized&&actual.W>0)
            next.Prepare(actual.X,actual.Y,actual.W,actual.H,Display.Scale,Radius*Display.Scale);
        glass=next;hubKey=key;hubFallback=false;
        Tone(light);
        if(IsVisible)Back();
        previous?.Dispose();
        QueueHubContrast();
    }
    bool HubStackValid(){
        if(glass==null||glass.Handle==0||!IsWindowVisible(glass.Handle)||IsIconic(glass.Handle))return false;
        using var dpi=new SpaceHost.PhysicalPixels();
        if(!GetWindowRect(hwnd,out var a)||!GetWindowRect(glass.Handle,out var b)||
            a.Left!=b.Left||a.Top!=b.Top||a.Right!=b.Right||a.Bottom!=b.Bottom)return false;
        // A covering application above the workspace is fine. Only a window
        // between the text and its own glass can split this pair.
        nint other=hwnd;
        for(int i=0;i<20;i++){
            other=NextWindow(other,2);
            if(other==glass.Handle)return true;
            if(other==0)return false;
            if(IsWindowVisible(other)&&!IsIconic(other)&&GetWindowRect(other,out var r)&&
                r.Left<a.Right&&r.Top<a.Bottom&&r.Right>a.Left&&r.Bottom>a.Top)return false;
        }
        return true;
    }
    void CheckHubStack(){
        if(!Hub||!Alive||!IsVisible||moving||animating||WindowState!=WindowState.Normal)return;
        if(SystemParameters.HighContrast!=hubKey.Contrast){SyncHubGlass();return;}
        if(SystemParameters.HighContrast)return;
        if(glass==null||glass.Handle==0){
            if(Environment.TickCount64>=nextRetry){nextRetry=Environment.TickCount64+4000;SyncHubGlass();}
            return;
        }
        if(!HubStackValid()){
            Back();
            if(!HubStackValid()){
                hubFallback=true;Tone(false);
                return;
            }
        }
        if(hubFallback){hubFallback=false;Tone(ink.Color.R<128);}
        var behind=NextWindow(glass.Handle,2);
        if(behind!=lastBehind){lastBehind=behind;QueueHubContrast();}
    }
    void QueueHubContrast(){
        if(!Hub||!Alive||checkingContrast||!IsVisible)return;
        checkingContrast=true;
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle,new Action(()=>{
            checkingContrast=false;
            if(!Alive||!IsVisible||moving||animating||hubFallback||
                WindowState!=WindowState.Normal||SystemParameters.HighContrast)return;
            // Wallpaper and video changes need not change HWND or activation.
            // Reuse the existing slow pulse; do not sample on animation frames.
            contrastDue=Environment.TickCount64+1050;
            if(Model.Look.HubSurface=="纯色")return;
            using var dpi=new SpaceHost.PhysicalPixels();
            var r=actual;
            if(!Exposed(r.X+r.W/2,r.Y+r.H/2))return;
            if(QuickContrast.Sample(r.X,r.Y,r.W,r.H) is not {} sample)return;
            UpdateHubInk(sample);
        }));
    }
    void UpdateHubInk(uint sample){
        int light=BitOperations.PopCount(sample&0x1fffff);
        // Dead band stops bright text and a narrow highlight from flipping the theme.
        bool wasLight=ink.Color.R<128;
        if((wasLight&&light<=7)||(!wasLight&&light>=14))Tone(!wasLight);
    }
    void HubTone(bool light){
        if(hubFallback){shell.Background=CardSkin.Flat;light=false;}
        rule.Color=light?Color.FromArgb(43,21,42,54):Color.FromArgb(42,230,244,255);
        tile.Color=light?Color.FromArgb(65,255,255,255):Color.FromArgb(56,12,23,36);
        selected.Color=light?Color.FromArgb(114,168,217,234):Color.FromArgb(100,34,98,123);
        secondary.Color=light?Color.FromRgb(27,41,55):Color.FromRgb(236,245,250);
        accent.Color=light?Color.FromRgb(0,67,87):Color.FromRgb(186,240,255);
    }
    void HubHeader(Grid root){
        var head=In(root,Sheet("*","* a"));
        var caption=In(head,new Border{Background=Brushes.Transparent});
        var title=Row();caption.Child=title;
        In(title,Glyph("\uECA5",22,accent)).Margin=new(8,0,11,0);
        In(title,Text("潮汐栖境",20,ink,true));
        In(title,Text("    /    TIDE SPACE",11,secondary,true));
        DragHandle(caption);
        var right=In(head,Row(),0,1);
        void Tab(string label,string key,bool current){
            var line=new Border{Child=Text(label,14,current?accent:ink,true),BorderBrush=current?accent:Brushes.Transparent,
                BorderThickness=new(0,0,0,2),Padding=new(1,2,1,0)};
            In(right,ActionTile(line,label,()=>Page(key),false,33,10));
        }
        if(!Configuring&&page is not ("home" or "ring"))Tab("返回收纳","home",false);
        if(!Configuring)Tab("便捷收纳","quick",page=="quick"||page=="newShelf"&&incoming.Length>0);
        if(!Model.PreferRing)Tab("＋ 新建组件","add",page=="add");
        if(Configuring)In(right,Mini("\uE72B","返回工作台",()=>Page(beforeSettings)));
        else In(right,Mini("\uE713","收纳设置",()=>Page("prefs")));
        In(right,Mini("\uE711",Configuring?"关闭设置":"关闭工作台，不移除已放置组件",Close));
        In(root,new Border{Height=1,Background=rule,Margin=new(8,0,8,0),
            VerticalAlignment=VerticalAlignment.Bottom,IsHitTestVisible=false});
    }
    void Divide(Grid container,int column){
        In(container,new Border{Width=1,Background=rule,Margin=new(0,10,0,10),
            HorizontalAlignment=HorizontalAlignment.Right,IsHitTestVisible=false},0,column);
    }
}
