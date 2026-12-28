using System.Runtime.InteropServices;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using Microsoft.Win32;

namespace TideDock.Panels;

public sealed partial class DesktopPanel {
    enum PowerItem { Lock, Sleep, Hibernate, Shutdown, Restart, Settings }
    const string FlyoutKey=@"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\FlyoutMenuSettings";
    const string ExplorerPolicy=@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Explorer";
    [DllImport("powrprof.dll")]static extern byte GetPwrCapabilities([Out] byte[] capabilities);
    [DllImport("powrprof.dll")]static extern byte IsPwrSuspendAllowed();
    [DllImport("powrprof.dll")]static extern byte IsPwrHibernateAllowed();
    [DllImport("powrprof.dll")]static extern byte SetSuspendState(byte hibernate,byte force,byte disableWakeEvents);
    [DllImport("user32.dll")]static extern bool LockWorkStation();

    static bool Flag(string path,string name,bool fallback){
        foreach(string root in new[]{@"HKEY_LOCAL_MACHINE\",@"HKEY_CURRENT_USER\"}){
            if(Registry.GetValue(root+path,name,null) is int n)return n!=0;
        }
        return fallback;
    }
    static List<PowerItem> PowerOptions(){
        var items=new List<PowerItem>();
        try{
            if(!Flag(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System","DisableLockWorkstation",false)
                && Flag(FlyoutKey,"ShowLockOption",true))items.Add(PowerItem.Lock);
            if(!Flag(ExplorerPolicy,"NoClose",false)){
                // SYSTEM_POWER_CAPABILITIES.AoAc (Windows SDK, offset 20).
                // Modern Standby laptops often have no legacy S1/S2/S3 states.
                var caps=new byte[128];
                bool standby=GetPwrCapabilities(caps)!=0 && caps[20]!=0;
                if((standby||IsPwrSuspendAllowed()!=0) &&
                   Flag(@"SOFTWARE\Policies\Microsoft\Windows\Explorer","ShowSleepOption",Flag(FlyoutKey,"ShowSleepOption",true)))
                    items.Add(PowerItem.Sleep);
                if(IsPwrHibernateAllowed()!=0 &&
                   Flag(@"SOFTWARE\Policies\Microsoft\Windows\Explorer","ShowHibernateOption",Flag(FlyoutKey,"ShowHibernateOption",false)))
                    items.Add(PowerItem.Hibernate);
                items.Add(PowerItem.Shutdown);
                items.Add(PowerItem.Restart);
            }
        }catch(Exception e) when(e is UnauthorizedAccessException or System.Security.SecurityException or IOException){}
        items.Add(PowerItem.Settings);
        return items;
    }
    static (string Symbol,string Label) PowerLabel(PowerItem item)=>item switch{
        PowerItem.Lock=>("\uE72E","锁定"),
        PowerItem.Sleep=>("\uE708","睡眠"),
        PowerItem.Hibernate=>("\uE823","休眠"),
        PowerItem.Shutdown=>("\uE7E8","关机"),
        PowerItem.Restart=>("\uE777","重新启动"),
        _=>("\uE713","电源选项")
    };

    // Keep the menu within the same glass window. Opening it must not
    // deactivate Start, trigger pointer-leave dismissal or reset the search.
    Grid? powerLayer;
    Border? powerCard;
    Button? powerAnchor;
    ScrollViewer? powerSource;
    readonly List<Button> powerRows=[];
    readonly SolidColorBrush powerWash=new();
    bool powerBusy;
    bool PowerOpen=>powerLayer?.Visibility==Visibility.Visible;
    void UpdatePowerInk(){
        if(page!=1)return;
        powerWash.Color=Color.FromArgb(clear?(byte)(liquid?209:228):(byte)255,
            dark?(byte)31:(byte)248,dark?(byte)33:(byte)249,dark?(byte)38:(byte)252);
        if(powerCard!=null)powerCard.BorderBrush=liquid&&clear?CapsuleGlass.Rim:Line;
    }
    void AttachPower(Grid root,Button anchor,ScrollViewer source){
        powerAnchor=anchor;powerSource=source;
        var overlay=powerLayer=Put(root,new Grid{Visibility=Visibility.Collapsed,Background=B("#01000000")});
        Grid.SetRowSpan(overlay,root.RowDefinitions.Count);
        Panel.SetZIndex(overlay,5);
        overlay.PreviewMouseDown+=(_,e)=>{
            if(powerCard?.IsMouseOver==true)return;
            // Consume the first outside press instead of launching an app underneath.
            e.Handled=true;ClosePower(true);
        };
        overlay.PreviewMouseWheel+=(_,e)=>e.Handled=true;
    }
    void ClosePower(bool focus){
        if(!PowerOpen)return;
        powerLayer!.Visibility=Visibility.Collapsed;
        powerLayer.Children.Clear();
        powerRows.Clear();powerCard=null;nextInkCheck=0;
        if(focus && IsVisible)powerAnchor?.Focus();
    }
    void TogglePower(){
        if(PowerOpen){ClosePower(true);return;}
        if(powerLayer==null||powerBusy||dead||IsDismissing)return;
        var body=new StackPanel{Margin=new Thickness(5)};
        var face=Box();
        // Sample only the sibling app list, clipped and blurred inside the
        // flyout. Never blur the power labels or capture the desktop.
        var card=powerCard=Put(powerLayer,Tile(face,null,12,0,Line));
        card.Width=194;
        card.VerticalAlignment=VerticalAlignment.Bottom;
        card.HorizontalAlignment=HorizontalAlignment.Right;
        card.Margin=new Thickness(0,0,38,58);
        card.Background=clear?hit:powerWash;
        UpdatePowerInk();
        if(clear && powerSource is {} source){
            var patch=Put(face,new Border{IsHitTestVisible=false,Effect=new BlurEffect{Radius=18}});
            var clip=new RectangleGeometry{RadiusX=11,RadiusY=11};
            face.Clip=clip;
            face.SizeChanged+=(_,_)=>{
                if(face.ActualWidth<1 || face.ActualHeight<1)return;
                var size=face.RenderSize;
                clip.Rect=new Rect(size);
                patch.Background=new VisualBrush(source){
                    ViewboxUnits=BrushMappingMode.Absolute,Viewbox=new Rect(face.TranslatePoint(new Point(),source),size)
                };
            };
            Put(face,new Border{Background=powerWash,IsHitTestVisible=false});
        }
        Put(face,body);
        AutomationProperties.SetName(card,"电源菜单");
        foreach(var item in PowerOptions()){
            if(item==PowerItem.Settings && powerRows.Count>0)
                Put(body,Pad(new Border{Background=Line,Height=1},6,4,6,4));
            var (symbol,text)=PowerLabel(item);
            var button=Put(body,Btn(Label(symbol,text),text,()=>ChoosePower(item),0,38));
            button.ToolTip=null;
            powerRows.Add(button);
        }
        powerLayer.Visibility=Visibility.Visible;
        if(PanelEntrance.Enabled(MotionEnabled)){
            var move=new TranslateTransform();
            card.RenderTransform=move;
            move.BeginAnimation(TranslateTransform.YProperty,new DoubleAnimation(9,0,TimeSpan.FromMilliseconds(145)){
                EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut}});
            card.BeginAnimation(OpacityProperty,new DoubleAnimation(.5,1,TimeSpan.FromMilliseconds(110)));
        }
        // Keep focus on the anchor until an explicit navigation action.
        // A held Enter on the anchor must never select a power command.
        powerAnchor?.Focus();
    }
    bool PowerKey(Key key,bool repeat){
        if(!PowerOpen)return false;
        if(key==Key.Escape){ClosePower(true);return true;}
        if(key is Key.Enter or Key.Space)return repeat;
        int pos=powerRows.FindIndex(b=>b.IsKeyboardFocusWithin);
        int n=powerRows.Count;
        switch(key){
            case Key.Home:pos=0;break;
            case Key.End:pos=n-1;break;
            case Key.Tab when Keyboard.Modifiers.HasFlag(ModifierKeys.Shift):
            case Key.Up:pos=pos<=0?n-1:pos-1;break;
            case Key.Tab:case Key.Down:pos=(pos+1)%n;break;
            default:return false;
        }
        powerRows[pos].Focus();return true;
    }
    static string[]? PowerArgs(PowerItem action)=>action switch{
        PowerItem.Shutdown=>["/s","/t","0"],
        PowerItem.Restart=>["/r","/t","0"],
        PowerItem.Hibernate=>["/h"],
        _=>null
    };
    static async Task<bool> RequestPower(PowerItem action){
        if(action==PowerItem.Lock)return LockWorkStation();
        if(action==PowerItem.Sleep)return await Task.Run(()=>SetSuspendState(0,0,0)!=0);
        var args=PowerArgs(action);
        if(args==null)return false;
        var info=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"shutdown.exe")){
            UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Environment.SystemDirectory
        };
        foreach(var arg in args)info.ArgumentList.Add(arg);
        using var request=Process.Start(info);
        if(request==null)return false;
        await request.WaitForExitAsync();
        return request.ExitCode==0;
    }
    async void ChoosePower(PowerItem action){
        if(!PowerOpen||!IsVisible||dead||IsDismissing||powerBusy)return;
        ClosePower(false);
        if(!PowerOptions().Contains(action)){Note("此电源选项当前不可用");return;}
        if(action==PowerItem.Settings){Open("ms-settings:powersleep");return;}
        powerBusy=true;
        try{
            if(await RequestPower(action)){if(!dead)Dismiss();}
            else if(!dead)Note("Windows 未接受请求，请在系统电源菜单中重试");
        }catch(Exception){if(!dead)Note("操作未完成，请按 Ctrl + Esc 打开系统开始菜单");}
        finally{powerBusy=false;}
    }
}
