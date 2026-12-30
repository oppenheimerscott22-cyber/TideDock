using System.Security.Cryptography;
using System.Text.Json;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using Microsoft.Win32;
namespace TideDock.Space;

// Only explicit rules on TideSpace-owned local partitions may move originals.
// Persist the intended move before touching the file. Never overwrite either end.
internal sealed record Filed(string Source,string Destination,string Hash,DateTime When,string Batch);
internal sealed class MoveBook(string file,string shelves){
    internal List<Filed> Rows {get;private set;}=[];
    internal bool Blocked {get;private set;}
    internal void Read(){
        try{
            if(File.Exists(file))Rows=JsonSerializer.Deserialize<List<Filed>>(SpaceLayout.ReadSmall(file)??throw new IOException())??throw new IOException();
            if(Rows.Any(r=>r==null||string.IsNullOrEmpty(r.Source)||string.IsNullOrEmpty(r.Destination)||r.Hash?.Length!=64))throw new IOException();
        }catch{Rows=[];Blocked=true;}
    }
    void Commit(){
        if(Blocked)throw new IOException();
        string folder=Path.GetDirectoryName(file)!;Directory.CreateDirectory(folder);
        if(!SpaceLayout.ValidFolder(folder))throw new IOException();
        string tmp=file+Guid.NewGuid().ToString("N")+".tmp";
        try{
            using(var s=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                JsonSerializer.Serialize(s,Rows);s.Flush(true);
                if(s.Length>7*1024*1024)throw new IOException();
            }
            File.Move(tmp,file,true);
        }finally{if(File.Exists(tmp))File.Delete(tmp);}
    }
    static string Fingerprint(string path){
        if(!SpaceIntake.Local(path))throw new IOException();
        using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.None);
        if(input.Length>100L*1024*1024)throw new IOException();
        return Convert.ToHexString(SHA256.HashData(input));
    }
    bool Shelf(string dir)=>SpaceLayout.ValidFolder(dir)&&SpaceIntake.Same(Path.GetDirectoryName(Path.GetFullPath(dir))??"",shelves);
    internal bool Move(string path,SpaceItem target,string[] sources,string batch){
        if(Blocked||!target.Managed||target.Original!=""||!Shelf(target.Folder)||!SpaceIntake.Acceptable(target,path)||
            !sources.Any(folder=>SpaceIntake.Same(Path.GetDirectoryName(path)??"",folder))||
            !SpaceLayout.Plain(path)||Directory.Exists(path)||Rows.Count>=2000)return false;
        var info=new FileInfo(path);
        var dest=Path.Combine(target.Folder,info.Name);
        for(int i=2;Path.Exists(dest);i++){
            if(i>999)return false;
            dest=Path.Combine(target.Folder,$"{Path.GetFileNameWithoutExtension(info.Name)} ({i}){info.Extension}");
        }
        var row=new Filed(path,dest,Fingerprint(path),DateTime.UtcNow,batch);
        Rows.Insert(0,row);
        try{Commit();File.Move(path,dest,false);return true;}
        catch{
            if(File.Exists(path)){Rows.Remove(row);Commit();}
            throw;
        }
    }
    internal bool Returned(string path){
        var row=Rows.LastOrDefault(r=>SpaceIntake.Same(r.Source,path));
        return row!=null&&!Path.Exists(row.Destination)&&Fingerprint(path)==row.Hash;
    }
    internal bool Undo(Filed r,string[] roots){
        if(Blocked||!Rows.Contains(r)||Path.Exists(r.Source)||!SpaceLayout.ValidFolder(Path.GetDirectoryName(r.Source))||
           !roots.Any(f=>SpaceIntake.Same(f,Path.GetDirectoryName(r.Source)!))||
           !Shelf(Path.GetDirectoryName(r.Destination)!)||Fingerprint(r.Destination)!=r.Hash)return false;
        File.Move(r.Destination,r.Source,false);Rows.Remove(r);Commit();return true;
    }
}
internal sealed partial class SpaceHost {
    internal MoveBook Book=null!;
    readonly List<FileSystemWatcher> watchers=[];
    readonly Dictionary<string,long> ignored=new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string,(long Stamp,long Length,int Retry)> pending=new(StringComparer.OrdinalIgnoreCase);
    readonly DispatcherTimer quiet=new(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(500)};
    static string DesktopPath=>Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
    static string Downloads(){
        var value=Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders",
            "{374DE290-123F-4565-9164-39C4925E467B}",null) as string;
        return string.IsNullOrEmpty(value)?Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads"):Environment.ExpandEnvironmentVariables(value);
    }
    internal static string[] Sources()=>[DesktopPath,Downloads()];
    internal SpaceItem[] MoveTargets()=>Model.Folders().Where(t=>t.Managed&&t.Original==""&&!string.IsNullOrWhiteSpace(t.Accept)).ToArray();
    internal bool Filing {get;private set;}
    void StopWatch(){
        foreach(var w in watchers)w.Dispose();
        watchers.Clear();quiet.Stop();pending.Clear();
    }
    internal void WatchNew(){
        StopWatch();if(closed||store.Blocked||Book.Blocked)return;
        var ui=Dispatcher.CurrentDispatcher;
        var roots=Sources();
        foreach(var path in roots.Where((f,i)=>i==0?Model.AutoDesktop:Model.AutoDownloads).Distinct(StringComparer.OrdinalIgnoreCase)){
            if(!SpaceLayout.ValidFolder(path))continue;
            try{
                var w=new FileSystemWatcher(path){NotifyFilter=NotifyFilters.FileName|NotifyFilters.Size|NotifyFilters.LastWrite};
                void Schedule(string key,bool created)=>ui.InvokeAsync(()=>{
                    if(!watchers.Contains(w)||closed||ignored.GetValueOrDefault(key)>Environment.TickCount64)return;
                    if(!pending.ContainsKey(key)&&(!created||pending.Count>=200))return;
                    pending[key]=(Environment.TickCount64,-1,0);quiet.Start();
                });
                w.Created+=(_,e)=>Schedule(e.FullPath,true);
                w.Renamed+=(_,e)=>Schedule(e.FullPath,true);
                w.Changed+=(_,e)=>Schedule(e.FullPath,false);
                w.Error+=(_,_)=>ui.InvokeAsync(()=>Tell("目录监视中断，请重新启用自动整理"));
                watchers.Add(w);w.EnableRaisingEvents=true;
            }catch{Tell("无法监听目录，请检查接收路径");}
        }
    }
    void CheckNew(object? sender,EventArgs args){
        if(Filing||collecting||closed)return;
        var jobs=new List<Intake>();var links=new List<Intake>();
        foreach(var (key,value) in pending.ToArray()){
            if(Environment.TickCount64-value.Stamp<500)continue;
            pending.Remove(key);
            try{
                var file=new FileInfo(key);
                if(!file.Exists||!SpaceIntake.Local(key)||file.Length>100*1024*1024||value.Retry>25||
                    file.Extension.ToLowerInvariant() is ".exe" or ".download" or ".ini" or ".bat" or ".cmd" or ".ps1" or ".msi")continue;
                if(Model.Released.GetValueOrDefault(key.ToUpperInvariant())==file.LastWriteTimeUtc.Ticks)continue;
                if(value.Length<0){pending[key]=(value.Stamp,file.Length,0);continue;}
                if(Environment.TickCount64-value.Stamp<1000L*Math.Clamp(Model.FilingDelay,1,300)){
                    pending[key]=value;continue;
                }
                bool busy=file.Length==0||file.Length!=value.Length;
                if(!busy)try{using var stream=file.Open(FileMode.Open,FileAccess.Read,FileShare.None);}catch(IOException){busy=true;}
                if(busy){pending[key]=(Environment.TickCount64,file.Length,value.Retry+1);continue;}
                if(FilingRule.Match(Model,key) is {} dest){
                    if(!dest.Managed)links.Add(new(dest,key));
                    else if(file.Extension.ToLowerInvariant() is not (".lnk" or ".url" or ".appref-ms"))jobs.Add(new(dest,key));
                }
            }catch{}
        }
        if(pending.Count==0)quiet.Stop();
        if(links.Count>0)_=Accept(links.ToArray());
        if(jobs.Count>0)_=FileBatch(jobs.ToArray(),true);
    }
    internal async Task<string[]> FileBatch(Intake[] jobs,bool automatic){
        if(Filing||closed||store.Blocked||Book.Blocked||jobs.Length is <1 or >200)return [];
        Filing=true;
        try{
            string[] roots=automatic?Sources().Where((_,i)=>i==0?Model.AutoDesktop:Model.AutoDownloads).ToArray():[DesktopPath];
            var batch=Guid.NewGuid().ToString("N");
            var done=await Task.Run(()=>{
                List<string> list=[];
                foreach(var job in jobs)try{
                    if(closed)break;
                    if(automatic&&Book.Returned(job.Path))continue;
                    if(Book.Move(job.Path,job.Target,roots,batch))list.Add(job.Path);
                }catch{}
                return list.ToArray();
            });
            if(!closed)Tell($"已移动 {done.Length} 项 · 跳过 {jobs.Length-done.Length} 项 · 可撤销");
            return done;
        }finally{Filing=false;}
    }
    internal async Task UndoFiles(Filed[] rows){
        if(Filing||closed||store.Blocked)return;
        Filing=true;
        foreach(var key in ignored.Keys.Where(k=>ignored[k]<Environment.TickCount64).ToArray())ignored.Remove(key);
        foreach(var r in rows){ignored[r.Source]=long.MaxValue;pending.Remove(r.Source);}
        try{
            var roots=Sources();
            int n=await Task.Run(()=>{
                int count=0;
                foreach(var r in rows)try{if(!closed&&Book.Undo(r,roots))count++;}catch{}
                return count;
            });
            if(!closed)Tell($"还原 {n} 项 · 已变化、占用或同名的 {rows.Length-n} 项保留原位");
        }finally{
            foreach(var r in rows){
                ignored[r.Source]=Environment.TickCount64+15000;
                if(!Book.Rows.Contains(r))Model.Release(r.Source);
            }
            Save();
            Filing=false;
        }
    }
}
