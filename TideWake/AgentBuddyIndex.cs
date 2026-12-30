using AI_Island.Services;
using TidePanel;

// WorkBuddy's CLI logs include deleted desktop tasks, automation and independent
// Tide transcripts. Only sessions in the desktop catalogue belong in its sidebar.
// Neither the SQLite database nor the transcript is ever written by this adapter.
internal static class AgentBuddyIndex {
    internal static bool Completed(AgentSources.Entry e){
        if(!e.BuddyDesktop||!Guid.TryParseExact(e.Id,"D",out var id))return false;
        try{
            var app=new FileInfo(e.Path).Directory?.Parent?.Parent;
            if(app==null||!Readable(e))return false;
            bool ok=false;
            ReadOnlySqlite.Query(Path.Combine(app.FullName,"workbuddy.db"),
                "SELECT status FROM sessions WHERE id='"+id.ToString("D")+"' COLLATE NOCASE LIMIT 1",
                row=>ok=ReadOnlySqlite.Text(row,0)=="completed");
            return ok;
        }catch{return false;}
    }
    internal sealed class Offline : List<AgentSources.Entry> {}
    sealed record Row(string Cwd,string Title,long Activity,long Updated,string Model,string Effort,long Pin);
    sealed class Catalogue : Dictionary<string,Row?> {
        internal Catalogue():base(StringComparer.OrdinalIgnoreCase){}
    }
    static bool Regular(FileSystemInfo f)=>f.Exists&&!f.Attributes.HasFlag(FileAttributes.ReparsePoint);
    static string DirectoryOf(string raw){
        if(raw.Length is <4 or >1024||!char.IsAsciiLetter(raw[0])||raw[1]!=':'||
           raw[2] is not ('\\' or '/')||raw.Skip(2).Any(x=>x==':'||char.IsControl(x)))return "";
        try{
            var path=Path.TrimEndingDirectorySeparator(Path.GetFullPath(raw));
            return AgentBuddy.Same(raw.Replace('/','\\'),path)?path:"";
        }catch(Exception e)when(e is ArgumentException or IOException or NotSupportedException){return "";}
    }
    // null means a legacy install with no database. A present but malformed,
    // moved, inaccessible or locked database is NOT permission to list raw logs.
    static Catalogue? Read(DirectoryInfo app,string only=""){
        string path=Path.Combine(app.FullName,"workbuddy.db");
        var db=new FileInfo(path);
        foreach(var ext in new[]{"-wal","-shm","-journal"}){
            var file=new FileInfo(path+ext);
            if(file.LinkTarget!=null||Directory.Exists(file.FullName)||file.Exists&&(!Regular(file)||!db.Exists))throw new IOException();
        }
        if(db.LinkTarget!=null||Directory.Exists(path))throw new IOException();
        if(!db.Exists){
            if(Directory.Exists(Path.Combine(app.FullName,".workbuddy-sqlite-migrations")))throw new IOException();
            return null;
        }
        if(!Regular(db)||db.Length<512)throw new IOException();
        var rows=new Catalogue();
        var where=only==""?"":Guid.TryParseExact(only,"D",out var id)?" WHERE id='"+id.ToString("D")+"' COLLATE NOCASE":throw new IOException();
        // One SELECT, one read snapshot. Never mix live rows from different
        // accounts. Do not fetch account identifiers, auth data or prompt bodies.
        const string visible=@"deleted_at IS NULL AND status IN ('active','completed','error','pending','cancelled','interrupted')
                 AND coalesce(is_background_automation,0)=0 AND coalesce(visibility,'') IN ('','visible','normal')
                 AND coalesce(transport,'local')='local'";
        string sql="SELECT id,("
            +visible+"),substr(cwd,1,1025),substr(coalesce(nullif(custom_title,''),title,''),1,512),"
            +"last_activity_at,updated_at,substr(model,1,129),substr(thought_level,1,32),pin_order,"
            +"(SELECT count(DISTINCT user_id) FROM sessions WHERE "+visible+") FROM sessions"+where+" LIMIT 50001";
        int count=0;
        ReadOnlySqlite.Query(path,sql,s=>{
            if(++count>50000||ReadOnlySqlite.Number(s,9)>1)throw new IOException();
            string key=ReadOnlySqlite.Text(s,0);
            if(!Guid.TryParseExact(key,"D",out var uid)||uid==Guid.Empty)return;
            if(rows.ContainsKey(key)||ReadOnlySqlite.Number(s,1)!=1){rows[key]=null;return;}
            string cwd=DirectoryOf(ReadOnlySqlite.Text(s,2));
            if(cwd.Length==0){rows[key]=null;return;}
            string title=TideHistory.Title(ReadOnlySqlite.Text(s,3));
            string model=ReadOnlySqlite.Text(s,6),effort=ReadOnlySqlite.Text(s,7);
            if(!AgentJobs.SupportedModel(model))model="";
            if(effort is not ("minimal" or "low" or "medium" or "high" or "xhigh" or "max"))effort="";
            rows[key]=new(cwd,title,ReadOnlySqlite.Number(s,4),ReadOnlySqlite.Number(s,5),model,effort,ReadOnlySqlite.Number(s,8));
        });
        return rows;
    }
    static AgentSources.Entry? Bind(AgentSources.Entry entry,Row? meta){
        if(meta==null||!AgentBuddy.FolderMatches(new FileInfo(entry.Path).Directory!.Name,meta.Cwd))return null;
        return entry with {BuddyDesktop=true,Folder=meta.Cwd,BuddyPin=meta.Pin,
            BuddyActivity=meta.Activity>0?meta.Activity:meta.Updated>0?meta.Updated:entry.Stamp,
            Title=meta.Title==""?entry.Title:meta.Title,Stamp=Math.Max(meta.Updated,entry.Stamp),
            Model=meta.Model,Effort=meta.Effort};
    }
    internal static AgentSources.Entry? Resolve(DirectoryInfo app,AgentSources.Entry entry){
        var db=Read(app,entry.Id);
        // An independent Tide receipt need not be in the desktop catalogue.
        // A previously bound task, however, must still have a visible row.
        // Do not accidentally reuse its old BuddyDesktop flag if the row or
        // database disappeared (e.g. after an account change).
        if(db==null||!db.TryGetValue(entry.Id,out var row))return entry.BuddyDesktop?null:entry;
        return Bind(entry,row);
    }
    internal static bool Readable(AgentSources.Entry entry){
        try{
            var app=new FileInfo(entry.Path).Directory?.Parent?.Parent;
            if(app==null||!Regular(app)||!AgentBuddy.Same(entry.Folder,AgentBuddy.Workdir(entry)))return false;
            var current=Resolve(app,entry);
            return current is {BuddyDesktop:true}&&AgentBuddy.Same(current.Folder,entry.Folder);
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException){return false;}
    }
    internal static List<AgentSources.Entry> Load(DirectoryInfo app,string agent,Func<FileInfo,string,string,string> title){
        try{
            var db=Read(app);
            var root=new DirectoryInfo(Path.Combine(app.FullName,"projects"));
            if(!Regular(root))return db==null||db.Count==0?[]:new Offline();
            var unique=new Dictionary<string,FileInfo?>(StringComparer.OrdinalIgnoreCase);
            foreach(var dir in root.EnumerateDirectories().Where(Regular)){
                foreach(var f in dir.EnumerateFiles("*.jsonl").Where(Regular)){
                    var native=Path.GetFileNameWithoutExtension(f.Name);
                    if(!Guid.TryParseExact(native,"D",out var id)||id==Guid.Empty||f.Length==0||
                       db!=null&&db.GetValueOrDefault(native)==null)continue;
                    if(!unique.TryAdd(native,f))unique[native]=null;
                }
            }
            var output=new List<AgentSources.Entry>();
            foreach(var (id,f) in unique){
                if(f==null)continue;
                string label=(agent=="buddycn"?"WorkBuddy 国内版":"WorkBuddy 国际版")+" · "+f.LastWriteTime.ToString("MM-dd HH:mm");
                var entry=new AgentSources.Entry(agent,id,f.FullName,label,new DateTimeOffset(f.LastWriteTimeUtc).ToUnixTimeMilliseconds());
                if(db==null)output.Add(entry with{Title=title(f,id,label)});
                else if(Bind(entry,db[id]) is {} bound)output.Add(bound);
            }
            return output.OrderByDescending(x=>x.BuddyPin).ThenByDescending(x=>x.BuddyDesktop?x.BuddyActivity:x.Stamp)
                .ThenBy(x=>x.Id,StringComparer.Ordinal).ToList();
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException){return new Offline();}
    }
}
