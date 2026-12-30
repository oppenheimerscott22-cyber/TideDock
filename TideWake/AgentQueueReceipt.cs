using System.Text.Json;
using TidePanel;

// Only instantiated when an explicitly requested conversation has an unconfirmed
// desktop-queue receipt. Observe the same read-only stream as the normal feed.
// No new agent process, no replay, and no transcript is returned by this class.
internal sealed class AgentQueueReceipt {
    readonly Dictionary<string,PhoneJob> pending=new(StringComparer.Ordinal);
    readonly Dictionary<string,string> started=new(StringComparer.Ordinal);
    readonly Dictionary<string,string> confirmed=new(StringComparer.Ordinal);
    readonly HashSet<string> seen=new(StringComparer.Ordinal);
    readonly HashSet<string> invalid=new(StringComparer.Ordinal);
    readonly string thread;
    AgentQueueReceipt(string id){thread=id;}
    internal static AgentQueueReceipt? For(string agent,string id,PhoneJob[] history){
        if(agent!="codex"||id=="")return null;
        AgentQueueReceipt? result=null;
        foreach(var row in history){
            if(!row.DesktopQueue||row.Status!="unknown"||row.Thread!=id||row.Agent!=agent||
               row.Origin!=""&&row.Origin!=id||!Guid.TryParseExact(row.Native,"D",out _)||
               ConversationFeed.Hash(row.Native)!=id||!AgentLedger.Valid(row.Request))continue;
            result??=new(id);
            if(!result.pending.TryAdd(AgentCodex.UserMessageId(row.Request),row))result.invalid.Add(row.Request);
        }
        return result;
    }
    static string S(JsonElement o,string k)=>o.ValueKind==JsonValueKind.Object&&o.TryGetProperty(k,out var x)&&
        x.ValueKind==JsonValueKind.String?x.GetString()??"":"";
    internal void Observe(string line){
        if(line.Length>1_000_000||!line.Contains("event_msg")||
           !(line.Contains("client_id")||line.Contains("task_complete")||line.Contains("turn_aborted")||line.Contains("task_aborted")))return;
        try{
            using var doc=JsonDocument.Parse(line);var e=doc.RootElement;
            if(S(e,"type")!="event_msg"||!e.TryGetProperty("payload",out var p))return;
            string turn=S(p,"turn_id"),type=S(p,"type");
            if(turn.Length is 0 or >128)return;
            if(type=="item_completed"&&p.TryGetProperty("item",out var i)&&S(i,"type")=="UserMessage"){
                string client=S(i,"client_id");
                if(!pending.TryGetValue(client,out var row))return;
                if(!seen.Add(row.Request)||S(p,"thread_id")!=row.Native||!i.TryGetProperty("content",out var content)||
                   !AgentCodex.MatchesPrompt(content,row.Prompt)){
                    invalid.Add(row.Request);return;
                }
                if(!started.TryAdd(turn,row.Request)){
                    invalid.Add(started[turn]);invalid.Add(row.Request);
                }
            }else if(type is "turn_aborted" or "task_aborted" or "task_complete"&&started.TryGetValue(turn,out var rid)){
                // Some versions omit thread_id at completion. An explicit
                // mismatch, conflicting terminal or duplicate must never win.
                if(type!="task_complete"||confirmed.ContainsKey(rid)||
                   p.TryGetProperty("thread_id",out _)&&S(p,"thread_id")!=pending[AgentCodex.UserMessageId(rid)].Native){
                    invalid.Add(rid);return;
                }
                string body=S(p,"last_agent_message").Trim();
                if(body.Length is >0 and <=180000)confirmed[rid]=ConversationFeed.Hash(body);
                else invalid.Add(rid);
            }
        }catch(JsonException){/* A partially written tail is not proof of completion. */}
    }
    internal string? Resolve(PhoneJob row,IEnumerable<object[]> visible){
        if(row.Thread!=thread||row.Status!="unknown"||invalid.Contains(row.Request)||!confirmed.TryGetValue(row.Request,out var answer)||
           !pending.TryGetValue(AgentCodex.UserMessageId(row.Request),out var candidate)||candidate!=row)return null;
        // Only use already-visible, filtered feed text. Never surface raw event content.
        foreach(var t in visible){
            if(t.Length<3||t[2] is not true||t[0] is not string q||t[1] is not string a||q!=row.Prompt)continue;
            if(ConversationFeed.Hash(a.Trim())==answer)return a;
        }
        return null;
    }
}
