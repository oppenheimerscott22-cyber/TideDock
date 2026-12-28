using System.Text.Json;

namespace TideDock.Panels;

public sealed partial class DesktopPanel {
    // Windows' export is read-only. Never import a layout or parse start2.bin.
    // The slow path runs off the UI thread only when a Start panel needs it.
    static async Task<string[]?> ReadPins(){
        string temp=Path.Combine(Path.GetTempPath(),"TideDock-Start-"+Guid.NewGuid().ToString("N")+".json");
        try{
            var info=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe")){
                UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Environment.SystemDirectory
            };
            info.Environment["TIDE_PIN_EXPORT"]=temp;
            foreach(string arg in new[]{"-NoLogo","-NoProfile","-NonInteractive","-Command",
                "Export-StartLayout -Path $env:TIDE_PIN_EXPORT -ErrorAction Stop"})info.ArgumentList.Add(arg);
            using var job=Process.Start(info);
            if(job==null)return null;
            using var limit=new CancellationTokenSource(7000);
            try{await job.WaitForExitAsync(limit.Token).ConfigureAwait(false);}
            catch(OperationCanceledException){if(!job.HasExited)job.Kill();await job.WaitForExitAsync().ConfigureAwait(false);return null;}
            if(job.ExitCode!=0 || new FileInfo(temp).Length>1024*1024)return null;
            using var layout=JsonDocument.Parse(await File.ReadAllTextAsync(temp).ConfigureAwait(false));
            var links=new List<string>();
            foreach(var pin in layout.RootElement.GetProperty("pinnedList").EnumerateArray()){
                if(pin.TryGetProperty("desktopAppLink",out var path))
                    links.Add(Environment.ExpandEnvironmentVariables(path.GetString()??""));
                else if(pin.TryGetProperty("packagedAppId",out var id)||pin.TryGetProperty("desktopAppId",out id))
                    links.Add(@"shell:AppsFolder\"+id.GetString());
            }
            return links.ToArray();
        }catch{return null;}
        finally{try{File.Delete(temp);}catch{}}
    }
    static List<Entry> MatchPins(List<Entry> apps,string[]? pins){
        var result=new List<Entry>();
        if(pins==null)return result;
        var byLink=new Dictionary<string,Entry>(StringComparer.OrdinalIgnoreCase);
        foreach(var app in apps)byLink.TryAdd(app.Link,app);
        foreach(var link in pins){
            // Only launch items from our installed application catalog, never
            // unverified paths or command lines from an exported layout.
            if(!byLink.TryGetValue(link,out var entry) && link.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase))
                entry=apps.Find(x=>x.Name.Equals(Path.GetFileNameWithoutExtension(link),StringComparison.OrdinalIgnoreCase));
            if(entry!=null&&!result.Contains(entry))result.Add(entry);
        }
        return result;
    }
    static string StartGroup(Entry app){
        var name=app.Name.ToLowerInvariant();
        bool Has(params string[] words)=>words.Any(name.Contains);
        if(Has("chatgpt","codex","gemini","antigravity","kimi","claude","豆包","workbuddy","copilot","ollama","trae","deepseek"))return "AI 助手";
        if(Has("微信","飞书","钉钉","qq","telegram","teams","discord","zoom","会议","outlook","邮件","通讯","whatsapp"))return "社交";
        if(Has("edge","chrome","firefox","浏览器","opera","brave","夸克","internet"))return "网页浏览";
        if(Has("excel","word","office","onenote","powerpoint","wps","notion","待办","日历","pdf","文档","笔记","网盘","onedrive","outlook"))return "生产力";
        if(Has("游戏","steam","epic","xbox","方舟","原神","鸣潮","game","启动器","纸牌","wegame","riot"))return "游戏";
        if(Has("音乐","播放器","视频","哔哩","抖音","spotify","网易云","movie","media","music"))return "娱乐";
        if(Has("照片","画图","photo","illustrator","剪映","adobe","blender","绘图","相机","设计","cad","创作","录音"))return "创意";
        if(Has("visual","code","python","github","git ","node","docker","studio","sdk","java","proteus","开发","编程","调试","sql","matlab"))return "开发工具";
        if(Has("windows","设置","管理","助手","计算器","时钟","工具","记事本","截图","终端","控制","帮助","系统","powershell","驱动","安全","配置","潮汐","microsoft"))return "实用程序和工具";
        return "其他";
    }
    static List<Entry> NewApplications(IEnumerable<Entry> items){
        // No recent documents or user activity database.
        var cutoff=DateTime.UtcNow.AddDays(-30);
        return items.Where(x=>Path.IsPathRooted(x.Link))
            .Select(x=>(App:x,Stamp:File.GetCreationTimeUtc(x.Link)))
            .Where(x=>x.Stamp>cutoff).OrderByDescending(x=>x.Stamp).Take(6).Select(x=>x.App).ToList();
    }
}
