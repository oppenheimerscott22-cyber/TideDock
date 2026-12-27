using System.IO;

namespace AI_Island.Services;
internal static partial class LocalTokenStats
{
    // DSH copies the parent's messages into most child sessions. Use the same
    // receipt namespace across the entire client, not one per session file.
    static void ScanDsh(string home,Dictionary<string,State> old,Dictionary<string,State> next,
        Action<string>? status,ref bool changed,ref int failed){
        const string prefix=DshJournal.App+"/";
        var files=Files(Path.Combine(home,".dsh","sessions"),"session.v3.jsonl*")
            .Where(f=>f.Exists && DshJournal.IsSession(f.FullName))
            .OrderByDescending(f=>f.Directory!.Name.StartsWith("session-"))
            .ThenBy(f=>f.LastWriteTimeUtc)
            .GroupBy(f=>prefix+KeyFor(f.Directory!.Name))
            .ToDictionary(g=>g.Key,g=>g.Last());
        if(files.Count==0)return;
        // An erased or rewritten parent may change which remaining file owns
        // a receipt. Rebuild DSH only on those uncommon changes.
        bool reset=old.Any(p=>p.Key.StartsWith(prefix,StringComparison.Ordinal) &&
            (!files.TryGetValue(p.Key,out var f) || p.Value.Size>f.Length ||
             p.Value.Size==f.Length && p.Value.Write!=f.LastWriteTimeUtc.Ticks));
        HashSet<ulong> ids=[];
        if(!reset)foreach(string key in files.Keys)
            if(old.TryGetValue(key,out var prior) && prior.Receipts!=null)ids.UnionWith(prior.Receipts);
        int index=0;
        foreach(var (key,file) in files){
            index++;
            old.TryGetValue(key,out var saved);
            var prior=reset?null:saved;
            try{
                long size=file.Length,stamp=file.LastWriteTimeUtc.Ticks;
                if(prior!=null && prior.Size==size && prior.Write==stamp){next[key]=prior;continue;}
                if(index==1 || index%12==0)status?.Invoke($"本机扫描  {index} / {files.Count}   ·   DSH");
                using var input=new FileStream(file.FullName,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,
                    1,FileOptions.SequentialScan);
                if(prior is {Offset:>0} && prior.EndMark!=Boundary(input,prior.Offset)){
                    // A longer rewrite rather than an append: drop the old receipts
                    // from this session before reading its replacement.
                    if(prior.Receipts!=null)ids.ExceptWith(prior.Receipts);
                    prior=null;
                }
                var s=new State{Size=size,Write=stamp,Model=prior?.Model??"未标注",Receipts=[]};
                string session=key[prefix.Length..];
                s.Offset=DshJournal.Read(input,prior?.Offset??0,size,e=>{
                    if(e.Model!="")s.Model=e.Model;
                    if(e.Type!="assistant/message" || e.Input+e.Cache+e.Output<=0)return;
                    var receipt=Fingerprint(e.Id.Length>0?e.Id:$"{e.Time.Ticks}:{s.Model}:{e.Input}:{e.Cache}:{e.Output}");
                    if(ids.Contains(receipt) || !s.Receipts.Add(receipt))return;
                    s.Items.Add(new(DshJournal.App,session,s.Model,Hour(new DateTimeOffset(e.Time).ToUnixTimeSeconds()),
                        e.Input,e.Cache,e.Output));
                });
                s.EndMark=Boundary(input,s.Offset);
                if(prior!=null){
                    s.Items.AddRange(prior.Items);
                    if(prior.Receipts!=null)s.Receipts.UnionWith(prior.Receipts);
                }
                ids.UnionWith(s.Receipts);
                Aggregate(s);next[key]=s;changed=true;
            }catch(Exception e) when(e is IOException or UnauthorizedAccessException or OverflowException){
                if(saved!=null){
                    next[key]=saved;
                    if(saved.Receipts!=null)ids.UnionWith(saved.Receipts);
                }
                failed++;
            }
        }
    }
}
