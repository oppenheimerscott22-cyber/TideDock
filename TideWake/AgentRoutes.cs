using TidePanel;

// Translate desktop ids and Tide-only ids in one place. A title, a cwd or the
// last app used is never an identity. The projection is read-only: old receipts
// keep their request ids, even after a pre-0.13.7 misrouted turn is separated.
internal sealed class AgentRoutes {
    readonly string agent;
    readonly HashSet<string> sources;
    internal readonly ConversationFeed.Catalog? Files;
    internal readonly List<AgentSources.Entry> Extra;
    internal readonly Dictionary<string,string> Recovered=new(StringComparer.Ordinal);
    internal AgentRoutes(string home,string agent,bool enabled){
        this.agent=agent;
        Files=enabled&&agent is ("codex" or "dsh")?ConversationFeed.Routes(home,agent=="codex"):null;
        Extra=enabled&&AgentSources.Supports(agent)?AgentSources.Index(home,agent):[];
        sources=Files!=null?new(Files.Info.Keys,StringComparer.Ordinal):new(Extra.Select(x=>x.Key),StringComparer.Ordinal);
    }
    internal bool IsDesktop(string key)=>sources.Contains(key);
    // Once the user selects a desktop key, never let a receipt from another
    // conversation win just because that row is more recent in the index.
    internal static AgentSources.Entry? Original(IEnumerable<AgentSources.Entry> source,string key,string native){
        if(key!="")return source.FirstOrDefault(e=>e.Key==key);
        return native==""?null:source.FirstOrDefault(e=>e.Id==native);
    }
    internal string Key(string native){
        if(native=="")return "";
        if(agent=="codex")return ConversationFeed.Hash(native);
        if(agent=="dsh")return Files?.ByNative.GetValueOrDefault(native)??"";
        return AgentSources.Supports(agent)?ConversationFeed.Hash(agent+":"+native):"";
    }
    internal PhoneJob[] Project(IEnumerable<PhoneJob> receipts){
        var rows=new List<PhoneJob>();
        foreach(var row in receipts){
            // A phone-created thread normally has a random key and a different
            // native key. Only split when BOTH keys identify distinct sessions.
            if(row.Agent==agent&&row.Origin==""&&row.Native!=""&&IsDesktop(row.Thread)){
                string actual=Key(row.Native);
                if(actual!=""&&actual!=row.Thread){
                    Recovered[row.Thread]=actual;
                    rows.Add(row with{Thread=actual,Origin=actual});
                    continue;
                }
            }
            rows.Add(row);
        }
        return rows.ToArray();
    }
    // Keep the mobile key on disk. Only project a verified local binding at the desktop RPC boundary.
    internal static bool BoundCodex(PhoneJob job,string native,IEnumerable<PhoneJob> previous){
        if(job.Agent!="codex"||job.FromPc||!job.Existing||job.Origin!=""||job.Project!=""||
           !Guid.TryParseExact(native,"D",out _)||!AgentLedger.Valid(job.Thread))return false;
        bool done=false;
        foreach(var old in previous){
            if(old.Native=="")continue;
            if(old.Thread!=job.Thread||old.Native!=native||old.Agent!=job.Agent||old.Owner!=job.Owner||
               old.Origin!=""||old.Project!=""||old.FromPc)return false;
            if(old.Status=="done"&&old.Epoch==job.Epoch)done=true;
        }
        return done;
    }
    internal string Source(PhoneJob row,PhoneJob[] previous){
        // Old phones forgot origin on Codex/DSH selections. A matching desktop
        // key is authoritative even when that flag or the cached list is stale.
        if(IsDesktop(row.Thread))return row.Thread;
        return previous.FirstOrDefault(x=>x.Origin!="")?.Origin??row.Origin;
    }
    internal bool CanContinue(PhoneJob job,string source,string native,PhoneJob[] previous){
        if(source!="")return source==job.Thread&&IsDesktop(source)&&(native==""||Key(native)==source);
        if(job.Origin!="")return false;
        if(!job.Existing)return true;
        if(native!="")return true;
        return job.Agent is ("mini" or "qwen")&&previous.Any(x=>x.Status=="done");
    }
}
