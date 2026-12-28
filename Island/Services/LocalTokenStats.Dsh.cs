using System.IO;

namespace AI_Island.Services;
internal static partial class LocalTokenStats
{
    enum DshEvidence { Unknown, Event, Usage }
    static bool ReplacedJournal(FileInfo file,State state){
        if(state.Size==file.Length)return state.Write!=file.LastWriteTimeUtc.Ticks;
        if(state.Size>file.Length || DshJournal.Gzip(file.Name))return true;
        if(state.Offset==0)return state.Items.Count>0;
        try{
            using var stream=new FileStream(file.FullName,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            return state.EndMark!=Boundary(stream,state.Offset);
        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){return false;}
    }
    // DSH copies the parent's messages into most child sessions. Use the same
    // receipt namespace across the entire client, not one per session file.
    static string ScanDsh(string home,string folder,Dictionary<string,State> old,Dictionary<string,State> next,
        Action<string>? status,ref bool changed,ref int failed){
        const string prefix=DshJournal.App+"/";
        int unsupported=0,unread=0,missing=0;
        string root;
        Dictionary<string,FileInfo> files;
        try{
            root=DshJournal.Root(home,folder);
            if(!Directory.Exists(root))return root==Path.Combine(home,".dsh","sessions")?"":"DSH 目录不可用，请重新选择";
            // One generation per session. A different generation/path invalidates byte offsets,
            // while the logical session identity stays unchanged for the report.
            files=Files(root,"*").Where(f=>{
                if(DshJournal.IsSession(f.Name))return f.Exists;
                if(DshJournal.UnknownName(f.Name))unsupported++;
                return false;
            }).GroupBy(f=>DshJournal.SessionId(f.FullName))
              .Select(g=>g.OrderByDescending(f=>DshJournal.Generation(f.Name)).ThenByDescending(f=>f.LastWriteTimeUtc)
                  .ThenBy(f=>f.FullName,StringComparer.OrdinalIgnoreCase).First())
              .OrderByDescending(f=>f.Directory!.Name.StartsWith("session-")).ThenBy(f=>f.LastWriteTimeUtc)
              .ToDictionary(f=>prefix+"fmt3/"+KeyFor(f.FullName.ToUpperInvariant()));
        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException){
            failed++;return "DSH 目录读取失败，请检查路径和权限";
        }
        if(files.Count==0)return unsupported>0?$"DSH：{unsupported} 份格式暂不支持":
            root==Path.Combine(home,".dsh","sessions")?"":"DSH：所选目录未找到会话";
        // An erased or rewritten parent may change which remaining file owns
        // a receipt. Rebuild DSH only on those uncommon changes.
        bool reset=old.Any(p=>p.Key.StartsWith(prefix,StringComparison.Ordinal) &&
            (!files.TryGetValue(p.Key,out var f) || ReplacedJournal(f,p.Value)));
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
                var s=new State{Size=size,Write=stamp,Model=prior?.Model??"未标注",Receipts=[]};
                string session=KeyFor(DshJournal.SessionId(file.FullName));
                s.Errors=prior?.Errors??0;
                s.Dsh=prior?.Dsh??DshEvidence.Unknown;
                s.Offset=DshJournal.Read(input,prior?.Offset??0,size,e=>{
                    if(s.Dsh==DshEvidence.Unknown)s.Dsh=DshEvidence.Event;
                    if(e.Model!="")s.Model=e.Model;
                    if(e.Type!="assistant/message" || e.Input+e.Cache+e.Output<=0)return;
                    s.Dsh=DshEvidence.Usage; // Includes inherited receipts.
                    var receipt=Fingerprint(e.Id.Length>0?e.Id:$"{e.Time.Ticks}:{s.Model}:{e.Input}:{e.Cache}:{e.Output}");
                    if(ids.Contains(receipt) || !s.Receipts.Add(receipt))return;
                    s.Items.Add(new(DshJournal.App,session,s.Model,Hour(new DateTimeOffset(e.Time).ToUnixTimeSeconds()),
                        e.Input,e.Cache,e.Output));
                },()=>s.Errors=1);
                s.EndMark=Boundary(input,s.Offset);
                if(prior!=null){
                    s.Items.AddRange(prior.Items);
                    if(prior.Receipts!=null)s.Receipts.UnionWith(prior.Receipts);
                }
                ids.UnionWith(s.Receipts);
                Aggregate(s);next[key]=s;changed=true;
            }catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException or OverflowException){
                if(!reset && saved!=null){
                    next[key]=saved;
                    if(saved.Receipts!=null)ids.UnionWith(saved.Receipts);
                }
                failed++;unread++;
            }
        }
        foreach(var key in files.Keys){
            if(!next.TryGetValue(key,out var state)||state.Size==0)continue;
            if(state.Errors!=0 || state.Dsh==DshEvidence.Unknown)unsupported++;
            else if(state.Dsh==DshEvidence.Event)missing++;
        }
        List<string> notes=[];
        if(unsupported>0)notes.Add($"{unsupported} 份含未识别格式或缺少有效用量");
        if(unread>0)notes.Add($"{unread} 份读取失败，检查压缩格式和权限");
        if(missing>0 && missing==files.Count)notes.Add("未发现用量字段");
        return notes.Count==0?"":"DSH："+string.Join("；",notes);
    }
}
