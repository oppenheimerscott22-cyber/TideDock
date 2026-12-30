using System.Text.Json;

internal static class AgentDiscovery {
    internal sealed record Result(string[] Missing,string[] Pending);
    static string Existing(params string[] files)=>files.FirstOrDefault(f=>
        Path.IsPathFullyQualified(f)&&File.Exists(f))??"";
    internal static string Codex(string root){
        // Never resolve a CLI relative to the current project or use a shell alias.
        if(Path.IsPathFullyQualified(root)){
            string installed=Path.Combine(root,@"app\resources\codex.exe");
            if(File.Exists(installed))return installed;
        }
        string registered=CodexPackage.RegisteredCli();
        if(registered!="")return registered;
        string local=LocalApps.Find("codex-cli",@"OpenAI\Codex\codex.exe");
        if(local!="")return local;
        var profile=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var npm=Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var vendor=@"vendor\x86_64-pc-windows-msvc\codex\codex.exe";
        var package=Path.Combine(npm,@"npm\node_modules\@openai\codex");
        return Existing(Path.Combine(profile,@".local\bin\codex.exe"),
            Path.Combine(package,@"node_modules\@openai\codex-win32-x64",vendor),
            Path.Combine(package,vendor));
    }
    internal static bool TryDesktop(string id,out Target target){
        target=null!;
        if(id is not ("buddycn" or "buddyglobal" or "zcode")||!Target.All.TryGetValue(id,out var original))return false;
        string file=id switch{
            "buddycn"=>LocalApps.Find(id,@"WorkBuddy\WorkBuddy.exe"),
            "buddyglobal"=>LocalApps.Find(id,@"WorkBuddyAI\WorkBuddyAI.exe"),
            _=>LocalApps.Find(id,@"ZCode\ZCode.exe")
        };
        if(file=="")return false;
        target=file.Equals(original.File,StringComparison.OrdinalIgnoreCase)?original:new Target(original.Label,file);
        return true;
    }
    internal static bool Installed(string id,Func<string,string> path,Func<string,string> script){
        try{
            string bin=path(id);
            if(!Path.IsPathFullyQualified(bin)||!File.Exists(bin))return false;
            if(id is not ("buddycn" or "buddyglobal" or "zcode" or "pi" or "openclaw" or "dsh"))return true;
            string js=script(id);
            return Path.IsPathFullyQualified(js)&&File.Exists(js);
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException){
            return false;
        }
    }
    internal static async Task<Result> Find(IEnumerable<string> agents,Func<string,string> path,
        Func<string,string> scripts,CancellationToken token,
        Func<CancellationToken,Task<HashSet<string>?>>? readTags=null){
        var absent=new List<string>();
        var queued=new List<string>();
        foreach(string id in agents){
            token.ThrowIfCancellationRequested();
            if(!Installed(id,path,scripts))absent.Add(id);
            else if(id is "qwen" or "mini")queued.Add(id);
        }
        if(queued.Count==0)return new(absent.ToArray(),[]);
        var tags=await (readTags??Tags)(token);
        if(tags==null)return new(absent.ToArray(),queued.ToArray());
        foreach(string id in queued)
            if(!tags.Contains(DefaultTag(id)))absent.Add(id);
        return new(absent.ToArray(),[]);
    }
    static string DefaultTag(string id)=>id=="mini"?"qwen3:1.7b":"qwen3:8b";
    // A missing tag would cause 'ollama run' to initiate a download. Recheck
    // the selected tag instead of using the handset's cached model catalog.
    internal static async Task<bool> LocalAvailable(string agent,string model,CancellationToken token,
        Func<CancellationToken,Task<HashSet<string>?>>? readTags=null){
        if(agent is not ("mini" or "qwen"))return false;
        string wanted=model==""?DefaultTag(agent):model;
        if(!wanted.StartsWith("qwen",StringComparison.OrdinalIgnoreCase)||!wanted.Contains(':'))return false;
        for(int i=0;i<4;i++){
            token.ThrowIfCancellationRequested();
            var tags=await (readTags??Tags)(token);
            if(tags!=null)return tags.Contains(wanted);
            if(i!=3)await Task.Delay(200<<i,token);
        }
        // Failure to confirm is not a reason to silently switch models.
        return false;
    }
    static readonly HttpClient loopback=new(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false,UseProxy=false}){
        Timeout=TimeSpan.FromMilliseconds(600),MaxResponseContentBufferSize=1024*1024
    };
    internal static HashSet<string>? ReadTags(byte[] bytes){
        try{
            using var doc=JsonDocument.Parse(bytes);
            if(doc.RootElement.ValueKind!=JsonValueKind.Object||!doc.RootElement.TryGetProperty("models",out var models)||
               models.ValueKind!=JsonValueKind.Array)return null;
            var tags=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var item in models.EnumerateArray()){
                if(item.ValueKind!=JsonValueKind.Object||!item.TryGetProperty("name",out var name)||
                    name.ValueKind!=JsonValueKind.String||name.GetString() is not {Length:>0} tag)return null;
                if(tag.StartsWith("qwen",StringComparison.OrdinalIgnoreCase)&&tag.Contains(':'))tags.Add(tag);
            }
            return tags;
        }catch(JsonException){return null;}
    }
    static async Task<HashSet<string>?> Tags(CancellationToken token){
        string host=(Environment.GetEnvironmentVariable("OLLAMA_HOST")??"").Trim().TrimEnd('/');
        if(host is not ("" or "127.0.0.1:11434" or "localhost:11434" or
            "http://127.0.0.1:11434" or "http://localhost:11434"))return null;
        try{return ReadTags(await loopback.GetByteArrayAsync("http://127.0.0.1:11434/api/tags",token));}
        catch(Exception e)when(!token.IsCancellationRequested&&e is HttpRequestException or OperationCanceledException){
            return null;
        }
    }
}
