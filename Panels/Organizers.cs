using System.Text.Json;
namespace TideDock.Panels;

public sealed partial class DesktopPanel {
    sealed record Organizer(string Name,string Path,bool Manual=false);
    static string? LocalContainer(string? raw,string desktop){
        try{
            if(string.IsNullOrWhiteSpace(raw)||!ValidSource(raw))return null;
            var path=Path.TrimEndingDirectorySeparator(Path.GetFullPath(raw));
            if(!ValidSource(path)||PathOrder.Equals(path,desktop)||new DriveInfo(path).DriveType!=DriveType.Fixed||
                !PlainFolder(path))return null;
            return path;
        }catch{return null;}
    }
    static JsonDocument? OrganizerConfig(string path){
        try{
            using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            return stream.Length<=8388608?JsonDocument.Parse(stream):null;
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException or JsonException){return null;}
    }
    static List<Organizer> DetectOrganizers(string user,string local,string roaming,string desktop,string docs)=>
        ScanOrganizers(user,local,roaming,desktop,docs,null);
    static List<Organizer> ScanOrganizers(string user,string local,string roaming,string desktop,string docs,HashSet<string>? watch){
        var result=new List<Organizer>();
        var seen=new HashSet<string>(PathOrder);
        void Add(string label,string? raw){
            if(LocalContainer(raw,desktop) is {} path&&seen.Add(path))result.Add(new(label,path));
        }
        static string? Value(JsonElement? e,string key)=>e is {ValueKind:JsonValueKind.Object} o&&
            o.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString():null;
        foreach(var app in new[]{"DeskBox","DeskIsland"}){
            foreach(var config in new[]{local,roaming}.Where(Path.IsPathFullyQualified).Distinct(PathOrder)){
                var data=Path.Combine(config,app,"data");
                if(watch!=null&&LocalContainer(data,desktop)!=null)watch.Add(data);
                using var settings=OrganizerConfig(Path.Combine(data,"settings.json"));
                var configured=LocalContainer(Value(settings?.RootElement,"defaultManagedStorageRootPath"),desktop);
                if(configured!=null)Add(app+" 分类",configured);
                using var layout=OrganizerConfig(Path.Combine(data,"widget-layout.json"));
                if(layout?.RootElement is not {ValueKind:JsonValueKind.Object} r||!r.TryGetProperty("layout",out var tree)||
                   tree.ValueKind!=JsonValueKind.Object||!tree.TryGetProperty("widgets",out var widgets)||widgets.ValueKind!=JsonValueKind.Array)continue;
                foreach(var widget in widgets.EnumerateArray()){
                    var path=LocalContainer(Value(widget,"mappedFolderPath"),desktop);
                    if(path==null||PathOrder.Equals(Path.GetDirectoryName(path),configured))continue;
                    Add(app+" · "+(Value(widget,"name")??Path.GetFileName(path)),path);
                }
            }
        }
        ReadOrganizerRoots(user,local,roaming,desktop,docs,Add,watch);
        foreach(var root in new[]{user,docs,desktop}.Where(Path.IsPathFullyQualified).Distinct(PathOrder)){
            var box=Path.Combine(root,"DeskBox");
            if(File.Exists(Path.Combine(box,".deskbox-managed-folders.manifest")))Add("DeskBox 分类",box);
            foreach(var name in new[]{"DeskIsland","DeskGo","腾讯桌面整理","360桌面助手","360DesktopLite","小智桌面","元气桌面","桌面整理","桌面收纳"}){
                var folder=LocalContainer(Path.Combine(root,name),desktop);
                if(folder==null)continue;
                var categories=new[]{"文档","视频","图片","音乐","文件夹","压缩包","应用与快捷方式","其他"};
                if(categories.Count(c=>Directory.Exists(Path.Combine(folder,c)))>=3&&
                    categories.Any(c=>SafeEntries(Path.Combine(folder,c)).Any()))
                    Add(name+" · 候选目录",folder);
            }
        }
        return result;
    }
    void ShowOrganizers(Grid shell,Grid root,Action<string> go){
        var (body,end,life)=ToolView(shell,root,"桌面收纳   /   与 Windows 桌面分开浏览");
        var panel=Put(body,Box("*","44 * 48 38"));
        var top=Put(panel,Box("* 100"));
        Put(top,Txt("自动跟随收纳路径 · 不移动文件或图标 · 手动入口保持固定",14,Soft));
        var entries=new StackPanel();Put(panel,Scroll(entries),0,1);
        var form=Put(panel,Box("180 10 * 12 110"),0,2);
        var name=Field(form,"软件名称");var path=Field(form,"粘贴其他收纳软件的分类目录",2);
        var state=Put(panel,Txt("",13,Soft),0,3);
        string desktop=Folder(Environment.SpecialFolder.DesktopDirectory);
        string? config=workHome==null?null:Path.Combine(workHome,"organizer-links.json");
        List<Organizer> detected=[],manual=[];
        bool loading=false,valid=true,queued=false;
        var listeners=new Dictionary<string,FileSystemWatcher>(PathOrder);
        var pulse=new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background,Dispatcher);
        void Schedule(int ms){
            if(life.IsCancellationRequested)return;
            pulse.Stop();pulse.Interval=TimeSpan.FromMilliseconds(ms);pulse.Start();
        }
        int posted=0;
        pulse.Tick+=(_,_)=>{pulse.Stop();if(body.IsVisible)Scan(true);};
        life.Register(()=>{
            pulse.Stop();
            foreach(var watcher in listeners.Values)watcher.Dispose();
            listeners.Clear();
        });
        void Changed(){
            if(life.IsCancellationRequested||Dispatcher.HasShutdownStarted||Interlocked.Exchange(ref posted,1)!=0)return;
            Dispatcher.InvokeAsync(()=>{Interlocked.Exchange(ref posted,0);Schedule(850);});
        }
        void Listen(HashSet<string> dirs){
            foreach(var old in listeners.Keys.Where(k=>!dirs.Contains(k)).ToArray()){
                listeners[old].Dispose();listeners.Remove(old);
            }
            foreach(var dir in dirs.Take(16)){
                if(listeners.ContainsKey(dir)||listeners.Count>=16)continue;
                FileSystemWatcher? watcher=null;
                try{
                    watcher=new FileSystemWatcher(dir){NotifyFilter=NotifyFilters.FileName|NotifyFilters.LastWrite};
                    bool managed=dir.EndsWith(@"\DeskBox\data",StringComparison.OrdinalIgnoreCase)||dir.EndsWith(@"\DeskIsland\data",StringComparison.OrdinalIgnoreCase);
                    foreach(var mask in managed?new[]{"settings.json","widget-layout.json"}:new[]{"*.ini","*.json","*.cfg","*.xml"})watcher.Filters.Add(mask);
                    watcher.Changed+=(_,_)=>Changed();watcher.Created+=(_,_)=>Changed();
                    watcher.Deleted+=(_,_)=>Changed();watcher.Renamed+=(_,_)=>Changed();
                    watcher.Error+=(_,_)=>Changed();
                    watcher.EnableRaisingEvents=true;listeners.Add(dir,watcher);
                }catch{watcher?.Dispose();}
            }
        }
        void Save(List<Organizer> next){
            if(config==null||!valid||loading){state.Text="当前无法保存，请刷新后再试";return;}
            try{
                var temp=config+".tmp";
                File.WriteAllText(temp,JsonSerializer.Serialize(next));
                File.Move(temp,config,true);manual=next;Draw();
            }catch{state.Text="未能保存本地入口，原目录未改动";}
        }
        void Draw(){
            entries.Children.Clear();
            foreach(var entry in detected.Concat(manual)){
                var row=Put(entries,Box("* 104"));
                var label=Box("232 *");
                Put(label,Txt(entry.Name,15,Ink,true));Put(label,Txt(entry.Path,13,Soft),1);
                Put(row,Btn(label,entry.Path,()=>{
                    if(LocalContainer(entry.Path,desktop)==null){state.Text="原目录不可用，请检查存储位置";return;}
                    end();go(entry.Path);
                },0,46));
                if(entry.Manual)Put(row,Btn(Txt("解除关联",13,Soft),"仅移除潮汐入口",()=>Save(manual.Where(x=>x!=entry).ToList()),100),1);
            }
            state.Text=!valid?"自定义列表读取失败，已保留原配置":entries.Children.Count==0?"未发现收纳目录，可在上方手动添加":"点击目录进入 · 解除关联不会删除文件";
        }
        async void Scan(bool quiet=false){
            if(life.IsCancellationRequested)return;
            if(loading){queued=true;return;}
            loading=true;pulse.Stop();
            bool redraw=!quiet;
            if(!quiet)state.Text="正在识别本地收纳目录…";
            try{
                var dirs=new HashSet<string>(PathOrder);
                var found=await Task.Run(()=>ScanOrganizers(Folder(Environment.SpecialFolder.UserProfile),
                    Folder(Environment.SpecialFolder.LocalApplicationData),Folder(Environment.SpecialFolder.ApplicationData),
                    desktop,Folder(Environment.SpecialFolder.MyDocuments),dirs));
                if(life.IsCancellationRequested)return;
                Listen(dirs);
                redraw|=!detected.SequenceEqual(found);
                detected=found;
                if(quiet)return;
                valid=true;
                if(config!=null&&File.Exists(config)){
                    using var json=OrganizerConfig(config);
                    manual=json?.Deserialize<List<Organizer>>()??throw new JsonException();
                    if(manual.Any(x=>x==null||!x.Manual||string.IsNullOrWhiteSpace(x.Name)||!ValidSource(x.Path)))throw new JsonException();
                }
            }catch{if(!quiet){valid=false;manual=[];}}
            finally{
                loading=false;
                if(!life.IsCancellationRequested){
                    if(redraw)Draw();
                    Schedule(queued?850:45000);queued=false;
                }
            }
        }
        Put(top,Btn(Txt("重新识别",14,Ink),"重新识别",()=>Scan(),98),1);
        Put(form,Btn(Txt("添加入口",14,Ink,true),"添加入口",()=>{
            string title=name.Text.Trim();
            if(title.Length is 0 or >32||LocalContainer(path.Text.Trim().Trim('"'),desktop) is not {} p){state.Text="填写名称和有效的本地分类目录，不能选整盘或系统桌面";return;}
            if(detected.Concat(manual).Any(x=>PathOrder.Equals(x.Path,p))){state.Text="此目录已有入口";return;}
            Save([..manual,new(title,p,true)]);
        },108,36,Card),4);
        Scan();
    }
}
