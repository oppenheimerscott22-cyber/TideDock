using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.IO;

namespace TidePanel;
sealed partial class Panel {
    static string ReadHealth(string name,string instance,int maxAge,bool tiedToPair=false){
        try{
            var f=new FileInfo(PathOptions.Safe(WakeHome,name));
            if(!f.Exists||f.Length is <1 or >256)return "";
            if(tiedToPair&&f.LastWriteTimeUtc<File.GetLastWriteTimeUtc(Path.Combine(WakeHome,"phone.session")))return "";
            var parts=File.ReadAllText(f.FullName).Trim().Split('|');
            if(parts.Length!=3||parts[0]!=instance||!long.TryParse(parts[2],out var at))return "";
            long age=DateTimeOffset.UtcNow.ToUnixTimeSeconds()-at;
            return age>=-2&&age<=maxAge?parts[1]:"";
        }catch{return "";}
    }
    static string DeviceSummary(string instance,bool paired){
        if(instance=="")return paired?"已配对 · 本机服务未运行":"尚未配对";
        string vault=ReadHealth("binding.state",instance,int.MaxValue);
        if(!paired)return vault switch{
            "Damaged"=>"配对记录异常 · 请重新扫码，原授权不会自动转移",
            "Revoked"=>"已解除配对 · 点击一键连接重新扫码",
            _=>"尚未配对 · 点击一键连接，用手机扫码"
        };
        var label=ReadHealth("handset.state",instance,45,true) switch{
            "lan"=>"手机在线 · 局域网直连",
            "fixed"=>"手机在线 · 固定公网",
            "temporary"=>"手机在线 · 临时公网",
            "other"=>"手机在线 · 备用入口",
            "loopback"=>"本机联调中",
            _=>"等待手机上线"
        };
        return "已配对 · "+label+(vault=="Restored"?" · 已从本机恢复配对":vault=="Damaged"?" · 配对备份异常":"");
    }
    Action AddPathOptions(CancellationToken lifetime,Func<string> instance){
        var direct=new ToggleSwitch();
        Name(direct,"局域网优先直连");
        var details=Text("",13);
        Card("\uE701","局域网优先直连","只接受同一子网的已配对设备。仅限 Windows 专用网络，使用加密端口 48177，不改变网络类型或防火墙。",direct,details);
        bool updating=false;
        void Show(){
            updating=true;
            try{
                direct.IsOn=Directory.Exists(WakeHome)&&PathOptions.Lan(WakeHome);
                string stamp=instance();
                details.Text=!direct.IsOn?"未开启 · 当前使用公网线路":stamp==""?"请先启动本机服务。":
                    ReadHealth("direct.state",stamp,180) switch {
                        "listening"=>"直连入口已就绪 · 手机验证通过后优先使用，连接失败自动回到公网。",
                        "private-only"=>"未找到专用网络 · 保持使用公网。",
                        "unpaired"=>"等待手机首次配对。",
                        "unavailable"=>"暂时无法启动直连 · 请检查适配器、证书或端口。",
                        _=>"正在检查本机网络…"
                    };
            }catch{details.Text="直连设置暂不可用。";}finally{updating=false;}
        }
        Show();
        direct.Toggled+=(_,_)=>{
            if(updating)return;
            try{
                Directory.CreateDirectory(WakeHome);
                PathOptions.Write(WakeHome,PathOptions.Direct,direct.IsOn?"1":"");
                Show();
            }catch{Show();details.Text="直连开关未保存，请检查目录权限。";}
        };
        var backup=new TextBox{PlaceholderText="https://备用域名",MaxLength=264,IsSpellCheckEnabled=false,IsTextPredictionEnabled=false};
        Name(backup,"备用 HTTPS 地址");
        var hint=Text("",13);
        var apply=new Button{Content="验证并保存"};
        var clear=new Button{Content="移除备用"};
        var edit=new Button{Content="设置"};
        var actions=new StackPanel{Orientation=Orientation.Horizontal,Spacing=8};
        actions.Children.Add(apply);actions.Children.Add(clear);
        var fields=new StackPanel{Spacing=7,Visibility=Visibility.Collapsed};
        fields.Children.Add(backup);fields.Children.Add(actions);
        var body=new StackPanel{Spacing=5};body.Children.Add(fields);body.Children.Add(hint);
        Card("\uE774","备用 HTTPS 入口","可选。使用你信任的独立服务转发至同一台电脑，主入口恢复后自动回切。仅验证回源，不判断服务商。",edit,body);
        string saved="";
        void Load(){
            try{
                saved=Directory.Exists(WakeHome)?PathOptions.Read(WakeHome):"";
                backup.Text=saved;
                hint.Text=saved==""?"未配置 · 不影响临时公网热备":saved+" · 已配置";
            }catch{hint.Text="备用地址无效，请移除或重新设置。";}
        }
        Load();
        edit.Click+=(_,_)=>{
            bool show=fields.Visibility!=Visibility.Visible;
            fields.Visibility=show?Visibility.Visible:Visibility.Collapsed;
            edit.Content=show?"收起":"设置";
            if(show)Load();
        };
        clear.Click+=(_,_)=>{
            try{
                if(Directory.Exists(WakeHome))PathOptions.Write(WakeHome,PathOptions.Alternate,"");
                Load();hint.Text="备用已移除 · 手机下次同步后停止使用。";
            }catch{hint.Text="备用入口移除失败。";}
        };
        apply.Click+=async (_,_)=>{
            try{
                var first=FixedLink.Read(WakeHome);
                if(!FixedLink.TryNormalize(backup.Text,out var origin)||!PathOptions.AlternateValid(origin,first)){
                    hint.Text="请填写与主入口不同的独立 HTTPS 域名，不含端口、路径或参数，不使用 Cloudflare 临时域名或 workers.dev。";return;
                }
                backup.IsEnabled=clear.IsEnabled=apply.IsEnabled=edit.IsEnabled=false;
                hint.Text="正在比对本机和备用入口，仅发送随机校验请求…";
                string error=await FixedLink.VerifyAsync(origin,lifetime);
                if(lifetime.IsCancellationRequested)return;
                if(error!=""){hint.Text=error+" 未修改原配置。";return;}
                if(FixedLink.Read(WakeHome)!=first||PathOptions.Read(WakeHome)!=saved){Load();hint.Text="连接配置已变化，请重新确认。";return;}
                PathOptions.Write(WakeHome,PathOptions.Alternate,origin);
                Load();hint.Text=origin+" · 已验证，手机下次同步后可用。";
            }catch(OperationCanceledException)when(lifetime.IsCancellationRequested){}
            catch{hint.Text="备用入口未保存，请检查本机服务与配置权限。";}
            finally{backup.IsEnabled=clear.IsEnabled=apply.IsEnabled=edit.IsEnabled=true;}
        };
        return Show;
    }
}
