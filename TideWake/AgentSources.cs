using System.Text.Json;
using System.Text.RegularExpressions;
using AI_Island.Services;
using TidePanel;
internal static class AgentSources{
    internal sealed record Entry(string Agent,string Id,string Path,string Title,long Stamp,bool V2=false,string Folder="",string Model="",string Effort=""){
        internal string Key=>ConversationFeed.Hash(Agent+":"+Id);
        internal bool BuddyDesktop {get;init;}
        internal long BuddyPin {get;init;}
        internal long BuddyActivity {get;init;}
    }
    internal static bool BuddyUnavailable(List<Entry> rows)=>rows is AgentBuddyIndex.Offline;
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string,(long stamp,string label)> titles=new();
    static string FriendlyTitle(FileInfo file,string id,string fallback){
        try{
            if(titles.TryGetValue(file.FullName,out var cached)&&cached.stamp==file.LastWriteTimeUtc.Ticks)return cached.label;
            using var stream=file.Open(FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            byte[] initial=new byte[Math.Min(stream.Length,32768)];
            int n=stream.ReadAtLeast(initial,initial.Length,false);
            string label=fallback;
            foreach(var row in System.Text.Encoding.UTF8.GetString(initial,0,n).Split('\n').Take(16)){
                if(!row.Contains("user"))continue;
                try{
                    using var doc=JsonDocument.Parse(row);
                    var item=doc.RootElement;
                    if(S(item,"sessionId") is {Length:>0} other&&other!=id)continue;
                    var (role,body,_)=BuddyText(item);
                    if(role!="user"||body.StartsWith('<')||body.Contains("<system-reminder>")||body.Contains("<environment_context>"))continue;
                    var text=TideHistory.Title(body);
                    if(text.Length==0)continue;
                    label=text[..Math.Min(96,text.Length)];break;
                }catch(JsonException){}
            }
            if(titles.Count>3000)titles.Clear();
            titles[file.FullName]=(file.LastWriteTimeUtc.Ticks,label);
            return label;
        }catch(IOException){return fallback;}catch(UnauthorizedAccessException){return fallback;}
    }
    // One device-scoped switch governs the native feed, imported threads and resume.
    // Pairing or permission to display a window alone never grants history access.
    internal static bool Enabled(string owner)=>SyncEnabled(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"TideWake","Link"),owner);
    internal static bool SyncEnabled(string folder,string owner){
        try{
            var f=Path.Combine(folder,"history-device");
            return owner.Length==64&&File.Exists(f)&&!File.GetAttributes(f).HasFlag(FileAttributes.ReparsePoint)&&File.ReadAllText(f)==owner;
        }catch{return false;}
    }
    internal static bool Supports(string a)=>a is "agy" or "claude" or "copilot" or "opencode" or "mimo" or "zcode" or "buddycn" or "buddyglobal";
    static bool Safe(FileSystemInfo f){
        if(!f.Exists||f.Attributes.HasFlag(FileAttributes.ReparsePoint))return false;
        for(DirectoryInfo? p=f is FileInfo file?file.Directory:((DirectoryInfo)f).Parent;p!=null;p=p.Parent)if(p.Attributes.HasFlag(FileAttributes.ReparsePoint))return false;
        return true;
    }
    // A moved data root is allowed only when it is explicitly pinned on this PC.
    // Never follow links below the pinned root, and never accept a location from a phone.
    internal static DirectoryInfo? PinnedRoot(string home,string agent,string folderName){
        var source=new DirectoryInfo(Path.Combine(home,folderName));
        if(Safe(source))return source;
        if(!AgentClients.Buddy(agent)||!OperatingSystem.IsWindows()||!source.Exists||
          !source.Attributes.HasFlag(FileAttributes.ReparsePoint)||!Safe(new DirectoryInfo(home)))return null;
        var pin=new FileInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"TideWake","paths",agent+"-history.txt"));
        if(!Safe(pin)||pin.Length>1024)return null;
        string path=File.ReadAllText(pin.FullName).Trim();
        if(!Path.IsPathFullyQualified(path)||path.StartsWith(@"\\")||new DriveInfo(Path.GetPathRoot(path)!).DriveType!=DriveType.Fixed)return null;
        var target=new DirectoryInfo(path);
        if(!Safe(target)||target.Parent==null||!target.Name.TrimStart('.').Equals(folderName.TrimStart('.'),StringComparison.OrdinalIgnoreCase))return null;
        return source.ResolveLinkTarget(false)?.FullName.Equals(target.FullName,StringComparison.OrdinalIgnoreCase)==true?target:null;
    }
    // Receipt polling must not walk the text of every unrelated WorkBuddy chat.
    // Resolve only the selected edition + UUID. Two candidate projects are ambiguous.
    internal static Entry? BuddyEntry(string home,string agent,string native){
        if(!AgentClients.Buddy(agent)||!Guid.TryParseExact(native,"D",out var id)||id==Guid.Empty)return null;
        try{
            var app=PinnedRoot(home,agent,agent=="buddycn"?".workbuddy":".workbuddy-ai");
            if(app==null)return null;
            var projects=new DirectoryInfo(Path.Combine(app.FullName,"projects"));
            if(!Safe(projects))return null;
            Entry? result=null;
            foreach(var folder in projects.EnumerateDirectories().Where(Safe)){
                var f=new FileInfo(Path.Combine(folder.FullName,native+".jsonl"));
                if(!Safe(f)||f.Length==0)continue;
                if(result!=null)return null;
                result=new(agent,native,f.FullName,"",new DateTimeOffset(f.LastWriteTimeUtc).ToUnixTimeMilliseconds());
            }
            return result==null?null:AgentBuddyIndex.Resolve(app,result);
        }catch(IOException){}catch(UnauthorizedAccessException){}
        return null;
    }
    internal static List<Entry> Index(string home,string agent){
        var list=new List<Entry>();
        try{
            if(agent=="agy"){
                var rows=AgentArchive.Snapshot(home);
                rows.AddRange(AgentAgyApp.Index(home));
                return rows;
            }
            if(agent is "opencode" or "mimo" or "zcode"){
                var cli=LocalApps.Find("opencode",@"OpenCode\bin\opencode2.exe",@"OpenCode\opencode.exe");
                string data=Path.Combine(home,".local","share");
                if(home==Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)&&
                    Environment.GetEnvironmentVariable("XDG_DATA_HOME") is {Length:>0} rootDir&&
                    Path.IsPathFullyQualified(rootDir)&&!rootDir.StartsWith(@"\\")&&Safe(new DirectoryInfo(rootDir)))data=rootDir;
                if(agent=="opencode"&&cli!=""&&Path.GetFileName(Path.GetDirectoryName(cli))=="bin"){
                    var root=Path.GetFullPath(Path.Combine(Path.GetDirectoryName(cli)!,"..","data"));
                    if(Directory.Exists(root))data=root;
                }
                string path=agent switch{
                    "zcode"=>Path.Combine(home,".zcode","cli","db","db.sqlite"),
                    "mimo"=>Path.Combine(data,"mimocode","mimocode.db"),
                    _=>Path.Combine(data,"opencode","opencode.db")};
                if(!Safe(new FileInfo(path)))return [];
                var tables=new HashSet<string>();
                ReadOnlySqlite.Query(path,"SELECT name FROM sqlite_master WHERE type='table' AND name IN ('session','session_v2','session_message','part','message')",s=>tables.Add(ReadOnlySqlite.Text(s,0)));
                void Scan(bool v2){
                  string table=v2?"session_v2":"session";
                  if(!tables.Contains(table)||!tables.Contains(v2?"session_message":"message"))return;
                  string any=v2?"EXISTS(SELECT 1 FROM session_message m WHERE m.session_id=session_v2.id AND m.type='user')":"EXISTS(SELECT 1 FROM message m WHERE m.session_id=session.id)";
                  var fields=new HashSet<string>();
                  ReadOnlySqlite.Query(path,"pragma table_info("+table+")",s=>fields.Add(ReadOnlySqlite.Text(s,1)));
                  string Column(string field)=>fields.Contains(field)?field:"''";
                  ReadOnlySqlite.Query(path,"SELECT id,title,time_updated,"+Column("directory")+",substr("+Column("model")+",1,2048) FROM "+table+" WHERE parent_id IS NULL AND time_archived IS NULL AND "+any+" ORDER BY time_updated DESC LIMIT 2000",s=>{
                    string id=ReadOnlySqlite.Text(s,0);
                    if(!Regex.IsMatch(id,@"\Asess?_[a-zA-Z0-9_-]{8,100}\z"))return;
                    string title=TideHistory.Title(ReadOnlySqlite.Text(s,1));
                    var state=NativeModel(agent,ReadOnlySqlite.Text(s,4));
                    list.Add(new(agent,id,path,title.Length==0?agent:title[..Math.Min(120,title.Length)],ReadOnlySqlite.Number(s,2),v2,
                        ReadOnlySqlite.Text(s,3),state.model,state.effort));
                  });
                }
                Scan(true);Scan(false);
            }else if(AgentClients.Buddy(agent)){
                var app=PinnedRoot(home,agent,agent=="buddycn"?".workbuddy":".workbuddy-ai");
                if(app==null)return [];
                return AgentBuddyIndex.Load(app,agent,FriendlyTitle);
            }else if(agent is "claude" or "copilot"){
                bool claude=agent!="copilot";
                var folderName=claude?".claude":".copilot";
                var appRoot=PinnedRoot(home,agent,folderName);
                if(appRoot==null)return [];
                var root=new DirectoryInfo(Path.Combine(appRoot.FullName,claude?"projects":"session-state"));
                if(!Safe(root))return [];
                foreach(var folder in root.EnumerateDirectories().Where(Safe)){
                    foreach(var f in folder.EnumerateFiles(claude?"*.jsonl":"events.jsonl").Where(Safe)){
                        string id=claude?Path.GetFileNameWithoutExtension(f.Name):folder.Name;
                        if(!Guid.TryParseExact(id,"D",out _)||f.Length==0)continue;
                        string label=(claude?"Claude Code":"Copilot")+" · "+f.LastWriteTime.ToString("MM-dd HH:mm");
                        list.Add(new(agent,id,f.FullName,label,new DateTimeOffset(f.LastWriteTimeUtc).ToUnixTimeMilliseconds()));
                    }
                }
            }
        }catch(IOException){}catch(UnauthorizedAccessException){}
        return list.OrderByDescending(x=>x.Stamp).DistinctBy(x=>x.Id).ToList();
    }
    static string S(JsonElement e,string k)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(k,out var p)&&p.ValueKind==JsonValueKind.String?p.GetString()??"":"";
    internal static (string model,string effort) NativeModel(string agent,string json){
        if(json.Length is <2 or >2048||agent is not ("opencode" or "mimo"))return ("","");
        try{
            using var doc=JsonDocument.Parse(json);
            var e=doc.RootElement;
            string vendor=S(e,"providerID"),model=S(e,"id"),effort=S(e,"variant");
            if(model=="")model=S(e,"modelID");
            string key=vendor+"/"+model;
            if(vendor==""||model==""||vendor.Contains('/')||!AgentJobs.SupportedModel(key))return ("","");
            return (key,AgentJobs.Levels(agent).Contains(effort)?effort:"");
        }catch(JsonException){return ("","");}
    }
    internal static (string role,string text,string model) BuddyText(JsonElement e){
        string role=S(e,"role");
        if(S(e,"type")!="message"||role is not ("user" or "assistant")||
           !e.TryGetProperty("content",out var body)||body.ValueKind!=JsonValueKind.Array)return ("","","");
        if(role=="assistant"&&(S(e,"status") is "incomplete" or "cancelled" or "error" or "failed"||
           e.TryGetProperty("providerData",out var data)&&data.ValueKind==JsonValueKind.Object&&
           data.TryGetProperty("error",out var error)&&error.ValueKind is not (JsonValueKind.Null or JsonValueKind.False)))return ("","","");
        var kind=role=="user"?"input_text":"output_text";
        var parts=body.EnumerateArray().Where(p=>S(p,"type")==kind||S(p,"type")=="text").Select(p=>S(p,"text")).ToArray();
        // The desktop editions prefix a user turn with large, private
        // system-reminder blocks. Never render or match those as user input.
        // Only strip a whole, separately framed query, never scan its contents.
        if(role=="user"){
            const string begin="<user_query>",end="</user_query>";
            var queries=parts.Select(s=>s.Trim()).Where(s=>s.StartsWith(begin,StringComparison.Ordinal)&&
                s.EndsWith(end,StringComparison.Ordinal)).ToArray();
            if(queries.Length==1)return (role,queries[0][begin.Length..^end.Length],"");
            if(queries.Length>1||parts.Any(s=>s.Contains("<system-reminder",StringComparison.OrdinalIgnoreCase)||
                s.Contains("<user_query>",StringComparison.Ordinal)))return ("","","");
        }
        string model=role=="assistant"&&e.TryGetProperty("providerData",out var provider)?S(provider,"requestModelId"):"";
        return (role,string.Join("\n",parts),AgentJobs.SupportedModel(model)?model:"");
    }
    // Only the selected conversation's own last requested model is eligible for resumption.
    internal static string SessionModel(Entry? entry)=>BuddySelection(entry).model;
    internal static (string model,string effort) BuddySelection(Entry? entry){
        if(entry==null||!AgentClients.Buddy(entry.Agent))return ("","");
        if(entry.BuddyDesktop&&entry.Model!="")return (entry.Model,entry.Effort);
        try{
            if(!Safe(new FileInfo(entry.Path)))return ("","");
            using var stream=File.Open(entry.Path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            stream.Position=Math.Max(0,stream.Length-2_000_000);
            using var reader=new StreamReader(stream);
            string model="",effort="";
            while(reader.ReadLine() is {} line){
                if(line.Length>350000||!line.Contains("requestModelId"))continue;
                try{
                    using var doc=JsonDocument.Parse(line);
                    var e=doc.RootElement;
                    if(S(e,"sessionId")!=entry.Id)continue;
                    var turn=BuddyText(e);
                    if(turn.model!=""){
                        model=turn.model;
                        effort=AgentBuddy.Effort(e.GetProperty("providerData"));
                    }
                }catch(JsonException){}
            }
            return (model,effort);
        }catch(IOException){}catch(UnauthorizedAccessException){}
        return ("","");
    }
    internal static string VisibleOpenCode(string type,JsonElement e){
        if(type=="user")return S(e,"text");
        if(type!="assistant"||!e.TryGetProperty("content",out var parts)||parts.ValueKind!=JsonValueKind.Array)return "";
        return string.Join("\n",parts.EnumerateArray().Where(p=>S(p,"type")=="text").Select(p=>S(p,"text")));
    }
    internal static object Read(Entry entry,CancellationToken ct){
        var turns=new List<object[]>();bool truncated=false;int total=0;string question="";
        void Add(string role,string body){
            if(role is not ("assistant" or "user")||string.IsNullOrWhiteSpace(body)||body.Contains("<system-reminder>")||body.Contains("<environment_context>"))return;
            if(body.Length>180000||TideHistory.Title(body)=="")body="[可能含敏感内容，已略去]";
            if(role=="user"){
                if(question!=""){turns.Add([question,"",false]);total+=question.Length;}
                question=body;
            }else{turns.Add([question,body,true]);total+=question.Length+body.Length;question="";}
            while(total>680000&&turns.Count>0){total-=((string)turns[0][0]).Length+((string)turns[0][1]).Length;turns.RemoveAt(0);truncated=true;}
        }
        if(AgentAgyAppRecords.IsApp(entry))return AgentAgyAppRecords.Read(entry,ct);
        if(entry.Agent=="agy")return AgentArchive.Content(entry,ct);
        if(entry.BuddyDesktop&&!AgentBuddyIndex.Readable(entry))return new{error="missing"};
        if(!Safe(new FileInfo(entry.Path)))return new{error="missing"};
        if(entry.Agent is "opencode" or "mimo" or "zcode"){
            if(!Regex.IsMatch(entry.Id,@"\Asess?_[a-zA-Z0-9_-]{8,100}\z"))return new{error="missing"};
            if(entry.V2)ReadOnlySqlite.Query(entry.Path,"SELECT type,data FROM session_message WHERE session_id='"+entry.Id+"' AND type IN ('user','assistant') ORDER BY seq",s=>{
                ct.ThrowIfCancellationRequested();
                try{
                    var role=ReadOnlySqlite.Text(s,0);
                    using var part=JsonDocument.Parse(ReadOnlySqlite.Text(s,1));
                    Add(role,VisibleOpenCode(role,part.RootElement));
                }catch(JsonException){}
            });
            else ReadOnlySqlite.Query(entry.Path,"SELECT m.data,p.data FROM message m JOIN part p ON p.message_id=m.id AND p.session_id=m.session_id WHERE m.session_id='"+entry.Id+"' ORDER BY m.time_created,m.id,p.time_created,p.id",s=>{
                ct.ThrowIfCancellationRequested();
                try{
                    using var m=JsonDocument.Parse(ReadOnlySqlite.Text(s,0));using var part=JsonDocument.Parse(ReadOnlySqlite.Text(s,1));
                    var p=part.RootElement;
                    if(S(p,"type")=="text"&&!p.TryGetProperty("synthetic",out _))Add(S(m.RootElement,"role"),S(p,"text"));
                }catch(JsonException){}
            });
        }else{
            using var reader=new StreamReader(File.Open(entry.Path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete));
            while(reader.ReadLine() is {} line){
                ct.ThrowIfCancellationRequested();
                if(line.Length>350000)continue;
                try{
                    using var doc=JsonDocument.Parse(line);var e=doc.RootElement;
                    var type=S(e,"type");
                    if(AgentClients.Buddy(entry.Agent)){
                        if(S(e,"sessionId") is {Length:>0} id&&id!=entry.Id)continue;
                        if(S(e,"session_id") is {Length:>0} sdkId&&sdkId!=entry.Id)continue;
                        if(type=="message"){
                            var turn=BuddyText(e);Add(turn.role,turn.text);
                            continue;
                        }
                        if(e.ValueKind!=JsonValueKind.Object||e.TryGetProperty("isApiErrorMessage",out var error)&&error.ValueKind==JsonValueKind.True||
                           e.TryGetProperty("isReplay",out var replay)&&replay.ValueKind==JsonValueKind.True)continue;
                    }
                    if(entry.Agent is "claude" or "buddycn" or "buddyglobal"&&type is "user" or "assistant"&&e.TryGetProperty("message",out var m)&&m.TryGetProperty("content",out var body)){
                        if(body.ValueKind==JsonValueKind.String)Add(type,body.GetString()??"");
                        if(body.ValueKind==JsonValueKind.Array)Add(type,string.Join("\n",body.EnumerateArray().Where(t=>S(t,"type")=="text").Select(t=>S(t,"text"))));
                    }
                    if(entry.Agent=="copilot"&&type is "user.message" or "assistant.message"&&e.TryGetProperty("data",out var data))Add(type.Split('.')[0],S(data,"content"));
                }catch(JsonException){}
            }
        }
        if(question!="")turns.Add([question,"",false]);
        return new{turns,truncated,revision=entry.Stamp.ToString(),external=true};
    }
}
