using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AI_Island.Services;

internal static partial class DshJournal
{
    const string DirectoryKey="dsh-directory.txt";
    internal static string Root(string home,string? settings=null){
        if(settings!=null){
            string file=Path.Combine(settings,DirectoryKey);
            if(File.Exists(file)){
                string value=File.ReadAllText(file).Trim();
                if(!Path.IsPathFullyQualified(value) || Path.GetPathRoot(value)==value)
                    throw new IOException("Invalid DSH directory");
                return value;
            }
        }
        return Path.Combine(home,".dsh","sessions");
    }
    internal static void SetRoot(string settings,string? value){
        string file=Path.Combine(settings,DirectoryKey);
        if(value==null){File.Delete(file);return;}
        value=Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));
        if(!Directory.Exists(value)||Path.GetPathRoot(value)==value)throw new IOException("Invalid DSH directory");
        Directory.CreateDirectory(settings);
        File.WriteAllText(file+".new",value);
        File.Move(file+".new",file,true);
    }

    // Official immutable generations: session.jsonl, session.vN.jsonl, optionally compressed.
    // Legacy flat journals use the session ID itself as the basename.
    [GeneratedRegex(@"^(?<base>session|(?:session-)?[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12})(?:\.v(?<v>[0-9]{1,9}))?\.(?:jsonl|ndjson)(?:\.(?:zstd|zst|gz|gzip))?$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)]
    private static partial Regex JournalName();
    internal static bool IsSession(string file)=>JournalName().IsMatch(Path.GetFileName(file));
    internal static int Generation(string file)=>int.TryParse(JournalName().Match(Path.GetFileName(file)).Groups["v"].Value,out var n)?n:0;
    internal static string SessionId(string path){
        var name=JournalName().Match(Path.GetFileName(path)).Groups["base"].Value;
        if(name.Equals("session",StringComparison.OrdinalIgnoreCase)){
            string folder=Path.GetDirectoryName(path)!;
            name=Path.GetFileName(folder);
            if(!Guid.TryParse(name.StartsWith("session-",StringComparison.OrdinalIgnoreCase)?name[8..]:name,out _))
                return folder.ToUpperInvariant();
        }
        return name.ToLowerInvariant();
    }
    internal static bool UnknownName(string name)=>name.StartsWith("session.",StringComparison.OrdinalIgnoreCase)
        && !IsSession(name) && !Regex.IsMatch(name,@"\.(tmp|bak|lock|part|idx|old)$",RegexOptions.IgnoreCase);

    static JsonElement First(JsonElement j,params ReadOnlySpan<string> names){
        foreach(var name in names)if(Get(j,name) is {ValueKind:not (JsonValueKind.Undefined or JsonValueKind.Null)} v)return v;
        return default;
    }
    static string Text(JsonElement j,params ReadOnlySpan<string> names)=>
        First(j,names) is {ValueKind:JsonValueKind.String} v?v.GetString()??"":"";
    static long Count(JsonElement j,params ReadOnlySpan<string> names){
        var v=First(j,names);
        long n;
        bool valid=v.ValueKind==JsonValueKind.Number?v.TryGetInt64(out n):
            long.TryParse(v.ValueKind==JsonValueKind.String?v.GetString():null,NumberStyles.None,CultureInfo.InvariantCulture,out n);
        return valid && n is >=0 and <=1_000_000_000_000?n:0;
    }
    static DateTime Timestamp(JsonElement j){
        long ms=CountTime(First(j,"time","timestamp","created_at","createdAt"));
        return ms is >=946684800000 and <=4102444800000?DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime:default;
    }
    static long CountTime(JsonElement value){
        if(value.ValueKind==JsonValueKind.Number && value.TryGetInt64(out long n) ||
           value.ValueKind==JsonValueKind.String && long.TryParse(value.GetString(),out n))
            return n switch {>=946684800 and <=4102444800=>n*1000,>=946684800000000=>n/1000,_=>n};
        return value.ValueKind==JsonValueKind.String && value.TryGetDateTimeOffset(out var dto)?dto.ToUnixTimeMilliseconds():0;
    }

    static void Parse(ReadOnlyMemory<byte> line,Action<Entry> consume,Action? problem,
        Action<JsonElement,JsonElement,DateTime>? assistant){
        if(line.Span.StartsWith("\uFEFF"u8))line=line[3..];
        if(line.Span.Trim((byte)' ').IsEmpty)return;
        // Ignore bulky fragments and tools. A message/usage can precede the type, so never require a short prefix.
        var span=line.Span;
        // Avoid scanning entire tool outputs or decoding stream fragments on a cold scan.
        var prefix=span[..Math.Min(128,span.Length)];
        if(prefix.IndexOf("\"type\":\"tool/"u8)>=0 || prefix.IndexOf("\"type\":\"assistant/chunk\""u8)>=0 ||
           prefix.IndexOf("\"type\":\"user/message\""u8)>=0)return;
        if(span.IndexOf("assistant"u8)<0 && span.IndexOf("turn/"u8)<0 && span.IndexOf("step/start"u8)<0
            && span.IndexOf("request/context"u8)<0 && span.IndexOf("session/end-seed"u8)<0
            && span.IndexOf("usage"u8)<0 && span.IndexOf("tokenUsage"u8)<0)return;
        try{
            using var doc=JsonDocument.Parse(line);
            var j=doc.RootElement;
            string type=Text(j,"type","event","kind");
            var data=First(j,"data","payload");
            if(data.ValueKind!=JsonValueKind.Object)data=j;
            var msg=Get(data,"message");
            string role=Str(msg,"role");
            if(role=="")role=Str(data,"role");
            if(role=="")role=Str(j,"role");
            if(type is "assistant.message" or "assistant_message" or "assistant/message" or "assistant" ||
                (type is "" or "message" or "message/end" && role=="assistant")){
                if(role!="" && role!="assistant")return;
                type="assistant/message";
            }else if(type is not ("step/start" or "request/context" or "session/end-seed" or "turn/start" or "turn/end" or "turn/error" or "turn/cancel")){
                // Never sum a second receipt from streaming chunks or a turn/session summary.
                if(type.StartsWith("assistant",StringComparison.Ordinal) && type is not ("assistant/chunk" or "assistant/attempt")
                   && First(data,"usage","tokenUsage","token_usage").ValueKind==JsonValueKind.Object)problem?.Invoke();
                return;
            }
            var time=Timestamp(j);
            if(time==default)time=Timestamp(data);
            if(time==default)time=Timestamp(msg);
            if(time==default){if(type=="assistant/message")problem?.Invoke();return;}
            string model=Str(Get(msg,"source"),"model");
            if(model=="")model=Text(msg,"model","modelId","model_id");
            if(model=="")model=Text(data,"model","modelId","model_id");
            if(model=="")model=Text(j,"model","modelId","model_id");
            string id=Text(msg,"id","messageId","message_id");
            if(id=="")id=Text(data,"messageId","message_id","requestId","request_id");
            if(id=="")id=Text(j,"messageId","message_id","requestId","request_id","id");
            long input=0,output=0,read=0;
            if(type=="assistant/message"){
                var u=First(data,"usage","tokenUsage","token_usage");
                if(u.ValueKind!=JsonValueKind.Object)u=First(msg,"usage","tokenUsage","token_usage");
                if(u.ValueKind!=JsonValueKind.Object)u=First(j,"usage","tokenUsage","token_usage");
                input=Count(u,"inputTokens","input_tokens","prompt_tokens","promptTokens");
                output=Count(u,"outputTokens","output_tokens","completion_tokens","completionTokens");
                read=Count(u,"cacheReadTokens","cache_read_tokens","cacheReadInputTokens","cache_read_input_tokens","prompt_cache_hit_tokens","cached_tokens");
                if(read==0)read=Count(First(u,"prompt_tokens_details","input_tokens_details"),"cached_tokens","cachedTokens");
                long write=Count(u,"cacheWriteTokens","cache_write_tokens","cacheCreationInputTokens","cache_creation_input_tokens");
                long total=Count(u,"totalTokens","total_tokens");
                bool inclusive=total>0?total==input+output:
                    First(u,"prompt_tokens","promptTokens","input_tokens_details").ValueKind!=JsonValueKind.Undefined;
                if(inclusive && read<=input)input-=read;
                else input+=write;
                if(input+output+read==0 && u.ValueKind==JsonValueKind.Object &&
                    (total>0 || First(u,"inputTokens","input_tokens","prompt_tokens","promptTokens","outputTokens","output_tokens","completion_tokens","completionTokens").ValueKind==JsonValueKind.Undefined))problem?.Invoke();
            }
            consume(new(type,time,AgentSample.Label(model),id,input,read,output));
            if(assistant!=null && type=="assistant/message")assistant(msg,data,time);
        }catch(JsonException){problem?.Invoke();}
    }
}
