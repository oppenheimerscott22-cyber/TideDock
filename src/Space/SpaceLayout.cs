using System.Text.Json;
using System.Text.Json.Serialization;

namespace TideDock.Space;

// Only this application's JSON is writable. A shelf is a set of references, not a
// directory. Grouping, scene changes and undo can never rename or move a shell item.
internal sealed class SpaceItem {
    public string Exclude {get;set;}="";
    public bool AutoReceive {get;set;}=true;
    public string Id {get;set;}=Guid.NewGuid().ToString("N");
    public string Kind {get;set;}="File";
    public string Title {get;set;}="";
    public string Folder {get;set;}="";
    public string Original {get;set;}="";
    public List<string> Order {get;set;}=[];
    public List<string> Links {get;set;}=[];
    public string Text {get;set;}="";
    public List<SpaceTask> Tasks {get;set;}=[];
    public bool Categories {get;set;}
    public bool Alphabetical {get;set;}
    public bool OffRing {get;set;}
    public bool Managed {get;set;}
    public string Accept {get;set;}="";
    public SpaceRect? Standalone {get;set;}
    public Dictionary<string,string> Rules {get;set;}=new();
}
internal sealed record SpaceTask(string Text,bool Done);
internal sealed record SpaceRect(int X,int Y,int W,int H);
internal sealed class SpaceGroup {
    public string Id {get;set;}=Guid.NewGuid().ToString("N");
    public List<SpaceItem> Tabs {get;set;}=[];
    public int Index {get;set;}
    public string Navigation {get;set;}="Tabs";
    public bool Compact {get;set;}
    public SpaceLook? Individual {get;set;}
    public bool Locked {get;set;}
    public SpaceRect? Reference {get;set;}
    public Dictionary<string,SpaceRect> Positions {get;set;}=new();
    public List<CardPose> Poses {get;set;}=[];
    public List<string> Scenes {get;set;}=[];
    [JsonIgnore] public SpaceItem Active=>Tabs[Math.Clamp(Index,0,Tabs.Count-1)];
    public void Advance(int step)=>Index=(Index+step+Tabs.Count)%Tabs.Count;
    public void Place(string profile,SpaceRect bounds){
        Positions[profile]=bounds;
        if(Positions.Count>48)Positions.Remove(Positions.Keys.First(k=>k!=profile));
    }
}

internal sealed class SpaceLayout {
    internal static readonly string[] Modes=["日常","工作","学习","游戏","极简","自选"];
    public int Schema {get;set;}=1;
    public string Mode {get;set;}="日常";
    public List<SpaceGroup> Groups {get;set;}=[];
    public bool Follow {get;set;}=true;
    public bool Live {get;set;}
    public bool Ring {get;set;}
    public bool PreferRing {get;set;}
    public bool FullAtEdge {get;set;}
    public SpaceFinish? Finish {get;set;}
    public SpaceLook Look {get;set;}=new();
    public int AppearanceRevision {get;set;}
    internal void LoadAppearance(){
        Look=Look.Checked();
        // Migrate the old preset once. Keep individual overrides and explicitly tuned values.
        if(AppearanceRevision<1){
            if(Look is {Surface:"跟随" or "原生亚克力",Opacity:80,Strength:60,CardOutline:false}
                && (Look.Surface!="跟随"||Finish is null or {Opacity:.8,Intensity:.6}))
                Look=Look with{Surface="原生亚克力",Opacity=20};
            AppearanceRevision=1;
        }
        if(Look.Surface=="跟随"&&Finish is {} f)
            Look=Look with{Opacity=(int)Math.Round(f.Opacity*100),Strength=(int)Math.Round(f.Intensity*100)};
    }
    public Dictionary<string,SpaceRect> RingCenters {get;set;}=new();
    public List<RingPin> RingPins {get;set;}=[];
    public List<string> RingOrder {get;set;}=[];
    internal SpaceItem[] Folders()=>Groups.SelectMany(g=>g.Tabs).Where(t=>t.Kind=="File")
        .OrderBy(t=>RingOrder.IndexOf(t.Id) is int i&&i>=0?i:int.MaxValue).ToArray();
    public bool Restore {get;set;}=true;
    public bool AutoDesktop {get;set;}
    public int FilingDelay {get;set;}=10;
    public bool ImportedFiling {get;set;}
    public List<FilingRule> FilingRules {get;set;}=[];
    public Dictionary<string,long> Released {get;set;}=new();
    internal void Release(string path){
        try{
            if(Released.Count>=500)Released.Remove(Released.Keys.First());
            Released[path.ToUpperInvariant()]=File.GetLastWriteTimeUtc(path).Ticks;
        }catch{}
    }
    public bool AutoDownloads {get;set;}
    public bool DoubleSpace {get;set;}
    public bool KeepDesktop {get;set;}=true;
    public string SpaceKey {get;set;}="关闭";
    public bool Clips {get;set;}
    public string ClipExcept {get;set;}="";
    public bool Suspend {get;set;}=true;
    public bool Wheel {get;set;}=true;
    public bool HoverSwitch {get;set;}
    public string Selected {get;set;}="";
    [JsonIgnore] public SpaceGroup Focus=>Groups.FirstOrDefault(g=>g.Id==Selected)??Groups[0];
    public static bool ValidFolder(string? path){
        try{
            if(!Path.IsPathFullyQualified(path!)||path!.StartsWith(@"\\")||path.StartsWith("//")||
                !char.IsAsciiLetter(path[0])||path[1]!=':'||path[2]!='\\'||path.IndexOf(':',2)>=0)return false;
            if(new DriveInfo(path).DriveType!=DriveType.Fixed)return false;
            for(DirectoryInfo? f=new(Path.GetFullPath(path));f!=null;f=f.Parent)
                if(!f.Exists||(f.Attributes&FileAttributes.ReparsePoint)!=0)return false;
            return true;
        }catch{return false;}
    }
    internal static bool Plain(string path){
        try{return ValidFolder(Path.GetDirectoryName(path))&&(File.GetAttributes(path)&FileAttributes.ReparsePoint)==0;}
        catch{return false;}
    }
    internal static string Category(string path,bool folder)=>folder?"文件夹":Path.GetExtension(path).ToLowerInvariant() switch{
        ".exe" or ".lnk" or ".url" or ".appref-ms"=>"应用",
        ".jpg" or ".jpeg" or ".bmp" or ".png" or ".webp" or ".gif" or ".svg" or ".heic" or ".avif"=>"图片",
        ".mp4" or ".mp3" or ".mkv" or ".mov" or ".flac" or ".avi" or ".wav" or ".webm" or ".m4a"=>"影音",
        ".docx" or ".pdf" or ".doc" or ".txt" or ".pptx" or ".xlsx" or ".xls" or ".ppt" or ".wps" or ".md" or ".csv"=>"文档",
        ".zip" or ".rar" or ".tar" or ".gz" or ".7z"=>"压缩包",_=>"其他"
    };
    internal bool Valid()=>Schema==1 && Released!=null&&FilingRules!=null&&FilingRules.All(r=>r is {Target:not null,Widget:not null,Include:not null,Exclude:not null})&&
        Look!=null && RingPins!=null&&RingPins.All(p=>p is {U:>=0 and <=1,V:>=0 and <=1})&&
        RingCenters!=null&&RingOrder!=null&&Modes.Contains(Mode) && Groups.Count is >0 and <=128 &&
        Groups.All(g=>g.Tabs.Count is >0 and <=48 && g.Index>=0 && g.Index<g.Tabs.Count &&
            g.Scenes!=null&&g.Positions!=null&&g.Positions.Values.All(p=>p!=null)&&
            g.Poses!=null&&g.Poses.All(p=>p is {W:>0 and <=100000,H:>0 and <=100000,U:>=0 and <=1,V:>=0 and <=1})&&
        g.Tabs.All(t=>t.Kind!=null&&t.Title!=null&&t.Order!=null&&t.Links!=null&&t.Tasks!=null&&t.Text!=null&&t.Folder!=null&&t.Original!=null&&t.Rules!=null&&t.Accept!=null))&&
        Groups.Select(g=>g.Id).Distinct().Count()==Groups.Count;
    public SpaceGroup Add(string kind,string title,string folder=""){
        var g=new SpaceGroup{Tabs=[new(){Kind=kind,Title=title,Folder=folder}]};
        Groups.Add(g);Selected=g.Id;return g;
    }
    public bool Join(SpaceGroup moving,SpaceGroup target){
        if(moving==target||moving.Locked||target.Locked||!Groups.Contains(target)||!Groups.Contains(moving)||
            moving.Tabs.Count+target.Tabs.Count>48)return false;
        target.Index=target.Tabs.Count+moving.Index;target.Tabs.AddRange(moving.Tabs);
        target.Scenes=target.Scenes.Union(moving.Scenes).ToList();
        Groups.Remove(moving);Selected=target.Id;return true;
    }
    public SpaceGroup? Separate(SpaceGroup g){
        if(g.Locked||g.Tabs.Count<2||Groups.Count>=128||!Groups.Contains(g))return null;
        var separated=new SpaceGroup{Tabs=[g.Active],Scenes=[..g.Scenes],Compact=false,Individual=g.Individual,Reference=g.Active.Standalone};
        g.Tabs.RemoveAt(g.Index);g.Index=Math.Min(g.Index,g.Tabs.Count-1);
        Groups.Insert(Groups.IndexOf(g)+1,separated);Selected=separated.Id;return separated;
    }
    internal static string DeskData=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"DeskBox","data");
    internal static string? ReadSmall(string file){
        if(!Plain(file))return null;
        using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        if(stream.Length>8*1024*1024)return null;
        using var reader=new StreamReader(stream);
        return reader.ReadToEnd();
    }
    internal static SpaceLayout? Snapshot(string folder){
        string file=Path.Combine(folder,"widget-layout.json");
        if(ReadSmall(file) is not {} text)return null;
        using var doc=JsonDocument.Parse(text,new(){MaxDepth=64});
        var root=doc.RootElement;
        if(root.TryGetProperty("schemaVersion",out var version)&&version.GetInt32()>3)return null;
        var tree=root.TryGetProperty("layout",out var inner)?inner:root;
        static string Str(JsonElement e,string key)=>e.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString()??"":"";
        static bool Flag(JsonElement e,string key,bool fallback)=>e.TryGetProperty(key,out var v)?v.ValueKind==JsonValueKind.True:fallback;
        static string Key(string id)=>Guid.TryParse(id,out var guid)?guid.ToString("N"):id;
        static SpaceRect? Bounds(JsonElement e){
            int? Num(string key)=>e.TryGetProperty(key,out var n)&&n.ValueKind==JsonValueKind.Number&&n.TryGetDouble(out var v)&&
                v is >-100000 and <100000?(int)Math.Round(v):null;
            return Num("x") is int x&&Num("y") is int y&&Num("width") is int w&&Num("height") is int h&&w>0&&h>0?
                new(x,y,w,h):null;
        }
        var model=new SpaceLayout{Finish=SpaceFinish.Read(folder),Wheel=Flag(tree,"widgetGroupWheelSwitchEnabled",true),
            HoverSwitch=Flag(tree,"widgetGroupHoverSwitchEnabled",false)};
        var loose=new Dictionary<string,(SpaceItem Item,JsonElement Json)>(StringComparer.OrdinalIgnoreCase);
        foreach(var e in tree.GetProperty("widgets").EnumerateArray().Take(96)){
            string id=Key(Str(e,"id")),kind=Str(e,"widgetKind");
            if(id.Length==0||kind is not ("File" or "Todo" or "QuickCapture" or "Music" or "Weather" or "Glance" or "Search" or "Clipboard"))continue;
            string title=Str(e,"name").Trim();
            var item=new SpaceItem{Original=id,Kind=kind,Title=title==""?kind:title[..Math.Min(60,title.Length)]};
            if(kind=="File"){
                var path=Str(e,"mappedFolderPath");
                if(!ValidFolder(path))continue;
                item.Folder=Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
                // Only base names affect presentation. Never launch items from this manifest.
                if(e.TryGetProperty("items",out var order)&&order.ValueKind==JsonValueKind.Array)
                    item.Order=order.EnumerateArray().Take(1500)
                        .OrderBy(x=>x.TryGetProperty("sortOrder",out var n)&&n.ValueKind==JsonValueKind.Number?n.GetDouble():0)
                        .Select(x=>Path.GetFileName(Str(x,"path"))).Where(x=>x.Length>0).ToList();
            }
            item.Standalone=Bounds(e);
            loose.TryAdd(id,(item,e));
        }
        void Add(JsonElement e,List<SpaceItem> members){
            if(members.Count==0)return;
            var active=Key(Str(e,"activeMemberId"));
            var nav=Str(e,"navigationStyle");
            if(nav is "" or "FollowDefault")nav=Str(tree,"widgetGroupDefaultNavigationStyle");
            var group=new SpaceGroup{Tabs=members,Reference=Bounds(e),Compact=Flag(e,"isCollapsed",false),
                Locked=Flag(e,"isPositionLocked",false),Navigation=nav is "DotStack" or "Stack" or "EqualTabs"?nav:"Tabs",
                Index=Math.Max(0,members.FindIndex(x=>x.Original==active))};
            if(Flag(e,"isVisible",true)&&!Flag(e,"isDisabled",false))group.Scenes.Add("日常");
            if(members.Any(t=>t.Kind is "Todo" or "QuickCapture" or "File"))group.Scenes.Add("工作");
            if(members.Any(t=>t.Kind is "Todo" or "QuickCapture" or "Glance"||t.Title.Contains("文档")))group.Scenes.Add("学习");
            if(members.Any(t=>t.Kind=="Music"))group.Scenes.Add("游戏");
            model.Groups.Add(group);
        }
        if(Flag(tree,"widgetGroupsEnabled",true)&&tree.TryGetProperty("widgetGroups",out var groups)&&groups.ValueKind==JsonValueKind.Array)
            foreach(var g in groups.EnumerateArray()){
                List<SpaceItem> members=[];
                foreach(var node in g.GetProperty("memberIds").EnumerateArray().Take(48))
                    if(loose.Remove(Key(node.GetString()??""),out var pair))members.Add(pair.Item);
                Add(g,members);
            }
        foreach(var pair in loose.Values)Add(pair.Json,[pair.Item]);
        return model.Valid()?model:null;
    }
    public static SpaceLayout Create(string? source){
        SpaceLayout? data=null;
        if(source!=null)try{data=Snapshot(source);}catch(Exception e){App.Log("space snapshot "+e.GetType().Name);}
        data??=new();
        if(data.Groups.Count==0){
            data.Add("File","桌面",Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)).Scenes=["日常","工作"];
            data.Add("Glance","时光").Scenes=["日常","学习"];
            data.Add("Todo","待办").Scenes=["工作","学习"];
            data.Add("QuickCapture","随记").Scenes=["工作","学习"];
        }
        data.Selected=(data.Groups.FirstOrDefault(g=>g.Scenes.Contains("日常"))??data.Groups[0]).Id;
        return data;
    }
    // Preserve local arrangements, notes and references when a third-party folder changes.
    public bool FollowFrom(SpaceLayout other){
        var sources=other.Groups.SelectMany(g=>g.Tabs).Where(t=>t.Original!=""&&t.Kind=="File")
            .ToDictionary(t=>t.Original,StringComparer.OrdinalIgnoreCase);
        bool changed=false;
        foreach(var item in Groups.SelectMany(g=>g.Tabs))
            if(item.Kind=="File"&&sources.TryGetValue(item.Original,out var fresh)&&item.Folder!=fresh.Folder){
                item.Folder=fresh.Folder;item.Order=fresh.Order;changed=true;
            }
        return changed;
    }
}

internal sealed class SpaceStore(string home) {
    internal string FileName=>Path.Combine(home,"TideSpace","workspace.json");
    internal bool Recovered,Blocked;
    public SpaceLayout Read(){
        bool damaged=false;
        foreach(var file in new[]{FileName,FileName+".bak"}){
            if(!File.Exists(file))continue;
            try{
                var data=JsonSerializer.Deserialize<SpaceLayout>(SpaceLayout.ReadSmall(file)??"");
                if(data!=null&&data.Valid()){Recovered=damaged;return data;}
            }catch(Exception e){App.Log("space read "+e.GetType().Name);}
            damaged=true;
        }
        Blocked=damaged;
        return SpaceLayout.Create(SpaceLayout.DeskData);
    }
    public void Save(SpaceLayout data){
        if(Blocked||!data.Valid())throw new InvalidDataException();
        var folder=Path.GetDirectoryName(FileName)!;
        Directory.CreateDirectory(folder);
        if(!SpaceLayout.ValidFolder(folder))throw new IOException();
        var bytes=JsonSerializer.SerializeToUtf8Bytes(data);
        if(bytes.Length>8*1024*1024)throw new InvalidDataException();
        var temp=FileName+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                stream.Write(bytes);stream.Flush(true);
            }
            if(!File.Exists(FileName))File.Move(temp,FileName);
            else if(Recovered)File.Move(temp,FileName,true);
            else File.Replace(temp,FileName,FileName+".bak");
            Recovered=false;
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }
}
