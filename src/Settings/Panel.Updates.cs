using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace TidePanel;

sealed partial class Panel {
    static string ProductVersion=>typeof(Panel).Assembly.GetName().Version!.ToString(3);
#if TIDE_DEVELOPMENT
    static string DisplayVersion=>ProductVersion+" 开发版";
#else
    static string DisplayVersion=>ProductVersion;
#endif
    JsonElement update;
    Action? updateView;
    void SyncUpdates()=>updateView?.Invoke();
    void Updates(){
#if TIDE_DEVELOPMENT
        var build=System.Diagnostics.FileVersionInfo.GetVersionInfo(typeof(Panel).Assembly.Location).ProductVersion?.Split('+')[0];
        Card("\uE895","开发通道 · "+build,"本机源码保存后自动编译，成功后重启。正式版更新不会覆盖此目录。",new HyperlinkButton{Content="查看正式版",NavigateUri=new Uri("https://github.com/oppenheimerscott22-cyber/TideDock/releases")});
#else
        string target="";
        var channels=new[]{"auto","cn","github"};
        var selector=new ComboBox{ItemsSource=new[]{"自动选择","国内镜像 · CNB 优先","GitHub 官方源优先"},MinWidth=190};
        bool syncing=false;
        selector.SelectionChanged+=(_,_)=>{if(!syncing && selector.SelectedIndex>=0)Send("releaseChannel",channels[selector.SelectedIndex]);};
        Card("\uE774","更新来源","自动模式比较两端版本。优先源不可用时切换备用源，使用同一签名清单和 SHA-256 校验。",selector);
        var check=ActionButton("检查更新","checkRelease");
        var body=new StackPanel{Spacing=10,Margin=new Thickness(36,6,0,2)};
        var state=Text("",14);
        var next=Text("",16);next.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;
        var notes=Text("",14);notes.IsTextSelectionEnabled=true;
        var details=new ScrollViewer{
            MaxHeight=185,Content=notes,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,HorizontalScrollMode=ScrollMode.Disabled
        };
        var progress=new ProgressBar{Minimum=0,Maximum=100,HorizontalAlignment=HorizontalAlignment.Stretch};
        var actions=new StackPanel{Orientation=Orientation.Horizontal,Spacing=8};
        var install=new Button{Content="下载并安装",Style=(Style)Application.Current.Resources["AccentButtonStyle"]};
        var skip=new Button();
        var cancel=ActionButton("取消下载","cancelRelease");
        install.Click+=(_,_)=>Send("installRelease",target);
        skip.Click+=(_,_)=>Send("ignoreRelease",target);
        var releases=new HyperlinkButton{Content="发布页",NavigateUri=new Uri("https://github.com/oppenheimerscott22-cyber/TideDock/releases/latest")};
        foreach(var child in new UIElement[]{install,skip,cancel,releases})actions.Children.Add(child);
        foreach(var child in new UIElement[]{state,next,details,progress,actions})body.Children.Add(child);
        Card("\uE895","版本更新","点击安装后校验 SHA-256，覆盖安装并重启潮汐桌面，保留本机设置。",check,body);
        Option("\uE72C","启动时检查更新","启动后在后台检查正式版，由顶部智能岛提醒。不会自动下载安装包。");
        updateView=()=>{
            if(update.ValueKind!=JsonValueKind.Object)return;
            target=update.GetProperty("version").GetString()??"";
            bool busy=update.GetProperty("busy").GetBoolean(),ignored=update.GetProperty("ignored").GetBoolean();
            bool canInstall=update.GetProperty("canInstall").GetBoolean();
            int pct=update.GetProperty("progress").GetInt32();
            state.Text=update.GetProperty("status").GetString()??"";
            syncing=true;
            selector.SelectedIndex=Math.Max(0,Array.IndexOf(channels,update.GetProperty("channel").GetString()));
            syncing=false;
            selector.IsEnabled=check.IsEnabled=!busy;
            next.Text="更新内容  ·  "+target;
            next.Visibility=details.Visibility=target!="" && (canInstall || busy)?Visibility.Visible:Visibility.Collapsed;
            notes.Text=update.GetProperty("notes").GetString()??"";
            install.Visibility=canInstall?Visibility.Visible:Visibility.Collapsed;
            skip.Visibility=target!="" && !busy?Visibility.Visible:Visibility.Collapsed;
            skip.Content=ignored?"恢复此版本提醒":"忽略此版本";
            progress.Value=Math.Max(0,pct);
            progress.Visibility=pct>=0?Visibility.Visible:Visibility.Collapsed;
            cancel.Visibility=update.GetProperty("cancel").GetBoolean()?Visibility.Visible:Visibility.Collapsed;
        };
#endif
    }
}
