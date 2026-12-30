using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Windows.Devices.WiFi;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;
using Windows.Networking.Connectivity;
using Windows.Security.Credentials;
using TideDock.Services;

namespace TideDock.Views;

internal sealed partial class TideQuick {
    int radioPage=-1;
    Border? expanded;
    long rescan;
    bool radioPending;
    void ResetRadio(){
        radioPage=-1;expanded=null;rescan=0;radioPending=false;
    }
    void UpdateRadio(){
        if(!Live||radioPage<0||radioPending||changing||expanded!=null||Environment.TickCount64<rescan)return;
        if(rescan!=0&&detail?.IsMouseOver==true)return;
        if(radioPage==0)Wireless();else Bluetooth();
    }
    Button RadioButton(string name,Action go,bool primary=false){
        var b=Button(Text(name,13),name,go,primary?Dark:tone[10]);
        b.Height=32;b.MinWidth=84;b.Margin=new(4,0,0,0);b.Background=primary?Blue:Back;
        b.BorderThickness=new(1);b.BorderBrush=Edge;
        return b;
    }
    TextBlock Caption(string name,int size=13){
        var t=Text(name,size);t.Foreground=tone[6];t.TextAlignment=TextAlignment.Left;
        return t;
    }
    void Hint(StackPanel rows,string label){
        var t=Caption(label);t.TextWrapping=TextWrapping.Wrap;t.Margin=new(12,10,8,6);
        rows.Children.Add(t);
    }
    async void RadioPower(int id){
        if(changing||radioPending)return;
        var page=detail;
        var on=id==0?wifi:bt;
        changing=true;
        try{
            if(on.HasValue&&!await QuickDevices.RadioSwitch(id==0?RadioKind.WiFi:RadioKind.Bluetooth,!on.Value)){
                Note("开关未更改，请检查设备或系统权限");return;
            }
            NetworkLink.Invalidate();
            var state=await Task.Run(QuickDevices.Read).WaitAsync(TimeSpan.FromSeconds(4));
            wifi=state.Wifi;network=state.Network;bt=state.Bluetooth;device=state.Device;States();
            if(Live&&detail==page){if(id==0)Wireless();else Bluetooth();}
        }catch{if(Live)Note("设备暂时不可用");}
        finally{changing=false;nextRadios=0;States();}
    }
    StackPanel RadioList(int id,Action refresh){
        bool? enabled=id==0?wifi:bt;
        var body=Subpage(id==0?"Wi-Fi":"蓝牙");
        radioPage=id;rescan=Environment.TickCount64+30000;
        body.Margin=new(0);
        var header=(StackPanel)body.Children[0];
        header.Margin=new(10,0,0,0);header.Height=56;
        var sw=new Border{Width=40,Height=20,CornerRadius=new(10),BorderThickness=new(1),
            BorderBrush=enabled==true?Blue:tone[2],Background=enabled==true?Blue:Back,
            Child=new Border{HorizontalAlignment=enabled==true?HorizontalAlignment.Right:HorizontalAlignment.Left,
                Background=enabled==true?Dark:tone[2],Width=12,Height=12,CornerRadius=new(6),Margin=new(3,0,3,0)}};
        var toggle=Button(sw,enabled==null?"重新检测":enabled==true?"关闭":"开启",()=>RadioPower(id),tone[2]);
        toggle.Width=54;toggle.Height=40;toggle.HorizontalAlignment=HorizontalAlignment.Right;toggle.Margin=new(0,0,13,0);
        var top=new Grid();body.Children.Remove(header);top.Children.Add(header);top.Children.Add(toggle);
        body.Children.Add(top);
        body.Children.Add(new Border{Height=1,Background=Line});
        var rows=new StackPanel{Margin=new(6,5,6,6)};
        var scroll=new ScrollViewer{Height=274,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Content=rows};
        scroll.Resources["InkText"]=TideDock.Panels.CapsuleGlass.RailInk(tone[1]);
        scroll.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/TideDock.Panels;component/GlassRails.xaml",UriKind.Relative)});
        body.Children.Add(scroll);body.Children.Add(new Border{Height=1,Background=Line});
        var foot=new Grid{Height=56,Margin=new(14,0,14,0)};
        string label=id==0?"更多 Wi-Fi 设置":"更多蓝牙设置";
        var settings=Button(Text(label,14),label,()=>Settings(id==0?"network-wifi":"bluetooth"),tone[18]);
        settings.Width=136;settings.Height=36;settings.HorizontalAlignment=HorizontalAlignment.Left;foot.Children.Add(settings);
        var update=Button(Icon("\uE72C",15),"刷新",refresh,tone[20]);
        update.Width=38;update.Height=36;update.IsEnabled=enabled==true;update.HorizontalAlignment=HorizontalAlignment.Right;foot.Children.Add(update);
        body.Children.Add(foot);
        if(enabled!=true)Hint(rows,enabled==null?"未检测到设备，请点击右上角重试":id==0?"Wi-Fi 已关闭":"蓝牙已关闭");
        return rows;
    }
    void Row(StackPanel rows,string icon,string name,string status,bool connected,Action<StackPanel> show,bool locked=false){
        var host=new StackPanel();
        var shell=new Border{CornerRadius=new(6),Background=connected?Fill(0x244CC2FF):Brushes.Transparent,Child=host,Margin=new(0,1,0,1)};
        var face=new Grid{Width=296,Height=status==""?46:58};
        var glyph=Icon(icon,18);glyph.HorizontalAlignment=HorizontalAlignment.Left;glyph.Margin=new(3,0,0,0);face.Children.Add(glyph);
        if(locked){var pad=Icon("\uE72E",10);pad.HorizontalAlignment=HorizontalAlignment.Left;pad.Margin=new(18,14,0,0);face.Children.Add(pad);}
        var names=new StackPanel{Margin=new(40,0,26,0),VerticalAlignment=VerticalAlignment.Center};
        var title=Caption(name,14);title.FontWeight=FontWeights.SemiBold;names.Children.Add(title);
        if(status!=""){var small=Caption(status,12);small.Opacity=.86;names.Children.Add(small);}
        face.Children.Add(names);
        var marker=Icon(connected?"\uE73E":"\uE70D",12);marker.HorizontalAlignment=HorizontalAlignment.Right;face.Children.Add(marker);
        var box=new StackPanel{Margin=new(45,1,14,12),Visibility=Visibility.Collapsed};
        void Collapse(){
            if(expanded?.Child is StackPanel old){
                ((StackPanel)old.Children[1]).Children.Clear();old.Children[1].Visibility=Visibility.Collapsed;
                expanded.Background=(Brush)expanded.Tag;
            }
            expanded=null;
        }
        shell.Tag=shell.Background;
        var head=Button(face,name+" "+status,()=>{
            if(radioPending)return;
            bool close=expanded==shell;Collapse();if(close)return;
            expanded=shell;shell.Background=Fill(0x304CC2FF);
            box.Visibility=Visibility.Visible;show(box);
            shell.Dispatcher.InvokeAsync(()=>shell.BringIntoView(),System.Windows.Threading.DispatcherPriority.Loaded);
        },tone[6]);
        host.Children.Add(head);host.Children.Add(box);rows.Children.Add(shell);
    }
    static StackPanel Buttons(StackPanel box){
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new(0,6,0,0)};
        box.Children.Add(buttons);return buttons;
    }
    async void Wireless(){
        if(radioPending)return;
        var rows=RadioList(0,Wireless);var page=detail;
        if(wifi!=true)return;
        Hint(rows,"正在查找网络…");
        try{
            var adapter=(await WiFiAdapter.FindAllAdaptersAsync()).FirstOrDefault()??throw new InvalidOperationException();
            if(!Live||page!=detail)return;
            var id=adapter.NetworkAdapter.NetworkAdapterId;
            async Task Render(){
                var known=await Task.Run(()=>SavedWifi.Profiles(id));
                if(!Live||page!=detail||expanded!=null||radioPending)return;
                var profiles=NetworkInformation.GetConnectionProfiles().Where(p=>p.IsWlanConnectionProfile).ToList();
                string Ssid(ConnectionProfile p){try{return p.WlanConnectionProfileDetails?.GetConnectedSsid()??p.ProfileName;}catch{return p.ProfileName;}}
                var current=profiles.FirstOrDefault(p=>p.NetworkAdapter?.NetworkAdapterId==adapter.NetworkAdapter.NetworkAdapterId&&p.GetNetworkConnectivityLevel()!=NetworkConnectivityLevel.None);
                network=current==null?"":Ssid(current);
                var aps=adapter.NetworkReport.AvailableNetworks.Where(n=>n.Ssid.Length>0)
                    .OrderByDescending(n=>n.Ssid==network).ThenByDescending(n=>n.SignalBars)
                    .DistinctBy(n=>(n.Ssid,n.SecuritySettings.NetworkAuthenticationType!=NetworkAuthenticationType.Open80211)).ToList();
                rows.Children.Clear();States();
                if(network!=""&&!aps.Any(a=>a.Ssid==network))
                    Row(rows,"\uE701",network,"已连接",true,box=>Buttons(box).Children.Add(RadioButton("断开连接",()=>Disconnect(adapter))));
                foreach(var ap in aps){
                    bool connected=ap.Ssid==network,secure=ap.SecuritySettings.NetworkAuthenticationType!=NetworkAuthenticationType.Open80211;
                    var label=secure?"安全":"开放";
                    string icon=ap.SignalBars switch{<=1=>"\uE872",2=>"\uE873",3=>"\uE874",_=>"\uE701"};
                    known.TryGetValue((ap.Ssid,secure),out var profile);
                    Row(rows,icon,ap.Ssid,connected?"已连接，"+label:profile!=null?"已保存，"+label:label,
                        connected,box=>NetworkInfo(box,adapter,ap,profile,secure,connected),secure);
                }
                if(rows.Children.Count==0)Hint(rows,"未找到可用网络");
                if(adapter.NetworkReport.AvailableNetworks.Any(n=>n.Ssid.Length==0))
                    Row(rows,"\uE701","隐藏的网络","",false,box=>Buttons(box).Children.Add(RadioButton("输入网络名称",()=>Launch("ms-availablenetworks:"))));
            }
            if(adapter.NetworkReport.AvailableNetworks.Count>0)await Render();
            if(!Live||page!=detail||radioPending)return;
            await adapter.ScanAsync();
            if(Live&&page==detail&&expanded==null)await Render();
        }catch{
            if(!Live||page!=detail||expanded!=null)return;
            if(rows.Children.OfType<Border>().Any())return;
            rows.Children.Clear();Hint(rows,"未能读取网络，请检查定位权限和无线网卡。");
            rows.Children.Add(RadioButton("定位权限",()=>Settings("privacy-location")));
            rows.Children.Add(RadioButton("系统网络列表",()=>Launch("ms-availablenetworks:")));
        }
    }
    void Disconnect(WiFiAdapter adapter){
        try{adapter.Disconnect();NetworkLink.Invalidate();nextRadios=0;Wireless();}catch{Note("断开失败，请重试");}
    }
    void NetworkInfo(StackPanel box,WiFiAdapter adapter,WiFiAvailableNetwork ap,string? profile,bool secure,bool connected){
        bool saved=profile!=null;
        if(connected){
            var controls=Buttons(box);
            controls.Children.Add(RadioButton("管理网络",()=>Settings("network-wifisettings")));
            controls.Children.Add(RadioButton("断开连接",()=>Disconnect(adapter),true));return;
        }
        var auto=new CheckBox{Content="自动连接",Foreground=tone[6],IsChecked=true,Margin=new(3,3,0,5)};
        if(!saved)box.Children.Add(auto);
        var page=detail;
        var password=new PasswordBox{Height=32,Padding=new(6,4,6,0),MaxLength=64,Background=Back,Foreground=tone[6],BorderBrush=Edge};
        if(!saved&&secure){
            box.Children.Add(Caption("输入网络安全密钥"));box.Children.Add(password);
        }
        var controls2=Buttons(box);
        var connect=RadioButton("连接",async ()=>{
            if(radioPending)return;
            if(secure&&!saved&&password.Password.Length==0){password.Focus();Note("请输入网络安全密钥");return;}
            var mode=auto.IsChecked==true?WiFiReconnectionKind.Automatic:WiFiReconnectionKind.Manual;
            radioPending=true;box.IsEnabled=false;
            try{
                var status=WiFiConnectionStatus.UnspecifiedFailure;
                if(profile!=null){
                    var id=adapter.NetworkAdapter.NetworkAdapterId;
                    for(int attempt=0;attempt<2;attempt++){
                        if(attempt>0){
                            if(!Live||page!=detail)return;
                            await adapter.ScanAsync();
                            var fresh=await Task.Run(()=>SavedWifi.Profiles(id));
                            if(!Live||page!=detail)return;
                            if(!fresh.TryGetValue((ap.Ssid,secure),out var next)||next!=profile){
                                Note("热点不可见或配置已变化，请刷新");return;
                            }
                        }
                        if(await Task.Run(()=>SavedWifi.Connect(id,profile))){status=WiFiConnectionStatus.Success;break;}
                    }
                }else{
                    var result=secure?await adapter.ConnectAsync(ap,mode,new PasswordCredential{Password=password.Password}):await adapter.ConnectAsync(ap,mode);
                    status=result.ConnectionStatus;
                }
                NetworkLink.Invalidate();nextRadios=0;
                if(!Live||page!=detail)return;
                if(status==WiFiConnectionStatus.Success){radioPending=false;network=ap.Ssid;States();Wireless();}
                else Note(status switch{
                    WiFiConnectionStatus.InvalidCredential=>"网络密钥不正确",
                    WiFiConnectionStatus.NetworkNotAvailable=>"热点已不可见",
                    WiFiConnectionStatus.Timeout=>"连接超时，请检查信号",
                    WiFiConnectionStatus.AccessRevoked=>"请检查无线网络权限",
                    _=>saved?"重试后仍未连接，请检查信号或已保存的凭据":"连接失败，请检查网络"
                });
            }catch{if(Live&&page==detail)Note("无线连接异常，请检查网卡和权限");}
            finally{password.Clear();if(page==detail){radioPending=false;box.IsEnabled=true;}}
        },true);
        if(secure)controls2.Children.Add(RadioButton("系统验证",()=>Launch("ms-availablenetworks:")));
        controls2.Children.Add(connect);
        password.KeyDown+=(_,e)=>{if(e.Key==System.Windows.Input.Key.Enter){e.Handled=true;connect.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));}};
    }
    async void Bluetooth(){
        if(radioPending)return;
        var rows=RadioList(1,Bluetooth);var page=detail;
        if(bt!=true)return;
        Hint(rows,"正在读取蓝牙设备…");
        try{
            var devices=await Task.Run(()=>QuickDevices.BluetoothList(true));
            if(!Live||page!=detail)return;
            rows.Children.Clear();
            Hint(rows,"你的设备");
            foreach(var d in devices){
                Row(rows,d.Audio==null?"\uE702":"\uE7F6",d.Info.Name,d.Connected?"已连接":"已配对",d.Connected,box=>{
                    var controls=Buttons(box);
                    if(d.Audio!=null)controls.Children.Add(RadioButton(d.Connected?"断开连接":"连接",async ()=>{
                        if(radioPending)return;
                        radioPending=true;box.IsEnabled=false;
                        try{
                            bool ok=await Task.Run(()=>DockSystemZone.BluetoothAudio(d.Audio,d.Connected));
                            if(!ok){if(Live&&detail==page)Note("驱动未接受操作，请使用蓝牙设置");return;}
                            for(int i=0;i<5&&Live&&page==detail;i++){
                                await Task.Delay(1050);
                                var updated=await Task.Run(()=>QuickDevices.BluetoothList(true));
                                if(updated.Any(x=>x.Info.Id==d.Info.Id&&x.Connected!=d.Connected))break;
                                if(i==4&&Live&&page==detail)Note("连接状态尚未改变，请检查设备");
                            }
                        }catch{if(Live&&detail==page)Note("设备操作未完成");}
                        finally{if(detail==page){radioPending=false;nextRadios=0;if(Live)Bluetooth();}}
                    },true));
                    controls.Children.Add(RadioButton("管理设备",()=>Settings("bluetooth")));
                });
            }
            if(devices.Length==0)Hint(rows,"尚未配对设备");
            Hint(rows,"新设备");
            var waiting=Caption("正在查找附近的设备…");waiting.Margin=new(12,6,0,4);rows.Children.Add(waiting);
            var nearby=await Task.Run(()=>QuickDevices.BluetoothList(false)).WaitAsync(TimeSpan.FromSeconds(18));
            if(!Live||page!=detail)return;
            rows.Children.Remove(waiting);
            if(nearby.Length==0)Hint(rows,"未找到新设备，请让设备进入配对模式");
            foreach(var d in nearby)Row(rows,"\uE702",d.Info.Name,"",false,box=>{
                Buttons(box).Children.Add(RadioButton("配对",async ()=>{
                    if(radioPending)return;
                    radioPending=true;box.IsEnabled=false;
                    try{
                        var result=await d.Info.Pairing.PairAsync();
                        if(Live&&detail==page)Note(result.Status==DevicePairingResultStatus.Paired?"已完成配对":"配对未完成");
                    }catch{if(Live&&page==detail)Note("请检查设备是否处于配对模式");}
                    finally{if(page==detail){radioPending=false;nextRadios=0;if(Live)Bluetooth();}}
                },true));
            });
        }catch{
            if(!Live||page!=detail)return;
            foreach(var t in rows.Children.OfType<TextBlock>().Where(t=>t.Text.StartsWith("正在")).ToArray())rows.Children.Remove(t);
            Hint(rows,"蓝牙扫描暂不可用，请刷新或打开蓝牙设置。");
        }
    }
}
