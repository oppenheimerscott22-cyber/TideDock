using System.Diagnostics;
using System.Text;

// Index only sessions which Antigravity itself publishes via ACP, never private
// desktop databases, login tokens or a screen scraper. No messages are cached here.
internal static class AgentArchive {
    static readonly SemaphoreSlim refresh=new(1,1);
    static volatile AgentSources.Entry[] items=[];
    static long last=-90000;
    static long mutation,refreshed;
    // A turn can finish while a read-only session/list is in flight.
    // Retain that invalidation until a newer list has actually completed.
    internal static void Invalidate()=>Interlocked.Increment(ref mutation);
    internal static bool NeedsRefresh(long age,bool force,bool focused,bool offline,bool changed)=>
        changed||age>=(force||offline?3000:focused?10000:45000);
    internal static bool SameRoot(string expected,string current)=>
        Local(expected)&&Local(current)&&string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(expected)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(current)),OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal);
    static volatile bool unavailable;
    internal static bool Unavailable=>unavailable;
    internal static bool Local(string path){
        try{
            if(!Path.IsPathFullyQualified(path)||path.StartsWith(@"\\")||path.StartsWith("//"))return false;
            var dir=new DirectoryInfo(path);
            if(!dir.Exists||dir.Parent==null||new DriveInfo(dir.Root.FullName).DriveType!=DriveType.Fixed)return false;
            for(var p=dir;p!=null;p=p.Parent)if(p.Attributes.HasFlag(FileAttributes.ReparsePoint))return false;
            return true;
        }catch{return false;}
    }
    internal static List<AgentSources.Entry> Snapshot(string home)=>
        !unavailable&&home==Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)?items.ToList():[];
    // A session/load reply can carry configuration even when session/list
    // returns only a title. Keep the effective options, not the transcript.
    static readonly object indexGate=new();
    internal static void Remember(AgentSources.Entry loaded,string model,string effort){
        if(model==""||loaded.Stamp<=0)return;
        lock(indexGate){
            if(unavailable)return;
            var update=items.ToArray();
            int n=Array.FindIndex(update,e=>e.Id==loaded.Id&&e.Path==loaded.Path&&e.Stamp==loaded.Stamp);
            if(n<0||update[n].Model!="")return;
            update[n]=update[n] with{Model=model,Effort=effort};items=update;
        }
    }
    static async Task<T> Call<T>(Func<AgentAcp,CancellationToken,Task<T>> action,CancellationToken token){
        var path=AgentJobs.ClientPath("agy");
        if(!File.Exists(path))throw new FileNotFoundException();
        var cwd=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"TideWake","Tasks");
        Directory.CreateDirectory(cwd);
        var si=new ProcessStartInfo(path){UseShellExecute=false,WorkingDirectory=cwd,CreateNoWindow=true,
            RedirectStandardOutput=true,RedirectStandardInput=true,RedirectStandardError=true,
            StandardOutputEncoding=Encoding.UTF8,StandardInputEncoding=new UTF8Encoding(false)};
        AgentClients.Configure(si,"agy");
        foreach(var arg in AgentJobs.Args("agy","","","",false))si.ArgumentList.Add(arg);
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(22));
        using var p=Process.Start(si)!;
        _=AgentOutput.Diagnostic(p.StandardError);
        try{
            var adapter=new AgentAcp(p.StandardOutput,p.StandardInput,client:"Antigravity");
            return await action(adapter,deadline.Token);
        }finally{
            try{p.StandardInput.Close();if(!p.HasExited&&!p.WaitForExit(500))p.Kill(true);}catch{}
        }
    }
    internal static async Task Warm(CancellationToken ct,bool force=false,bool focused=false){
        await refresh.WaitAsync(ct);
        var before=Interlocked.Read(ref mutation);
        try{
            if(!NeedsRefresh(Environment.TickCount64-Interlocked.Read(ref last),force,focused,unavailable,before!=refreshed))return;
            var result=await Call((client,stop)=>client.Conversations(stop),ct);
            ct.ThrowIfCancellationRequested();
            lock(indexGate){
                var prior=items.Where(x=>x.Stamp>0&&x.Model!="").ToDictionary(x=>(x.Id,x.Path,x.Stamp));
                items=result.Select(x=>x.Model==""&&prior.TryGetValue((x.Id,x.Path,x.Stamp),out var old)?
                    x with{Model=old.Model,Effort=old.Effort}:x).ToArray();
                unavailable=false;
            }
            refreshed=before;
            Interlocked.Exchange(ref last,Environment.TickCount64);
        }catch(Exception)when(!ct.IsCancellationRequested){
            // A failed ACP handshake is not an authoritative empty index.
            // Retain no stale user data across provider sign-ins.
            lock(indexGate){unavailable=true;items=[];}
            refreshed=before;
            Interlocked.Exchange(ref last,Environment.TickCount64);
        }
        finally{refresh.Release();}
    }
    internal static object Content(AgentSources.Entry entry,CancellationToken ct){
        if(unavailable)return new{error="offline"};
        if(!items.Any(e=>e.Key==entry.Key&&SameRoot(e.Path,entry.Path)))return new{error="missing"};
        try{return Call((client,stop)=>client.Replay(entry.Key,stop,entry),ct).GetAwaiter().GetResult();}
        catch(Exception)when(!ct.IsCancellationRequested){return new{error="offline"};}
    }
}
