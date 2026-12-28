using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
internal static class AgentJobs {
    record Job(string Owner,DateTime Epoch,string Agent,string Status,string Answer,DateTime Until);
    static readonly object gate=new();
    static Job? current;
    static DateTime next;
    [DllImport("user32.dll",CharSet=CharSet.Unicode,EntryPoint="MessageBoxTimeoutW",ExactSpelling=true)]
    static extern int Ask(IntPtr owner,string body,string title,uint style,ushort lang,uint timeout);
    static readonly Dictionary<string,string> Labels=new(){
        ["codex"]="Codex（只读）",["dsh"]="DSH",["agy"]="Antigravity",["opencode"]="OpenCode",
        ["copilot"]="GitHub Copilot",["claude"]="Claude Code",["qwen"]="Ollama · Qwen3 8B",["mini"]="Ollama · Qwen3 1.7B"
    };
    internal static bool Trusted(string id){
        try{
            var file=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"TideWake","Link","agent-allow");
            var fields=File.ReadAllText(file).Split(':');
            return fields.Length==2&&fields[0]==id&&long.TryParse(fields[1],out long until)&&until>DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        }catch{return false;}
    }
    public static async Task Handle(HttpContext ctx,string id,DateTime epoch,Func<bool> live){
        var r=ctx.Request;var res=ctx.Response;
        if(r.Method=="GET"){
            var trusted=Trusted(id);Job? j;lock(gate)j=current;
            if(j==null||j.Owner!=id||j.Epoch!=epoch||j.Until<DateTime.UtcNow){await res.WriteAsJsonAsync(new{trusted,status="idle"});return;}
            await res.WriteAsJsonAsync(new{trusted,agent=j.Agent,status=j.Status,answer=j.Answer});return;
        }
        var agent=r.Query["agent"].ToString();
        if(r.Method!="POST"||!Labels.ContainsKey(agent)||r.ContentLength is not (>0 and <=1024)){res.StatusCode=400;return;}
        using var rd=new StreamReader(r.Body,Encoding.UTF8,false);
        string prompt=(await rd.ReadToEndAsync()).Trim();
        if(prompt.Length is <1 or >300||Regex.IsMatch(prompt,@"[\p{C}\p{Zl}\p{Zp}]")){res.StatusCode=400;return;}
        lock(gate){
            if(current?.Status is "waiting" or "running"||DateTime.UtcNow<next){res.StatusCode=429;return;}
            if(!live()){res.StatusCode=403;return;}
            next=DateTime.UtcNow.AddSeconds(12);
            current=new(id,epoch,agent,"waiting","",DateTime.UtcNow.AddMinutes(10));
        }
        _=Task.Run(()=>Run(agent,prompt,live,id,epoch,Trusted(id)));
        res.StatusCode=202;
    }
    static void Set(string state,string answer=""){
        lock(gate) current=current! with{Status=state,Answer=answer,Until=DateTime.UtcNow.AddMinutes(10)};
    }
    static async Task Run(string agent,string prompt,Func<bool> live,string id,DateTime epoch,bool trusted){
        try{
            bool codex=agent=="codex";
            var label=Labels[agent];
            bool Active()=>live()&&(!trusted||Trusted(id));
            if(!Active()||!trusted&&Ask(IntPtr.Zero,$"手机请求 {label} 执行一次任务，并将回答发回手机。\n请核对下方完整内容。两分钟未确认将取消。\n\n「{prompt}」\n\n仅同意这一次？","潮汐互联 · 电脑任务确认",0x40000|0x100|0x30|4,0,120000)!=6||!Active()){Set("declined");return;}
            Set("running");
            var cwd=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"TideWake","Tasks");
            Directory.CreateDirectory(cwd);
            var root=Environment.GetEnvironmentVariable("TIDE_CODEX_ROOT")??"";
            var local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var exe=agent switch{
                "codex"=>Path.Combine(root,"app","resources","codex.exe"),
                "dsh"=>LocalApps.Find("node",@"nodejs\node.exe"),
                "opencode"=>LocalApps.Find("opencode",@"OpenCode\bin\opencode2.exe",@"OpenCode\opencode.exe"),
                "agy"=>LocalApps.Find("agy",@"Antigravity\bin\agy.exe",@"Antigravity\agy.exe"),
                "copilot"=>Path.Combine(local,@"github-copilot-sdk\cli\1.0.83-5\copilot.exe"),
                "claude"=>LocalApps.Find("claude-cli",@"Cherry Studio\resources\app.asar.unpacked\node_modules\@anthropic-ai\claude-agent-sdk-win32-x64\claude.exe"),
                _=>Path.Combine(local,@"Programs\Ollama\ollama.exe")
            };
            var js=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),@"npm\node_modules\@deepseek-ai\dsh\lib\bin.js");
            if(!Path.IsPathFullyQualified(exe)||!File.Exists(exe)||agent=="dsh"&&!File.Exists(js)){Set("failed","电脑端未找到 "+label);return;}
            var info=new ProcessStartInfo(exe){UseShellExecute=false,WorkingDirectory=cwd,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8,StandardInputEncoding=new UTF8Encoding(false),CreateNoWindow=true};
            string task="手机用户任务："+prompt;
            if(agent=="opencode"&&Path.GetFileName(Path.GetDirectoryName(exe))=="bin")
                foreach(string k in new[]{"DATA","CONFIG","CACHE","STATE"}){
                    var dir=Path.GetFullPath(Path.Combine(Path.GetDirectoryName(exe)!,"..",k.ToLowerInvariant()));
                    if(Directory.Exists(dir))info.Environment["XDG_"+k+"_HOME"]=dir;
                }
            string[] argv=agent switch{
                "codex"=>["exec","--ephemeral","--sandbox","read-only","--skip-git-repo-check","-"],
                "dsh"=>[js,"--profile","headless",task],
                "agy"=>["--mode","plan","--disable-slash-commands","--print",task],
                "opencode"=>["run","--standalone","--agent","plan",task],
                "claude"=>["--permission-mode","plan","--print",task],
                "copilot"=>["--silent","--prompt",task],
                _=>["run",agent=="mini"?"qwen3:1.7b":"qwen3:8b","--hidethinking"]
            };
            foreach(string a in argv)info.ArgumentList.Add(a);
            if(!Active()){Set("declined");return;}
            using var p=Process.Start(info)!;
            try{
                var output=p.StandardOutput.ReadToEndAsync();
                var errors=p.StandardError.BaseStream.CopyToAsync(Stream.Null);
                if(codex||agent is "mini" or "qwen")await p.StandardInput.WriteLineAsync(prompt);
                p.StandardInput.Close();
                var end=DateTime.UtcNow.AddMinutes(4);
                while(!p.HasExited){
                    if(!Active()||DateTime.UtcNow>end){Set("failed","授权结束、连接断开或任务超时");return;}
                    await Task.Delay(500);
                }
                var answer=(await output.WaitAsync(TimeSpan.FromSeconds(4))).Trim();
                if(!Active()){Set("declined");return;}
                if(p.ExitCode!=0||answer==""){Set("failed","电脑执行失败，请检查 "+label+" 登录与运行环境");return;}
                Set("done",answer.Length>20000?answer[..20000]+"\n（仅显示前两万字）":answer);
            }finally{if(!p.HasExited)p.Kill(true);}
        }catch{Set("failed","任务未完成，请检查电脑端智能体");}
    }
}
