using System.Runtime.InteropServices;
using System.Globalization;

namespace TideDock.Panels;

public sealed partial class DesktopPanel {
    int category=1;
    static readonly (string Label,string Data)[] Sections=[
        ("主页","显示器:display|声音:sound|蓝牙:bluetooth|个性化:personalization|存储:storagesense|应用启动项:startupapps|日期和时间:dateandtime|关于本机:about"),
        ("系统","显示器:display|高级显示:display-advanced|图形:display-advancedgraphics|声音:sound|音量合成器:apps-volume|通知:notifications|电源和电池:powersleep|存储:storagesense|多任务处理:multitasking|剪贴板:clipboard|关于本机:about"),
        ("Windows 更新","Windows 更新:windowsupdate|更新历史记录:windowsupdate-history|高级选项:windowsupdate-options|传递优化:delivery-optimization|恢复:recovery"),
        ("隐私和安全性","Windows 安全中心:windowsdefender|查找我的设备:findmydevice|隐私设置:privacy|位置:privacy-location|相机:privacy-webcam|麦克风:privacy-microphone|诊断和反馈:privacy-feedback"),
        ("辅助功能","文本大小:easeofaccess-display|视觉效果:easeofaccess-visualeffects|鼠标指针和触控:easeofaccess-mousepointer|对比度主题:easeofaccess-highcontrast|讲述人:easeofaccess-narrator|放大镜:easeofaccess-magnifier|键盘:easeofaccess-keyboard"),
        ("游戏","游戏栏:gaming-gamebar|屏幕截图与录制:gaming-gamedvr|游戏模式:gaming-gamemode|默认图形设置:display-advancedgraphics-default"),
        ("时间和语言","日期和时间:dateandtime|语言和区域:regionlanguage|输入:typing|高级键盘设置:keyboard-advanced|微软拼音:regionlanguage-chsime-pinyin|语音:speech"),
        ("账户","账户信息:yourinfo|电子邮件和账户:emailandaccounts|登录选项:signinoptions|其他用户:otherusers|Windows 备份:backup"),
        ("应用","安装的应用:appsfeatures|默认应用:defaultapps|可选功能:optionalfeatures|视频播放:videoplayback|启动:startupapps"),
        ("个性化","背景:personalization-background|颜色:personalization-colors|主题:themes|锁屏界面:lockscreen|开始菜单:personalization-start|任务栏:taskbar|字体:fonts|文本输入:personalization-textinput"),
        ("网络和 Internet","网络状态:network-status|Wi-Fi:network-wifi|以太网:network-ethernet|VPN:network-vpn|移动热点:network-mobilehotspot|代理:network-proxy|高级网络设置:network-advancedsettings"),
        ("蓝牙和设备","蓝牙:bluetooth|设备:connecteddevices|打印机和扫描仪:printers|相机:camera|鼠标:mousetouchpad|触摸板:devices-touchpad|自动播放:autoplay|USB:usb")
    ];
    FrameworkElement SettingsPage(){
        var values=book.Get("Settings","SplitView#RootSplitView > Grid > Grid#ContentRoot > Border > Grid#ContentGrid","Normal",dark,new Dictionary<string,string>{{"Span","1"}});
        var layout=Box("65 *","48 *");
        var header=Put(layout,Box("150 * 320 18"));
        Grid.SetColumnSpan(header,2);
        Put(header,Pad(Txt("Windows 设置",14,Ink,true),20,0,0,0));
        var search=Field(header,"查找设置",2,radius:Number(book.Get("Settings","TextBox#CommandSearchTextBox")["CornerRadius"]));
        DragGrip(header,1);
        var rail=Put(layout,new StackPanel(),0,1);
        var column=Box("*","a *");
        var panel=Put(layout,Tile(column,settingsFill,0),1,1);
        panel.CornerRadius=new(Number(values["CornerRadius"].Split(',')[0]),0,8,0);
        panel.BorderBrush=settingsLine;panel.BorderThickness=new(1,1,0,0);
        var heading=Put(column,Pad(Txt("",27,Ink,true),38,22,0,17));
        var body=new StackPanel{Margin=new(38,0,38,22)};
        var viewer=Put(column,Scroll(body),0,1);
        void Nav(){
            rail.Children.Clear();
            for(int j=1;j<=Sections.Length;j++){
                int k=j;bool active=category==j;var slot=Box();
                var indicator=Put(slot,new Border{Width=3,Height=22,HorizontalAlignment=HorizontalAlignment.Left,CornerRadius=new(2),Background=active?Accent:Clear});
                var icon=Put(slot,new Grid{HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,Width=24,Height=24});
                void Symbol(string s){
                    icon.Children.Clear();
                    var path=book.nav[k];var d=book.Get("Settings",path,s,dark);
                    var v=d["Content"];Brush brush=active?Accent:s=="Normal"?Soft:Ink;
                    if(v.StartsWith("<Viewbox",StringComparison.Ordinal)){
                        var shape=new System.Windows.Shapes.Path{Data=Geometry.Parse(Data(v)),Fill=brush,Stretch=Stretch.Uniform,Width=Number(Attr(v,"Width","20")),Height=Number(Attr(v,"Height","20"))};
                        shape.SetResourceReference(EffectProperty,"GlassInk");Put(icon,shape);
                    }else Put(icon,Glyph(v,19,brush));
                }
                string name=Sections[j-1].Label;
                var btn=Put(rail,Pad(Btn(slot,name,()=>{category=k;search.Clear();Nav();Paint();},55,44,active?Hover:null),5,2,5,2));
                btn.MouseEnter+=(_,_)=>Symbol(active?"PointerOverSelected":"PointerOver");
                btn.MouseLeave+=(_,_)=>Symbol(active?"Selected":"Normal");
                btn.PreviewMouseLeftButtonDown+=(_,_)=>Symbol(active?"PressedSelected":"Pressed");
                btn.PreviewMouseLeftButtonUp+=(_,_)=>Symbol(active?"PointerOverSelected":"PointerOver");
                Symbol(active?"Selected":"Normal");
            }
        }
        void Summary(){
            var cards=Put(body,Pad(new UniformGrid{Columns=3},0,0,0,17));
            void SummaryCard(string icon,string name,string value,string page,double ratio=-1){
                var p=Box("42 *","30 25 17");p.Margin=new(12,10,10,6);
                Put(p,Glyph(icon,18,Accent));Put(p,Txt(name,14,Ink,true),1);
                Put(p,Txt(value,12.5,Soft),1,1);
                if(ratio>=0){
                    var bar=Put(p,new Border{Height=6,CornerRadius=new(3),Background=Line,Margin=new(0,0,12,0)},1,2);
                    var progress=new Border{HorizontalAlignment=HorizontalAlignment.Left,CornerRadius=new(3),Background=Accent};
                    bar.Child=progress;bar.SizeChanged+=(_,_)=>progress.Width=bar.ActualWidth*ratio;
                }
                Put(cards,Pad(Btn(p,name,()=>Open("ms-settings:"+page),0,96,Card),0,0,6,0));
            }
            SummaryCard("\uE7F4","系统","Windows 11  ·  "+Environment.OSVersion.Version.Build,"about");
            SummaryCard("\uE770","显示器",$"{SystemParameters.PrimaryScreenWidth:0} × {SystemParameters.PrimaryScreenHeight:0}  逻辑像素","display");
            try{
                var volume=new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!);
                SummaryCard("\uEDA2","系统盘",$"{SizeText(volume.AvailableFreeSpace)} 可用 / {SizeText(volume.TotalSize)}","storagesense",1-volume.AvailableFreeSpace/(double)volume.TotalSize);
            }catch{SummaryCard("\uEDA2","系统盘","管理本地存储","storagesense");}
        }
        void Paint(){
            body.Children.Clear();viewer.ScrollToHome();
            string q=search.Text.Trim();bool home=q==""&&category==1;
            heading.Text=q==""?Sections[category-1].Label:"搜索结果";
            if(home)Summary();
            Put(body,Pad(Txt(home?"常用设置":"选择一项，在 Windows 设置中打开",13,Soft),0,1,0,12));
            int count=0;
            var seen=new HashSet<string>();
            for(int k=0;k<Sections.Length;k++){
                if(q==""&&category!=k+1 || q!=""&&k==0)continue;
                foreach(var record in Sections[k].Data.Split('|')){
                    var pair=record.Split(':');var section=Sections[k].Label;
                    if(q!=""&&!(section+pair[0]+pair[1]).Contains(q,StringComparison.OrdinalIgnoreCase)||!seen.Add(pair[1]))continue;
                    string title=pair[0],uri="ms-settings:"+pair[1];
                    string sym=pair[1] switch{
                        "display"=>"\uE7F4","sound"=>"\uE767","bluetooth"=>"\uE702","personalization"=>"\uE771","storagesense"=>"\uEDA2",
                        "startupapps"=>"\uE7B8","dateandtime"=>"\uE787","about"=>"\uE946","notifications"=>"\uE7E7",
                        "powersleep"=>"\uE7E8","keyboard-advanced"=>"\uE765",_=>book.Get("Settings",book.nav[k+1])["Content"]};
                    var row=Box("56 * a 48");Put(row,Glyph(sym,18));Put(row,Txt(title),1);
                    if(q!="")Put(row,Txt(section,12,Soft),2);
                    Put(row,Glyph("\uE8A7",13,Soft),3);
                    Put(body,Pad(Btn(row,title,()=>Open(uri),0,55,Card),0,0,5,4));count++;
                }
            }
            if(count==0)Put(body,Txt("没有符合条件的设置。",14,Soft));
        }
        search.TextChanged+=(_,_)=>Paint();Nav();Paint();return Pane(layout,book.SettingsGlass());
    }
}
