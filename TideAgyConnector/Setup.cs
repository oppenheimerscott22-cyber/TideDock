using System;
using System.IO;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using System.Security.Cryptography;
using System.Collections.Generic;

// Optional first-use installer. It has no login, listener, background task
// or elevation. --check prints nothing and never writes application data.
internal static class Setup {
    const string Title="潮汐互联 · 连接反重力";
    static readonly string Base=AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
    static readonly string Local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    static readonly string Root=Path.Combine(Local,"TideWake");
    static readonly string Wsl=Path.Combine(Environment.SystemDirectory,"wsl.exe");
    static readonly string WindowsSide=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),@".gemini\config\sidecars\tide-link");
    static readonly string Relay=Path.Combine(Root,@"Connectors\Antigravity\TideWslRelay.exe");
    static int phase=1;
    static void Assert(bool b){if(!b)throw new InvalidOperationException();}
    static void Plain(string path){
        Assert(path.Length>3 && path[1]==':' && path[2]=='\\' && Path.GetFullPath(path)==path);
        for(string p=path;!String.IsNullOrEmpty(p);p=Path.GetDirectoryName(p)){
            if(File.Exists(p)||Directory.Exists(p))Assert((File.GetAttributes(p)&FileAttributes.ReparsePoint)==0);
        }
    }
    static string Quote(string arg){
        Assert(!arg.EndsWith("\\")&&arg.IndexOfAny(new[]{'"','\0','\n','\r'})<0);
        // wsl.exe parses its own switches before the distribution command.
        // Quoted switches such as "--exec" can become Linux command names.
        return arg.Length>0&&!arg.Any(Char.IsWhiteSpace)?arg:"\""+arg+"\"";
    }
    static string Call(params string[] args){
        var start=new ProcessStartInfo(Wsl,String.Join(" ",args.Select(Quote))){
            CreateNoWindow=true,UseShellExecute=false,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
            StandardOutputEncoding=Encoding.UTF8
        };
        int startPhase=phase;
        phase=startPhase+20;
        using(var p=Process.Start(start)){
            phase=startPhase+40;
            p.StandardInput.Close();
            var result=p.StandardOutput.ReadToEndAsync();
            var errors=p.StandardError.ReadToEndAsync();
            phase=startPhase+60;
            Assert(p.WaitForExit(18000));
            phase=startPhase+80;
            Assert(p.ExitCode==0&&result.Wait(3000)&&errors.Wait(3000));
            phase=startPhase;
            return result.Result.TrimEnd('\r','\n','\0');
        }
    }
    static void Running(string distro){
        phase=5;
        string all=Call("--list","--running","--quiet").Replace("\0","").Trim('\ufeff');
        phase=6;
        Assert(all.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries).Contains(distro));
    }
    static string Translate(string distro,string file){
        Running(distro);
        phase=7;
        string dest=Call("-d",distro,"--exec","/usr/bin/wslpath","-u",file);
        phase=8;
        Assert(dest.StartsWith("/")&&!dest.Contains("/../")&&!dest.Contains("\n"));
        return dest;
    }
    static byte[] Digest(string f){
        using(var s=File.OpenRead(f))using(var sha=SHA256.Create())return sha.ComputeHash(s);
    }
    static void InstallFile(string source,string dest){
        Plain(source);Plain(dest);
        Assert(File.Exists(source));
        if(!File.Exists(dest)){
            Directory.CreateDirectory(Path.GetDirectoryName(dest));
            Plain(dest);File.Copy(source,dest,false);
        }
        Assert(Digest(dest).SequenceEqual(Digest(source)));
    }
    static string Detect(){
        var titles=new List<string>();
        foreach(var p in Process.GetProcessesByName("Antigravity")){
            using(p)if(p.MainWindowHandle!=IntPtr.Zero&&p.MainWindowTitle.StartsWith("Antigravity",StringComparison.OrdinalIgnoreCase))
                titles.Add(p.MainWindowTitle);
        }
        Assert(titles.Count==1);
        var m=Regex.Match(titles[0],@"\(WSL:\s*([\p{L}\p{Nd}][\p{L}\p{Nd} ._-]{0,127})\)$");
        if(m.Success)return m.Groups[1].Value;
        // A remote, renamed, localized, or ambiguous window must never
        // silently install into the Windows profile.
        Assert(titles[0]=="Antigravity");
        return "";
    }
    static void InstallWin(){
        string exe=Path.Combine(WindowsSide,"TideAgyConnector.exe");
        string manifest=Path.Combine(WindowsSide,"sidecar.json");
        string json=new JavaScriptSerializer().Serialize(new{
            display_name="潮汐互联 · 桌面续聊",description="仅连接本机受配对保护的潮汐宿主，沿用原会话。",
            command=exe,args=new string[0],restart_policy="on-failure"
        });
        Plain(manifest);
        if(Directory.Exists(WindowsSide)){
            Assert(File.Exists(manifest)&&File.ReadAllText(manifest)==json&&File.Exists(exe));
        }else{
            // Unknown pre-existing sidecar preferences may auto-enable.
            var cfg=Path.Combine(Directory.GetParent(Directory.GetParent(WindowsSide).FullName).FullName,"config.json");
            Plain(cfg);
            if(File.Exists(cfg)){
                var doc=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(File.ReadAllText(cfg));
                object obj;
                if(doc.TryGetValue("sidecars",out obj))Assert(!((Dictionary<string,object>)obj).ContainsKey("tide-link"));
            }
        }
        InstallFile(Path.Combine(Base,"TideAgyConnector.exe"),exe);
        if(!File.Exists(manifest))using(var s=new FileStream(manifest,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
            var data=Encoding.UTF8.GetBytes(json);s.Write(data,0,data.Length);
        }
    }
    static string WslSetup(string distro,bool apply){
        Assert(File.Exists(Wsl));
        string installer=Translate(distro,Base)+"/install_wsl.py";
        string relay=Translate(distro,Local)+"/TideWake/Connectors/Antigravity/TideWslRelay.exe";
        Running(distro);
        phase=9;
        var result=Call("-d",distro,"--exec","/usr/bin/python3","-I","-B",installer,"--relay",relay,apply?"--enable":"--check");
        phase=10;
        return result;
    }
    [STAThread] static int Main(string[] args){
        bool check=args.Length==1&&args[0]=="--check";
        if(args.Length!=0&&!check)return 20;
        string help="请先打开唯一一个反重力桌面窗口。远程或环境不明确时不会安装。";
        try{
            var distro=Detect();
            phase=2;
            help="请核对潮汐电脑端及完整连接包，勿在压缩包内直接运行。";
            foreach(var name in new[]{"TideAgyConnector.exe","TideWslRelay.exe","records.py","bridge.py","install_wsl.py"}){
                string file=Path.Combine(Base,name);Plain(file);Assert(File.Exists(file));
            }
            var host=Path.Combine(Root,@"app\TideWake.exe");
            phase=3;
            Plain(host);Assert(File.Exists(host));
            if(distro!=""){
                phase=4;
                help="请打开目标 WSL 发行版的反重力，确认当前普通用户具备 Python 3、WSL 互操作和配套 agentapi。";
                Assert(WslSetup(distro,false).Contains("\"prerequisites\":true"));
            }
            if(check)return 0;
            string notice=distro==""?"为当前 Windows 用户安装连接组件。安装后请在 Automations 手动启用「潮汐互联」。":
                "检测到 WSL："+distro+"。为当前用户备份配置并在此发行版安装、启用潮汐连接组件。";
            notice+="\n\n已配对且有相应权限的手机可读取、续聊电脑原会话。不会打开新端口、修改项目权限或自动发送消息。是否继续？";
            if(MessageBox.Show(notice,Title,MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return 0;
            Assert(Detect()==distro);
            help="安装未完成。请检查是否已在别的环境启用、已有不同版本或安装目录不可用。没有覆盖已有连接组件。";
            if(distro==""){
                Assert(Process.GetProcessesByName("TideWslRelay").Length==0);
                InstallWin();
            }else{
                Assert(Process.GetProcessesByName("TideAgyConnector").Length==0);
                InstallFile(Path.Combine(Base,"TideWslRelay.exe"),Relay);
                Assert(WslSetup(distro,true).Contains("\"verified\": true"));
            }
            MessageBox.Show((distro==""?"已安装，请在反重力 Automations 里启用「潮汐互联」。":"已在 "+distro+" 启用，请等反重力加载组件。")+
                "\n在潮汐中按需授权「对话同步」「调用智能体」和「跟随电脑原会话」。手机选择反重力 → 会话与搜索 → 同步，认准「桌面 App」。",Title);
            return 0;
        }catch(Exception){if(!check)MessageBox.Show(help+" ["+phase+"]",Title,MessageBoxButtons.OK,MessageBoxIcon.Information);return phase;}
    }
}
