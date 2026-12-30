using System.IO;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using AI_Island.Native;
using System.Net;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AI_Island.Services;
using QRCoder;
namespace AI_Island.Views;

public partial class IslandWindow {
    LinkWindow? _link;
    internal void OpenLink(){
        if(_link==null){
            var w=_link=new LinkWindow(this,path=>{_shelf.Add([path]);ShelfChanged();},()=>{if(!_glassClosed)RefreshFlow();});
            w.Closed+=(_,_)=>{_link=null;if(!_glassClosed)RefreshFlow();};
            RefreshFlow();
        }
        _link.RevealLink();
    }
}
internal sealed class LinkWindow:Window {
    readonly TideLink link=new();
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(1)};
    readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap};
    readonly TextBox incoming=new(){IsReadOnly=true,MaxHeight=80,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    readonly StackPanel setup=new(),tools=new(){Visibility=Visibility.Collapsed};
    readonly Action<string> saved;
    readonly Action refresh;
    Task? starting;
    bool done;
    internal string Summary=>link.Pending!=null?"待保存文件":link.ReceivedText!=""?"收到文字":link.Paired?"拖入发送":"等待配对";
    bool handling,closing;
    int transition;
    internal void RevealLink(){
        if(done)return;
        if(closing){
            ++transition;closing=false;IsHitTestVisible=true;
            ((Border)Content).BeginAnimation(OpacityProperty,null);
        }
        WindowState=WindowState.Normal;
        if(!IsVisible)Show();
        Activate();
    }
    Button Btn(Panel p,string label,Action click){
        var b=new Button{Content=label,Margin=new Thickness(3),Padding=new Thickness(6,4,6,4),Height=40,FontSize=13,FontWeight=FontWeights.SemiBold};
        b.SetResourceReference(StyleProperty,"MacButtonStyle");
        b.Click+=(_,_)=>{try{handling=true;click();}catch(Exception ex){MessageBox.Show(this,ex.Message,"潮汐互联");}finally{handling=false;}};
        p.Children.Add(b);return b;
    }
    void Note(string message){status.Text=message;incoming.Text=link.ReceivedText;refresh();}
    internal void OfferFiles(string[] paths){
        if(!link.Paired||paths.Length!=1){Note("配对后一次拖入一个文件");return;}
        var f=new FileInfo(paths[0]);
        if(!f.Exists||f.Length is <=0 or >TideLink.Max||f.Attributes.HasFlag(FileAttributes.ReparsePoint)){Note("请选择 64 MiB 以内的非空普通文件");return;}
        if(MessageBox.Show(this,"允许已配对手机本次下载 "+f.Name+"？","潮汐互联",MessageBoxButton.YesNo)!=MessageBoxResult.Yes||!link.Paired)return;
        link.Outgoing=new(f.FullName,f.Name,f.Length,f.LastWriteTimeUtc);Note("已分享："+f.Name);
    }
    void Save(){
        if(link.Pending is not {} tmp)return;
        var name=link.IncomingName;
        if(Path.GetExtension(name).ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg" or ".webp" or ".heic" or ".mp4" or ".mov" or ".txt" or ".pdf"))name+=".download";
        var dlg=new Microsoft.Win32.SaveFileDialog{FileName=name,Title="另存为新文件 · 不覆盖已有文件"};
        if(dlg.ShowDialog(this)!=true||link.Pending!=tmp)return;
        File.Copy(tmp,dlg.FileName,false);
        try{File.WriteAllText(dlg.FileName+":Zone.Identifier","[ZoneTransfer]\r\nZoneId=3\r\n");}catch{}
        link.Clear();saved(dlg.FileName);Note("已保存并加入暂存");
    }
    internal LinkWindow(IslandWindow anchor,Action<string> save,Action update){
        saved=save;refresh=update;
        Title="潮汐互联";WindowStyle=WindowStyle.None;AllowsTransparency=true;
        Background=System.Windows.Media.Brushes.Transparent;ShowInTaskbar=false;
        WindowStartupLocation=WindowStartupLocation.Manual;ResizeMode=ResizeMode.NoResize;
        Topmost=true;UseLayoutRounding=true;SnapsToDevicePixels=true;
        SetResourceReference(ForegroundProperty,"InkText");
        var p=new StackPanel{Margin=new Thickness(20)};
        var shell=new Border{CornerRadius=new CornerRadius(22),BorderThickness=new Thickness(1),Child=GlassDrag.GlassScroll(p,true)};
        Content=shell;
        bool moved=false;
        GlassDrag.Attach(this,()=>moved=true);
        void Follow(object? sender,EventArgs e){
            if(moved||closing||!Win32.GetWindowRect(new WindowInteropHelper(anchor).Handle,out var box))return;
            var screen=IslandScreen.Primary();
            Width=Math.Min(464,Math.Max(1,screen.Width-12));
            Height=Math.Min(link.Joined||starting!=null?660:390,Math.Max(1,screen.Height-90));
            screen.Position(this,screen.Below(anchor.MainCenter(box,screen),box.Top,box.Bottom,Width,Height));
        }
        anchor.LocationChanged+=Follow;anchor.SizeChanged+=Follow;
        SourceInitialized+=Follow;
        Closed+=(_,_)=>{closing=true;anchor.LocationChanged-=Follow;anchor.SizeChanged-=Follow;};
        bool waitingMobile=false;
        IsVisibleChanged+=(_,_)=>{
            if(!IsVisible)return;
            Follow(null,EventArgs.Empty);
            shell.BeginAnimation(OpacityProperty,new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(180)));
        };
        void Retract(){
            if(closing)return;
            if(!IsVisible||done)return;
            int ticket=++transition;
            closing=true;IsHitTestVisible=false;
            var fade=new DoubleAnimation(0,TimeSpan.FromMilliseconds(150));
            fade.Completed+=(_,_)=>{
                if(ticket!=transition||done||!IsVisible)return;
                if(waitingMobile||link.Joined||starting!=null||link.Pending!=null){
                    Hide();closing=false;IsHitTestVisible=true;
                }else Close();
            };
            shell.BeginAnimation(OpacityProperty,fade);
        }
        PreviewKeyDown+=(_,e)=>{if(e.Key==System.Windows.Input.Key.Escape)Retract();};
        void Fold(){if(IsLoaded&&!handling)Retract();}
        GlassDrag.ClickAway(this,Fold);
        GlassDrag.FoldOnDeactivate(this,Fold);
        p.Children.Add(new TextBlock{Text="潮汐互联",FontSize=23,Margin=new Thickness(0,0,0,10)});
        var device=new TextBlock{Margin=new Thickness(4,0,0,6),FontSize=15};
        var actions=new WrapPanel();
        p.Children.Add(device);p.Children.Add(actions);
        var updatePhoneTask=PhonePulse.Panel(p);
        var invite=Btn(actions,"邀请手机",()=>{LinkSession.Change("invite");Note("请在手机上接受邀请，2 分钟内有效。");});
        var allow=Btn(actions,"接受连接",()=>{
            if(MessageBox.Show(this,"允许已配对手机同步互联文件夹和共享记忆，最长 8 小时？","潮汐互联",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes)LinkSession.Change("accept");
        });
        var cancel=Btn(actions,"取消邀请",()=>{LinkSession.Change("cancel");Note("已取消");});
        var disconnect=Btn(actions,"断开连接",()=>{LinkSession.Change("disconnect");Close();});
        Btn(actions,"设备与权限",()=>{SuiteLink.ManagePhone();Retract();});
        var folders=new System.Windows.Controls.Primitives.UniformGrid{Columns=3};p.Children.Add(folders);
        void Browse(string folder)=>System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(TideLink.Folder(folder)){UseShellExecute=true});
        Btn(folders,"互传文件",()=>Browse("Files"));
        Btn(folders,"共享记忆",()=>Browse("Memory"));
        Btn(folders,"查看接收的对话",()=>Browse("History"));
        p.Children.Add(status);p.Children.Add(setup);p.Children.Add(tools);
        var ips=new ComboBox{ItemsSource=TideLink.Addresses().ToArray(),SelectedIndex=0,Margin=new Thickness(0,10,0,8)};
        var local=new StackPanel{Visibility=Visibility.Collapsed};
        Btn(setup,"离线备用 · 仅限浏览器",()=>{local.Visibility=local.Visibility==Visibility.Visible?Visibility.Collapsed:Visibility.Visible;Height=Math.Min(local.Visibility==Visibility.Visible?660:390,Math.Max(1,IslandScreen.Primary().Height-90));});
        setup.Children.Add(local);
        local.Children.Add(ips);
        local.Children.Add(new TextBlock{Text="无需更换已配对手机。仅在可信局域网使用，核对证书指纹，30 分钟后自动断开。",TextWrapping=TextWrapping.Wrap});
        Note("首次使用请点击「设备与权限」配对。");
        var start=Btn(local,"生成离线配对码",()=>{});
        var qr=new Image{Width=230,Height=230};
        local.Children.Add(qr);
        var fingerprint=new TextBlock{TextWrapping=TextWrapping.Wrap};local.Children.Add(fingerprint);
        var accept=Btn(local,"手机配对码一致 · 允许",()=>{if(link.Accept()){setup.Visibility=Visibility.Collapsed;tools.Visibility=Visibility.Visible;Note("已连接 · 文件可拖到接力胶囊");}});
        accept.IsEnabled=false;
        link.Notify=m=>Dispatcher.InvokeAsync(()=>{if(!done){Note(m);accept.IsEnabled=link.Pin!="";}});
        link.Control=dir=>Dispatcher.InvokeAsync(async ()=>link.Paired&&link.MediaAccess&&IslandMedia.LyricTrack is {} song && await IslandMedia.Control(song,dir)).Task.Unwrap();
        start.Click+=async (_,_)=>{
            if(ips.SelectedItem is not IPAddress address){Note("未找到局域网地址");return;}
            actions.Visibility=Visibility.Collapsed;device.Text="局域网备用连接";
            start.IsEnabled=ips.IsEnabled=false;
            try{
                starting=Task.Run(()=>link.Start(address));await starting;if(done)return;
                using var code=QRCodeGenerator.GenerateQrCode(link.Url,QRCodeGenerator.ECCLevel.M);
                using var png=new PngByteQRCode(code);
                using var ms=new MemoryStream(png.GetGraphic(6));
                var bmp=new BitmapImage();bmp.BeginInit();bmp.CacheOption=BitmapCacheOption.OnLoad;bmp.StreamSource=ms;bmp.EndInit();bmp.Freeze();qr.Source=bmp;
                fingerprint.Text="SHA-256  "+link.Fingerprint;
                timer.Start();
            }catch(Exception ex){if(!done){MessageBox.Show(this,ex.GetBaseException().Message,"接力启动失败");Close();}}
        };
        var mobile=new StackPanel{Margin=new Thickness(3,6,3,8),Visibility=Visibility.Collapsed};
        tools.Children.Add(mobile);
        mobile.Children.Add(new TextBlock{Text="手机 DSH",FontSize=16});
        var prompt=new TextBox{MaxLength=300,MinHeight=42,MaxHeight=86,TextWrapping=TextWrapping.Wrap};
        mobile.Children.Add(prompt);
        var reply=new TextBox{IsReadOnly=true,Text="输入任务，在手机上确认后运行。",TextWrapping=TextWrapping.Wrap,MaxHeight=140,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        var buttons=new System.Windows.Controls.Primitives.UniformGrid{Columns=2};mobile.Children.Add(buttons);
        var send=Btn(buttons,"发送给手机",()=>{link.SendMobile(prompt.Text.Trim());waitingMobile=true;reply.Text="等待手机确认 · 可收起，稍后回来查看";});
        Btn(buttons,"停止等待",()=>{link.CancelMobile();waitingMobile=false;reply.Text="停止接收，已启动的任务仍在手机运行。";});
        mobile.Children.Add(reply);
        tools.Children.Add(new TextBlock{Text="临时传输 · 关闭面板后停止分享",Margin=new Thickness(4,10,4,5)});
        var row=new System.Windows.Controls.Primitives.UniformGrid{Columns=2};tools.Children.Add(row);
        Btn(row,"选择发送文件",()=>{var dlg=new Microsoft.Win32.OpenFileDialog();if(dlg.ShowDialog(this)==true)OfferFiles([dlg.FileName]);});
        Btn(row,"撤回文件",()=>{link.Outgoing=null;Note("文件已撤回");});
        Btn(row,"另存手机文件",Save);Btn(row,"移出列表",()=>{link.Clear();Note("已移出列表");});
        tools.Children.Add(incoming);
        Btn(tools,"复制手机文字",()=>{if(incoming.Text!="")Clipboard.SetText(incoming.Text);});
        var draft=new TextBox{Height=72,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,MaxLength=8192};tools.Children.Add(draft);
        foreach(var field in new[]{prompt,reply,draft,incoming})field.SetResourceReference(StyleProperty,"LinkField");
        Btn(tools,"发给手机 · 留空撤回文字",()=>{link.OutText=draft.Text;Note("文字已更新");});
        var saveMemo=Btn(tools,"将上方文字共享为记忆",()=>{
            var t=draft.Text.Trim();if(!link.Joined||t==""){Note("请连接手机并输入文字");return;}
            if(MessageBox.Show(this,"保存到共享记忆，并允许配对手机同步？","共享记忆",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes||!link.Joined)return;
            File.WriteAllText(Path.Combine(TideLink.Folder("Memory"),"desktop-"+Guid.NewGuid().ToString("N")+".md"),t);Note("已保存到共享记忆");
        });
        saveMemo.Visibility=Visibility.Collapsed;
        foreach(var title in new[]{"允许手机控制音乐","允许查看内存和磁盘余量"}){
            var c=new CheckBox{Content=title,Margin=new Thickness(4,8,0,6),VerticalContentAlignment=VerticalAlignment.Center};
            c.SetResourceReference(ForegroundProperty,InkTheme.KeyText);c.Click+=(_,_)=>{if(title.Contains("音乐"))link.MediaAccess=c.IsChecked==true;else link.StatsAccess=c.IsChecked==true;};tools.Children.Add(c);
        }
        Btn(p,"收起",Retract);
        AllowDrop=true;PreviewDrop+=(_,e)=>{e.Handled=true;try{if(e.Data.GetData(DataFormats.FileDrop) is string[] paths)OfferFiles(paths);}catch{Note("文件不可用");}};
        void Tick(){
            updatePhoneTask();
            if(starting!=null){if(link.Expired)Close();return;}
            try{
                bool before=link.Joined;
                link.Poll();
                var state=LinkSession.Connection();
                if(device.Text!=state){
                    device.Text=state;
                    if(IsLoaded&&!moved)Follow(null,EventArgs.Empty);
                    invite.Visibility=state=="已配对"?Visibility.Visible:Visibility.Collapsed;
                    allow.Visibility=state=="手机请求连接"?Visibility.Visible:Visibility.Collapsed;
                    cancel.Visibility=state is "手机请求连接" or "等待手机接受"?Visibility.Visible:Visibility.Collapsed;
                    cancel.Content=state=="手机请求连接"?"拒绝":"取消邀请";
                    disconnect.Visibility=saveMemo.Visibility=link.Joined?Visibility.Visible:Visibility.Collapsed;
                    if(!link.Joined)status.Text=state=="未配对"?"首次使用请点击「设备与权限」配对。":state=="等待手机接受"?"请在手机上接受邀请，2 分钟内有效。":"连接后可互传文件、文字和共享记忆。";
                }
                if(before&&!link.Joined){Close();return;}
                if(link.Joined){mobile.Visibility=Visibility.Visible;if(link.MobileReply() is {} response){waitingMobile=false;reply.Text=response;}setup.Visibility=Visibility.Collapsed;tools.Visibility=Visibility.Visible;}
            }catch(IOException){}catch(UnauthorizedAccessException){status.Text="无法访问互联目录";}
        }
        timer.Tick+=(_,_)=>Tick();
        // A preloaded, never displayed view must not poll or detach a live transfer.
        Loaded+=(_,_)=>{if(!done&&!timer.IsEnabled){timer.Start();Tick();}};
        Closed+=async (_,_)=>{
            done=true;
            if(!timer.IsEnabled && starting==null)return;
            timer.Stop();
            try{if(starting!=null)await starting;}catch{}
            try{await link.DisposeAsync();}catch{}
        };
    }
}
