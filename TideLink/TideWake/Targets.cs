using System.Diagnostics;

internal sealed record Target(string Label,string File,string? AppId=null)
{
    static readonly string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    public static readonly Dictionary<string, Target> All = new() {
        ["codex"]=new("Codex",Path.Combine(Environment.GetEnvironmentVariable("TIDE_CODEX_ROOT") ?? "", "app","ChatGPT.exe"),"OpenAI.Codex_2p2nqsd0c76g0!App"),
        ["agy"]=new("Antigravity",Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","antigravity","Antigravity.exe")),
        ["gemini"]=new("Gemini",Path.Combine(local,@"Google\Gemini\Gemini.exe")),
        ["doubao"]=new("豆包工作",Path.Combine(local,@"DoubaoWork\Application\DoubaoWork.exe")),
        ["qianwen"]=new("千问",Path.Combine(local,@"Programs\QianwenApp\qianwen.exe")),
        ["kimi"]=new("Kimi",LocalApps.Find("kimi",@"Kimi\Kimi.exe")),
        ["trae"]=new("TRAE CN",LocalApps.Find("trae",@"Trae CN\Trae CN.exe")),
        ["cherry"]=new("Cherry Studio",LocalApps.Find("cherry",@"Cherry Studio\Cherry Studio.exe")),
        ["copilot"]=new("GitHub Copilot",LocalApps.Find("copilot",@"GitHub Copilot\github.exe")),
        ["claude"]=new("Claude",Path.Combine(Environment.GetEnvironmentVariable("TIDE_CLAUDE_ROOT")??"","app","claude.exe"),"Claude_pzs8sxrjxfjjc!Claude"),
        ["bird"]=new("飞鸟 · 极速版",LocalApps.Find("bird",@"飞鸟-极速版\Apex.exe")),
        ["clash"]=new("Clash Verge",LocalApps.Find("clash",@"Clash Verge\clash-verge.exe"))
    };
    public string Status() {
        if(!System.IO.File.Exists(File)) return "未安装";
        foreach(var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(File))){
            using(p){
                try {
                    if(p.SessionId!=Session) continue;
                    if(string.Equals(p.MainModule?.FileName,File,StringComparison.OrdinalIgnoreCase))return "已运行";
                } catch(System.ComponentModel.Win32Exception){return "状态未知";} catch(InvalidOperationException){}
            }
        }
        return "未运行";
    }
    static readonly int Session=Process.GetCurrentProcess().SessionId;
    DateTime last;
    public string Launch(){
        lock(this){
            if(Status() is string s && s is "未安装" or "已运行")return s;
            if(DateTime.UtcNow-last<TimeSpan.FromSeconds(20))return "请稍后刷新";
            try{
                using var process=Process.Start(AppId is null?new ProcessStartInfo(File){WorkingDirectory=Path.GetDirectoryName(File)!,UseShellExecute=true}:
                  new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"),@"shell:AppsFolder\"+AppId){UseShellExecute=false});
                last=DateTime.UtcNow;
                return "已请求启动，请刷新确认";
            }catch(Exception){return "启动失败，请检查电脑端权限";}
        }
    }
}
