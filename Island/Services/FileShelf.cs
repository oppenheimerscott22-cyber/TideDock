using System.IO;
using System.Runtime.InteropServices;

namespace AI_Island.Services;

// UI-thread only. Paths are session references, never a copy queue or a log.
internal sealed class FileShelf {
    internal const int Limit=64;
    internal const long Lifetime=60000;
    internal readonly List<string> Staged=[];
    internal readonly List<(string Path,long Until)> Recent=[];
    static bool Same(string a,string b)=>string.Equals(a,b,StringComparison.OrdinalIgnoreCase);

    internal bool Add(string[] batch){
        if(batch.Length==0 || batch.Length>Limit)return false;
        var additions=new HashSet<string>(Staged,StringComparer.OrdinalIgnoreCase);
        var accepted=new List<string>();
        foreach(string path in batch){
            if(string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))return false;
            if(additions.Add(path))accepted.Add(path);
        }
        // Reject the entire batch on overflow, rather than silently exporting a subset.
        if(additions.Count>Limit)return false;
        Staged.AddRange(accepted);
        Recent.RemoveAll(r=>additions.Contains(r.Path));
        return true;
    }
    internal void Download(string path,long now){
        if(Staged.Any(x=>Same(x,path)))return;
        Recent.RemoveAll(r=>Same(r.Path,path));
        Recent.Insert(0,(path,now+Lifetime));
        if(Recent.Count>8)Recent.RemoveAt(8);
    }
    internal bool Expire(long now)=>Recent.RemoveAll(r=>r.Until<=now)>0;
    readonly HashSet<string> pinned=new(StringComparer.OrdinalIgnoreCase);
    internal void ClearStaged(){Staged.Clear();pinned.Clear();}
    internal bool Pinned(string path)=>pinned.Contains(path);
    internal bool TogglePin(string path){
        if(pinned.Remove(path))return true;
        return Add([path]) && pinned.Add(path);
    }
    internal bool CompleteDrag(string[] paths,bool copied,bool staged){
        if(!copied)return false;
        var sent=new HashSet<string>(paths,StringComparer.OrdinalIgnoreCase);
        return staged ? Staged.RemoveAll(p=>sent.Contains(p) && !Pinned(p))>0
                      : Recent.RemoveAll(r=>sent.Contains(r.Path))>0;
    }
    internal void Remove(string path){
        pinned.Remove(path);
        Staged.RemoveAll(x=>Same(x,path));
        Recent.RemoveAll(x=>Same(x.Path,path));
    }
}

// Watch only new entries in the current user's Downloads known folder.
// No recursive scan, browser history, past files, or file content reads.
internal sealed class DownloadRelay : IDisposable {
    [DllImport("shell32.dll")]static extern int SHGetKnownFolderPath(in Guid id,uint flags,nint token,out nint path);
    internal static string Folder(){
        Guid id=new("374DE290-123F-4565-9164-39C4925E467B");
        if(SHGetKnownFolderPath(id,0,0,out var ptr)<0)return "";
        try{return Marshal.PtrToStringUni(ptr)??"";}
        finally{Marshal.FreeCoTaskMem(ptr);}
    }

    static readonly string[] Incomplete=[".crdownload",".partial",".part",".tmp",".download",".opdownload",
        ".aria2",".td",".td.cfg",".bc!",".!ut",".xltd",".downloading",".temp"];
    internal static bool Temporary(string path)=>Incomplete.Any(x=>path.EndsWith(x,StringComparison.OrdinalIgnoreCase));
    readonly FileSystemWatcher watcher;
    readonly Action<string> ready;
    readonly System.Threading.Timer timer;
    readonly object gate=new();
    readonly Dictionary<string,Pending> pending=new(StringComparer.OrdinalIgnoreCase);
    sealed record Pending(long Born,long Due,long Size=-1,long Stamp=0);
    bool closed;
    internal DownloadRelay(string dir,Action<string> ready){
        this.ready=ready;
        watcher=new(dir){NotifyFilter=NotifyFilters.FileName|NotifyFilters.Size|NotifyFilters.LastWrite};
        timer=new(Check);
        watcher.Created+=(_,e)=>Consider(e.FullPath,true);
        watcher.Changed+=(_,e)=>Consider(e.FullPath,false);
        watcher.Deleted+=(_,e)=>Forget(e.FullPath);
        watcher.Renamed+=(_,e)=>{
            bool tracked=Forget(e.OldFullPath);
            if(tracked || Temporary(e.OldFullPath))Consider(e.FullPath,true);
        };
        try{watcher.EnableRaisingEvents=true;}
        catch{Dispose();throw;}
    }
    bool Forget(string path){lock(gate)return pending.Remove(path);}
    void Consider(string path,bool fresh){
        var name=Path.GetFileName(path);
        if(name.StartsWith('.') || name.StartsWith('~') || name.Equals("desktop.ini",StringComparison.OrdinalIgnoreCase) ||
           Temporary(path))return;
        lock(gate){
            if(closed)return;
            if(!pending.TryGetValue(path,out var old) && (!fresh || pending.Count>=128))return;
            long now=Environment.TickCount64;
            pending[path]=new(old?.Born??now,now+650);
            if(pending.Count==1 && old==null)timer.Change(700,Timeout.Infinite);
        }
    }
    enum State { Skip,Wait,Ready }
    static State Inspect(string path,Pending item,out Pending next){
        long now=Environment.TickCount64;
        next=item with{Due=now+1000};
        try{
            var f=new FileInfo(path);
            if(!f.Exists || (f.Attributes&(FileAttributes.Hidden|FileAttributes.System|FileAttributes.ReparsePoint))!=0)
                return State.Skip;
            if(f.Length==0 || File.Exists(path+".part") || File.Exists(path+".crdownload") ||
               File.Exists(path+".aria2") || File.Exists(path+".td.cfg"))return State.Wait;
            if(f.Length!=item.Size || f.LastWriteTimeUtc.Ticks!=item.Stamp){
                next=next with{Size=f.Length,Stamp=f.LastWriteTimeUtc.Ticks};
                return State.Wait;
            }
            // A writer that pauses between chunks must still block promotion.
            using var handle=File.OpenHandle(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
            return State.Ready;
        }catch(IOException){return State.Wait;}
        catch(UnauthorizedAccessException){return State.Skip;}
        catch(ArgumentException){return State.Skip;}
    }
    void Check(object? _){
        KeyValuePair<string,Pending>[] snapshot;
        lock(gate){
            if(closed)return;
            snapshot=pending.Where(p=>p.Value.Due<=Environment.TickCount64).ToArray();
        }
        foreach(var (path,entry) in snapshot){
            var state=Inspect(path,entry,out var next);
            lock(gate){
                if(closed)return;
                if(!pending.TryGetValue(path,out var live) || !ReferenceEquals(live,entry))continue;
                if(state==State.Wait && Environment.TickCount64-entry.Born<3600000){pending[path]=next;continue;}
                pending.Remove(path);
            }
            if(state==State.Ready)ready(path);
        }
        lock(gate)if(!closed && pending.Count>0)timer.Change(500,Timeout.Infinite);
    }
    public void Dispose(){
        lock(gate){closed=true;pending.Clear();timer.Dispose();}
        watcher.Dispose();
    }
}
