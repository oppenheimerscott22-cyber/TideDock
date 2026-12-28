using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TideDock.Native;
using Windows.Devices.Radios;

namespace TideDock.Views;

internal sealed partial class TideQuick {
    Grid? detail;
    int? pendingLight,pendingVolume;
    bool writingLight,writingVolume;
    long lightEdit,volumeEdit;
    bool Live=>!closed && window.IsVisible && !window.Retiring;

    void Refresh(){
        if(!Live)return;
        long now=Environment.TickCount64;
        if(now>=showUntil)toast.Visibility=Visibility.Collapsed;
        if(now>=nextRefresh && !sampling)_=Sample(now);
    }
    static bool CaptionRunning(){
        foreach(var p in Process.GetProcessesByName("LiveCaptions"))
            using(p)if(p.MainWindowHandle!=0)return true;
        return false;
    }
    async Task Sample(long now,bool prime=false){
        sampling=true;nextRefresh=now+560;
        try{
            var power=DockSystemZone.QuickPower();
            linkStatus.Text=DockSystemZone.WiredStatus;
            battery.Text=power.Level>=0?power.Level+"%":"电源";
            int step=power.Level/10;
            batterySymbol.Text=power.Level<0?"\uE945":char.ConvertFromUtf32(
                power.Ac?step switch{10=>0xEA93,9=>0xE83E,_=>0xE85A+step}:
                step==10?0xE83F:0xE850+step);
            var beforeAudio=volumeEdit;var beforeLight=lightEdit;
            var read=await Task.Run(()=>(Audio:DockSystemZone.QuickAudio(),Light:DockSystemZone.QuickBrightness(),
                Flight:QuickDevices.Airplane(),Captions:CaptionRunning()));
            if(closed || (!prime && !Live))return;
            syncing=true;
            if(!writingVolume && beforeAudio==volumeEdit && !volume.IsMouseCaptureWithin){
                var audio=read.Audio;
                volume.IsEnabled=audio.Level>=0;
                if(audio.Level>=0){
                    volume.Value=audio.Level;muted=audio.Muted;
                    volumeIcon.Text=muted?"\uE74F":audio.Level switch{0=>"\uE992",<=33=>"\uE993",<=66=>"\uE994",_=>"\uE995"};
                }
            }
            if(!writingLight && beforeLight==lightEdit && !light.IsMouseCaptureWithin){
                light.IsEnabled=read.Light is >=0 and <=100;
                if(light.IsEnabled)light.Value=read.Light;else light.ToolTip="显示器未提供亮度调节";
            }
            syncing=false;
            captions=read.Captions;
            if(!changing){flight=read.Flight;States();}
            if(now>=nextRadios && !changing){
                nextRadios=now+2400;
                var state=await Task.Run(QuickDevices.Read).WaitAsync(TimeSpan.FromSeconds(3));
                if(closed || (!prime && !Live) || changing)return;
                wifi=state.Wifi;bt=state.Bluetooth;network=state.Network;device=state.Device;
                States();
            }
        }catch(Exception e){App.Log("quick sample "+e.GetType().Name);}
        finally{sampling=false;syncing=false;}
    }
    // Slider input is the only write path. Coalesce drag updates per device;
    // sampling, page changes and showing the window never write a setting.
    async void WriteLight(int value){
        pendingLight=value;++lightEdit;
        if(writingLight)return;
        writingLight=true;
        try{
            while(pendingLight is int target){
                pendingLight=null;
                int applied=await Task.Run(()=>DockSystemZone.QuickBrightness(target));
                if(applied<0){Note("此屏幕的亮度调节不可用");break;}
                if(pendingLight!=null)await Task.Delay(45);
            }
        }catch{Note("亮度调节未完成");}
        finally{writingLight=false;nextRefresh=0;}
    }
    async void WriteVolume(int value){
        pendingVolume=value;++volumeEdit;
        if(writingVolume)return;
        writingVolume=true;
        try{
            while(pendingVolume is int target){
                pendingVolume=null;
                var audio=await Task.Run(()=>DockSystemZone.QuickAudio(target));
                if(audio.Level<0){Note("没有可用的音频设备");break;}
                muted=audio.Muted;
                if(pendingVolume!=null)await Task.Delay(20);
            }
        }catch{Note("音量调节未完成");}
        finally{writingVolume=false;nextRefresh=0;}
    }
    void ToggleMute(){
        if(writingVolume || !volume.IsEnabled)return;
        ++volumeEdit;
        var actual=DockSystemZone.QuickAudio(mute:!muted);
        if(actual.Level<0)Note("没有可用的音频设备");
        else{muted=actual.Muted;volumeIcon.Text=muted?"\uE74F":"\uE767";}
        nextRefresh=0;
    }
    async void Switch(int id){
        if(changing)return;
        bool? before=id==0?wifi:id==1?bt:flight;
        if(before==null){
            Settings(id==0?"network-wifi":id==1?"bluetooth":"network-airplanemode");return;
        }
        changing=true;States();
        try{
            bool desired=!before.Value;
            if(id==2){
                flight=await Task.Run(()=>QuickDevices.Airplane(desired));
                if(flight!=desired){await Task.Delay(350);flight=await Task.Run(()=>QuickDevices.Airplane());}
                if(flight!=desired)Note("飞行模式未更改，请右键打开系统设置");
            }else{
                bool ok=await QuickDevices.RadioSwitch(id==0?RadioKind.WiFi:RadioKind.Bluetooth,desired);
                if(ok){if(id==0)wifi=desired;else bt=desired;}
                else Note("系统未切换无线设备，请右键打开设置");
            }
        }catch{Note("本次切换未完成");}
        finally{changing=false;nextRefresh=nextRadios=0;if(Live)States();}
    }
    void Launch(string uri){
        try{
            if(uri.StartsWith("ms-settings:",StringComparison.OrdinalIgnoreCase))ShellAdapter.SettingsOpening();
            using var task=Process.Start(new ProcessStartInfo(uri){UseShellExecute=true});
            window.Retreat();
        }catch{Note("系统未能打开这个入口");}
    }
    void Settings(string name)=>Launch("ms-settings:"+name);
    [StructLayout(LayoutKind.Explicit,Size=40)]
    struct KeyEvent {
        [FieldOffset(0)]public int type;
        [FieldOffset(8)]public ushort vk;
        [FieldOffset(12)]public int flags;
    }
    [DllImport("user32.dll")]static extern uint SendInput(uint count,KeyEvent[] keys,int size);
    [DllImport("user32.dll")]static extern short GetAsyncKeyState(int key);
    void Chord(ushort key,bool ctrl=false){
        if(!window.IsActive || new[]{0x10,0x11,0x12,0x5B,0x5C}.Any(k=>GetAsyncKeyState(k)<0)){
            Note("请松开组合键后再试");return;
        }
        ushort[] vk=ctrl?[0x5B,0x11,key]:[0x5B,key];
        var batch=vk.Select(v=>new KeyEvent{type=1,vk=v,flags=v==0x5B?1:0})
            .Concat(vk.Reverse().Select(v=>new KeyEvent{type=1,vk=v,flags=v==0x5B?3:2})).ToArray();
        if(SendInput((uint)batch.Length,batch,40)==batch.Length)window.Retreat();
        else Note("系统快捷键未响应");
    }
    void Caption(){
        if(captions){
            foreach(var p in Process.GetProcessesByName("LiveCaptions"))
                using(p)if(p.MainWindowHandle!=0 && p.CloseMainWindow()){nextRefresh=0;return;}
        }
        Chord(0x4C,true);
    }
    void BackHome(){
        if(detail!=null)root.Children.Remove(detail);
        home.Visibility=Visibility.Visible;detail=null;
    }
    StackPanel Subpage(string heading){
        BackHome();
        home.Visibility=Visibility.Collapsed;
        detail=new Grid();
        root.Children.Insert(1,detail);
        // The same glass and rim stay alive across pages. The title row
        // and detail rows have their own ink, not a background overlay.
        var body=new StackPanel{Margin=new(16,12,16,14)};
        detail.Children.Add(body);
        var row=new StackPanel{Orientation=Orientation.Horizontal};
        var back=Button(Icon("\uE72B"),"返回快速设置",BackHome,tone[0]);back.Width=38;back.Height=38;
        row.Children.Add(back);
        var title=Text(heading,15);title.FontWeight=FontWeights.SemiBold;title.Foreground=tone[1];
        title.Margin=new(9,0,0,0);row.Children.Add(title);body.Children.Add(row);
        return body;
    }
    void Item(Panel list,string icon,string caption,Action run,int n){
        var content=new Grid{Width=292};
        var left=Icon(icon);left.HorizontalAlignment=HorizontalAlignment.Left;content.Children.Add(left);
        var name=Text(caption,14);name.Margin=new(34,0,22,0);name.TextAlignment=TextAlignment.Left;content.Children.Add(name);
        var right=Icon("\uE76C",11);right.HorizontalAlignment=HorizontalAlignment.Right;content.Children.Add(right);
        var b=Button(content,caption,run,tone[Math.Min(19,4+n*3)]);
        b.Height=46;b.Margin=new(0,6,0,0);b.Background=Back;b.BorderBrush=Edge;b.BorderThickness=new(1);
        list.Children.Add(b);
    }
    void Accessibility(){
        var body=Subpage("辅助功能");
        Item(body,"\uE71E","放大镜",()=>Chord(0xBB),0);
        Item(body,"\uE8D6","讲述人",()=>Chord(0x0D,true),1);
        Item(body,"\uE765","屏幕键盘",()=>Chord(0x4F,true),2);
        Item(body,"\uE7E6","颜色筛选器",()=>Settings("easeofaccess-colorfilter"),3);
        Item(body,"\uE790","对比度主题",()=>Settings("easeofaccess-highcontrast"),4);
        Item(body,"\uE713","更多辅助功能设置",()=>Settings("easeofaccess"),5);
    }
    async void Bluetooth(){
        var body=Subpage("蓝牙设备");
        var currentPage=detail;
        Item(body,"\uE702",bt==true?"蓝牙已开启 · 点击关闭":"蓝牙 · 点击开启",()=>{BackHome();Switch(1);},0);
        var devices=new StackPanel();
        var list=new ScrollViewer{Height=210,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Content=devices};
        body.Children.Add(list);
        Item(body,"\uE713","添加或管理蓝牙设备",()=>Settings("bluetooth"),5);
        var waiting=Text(bt==true?"正在读取已配对设备…":"蓝牙已关闭");
        waiting.Foreground=tone[10];waiting.Margin=new(0,24,0,0);devices.Children.Add(waiting);
        if(bt!=true)return;
        var paired=await QuickDevices.Paired();
        if(!Live || currentPage!=detail)return;
        if(paired.Length==0){waiting.Text="暂无可列出的已配对设备";return;}
        devices.Children.Clear();
        int n=1;
        foreach(var label in paired)Item(devices,"\uE702",label+(label==device?" · 已连接":" · 已配对"),()=>Settings("bluetooth"),n++);
    }
}
