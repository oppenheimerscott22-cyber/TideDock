using System.Text.Json;
using System.Runtime.InteropServices;
namespace TideDock.Panels;

public sealed partial class DesktopPanel {
    const string Inbox="智能收件箱",InboxRoots="收件来源",Global="全局搜索";
    Action? updateChannels;
    string[] inboxEntries=[];
    public string[] InboxSources {get=>inboxEntries;set{inboxEntries=value;updateChannels?.Invoke();}}
    public Action<string[]>? InboxChanged {get;set;}
    static readonly string[] InFlight=[".crdownload",".partial",".part",".tmp",".download",".opdownload",
        ".aria2",".td",".td.cfg",".bc!",".!ut",".xltd",".downloading",".temp"];
    static bool Incomplete(string name)=>name.StartsWith('.')||name.StartsWith('~')||
        InFlight.Any(x=>name.EndsWith(x,StringComparison.OrdinalIgnoreCase));

    static string[] Children(string parent,string pattern="*"){
        try{return Directory.GetDirectories(parent,pattern);}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException){return [];}
    }
    // Only the local download directory. No browser history, messages or file contents.
    static string? DownloadSetting(string profile){
        try{
            using var stream=new FileStream(Path.Combine(profile,"Preferences"),FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            if(stream.Length>16*1024*1024)return null;
            using var doc=JsonDocument.Parse(stream);
            if(doc.RootElement.TryGetProperty("download",out var prefs) &&
               prefs.TryGetProperty("default_directory",out var dir))return dir.GetString();
        }catch(Exception ex) when(ex is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException){}
        return null;
    }
    static Dictionary<string,string> ReceiveFolders(string[] manual)=>ResolveInbox(manual,[]);
    static Dictionary<string,string> ResolveInbox(string[] manual,string[] indexed){
        var dirs=new InboxMap();
        void Add(string? raw,string tag,bool browser=false){
            if(string.IsNullOrWhiteSpace(raw)||!Path.IsPathFullyQualified(raw)||raw.StartsWith(@"\\")||raw.Length>1024)return;
            try{
                var path=Path.TrimEndingDirectorySeparator(Path.GetFullPath(raw));
                if((ValidSource(path)||browser && new DriveInfo(path).DriveType==DriveType.Fixed) &&
                    Directory.Exists(path)){
                    if(dirs.TryAdd(path,tag)){
                        if(!browser&&tag!="下载")dirs.Deep.Add(path);
                    }else if(browser&&dirs[path]!=tag&&!dirs.Deep.Contains(path))dirs[path]="下载";
                }
            }catch(Exception e) when(e is IOException or ArgumentException or NotSupportedException){}
        }
        var home=Folder(Environment.SpecialFolder.UserProfile);
        var docs=Folder(Environment.SpecialFolder.MyDocuments);
        Add(DownloadsFolder(),"下载",true);
        Add(Path.Combine(home,"Downloads"),"下载");
        var configured=ReceiveSettings(Folder(Environment.SpecialFolder.LocalApplicationData),Folder(Environment.SpecialFolder.ApplicationData),true);
        foreach(var item in configured.Direct)Add(item.Key,item.Value);
        foreach(var root in InboxBases(home,docs).Concat(indexed).Concat(configured.Bases).Distinct(PathOrder)){
            foreach(var (folder,label) in KnownInboxFolders)Add(Path.Combine(root,folder),label);
            foreach(var wx in Children(Path.Combine(root,"WXWork")))Add(Path.Combine(wx,"Cache","File"),"企业微信");
            foreach(var wx in Children(Path.Combine(root,"xwechat_files")))Add(Path.Combine(wx,"msg","file"),"微信");
            foreach(var wx in Children(Path.Combine(root,"WeChat Files")))Add(Path.Combine(wx,"FileStorage","File"),"微信");
            foreach(var qq in Children(Path.Combine(root,"Tencent Files"))){
                Add(Path.Combine(qq,"FileRecv"),"QQ");
                Add(Path.Combine(qq,"nt_qq","nt_data","File"),"QQ");
                Add(Path.Combine(qq,"nt_qq","nt_data","FileRecv"),"QQ");
            }
        }
        var local=Folder(Environment.SpecialFolder.LocalApplicationData);
        foreach(var (app,tag) in new[]{(@"Google\Chrome","Chrome"),(@"Microsoft\Edge","Edge"),
            ("Quark","夸克"),(@"BraveSoftware\Brave-Browser","Brave"),("Vivaldi","Vivaldi"),
            (@"Tencent\QQBrowser","QQ浏览器"),("Chromium","Chromium")}){
            var root=Path.Combine(local,app,"User Data");
            foreach(var profile in Children(root,"Profile *").Prepend(Path.Combine(root,"Default")))
                Add(DownloadSetting(profile),tag,true);
        }
        var roaming=Folder(Environment.SpecialFolder.ApplicationData);
        Add(DownloadSetting(Path.Combine(roaming,@"Opera Software\Opera Stable")),"Opera",true);
        foreach(var profile in Children(Path.Combine(roaming,@"Mozilla\Firefox\Profiles")))
            Add(FirefoxInbox(profile),"Firefox",true);
        foreach(var extra in manual){
            var (name,path)=ReadInboxSource(extra);
            if(!ValidSource(path))continue;
            try{
                path=Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
                if(!ValidSource(path)||new DriveInfo(path).DriveType==DriveType.Network)continue;
                dirs[path]=name;
                dirs.Deep.Add(path);
            }catch(Exception e) when(e is IOException or ArgumentException or NotSupportedException){}
        }
        return dirs;
    }
    static readonly EnumerationOptions BrowseOptions=new(){IgnoreInaccessible=true,
        AttributesToSkip=FileAttributes.System|FileAttributes.Hidden};

    // One directory at a time, with a cancellation point between entries.
    // Never descend through junctions, including a junction back into a source.
    static void Walk(IEnumerable<string> roots,Func<FileSystemInfo,bool> visit,CancellationToken stop,
                     bool full=false){
        var seen=new HashSet<string>(PathOrder);
        var pending=new Queue<string>(roots);
        while(pending.TryDequeue(out var path)){
            stop.ThrowIfCancellationRequested();
            if(!seen.Add(path))continue;
            try{
                foreach(var entry in new DirectoryInfo(path).EnumerateFileSystemInfos("*",BrowseOptions)){
                    stop.ThrowIfCancellationRequested();
                    if(!OrdinaryName(entry.Name)||entry.FullName.Length<=path.Length)continue;
                    if(entry is DirectoryInfo && (entry.Attributes&FileAttributes.ReparsePoint)==0 &&
                       (full || entry.Name is not ("node_modules" or ".git" or ".venv")))pending.Enqueue(entry.FullName);
                    if(!visit(entry))return;
                }
            }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException){}
        }
    }
    static Item Describe(FileSystemInfo info,string label){
        var date=info.LastWriteTime;
        long size=info is FileInfo f?f.Length:-1;
        return new(info.Name,info.FullName,size<0,label,date.ToString("yyyy/M/d  HH:mm"),
                   size<0?"":SizeText(size),date,size);
    }
    static List<Item> Incoming(Dictionary<string,string> roots,bool folders,CancellationToken stop)=>ReadChannel(roots,folders,stop,null);
    static List<Item> ReadChannel(Dictionary<string,string> roots,bool folders,CancellationToken stop,string? channel){
        bool Match(string name)=>channel==null||PathOrder.Equals(channel,name);
        bool Deep(KeyValuePair<string,string> pair)=>roots is InboxMap map?map.Deep.Contains(pair.Key):RecursiveSource(pair.Value);
        var rows=new List<Item>();
        if(folders){
            foreach(var pair in roots)rows.Add(new(pair.Key,pair.Key,true,pair.Value,
                Directory.Exists(pair.Key)?"可用":"暂不可用","",default,0));
            return rows;
        }
        var ordered=roots.OrderByDescending(pair=>pair.Key.Length).ToArray();
        var seen=new HashSet<string>(PathOrder);
        bool Include(FileSystemInfo entry){
            if(entry is not FileInfo f || Incomplete(f.Name)||!seen.Add(f.FullName))return true;
            try{
                var src=ordered.First(pair=>f.FullName.StartsWith(pair.Key.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase));
                if(!Match(src.Value)||File.Exists(f.FullName+".aria2"))return true;
                rows.Add(Describe(f,src.Value));
            }catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
            return true;
        }
        // Browser targets can even be D:\. Never import an entire volume or
        // recursively treat every dependency of an unpacked app as a download.
        foreach(var pair in roots.Where(x=>Match(x.Value)&&!Deep(x))){
            try{
                foreach(var file in new DirectoryInfo(pair.Key).EnumerateFiles("*",BrowseOptions)){
                    stop.ThrowIfCancellationRequested();Include(file);
                }
            }catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
        }
        Walk(roots.Where(x=>Match(x.Value)&&Deep(x)&&ValidSource(x.Key)).Select(x=>x.Key),Include,stop);
        return rows;
    }
    static bool RecursiveSource(string tag)=>tag is "手动添加" or "微信" or "QQ";

    const int SearchLimit=500;
    static void ReleaseCom(object? value){
        if(value!=null && Marshal.IsComObject(value))Marshal.FinalReleaseComObject(value);
    }
    // Windows Search is optional (some machines disable indexing). Use a
    // bounded literal predicate; paths returned by the index may be stale.
    static void Indexed(string term,HashSet<string> volumes,Func<FileSystemInfo,bool> visit,CancellationToken stop){
        if(term.Length<2 || term.Any(c=>!char.IsLetterOrDigit(c) && c is not ('.' or '-' or ' ')))return;
        dynamic? conn=null,rows=null,fields=null,field=null;
        try{
            var type=Type.GetTypeFromProgID("ADODB.Connection");
            if(type==null)return;
            conn=Activator.CreateInstance(type);
            if(conn==null)return;
            conn.ConnectionTimeout=2;conn.CommandTimeout=3;
            conn.Open("Provider=Search.CollatorDSO.1;Extended Properties=\"Application=Windows\";");
            stop.ThrowIfCancellationRequested();
            // ItemPathDisplay is localized (e.g. C:\用户) and is not a filesystem path.
            rows=conn.Execute($"SELECT TOP 500 System.ItemUrl FROM SYSTEMINDEX WHERE System.FileName LIKE '%{term}%'");
            fields=rows.Fields;field=fields.Item(0);
            while(!rows.EOF){
                stop.ThrowIfCancellationRequested();
                if(field.Value is string raw && Uri.TryCreate(raw,UriKind.Absolute,out var uri) && uri.IsFile &&
                   !uri.IsUnc && volumes.Contains(Path.GetPathRoot(uri.LocalPath)??"")){
                    string path=uri.LocalPath;
                    try{
                        var attr=File.GetAttributes(path);
                        if((attr&(FileAttributes.Hidden|FileAttributes.System))==0 &&
                           !visit(attr.HasFlag(FileAttributes.Directory)?new DirectoryInfo(path):new FileInfo(path)))break;
                    }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException){}
                }
                rows.MoveNext();
            }
        }catch(Exception ex) when(ex is not OperationCanceledException){/* Continue with directory enumeration. */}
        finally{
            try{rows?.Close();}catch{}
            try{conn?.Close();}catch{}
            ReleaseCom(field);ReleaseCom(fields);ReleaseCom(rows);ReleaseCom(conn);
        }
    }

    static List<Item> Discover(string text,bool full,string[] media,string[] inbox,
                               CancellationToken stop,Action<List<Item>> publish,string? home=null){
        var disks=DriveInfo.GetDrives().Where(d=>d.DriveType==DriveType.Fixed&&d.IsReady)
            .Select(d=>d.Name).ToHashSet(PathOrder);
        var hits=new Dictionary<string,(Item row,int score)>(PathOrder);
        using var matcher=new NameMatch(text);
        var timer=Stopwatch.StartNew();
        List<Item> Snapshot()=>hits.Values.OrderBy(x=>x.score).ThenByDescending(x=>x.row.Modified).Select(x=>x.row).ToList();
        bool Read(FileSystemInfo info){
            int rank=matcher.Score(info.Name);
            if(rank<0)return true;
            try{
                if(!hits.TryAdd(info.FullName,(Describe(info,Path.GetFileName(Path.GetDirectoryName(info.FullName))??""),rank)))return true;
                if(hits.Count==1||timer.ElapsedMilliseconds>=180){publish(Snapshot());timer.Restart();}
            }catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
            return hits.Count<SearchLimit;
        }
        if(!full&&home!=null&&File.Exists(IndexName(home))){
            QueryNames(home,text,SearchLimit,stop,Read);
            if(hits.Count>0)return Snapshot();
        }
        var priority=media.Concat(ReceiveFolders(inbox).Keys).Concat(AutoFolders())
            .Append(Folder(Environment.SpecialFolder.MyDocuments)).Where(ValidSource)
            .Where(d=>disks.Contains(Path.GetPathRoot(d)??"")&&Directory.Exists(d)).Distinct(PathOrder).ToArray();
        // The optional index may take seconds to wake. Let the primary walker
        // show results immediately; it alone owns the ICU matcher and ranking.
        var indexed=new System.Collections.Concurrent.ConcurrentQueue<FileSystemInfo>();
        var index=Task.Run(()=>Indexed(text,disks,info=>{indexed.Enqueue(info);return true;},stop),stop);
        void Drain(){
            while(hits.Count<SearchLimit&&indexed.TryDequeue(out var entry))Read(entry);
        }
        int step=0;
        bool Visit(FileSystemInfo entry){
            if((++step&255)==0)Drain();
            return hits.Count<SearchLimit&&Read(entry);
        }
        if(full){
            // Descend one branch at a time; don't retain every visited directory.
            var stack=new Stack<string>(disks);
            while(hits.Count<SearchLimit&&stack.TryPop(out var dir)){
                stop.ThrowIfCancellationRequested();
                foreach(var entry in SafeEntries(dir)){
                    stop.ThrowIfCancellationRequested();
                    if(!Visit(entry))break;
                    if(entry is DirectoryInfo)stack.Push(entry.FullName);
                }
            }
        }else Walk(priority,Visit,stop);
        if(hits.Count>0)publish(Snapshot());
        if(hits.Count<SearchLimit){
            index.WaitAsync(stop).GetAwaiter().GetResult();
            Drain();
        }
        return Snapshot();
    }
}
