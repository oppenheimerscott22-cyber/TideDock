using System.Buffers;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AI_Island.Services;

internal static partial class LocalTokenStats
{
    internal const string BuddyCN="WorkBuddy 国内版", BuddyAI="WorkBuddy 国际版",
        ZCode="ZCode", Copilot="GitHub Copilot CLI",
        OpenCode="OpenCode", MiMo="MiMo Code", OpenClaw="OpenClaw", Pi="Pi";
    internal static bool IsBuddy(string agent)=>agent is BuddyCN or BuddyAI;
    readonly record struct Meter(string Agent,FileInfo File,string Session,string Key) {
        public bool Database=>Agent is ZCode or OpenCode or MiMo;
    }
    // Never persist project paths, raw request IDs, prompts or tool arguments.
    static ulong Fingerprint(string id)=>BitConverter.ToUInt64(SHA256.HashData(Encoding.UTF8.GetBytes(id)));
    static string KeyFor(string id)=>Fingerprint(id).ToString("x16");
    static IEnumerable<Meter> Meters(string home,string folder){
        foreach(var client in ByteClients.All){
            var exports=Path.Combine(folder,client.App);
            foreach(var f in Files(exports,"*.jsonl").Where(f=>f.DirectoryName==exports)){
                var session=KeyFor(f.Name);
                yield return new(client.App,f,session,client.App+"/"+session);
            }
        }
        foreach(var f in Files(ByteClients.Trajectories(home),"trajectory.jsonl").Where(f=>ByteClients.IsTrajectory(f.FullName))){
            var session=KeyFor(f.Directory!.Parent!.Parent!.Parent!.Name);
            yield return new(ByteClients.Doubao,f,session,ByteClients.Doubao+"/local/"+session+"/"+KeyFor(f.Directory.Parent.Name));
        }
        // Product roots, not UI language: WorkBuddy AI can also run in zh-CN.
        foreach(var (edition,root) in new[]{(BuddyCN,".workbuddy"),(BuddyAI,".workbuddy-ai")}){
            foreach(var f in Files(Path.Combine(home,root,"projects"),"*.jsonl")){
                string stem=Path.GetFileNameWithoutExtension(f.Name);
                bool child=f.Directory?.Name=="subagents" && stem.StartsWith("agent-",StringComparison.OrdinalIgnoreCase);
                if(!Guid.TryParse(child?f.Directory?.Parent?.Name:stem,out var id))continue;
                var session=KeyFor(id.ToString("N"));
                // Child calls consume real tokens but belong to the parent's conversation.
                yield return new(edition,f,session,edition+"/"+session+(child?"/"+KeyFor(stem):""));
            }
        }
        foreach(var (agent,relative,pattern) in new[]{
            (Copilot,Path.Combine(".copilot","session-state"),"events.jsonl"),
            (OpenClaw,Path.Combine(".openclaw","agents"),"*.jsonl"),
            (Pi,Path.Combine(".pi","agent","sessions"),"*.jsonl")
        }){
            foreach(var f in Files(Path.Combine(home,relative),pattern)){
                if(agent==OpenClaw && f.Directory?.Name!="sessions")continue;
                var session=KeyFor(agent==Copilot?f.Directory!.Name:f.Name);
                yield return new(agent,f,session,agent+"/"+session);
            }
        }
        foreach(var (agent,relative) in new[]{
            (ZCode,Path.Combine(".zcode","cli","db","db.sqlite")),
            (OpenCode,Path.Combine(".local","share","opencode","opencode.db")),
            (MiMo,Path.Combine(".local","share","mimocode","mimocode.db"))
        }){
            var f=new FileInfo(Path.Combine(home,relative));
            if(f.Exists && (f.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Offline))==0)
                yield return new(agent,f,"",agent+"/local");
        }
    }

    static void ScanAgents(string home,string folder,Dictionary<string,State> old,Dictionary<string,State> next,
        Action<string>? status,ref bool changed,ref int failed){
        // Collapse backup copies only within one client. Edition-specific keys
        // also invalidate earlier, combined WorkBuddy cache entries on upgrade.
        var meters=Meters(home,folder).Where(m=>m.File.Exists).GroupBy(m=>m.Key).Select(g=>g.OrderByDescending(m=>m.File.Length)
            .ThenByDescending(m=>m.File.LastWriteTimeUtc).First()).ToArray();
        string last="";
        foreach(var meter in meters){
            old.TryGetValue(meter.Key,out var prior);
            try{
                var f=meter.File;
                long len=f.Length,stamp=f.LastWriteTimeUtc.Ticks;
                FileInfo? wal=meter.Database?new(f.FullName+"-wal"):null;
                long walSize=wal is {Exists:true}?wal.Length:0,walWrite=walSize>0?wal!.LastWriteTimeUtc.Ticks:0;
                if(prior!=null && prior.Size==len && prior.Write==stamp && prior.WalSize==walSize && prior.WalWrite==walWrite){
                    next[meter.Key]=prior;failed+=prior.Errors;continue;
                }
                if(last!=meter.Agent){last=meter.Agent;status?.Invoke("本机扫描  ·  "+last);}
                // A busy project can exceed 200 MiB. Only scan its appended records on refresh.
                State s=new(){Size=len,Write=stamp,WalWrite=walWrite,WalSize=walSize};
                if(meter.Database)ReadDatabase(meter,s);
                else{
                    if(IsBuddy(meter.Agent) && prior is {Receipts:not null} && prior.Size<len && prior.Write<=stamp){
                        s.Items=[..prior.Items];s.Receipts=new(prior.Receipts);s.Offset=prior.Offset;s.Errors=prior.Errors;
                        s.EndMark=prior.EndMark;
                    }
                    ReadJournal(meter,s);
                }
                Aggregate(s);
                changed=true;next[meter.Key]=s;failed+=s.Errors;
            }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException or OverflowException){
                // Do not replace a good reading with zero during a write lock.
                if(prior!=null)next[meter.Key]=prior;
                failed++;
            }
        }
    }

    static long Hour(JsonElement row){
        var stamp=row.At("timestamp");
        if(stamp.ValueKind==JsonValueKind.Number && stamp.TryGetInt64(out long n))return Hour(n);
        return stamp.ValueKind==JsonValueKind.String && stamp.TryGetDateTimeOffset(out var t)?Hour(t.ToUnixTimeSeconds()):-1;
    }
    static long Hour(long timestamp){
        if(timestamp>100_000_000_000)timestamp/=1000;
        return timestamp is >=946684800 and <4102444800?timestamp/3600:-1;
    }
    // One authoritative ledger per client. Do not also sum ZCode's turn_usage,
    // model-io traces, or backups. No message bodies leave the SQLite query.
    static void ReadDatabase(Meter m,State s){
        const string zcode="""
            SELECT session_id, model_id, COALESCE(NULLIF(completed_at,0),started_at),
                   input_tokens, output_tokens, cache_read_input_tokens, cache_creation_input_tokens,
                   reasoning_tokens, COALESCE(NULLIF(provider_total_tokens,0),computed_total_tokens)
            FROM model_usage
            WHERE input_tokens>0 OR output_tokens>0 OR cache_read_input_tokens>0 OR cache_creation_input_tokens>0 OR reasoning_tokens>0
            """;
        const string openCode="""
            SELECT session_id, json_extract(data,'$.modelID'), time_created,
                   json_extract(data,'$.tokens.input'), json_extract(data,'$.tokens.output'),
                   json_extract(data,'$.tokens.cache.read'), json_extract(data,'$.tokens.cache.write'),
                   json_extract(data,'$.tokens.reasoning'), json_extract(data,'$.tokens.total')
            FROM message
            WHERE json_valid(data) AND json_extract(data,'$.role')='assistant'
            """;
        ReadOnlySqlite.Query(m.File.FullName,m.Agent==ZCode?zcode:openCode,row=>{
            long N(int i)=>ReadOnlySqlite.Number(row,i);
            long hour=Hour(N(2)),input=N(3),output=N(4),read=N(5),write=N(6),reason=N(7),declared=N(8);
            if(hour<0)return;
            if(m.Agent==ZCode){
                // ZCode's prompt count already includes cache hits.
                if(declared==input+output+reason || declared==input+output+read+write+reason)output+=reason;
                if(declared==input+output+read+write || input<read)input+=read+write;
                read=Math.Min(input,read);input-=read;
            }else{
                // OpenCode-compatible ledgers normally store disjoint token buckets.
                if(declared!=input+write+read+output)output+=reason;
                if(declared>0 && declared==input+output && input>=read)input-=read;
                else input+=write;
            }
            if(input+read+output>0)s.Items.Add(new(m.Agent,KeyFor(ReadOnlySqlite.Text(row,0)),
                Model(ReadOnlySqlite.Text(row,1)),hour,input,read,output));
        });
    }
    static string First(params string[] values)=>values.FirstOrDefault(x=>!string.IsNullOrWhiteSpace(x))??"";
    static long CachePart(JsonElement part)=>Math.Max(part.Num("cached_tokens"),part.Num("cacheReadTokens"));
    static long Cached(JsonElement details){
        if(details.ValueKind!=JsonValueKind.Array)return CachePart(details);
        long total=0;
        foreach(var part in details.EnumerateArray())total+=CachePart(part);
        return total;
    }
    static void ReadJournal(Meter m,State s){
        HashSet<ulong> seen=IsBuddy(m.Agent)?(s.Receipts??=[]):[];
        HashSet<string> detailed=[];
        void Accept(JsonElement j){
            var type=j.Str("type");long hour=Hour(j);
            if(hour<0)return;
            void Add(string id,string model,long input,long read,long output){
                if(input+read+output<=0 || (id!="" && !seen.Add(Fingerprint(id))))return;
                s.Items.Add(new(m.Agent,m.Session,Model(model),hour,input,read,output));
            }
            if(ByteClients.IsClient(m.Agent)){
                // Never infer usage from file size, tool output, a context limit or quota.
                if(j.Str("role") is not ("" or "assistant") || j.Str("status") is "start" or "running")return;
                var u=j.At("usage");
                string id=First(j.Str("id"),j.Str("request_id"),j.Str("message_id"));
                if(id=="" || u.ValueKind!=JsonValueKind.Object)return;
                long input=Math.Max(u.Num("input_tokens"),Math.Max(u.Num("prompt_tokens"),u.Num("inputTokens")));
                long output=Math.Max(u.Num("output_tokens"),Math.Max(u.Num("completion_tokens"),u.Num("outputTokens")));
                long cached=Math.Min(input,Math.Max(u.Num("cached_input_tokens"),Math.Max(CachePart(u.At("prompt_tokens_details")),CachePart(u.At("input_tokens_details")))));
                if(input>1_000_000_000 || output>1_000_000_000)return;
                Add(id,ByteClients.Model(j),input-cached,cached,output);
            }else if(IsBuddy(m.Agent)){
                var p=j.At("providerData");var u=p.At("usage");var raw=p.At("rawUsage");
                if(u.ValueKind!=JsonValueKind.Object && raw.ValueKind!=JsonValueKind.Object)return;
                // Normalized usage and rawUsage describe the SAME call. Input already
                // includes hits and output already includes reasoning.
                long prompt=u.Num("inputTokens"),output=u.Num("outputTokens");
                if(prompt==0)prompt=Math.Max(raw.Num("prompt_tokens"),Math.Max(raw.Num("inputTokens"),raw.Num("input_tokens")));
                if(output==0)output=Math.Max(raw.Num("completion_tokens"),Math.Max(raw.Num("outputTokens"),raw.Num("output_tokens")));
                long cache=Cached(u.At("inputTokensDetails"));
                if(cache==0)cache=CachePart(u);
                if(cache==0)cache=Math.Max(raw.Num("prompt_cache_hit_tokens"),raw.Num("cache_read_input_tokens"));
                if(cache==0)cache=Math.Max(CachePart(raw),Cached(raw.At("prompt_tokens_details")));
                if(cache==0)cache=Cached(raw.At("inputTokensDetails"));
                cache=Math.Min(cache,prompt);
                Add(First(p.Str("messageId"),j.Str("id")),First(p.Str("model"),p.Str("requestModelName"),p.Str("requestModelId")),
                    prompt-cache,cache,output);
            }else if(m.Agent==Copilot){
                var data=j.At("data");
                void Count(JsonElement u,string model,string key){
                    long input=u.Num("inputTokens"),read=u.Num("cacheReadTokens"),output=u.Num("outputTokens");
                    if(input+read+output==0)return;
                    if(type=="assistant.usage")detailed.Add(model);
                    else if(detailed.Contains(model))return;
                    Add(key,model,input>=read?input-read:input,read,output);
                }
                if(type=="session.resume" || type=="session.start")detailed.Clear();
                if(type=="assistant.usage")
                    Count(data,data.Str("model"),First(data.Str("serviceRequestId"),data.Str("providerCallId"),j.Str("id")));
                if(type=="session.shutdown" && data.At("modelMetrics").ValueKind==JsonValueKind.Object){
                    foreach(var entry in data.At("modelMetrics").EnumerateObject())
                        Count(entry.Value.At("usage"),entry.Name,"summary:"+data.Num("sessionStartTime")+":"+entry.Name);
                }
            }else{
                var msg=j.At("message");
                if(type!="message" || msg.Str("role")!="assistant")return;
                var u=msg.At("usage");
                // Pi and OpenClaw report non-cached input and cache writes separately.
                long read=u.Num("cacheRead"),output=u.Num("output"),input=u.Num("input")+u.Num("cacheWrite");
                long total=u.Num("totalTokens");
                if(total>0 && total==u.Num("input")+output && total>=read+output)input=total-read-output;
                Add(First(j.Str("id"),msg.Str("id")),msg.Str("model"),input,read,output);
            }
        }
        ReadMeterLines(m,s,Accept);
    }

    // A session file may be replaced by a longer snapshot, not merely appended.
    // Check the last committed boundary before reusing its counters and receipt set.
    static ulong Boundary(FileStream stream,long offset){
        if(offset==0)return 0;
        Span<byte> tail=stackalloc byte[(int)Math.Min(offset,256)];
        stream.Position=offset-tail.Length;
        stream.ReadExactly(tail);
        return BitConverter.ToUInt64(SHA256.HashData(tail));
    }

    // Bounded line buffer; skip large media/tool payloads without making UTF-16 copies.
    // Only commit a trailing record if it parses, so interrupted writes are retried.
    static void ReadMeterLines(Meter m,State s,Action<JsonElement> accept){
        using var stream=new FileStream(m.File.FullName,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,
            1,FileOptions.SequentialScan);
        if(s.Offset>0 && (s.Offset>s.Size || s.EndMark!=Boundary(stream,s.Offset))){
            s.Items.Clear();s.Receipts?.Clear();s.Offset=0;s.Errors=0;
        }
        long pos=s.Offset;stream.Position=pos;
        var buf=ArrayPool<byte>.Shared.Rent(1024*1024);
        try{
            int used=0;bool skipping=false;
            while(pos<s.Size){
                int n=stream.Read(buf,used,(int)Math.Min(s.Size-pos,buf.Length-used));
                if(n==0)throw new EndOfStreamException();
                pos+=n;used+=n;
                int start=0;
                while(start<used){
                    int end=Array.IndexOf(buf,(byte)10,start,used-start);
                    if(end<0 && pos<s.Size)break;
                    int stop=end<0?used:end;
                    var line=buf.AsMemory(start,stop-start);
                    if(!skipping && (m.Agent==Copilot || line.Span.IndexOf("\"usage\""u8)>=0 || line.Span.IndexOf("\"rawUsage\""u8)>=0)){
                        if(line.Span.StartsWith("\uFEFF"u8))line=line[3..];
                        try{using var doc=JsonDocument.Parse(line);accept(doc.RootElement);if(end<0)s.Offset=pos;}
                        catch(JsonException){if(end<0)return;s.Errors++;}
                    }
                    if(end<0)return;
                    skipping=false;start=end+1;s.Offset=pos-used+start;
                }
                if(start==0 && used==buf.Length){skipping=true;used=0;}
                else if(start>0){used-=start;Buffer.BlockCopy(buf,start,buf,0,used);}
            }
        }finally{
            ArrayPool<byte>.Shared.Return(buf,clearArray:true);
            if(IsBuddy(m.Agent))s.EndMark=Boundary(stream,s.Offset);
        }
    }
}
