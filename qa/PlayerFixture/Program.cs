using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Threading;
using Forms=System.Windows.Forms;
using System.Windows.Forms.Integration;

// Real out-of-process UIA, fake metadata. No audio session, service, user
// library, network, or credentials. Never register a startup or shell handler.
static class TransportFixture {
    sealed class Shell:Forms.Form {
        protected override bool ShowWithoutActivation=>true;
    }
    [DllImport("user32")]static extern bool ShowWindow(nint h,int mode);
    [DllImport("user32")]static extern bool IsIconic(nint h);
    [DllImport("user32")]static extern bool IsWindowVisible(nint h);
    [STAThread] static void Main(string[] args){
        if(args.Length!=4 || !Guid.TryParseExact(args[3],"N",out _))return;
        string app=args[0],mode=args[1],label=args[2].Replace("_"," "),key=args[3];
        string file=Path.Combine(AppContext.BaseDirectory,key);
        const string title="TideFixture - Ж / 夏",artist="Écho";
        string caption=mode is "metadata" or "wrong" ? label : title+" - "+artist+" - "+label;
        var bar=new StackPanel{Orientation=Orientation.Horizontal,Height=44};
        var host=new GroupBox{Content=bar,VerticalAlignment=app=="AppleMusic"?VerticalAlignment.Top:VerticalAlignment.Bottom,
            BorderThickness=new Thickness(0),Padding=new Thickness(0)};
        AutomationProperties.SetName(host,"播放控制");
        var (add,remove)=app switch{
            "QQMusic"=>("添加到“我喜欢” (Ctrl+L)","从“我喜欢”中移除"),
            "Spotify"=>("Add to Liked Songs","Remove from Liked Songs"),
            "AppleMusic"=>("Favorite","Undo Favorite"),
            "KuGou"=>("收藏这首歌","取消收藏这首歌"),
            "KwMusic"=>("我喜欢","取消我喜欢"),
            "SodaMusic"=>("喜欢这首歌","取消喜欢这首歌"),
            "MiguMusic"=>("喜欢歌曲","取消喜欢歌曲"),
            "Deezer"=>("Add to my favorite tracks","Remove from my favorite tracks"),
            "TIDAL"=>("Add to Favorites","Remove from Favorites"),
            _=>("Like","Unlike")
        };
        int count=0;
        bool liked=false;
        bar.Children.Add(new TextBlock{Text=title,VerticalAlignment=VerticalAlignment.Center,Width=160});
        bar.Children.Add(new TextBlock{Text=mode=="wrong"?"Not the artist":artist,VerticalAlignment=VerticalAlignment.Center,Width=100});
        foreach(string keyName in new[]{"上一首","暂停","下一首"}){
            var b=new Button{Content=keyName,Width=85};
            b.Click+=(_,_)=>File.WriteAllText(file+".unexpected","transport");
            bar.Children.Add(b);
        }
        bool toggle=mode is "direct" or "layered";
        ButtonBase heart=toggle?new ToggleButton():new Button();
        heart.Content=mode=="unsupported"?"喜欢这张专辑":add;
        heart.Width=200;
        if(mode=="conflict")AutomationProperties.SetHelpText(heart,remove);
        if(mode=="disabled")heart.IsEnabled=false;
        Action<string> changeTitle=delegate{};
        void Change(object sender,RoutedEventArgs e){
            count++;
            if(mode!="uncertain")liked=!liked;
            if(!toggle)heart.Content=liked?remove:add;
            if(mode=="skip")changeTitle("New song - New artist");
            File.WriteAllText(file+".state",count+":"+liked);
        }
        if(heart is ToggleButton t){t.Checked+=Change;t.Unchecked+=Change;}
        else heart.Click+=Change;
        bar.Children.Add(heart);
        if(mode=="duplicate"){
            var b=new Button{Content="喜欢",Width=100};
            b.Click+=(_,_)=>File.WriteAllText(file+".unexpected","duplicate");
            bar.Children.Add(b);
        }
        // Some players remove their transport altogether when minimized.
        void Started(nint h,Action close){
            if(!IsIconic(h) || !IsWindowVisible(h))ShowWindow(h,7);
            File.WriteAllText(file+".state","0:False");
            File.WriteAllText(file+".ready",h.ToString());
            long until=Environment.TickCount64+45000;
            var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(60)};
            timer.Tick+=(_,_)=>{
                if(Environment.TickCount64>until || File.Exists(file+".exit")){timer.Stop();close();}
            };
            timer.Start();
        }
        if(mode is "direct" or "layered" or "blocked"){
            // WPF's non-transparent top-level rejects WS_EX_LAYERED. The
            // named toolbar can still operate in-place, but never restore it.
            var window=new Window{
                Width=1050,Height=620,Left=50,Top=100,WindowStyle=WindowStyle.None,
                WindowStartupLocation=WindowStartupLocation.Manual,ShowInTaskbar=false,
                WindowState=WindowState.Minimized,ShowActivated=false,Content=host,Title=caption,AllowsTransparency=mode=="layered"
            };
            if(mode=="blocked")host.Visibility=Visibility.Collapsed;
            var loop=new Application();
            loop.Startup+=(_,_)=>{
                window.Show();Started(new WindowInteropHelper(window).Handle,window.Close);
            };
            loop.Run();
        }else{
            // The transport is laid out in WPF DIPs; WinForms sizes the host in pixels.
            // Keep the last button (including the duplicate case) inside the fixture at high desktop scaling.
            int width=Math.Max(1050,(int)Math.Ceiling(1050*System.Windows.Media.VisualTreeHelper.GetDpi(bar).DpiScaleX));
            using var form=new Shell{Width=width,Height=620,Left=50,Top=100,StartPosition=Forms.FormStartPosition.Manual,
                WindowState=Forms.FormWindowState.Minimized,ShowInTaskbar=false,Text=caption};
            var grid=new Grid();
            grid.Children.Add(host);
            var element=new ElementHost{Dock=Forms.DockStyle.Fill,Child=grid};
            form.Controls.Add(element);
            changeTitle=s=>form.Text=s;
            void Layout()=>host.Visibility=IsIconic(form.Handle)?Visibility.Collapsed:Visibility.Visible;
            form.Resize+=(_,_)=>Layout();
            form.Shown+=(_,_)=>{Started(form.Handle,form.Close);Layout();};
            Forms.Application.Run(form);
        }
    }
}
