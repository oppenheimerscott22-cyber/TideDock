using Microsoft.Win32;
namespace TideDock.Panels;

public sealed partial class DesktopPanel {
    static readonly (string Label,string Dir)[] ReceiveApps=[
        ("微信",@"Tencent\WeChat"),("微信",@"Tencent\xwechat"),("微信",@"Tencent\Weixin"),
        ("QQ",@"Tencent\QQ"),("QQ",@"Tencent\QQNT"),("TIM",@"Tencent\TIM"),
        ("企业微信",@"Tencent\WXWork"),("钉钉","DingTalk"),("飞书","Feishu"),("Telegram","Telegram Desktop")];
    static IEnumerable<(string Label,string Dir)> ReceiveDirs(string local,string roaming){
        foreach(var app in ReceiveApps)
            foreach(var root in new[]{local,roaming}.Where(Path.IsPathFullyQualified).Distinct(PathOrder)){
                var path=Path.Combine(root,app.Dir);
                foreach(var child in new[]{"","config","settings"}){
                    var dir=Path.Combine(path,child);
                    if(LocalContainer(dir,"")!=null)yield return(app.Label,dir);
                }
            }
    }
    static (Dictionary<string,string> Direct,HashSet<string> Bases) ReceiveSettings(string local,string roaming,bool registry){
        var direct=new Dictionary<string,string>(PathOrder);
        var bases=new HashSet<string>(PathOrder);
        void Read(string label,string key,string raw){
            var k=key.Replace("_","").Replace("-","").ToLowerInvariant();
            bool container=k is "filesavepath" or "datapath" or "userdatapath" or "usersavedir" or "userdatadir";
            if(!container&&k is not ("filerecvpath" or "filerecvdir" or "receivefilepath" or "receivedfiledir" or
                "recvfilepath" or "recvfiledir" or "receivepath" or "receivedir" or "downloadpath" or "downloaddir" or
                "filedownloadpath" or "filedownloaddir" or "filetransferpath" or "接收文件夹" or "文件接收路径"))return;
            if(raw.Length>1024)return;
            var value=raw.Trim().Trim('"');
            if(value.StartsWith("%USERPROFILE%",StringComparison.OrdinalIgnoreCase))value=Folder(Environment.SpecialFolder.UserProfile)+value[13..];
            if(LocalContainer(value,"") is not {} path)return;
            if(container){
                bases.Add(path);
                if(Path.GetFileName(path).ToLowerInvariant() is "tencent files" or "xwechat_files" or "wechat files" or "wxwork")
                    bases.Add(Path.GetDirectoryName(path)!);
                if(Path.GetFileName(path).ToLowerInvariant()!="filerecv")return;
            }
            if(new[]{local,roaming,Folder(Environment.SpecialFolder.UserProfile),Folder(Environment.SpecialFolder.MyDocuments),
                Folder(Environment.SpecialFolder.DesktopDirectory),Folder(Environment.SpecialFolder.Windows),Folder(Environment.SpecialFolder.ProgramFiles)}
                .Contains(path,PathOrder)||path.Split('\\').Any(x=>x.ToLowerInvariant() is "cache" or "temp" or "logs" or "appdata"))return;
            direct.TryAdd(path,label);
        }
        foreach(var (label,dir) in ReceiveDirs(local,roaming)){
            foreach(var f in SafeEntries(dir).OfType<FileInfo>().Take(100)){
                if(f.Extension.ToLowerInvariant() is not (".json" or ".ini" or ".xml" or ".cfg"))continue;
                if(!new[]{"config","setting","user","global","file","download","preferences","receive"}.Any(k=>f.Name.StartsWith(k,StringComparison.OrdinalIgnoreCase)))continue;
                try{ReadOrganizerFile(f,(k,v)=>Read(label,k,v));}
                catch(Exception e)when(e is IOException or UnauthorizedAccessException or ArgumentException or System.Xml.XmlException or System.Text.Json.JsonException){}
            }
        }
        if(registry)foreach(var (label,dir) in ReceiveApps){
            try{
                using var key=Registry.CurrentUser.OpenSubKey(@"Software\"+dir,false);
                if(key!=null)foreach(var k in key.GetValueNames().Where(x=>x.Contains("path",StringComparison.OrdinalIgnoreCase)||x.EndsWith("dir",StringComparison.OrdinalIgnoreCase)))
                    if(key.GetValue(k) is string v)Read(label,k,v);
            }catch(Exception e)when(e is UnauthorizedAccessException or IOException or System.Security.SecurityException){}
        }
        return(direct,bases);
    }
    static List<Item> MediaWithInbox(string view,IEnumerable<string> roots,string[] manual,Dictionary<string,string> received,CancellationToken token){
        var deep=received is InboxMap map?map.Deep:new HashSet<string>(received.Keys,PathOrder);
        var result=Library(view,roots.Concat(deep),manual,token);
        var known=new HashSet<string>(result.Select(x=>x.Path),PathOrder);
        foreach(var p in received.Keys.Where(p=>!deep.Contains(p)&&ValidSource(p))){
            token.ThrowIfCancellationRequested();
            if(view==Sources){
                if(known.Add(p))result.Add(new(p,p,true,"收件 · 仅本层","可用","",default,0));
                continue;
            }
            foreach(var entry in SafeEntries(p)){
                token.ThrowIfCancellationRequested();
                if(entry is not FileInfo f||Incomplete(f.Name)||!(view==Pictures?PhotoTypes:MovieTypes).Contains(f.Extension)||!known.Add(f.FullName))continue;
                try{result.Add(Describe(f,Path.GetFileName(p)));}catch(IOException){}
            }
        }
        return result;
    }
    static bool FollowView(string path)=>path is Inbox or InboxRoots or Pictures or Videos or Sources||IsChannel(path);
    Action FollowSources(Grid root,FileSide[] sides){
        var clock=new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background,Dispatcher);
        var watches=new List<FileSystemWatcher>();
        CancellationTokenSource? scope=null;
        string[]? previous=null;
        int posted=0;
        void Delay(int ms){clock.Stop();clock.Interval=TimeSpan.FromMilliseconds(ms);clock.Start();}
        void Changed(){
            if(Dispatcher.HasShutdownStarted||Interlocked.Exchange(ref posted,1)!=0)return;
            Dispatcher.InvokeAsync(()=>{Interlocked.Exchange(ref posted,0);if(scope!=null)Delay(1000);});
        }
        void Listen(){
            foreach(var watcher in watches)watcher.Dispose();
            watches.Clear();
            foreach(var (_,dir) in ReceiveDirs(Folder(Environment.SpecialFolder.LocalApplicationData),Folder(Environment.SpecialFolder.ApplicationData)).Take(16)){
                FileSystemWatcher? w=null;
                try{
                    w=new(dir){NotifyFilter=NotifyFilters.FileName|NotifyFilters.LastWrite};
                    foreach(var pattern in new[]{"*.ini","*.json","*.cfg","*.xml"})w.Filters.Add(pattern);
                    w.Changed+=(_,_)=>Changed();w.Created+=(_,_)=>Changed();w.Renamed+=(_,_)=>Changed();w.Deleted+=(_,_)=>Changed();
                    w.EnableRaisingEvents=true;watches.Add(w);
                }catch{w?.Dispose();}
            }
        }
        bool busy=false;
        clock.Tick+=async (_,_)=>{
            clock.Stop();
            if(scope==null)return;
            if(busy){Delay(1500);return;}
            busy=true;
            var owner=scope;var token=owner.Token;var manual=InboxSources;var media=MediaSources;
            try{
                var signature=await Task.Run(()=>{
                    var dirs=PanelInbox(manual,token);
                    return dirs.Select(x=>x.Value+"|"+x.Key+"|"+Directory.Exists(x.Key))
                        .Concat(AutoFolders().Concat(media).Where(Directory.Exists)).OrderBy(x=>x,PathOrder).ToArray();
                },token);
                if(owner!=scope)return;
                bool changed=previous!=null&&!previous.SequenceEqual(signature,PathOrder);
                previous=signature;
                if(changed)foreach(var s in sides){
                    if(!s.Body.IsVisible||!FollowView(s.Path))continue;
                    var filter=s.Search.Text;s.Refresh();
                    if(filter.Length>0)s.Search.Text=filter;
                }
            }catch(Exception e)when(e is OperationCanceledException or IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException){}
            finally{busy=false;if(scope==owner&&!clock.IsEnabled)Delay(45000);}
        };
        void Update(){
            bool active=root.IsVisible&&sides.Any(s=>s.Body!=null&&s.Body.IsVisible&&FollowView(s.Path));
            if(active==(scope!=null))return;
            if(active){scope=new();Listen();Delay(100);}
            else{
                clock.Stop();scope?.Cancel();scope?.Dispose();scope=null;
                foreach(var w in watches)w.Dispose();watches.Clear();
            }
        }
        root.IsVisibleChanged+=(_,_)=>Dispatcher.InvokeAsync(Update);
        return Update;
    }
}
