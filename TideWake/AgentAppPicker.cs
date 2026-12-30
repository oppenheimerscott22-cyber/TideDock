// App identity is obtained from the authenticated App connector. agy models
// is a read-only ID directory, never used to resume or create App sessions.
internal static class AgentAppPicker {
    internal sealed record Choices(AgentJobs.ModelOption[] Items,string Bound,string Effort){
        internal string? Select(string model,string effort){
            if(model==""&&effort=="")return "";
            if(model=="")model=Bound;
            var row=Items.SingleOrDefault(m=>m.Id==model);
            if(row==null)return null;
            if(effort==""&&model==Bound)effort=Effort;
            if(row.Efforts.Length>0&&!row.Efforts.Contains(effort)||row.Efforts.Length==0&&effort!="")return null;
            var wire=model+(effort==""?"":"-"+effort);
            return Valid(wire)?wire:null;
        }
    }
    static bool Valid(string id)=>id.Length is >0 and <=127&&AgentJobs.SupportedModel(id)&&id.All(c=>char.IsAsciiLetterOrDigit(c)||"._/+-:".Contains(c));
    internal static Choices Build(string? actual,AgentJobs.ModelOption[] source){
        if(string.IsNullOrEmpty(actual)||!Valid(actual))return new([],"","");
        var ranks=new[]{"none","low","medium","high","xhigh","max"};
        string bind="",level="";
        List<AgentJobs.ModelOption> rows=[];
        foreach(var m in source){
            if(!Valid(m.Id)||rows.Any(x=>x.Id==m.Id))continue;
            var levels=ranks.Where(x=>m.Efforts.Contains(x)&&Valid(m.Id+"-"+x)).ToArray();
            if(levels.Length!=m.Efforts.Length)continue;
            var names=levels.ToDictionary(x=>x,x=>x=="xhigh"?"Extra High":m.EffortLabels?.GetValueOrDefault(x)??x);
            var current=levels.FirstOrDefault(x=>actual==m.Id+"-"+x)??"";
            if(current!=""||levels.Length==0&&m.Id==actual){
                if(bind!="")return new([],"",""); // ambiguous wire id
                bind=m.Id;level=current;
            }
            rows.Add(m with{Efforts=levels,EffortLabels=names,SelectedEffort=current,Default=false});
        }
        // Different accounts/builds may have disjoint sets. Fail closed if
        // not even the model in the actual App transcript can be matched.
        return bind==""?new([],"",""):new(rows.ToArray(),bind,level);
    }
    internal static async Task<Choices> Read(AgentSources.Entry e,CancellationToken ct,bool refresh=false){
        var current=await AgentAgyApp.Current(e,ct);
        if(string.IsNullOrEmpty(current))return new([],"","");
        return Build(current,await AgentJobs.Models("agy",ct,refresh));
    }
}
