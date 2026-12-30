using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using TidePanel;

// Desktop App only, never a source of CLI IDs or a permission to send.
// The documented hooks transcript does not attest rootConversationId.
// A USER_EXPLICIT first step is a filter, not a positive root assertion.
internal static class AgentAgyAppRecords {
    const string Prefix="app:",FileName="transcript.jsonl";
    const int MaxBytes=2*1024*1024, MaxText=650000, MaxEntries=512;
    static readonly UTF8Encoding Utf8=new(false,true);
    static readonly StringComparison PathCase=OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal;
    // Only bind entries created by this adapter. No transcript body is cached.
    sealed record Binding(string Home);
    static readonly ConditionalWeakTable<AgentSources.Entry,Binding> bindings=new();
    static bool Uuid(string s)=>Guid.TryParseExact(s,"D",out var id)&&id!=Guid.Empty&&s==id.ToString("D");
    internal static bool IsApp(string id)=>AgentAgyWsl.Is(id)||id.StartsWith(Prefix,StringComparison.Ordinal)&&Uuid(id[Prefix.Length..]);
    internal static bool IsApp(AgentSources.Entry entry)=>entry.Agent=="agy"&&IsApp(entry.Id);
    static string Root(string home)=>Path.Combine(home,".gemini","antigravity","brain");
    static string Log(string home,string id)=>Path.Combine(Root(home),id,".system_generated","logs",FileName);
    static bool PlainDirectory(string path){
        if(!Path.IsPathFullyQualified(path)||path.StartsWith(@"\\")||path.StartsWith("//"))return false;
        for(var d=new DirectoryInfo(path);d!=null;d=d.Parent)
            if(!d.Exists||(d.Attributes&FileAttributes.ReparsePoint)!=0)return false;
        return true;
    }
    static bool Plain(FileInfo f)=>f.Exists&&(f.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Directory))==0&&
        f.Length is >0 and <=MaxBytes&&f.DirectoryName!=null&&PlainDirectory(f.DirectoryName);
    [StructLayout(LayoutKind.Sequential)]
    struct StandardInfo { public long Allocation,End;public uint Links;public byte Pending,Directory; }
    [DllImport("kernel32.dll")] static extern bool GetFileInformationByHandleEx(SafeFileHandle h,int kind,out StandardInfo info,uint size);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern uint GetFinalPathNameByHandleW(SafeFileHandle h,StringBuilder name,uint size,uint flags);
    static bool SameFile(FileStream s,string path){
        if(!OperatingSystem.IsWindows())return true;
        var dest=new StringBuilder(4096);
        var n=GetFinalPathNameByHandleW(s.SafeFileHandle,dest,(uint)dest.Capacity,0);
        return n>0&&n<dest.Capacity&&string.Equals(dest.ToString(),@"\\?\"+path,PathCase)&&
            GetFileInformationByHandleEx(s.SafeFileHandle,1,out var info,(uint)Marshal.SizeOf<StandardInfo>())&&
            info.Links==1&&info.Pending==0&&info.Directory==0;
    }
    static bool BadFile(Exception e)=>e is IOException or UnauthorizedAccessException or ArgumentException or
        NotSupportedException or JsonException or InvalidOperationException or System.Security.SecurityException;
    static string Prop(JsonElement row,string key)=>row.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString()??"":"";
    static bool Public(string text)=>text.Length is >0 and <=180000&&TideHistory.Title(text)!=""&&
        !text.Contains("<environment_context>")&&!text.Contains("<system-reminder>")&&!text.Contains("<developer_message>")&&
        !text.Contains("<ADDITIONAL_METADATA>")&&!text.Contains("<USER_SETTINGS_CHANGE>")&&!text.Contains("<USER_REQUEST>");
    static bool Subagent(string metadata){
        // A normal system notice may discuss subagent tools. Only explicit
        // role/ancestry markers indicate a different conversation surface.
        foreach(var token in new[]{"<subagent","<sub_agent","you are a subagent","you are a sub-agent","subagent:",
                    "parentConversationId","parent_conversation_id","rootConversationId","root_conversation_id"})
            if(metadata.Contains(token,StringComparison.OrdinalIgnoreCase))return true;
        return false;
    }
    // The metadata/settings tails are explicitly NOT part of the user's message.
    static string Request(string value){
        const string begin="<USER_REQUEST>\n", end="\n</USER_REQUEST>\n<ADDITIONAL_METADATA>", close="</ADDITIONAL_METADATA>";
        if(!value.StartsWith(begin,StringComparison.Ordinal))return "";
        int at=value.IndexOf(end,begin.Length,StringComparison.Ordinal);
        if(at<=begin.Length)return "";
        int start=at+end.Length;
        int stop=value.IndexOf(close,start,StringComparison.Ordinal);
        if(stop<0||Subagent(value[start..])||value[start..].Contains("subagent",StringComparison.OrdinalIgnoreCase))return "";
        string tail=value[(stop+close.Length)..].TrimEnd();
        if(tail!=""&&!(tail.StartsWith("\n<USER_SETTINGS_CHANGE>",StringComparison.Ordinal)&&
            tail.EndsWith("</USER_SETTINGS_CHANGE>",StringComparison.Ordinal)))return "";
        var q=value[begin.Length..at];
        return !q.Contains("</USER_REQUEST>")&&Public(q)?q:"";
    }
    static bool Shape(JsonElement row,bool reply){
        int mask=0;
        foreach(var p in row.EnumerateObject()){
            int bit=p.Name switch {
                "step_index"=>1,"source"=>2,"type"=>4,"status"=>8,"created_at"=>16,"content"=>32,
                "model"=>64,"input_tokens"=>128,"cache_read_tokens"=>256,"output_tokens"=>512,_=>0
            };
            if(bit==0||(mask&bit)!=0)return false;
            if(bit>=128&&(p.Value.ValueKind!=JsonValueKind.Number||!p.Value.TryGetInt64(out long n)||n<0))return false;
            mask|=bit;
        }
        return mask==(reply?1023:63)&&(!reply||Prop(row,"model")!="");
    }
    sealed record Snapshot(string Title,long Stamp,List<(string Prompt,string Answer,bool Done)> Turns,string LastModel);
    internal static string LastModel(AgentSources.Entry entry,CancellationToken ct)=>Current(entry,ct)?.LastModel??"";
    static Snapshot? Parse(FileInfo f,CancellationToken ct,bool indexOnly){
        try{
            ct.ThrowIfCancellationRequested();
            if(!Plain(f))return null;
            long modified=f.LastWriteTimeUtc.Ticks,length=f.Length;
            using var stream=new FileStream(f.FullName,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,16384,FileOptions.SequentialScan);
            if(!SameFile(stream,f.FullName)||stream.Length!=length)return null;
            var bytes=new byte[(int)length];
            stream.ReadExactly(bytes);
            if(bytes[^1]!='\n'||stream.Length!=length)return null;
            using var input=new StringReader(Utf8.GetString(bytes));
            int step=0,total=0,answered=0;
            long stamp=0;
            string question="",title="",model="";
            var turns=new List<(string Prompt,string Answer,bool Done)>();
            while(input.ReadLine() is {} line){
                ct.ThrowIfCancellationRequested();
                if(line.Length is 0 or >350000||step>=4096)return null;
                using var doc=JsonDocument.Parse(line,new JsonDocumentOptions{MaxDepth=4});
                var row=doc.RootElement;
                if(row.ValueKind!=JsonValueKind.Object||!row.TryGetProperty("step_index",out var seq)||
                   seq.ValueKind!=JsonValueKind.Number||!seq.TryGetInt32(out int ordinal)||ordinal!=step++||
                   Prop(row,"status")!="DONE"||!row.TryGetProperty("created_at",out var at)||
                   at.ValueKind!=JsonValueKind.String||!at.TryGetDateTimeOffset(out var time)||
                   time.ToUnixTimeMilliseconds()<stamp)return null;
                stamp=time.ToUnixTimeMilliseconds();
                string body=Prop(row,"content");
                if(body==""||!Shape(row,Prop(row,"type")=="PLANNER_RESPONSE"))return null;
                switch(Prop(row,"source"),Prop(row,"type")){
                    case ("USER_EXPLICIT","USER_INPUT") when question=="":
                        question=Request(body);
                        if(question=="")return null;
                        if(title==""){
                            title=TideHistory.Title(question);
                            if(title.Length>100)title=title[..(char.IsHighSurrogate(title[99])?99:100)];
                        }
                        break;
                    case ("SYSTEM","SYSTEM_MESSAGE") when question!=""&&step>1:
                        if(Subagent(body))return null;
                        break;
                    case ("MODEL","PLANNER_RESPONSE") when question!="":
                        model=Prop(row,"model");
                        if(!Public(body)||(total+=question.Length+body.Length)>MaxText)return null;
                        if(!indexOnly)turns.Add((question,body,true));
                        answered++;
                        question="";
                        break;
                    default:return null;
                }
            }
            f.Refresh();
            if(question!=""||answered==0||stamp<=0||!Plain(f)||f.Length!=length||modified!=f.LastWriteTimeUtc.Ticks||
               stream.Length!=length||!SameFile(stream,f.FullName))return null;
            return new(title,stamp,turns,model);
        }catch(Exception e)when(BadFile(e)){return null;}
    }
    internal static List<AgentSources.Entry> Index(string home){
        var result=new List<AgentSources.Entry>();
        try{
            if(!PlainDirectory(home)||!PlainDirectory(Root(home)))return result;
            home=Path.GetFullPath(home);
            var folder=new DirectoryInfo(Root(home));
            var binding=new Binding(home);
            long budget=24*1024*1024;
            foreach(var d in folder.EnumerateDirectories().Where(d=>Uuid(d.Name)&&!d.Attributes.HasFlag(FileAttributes.ReparsePoint))
                        .OrderByDescending(d=>d.LastWriteTimeUtc).Take(MaxEntries)){
                try{
                    var f=new FileInfo(Log(home,d.Name));
                    if(!Plain(f)||f.Length>budget)continue;
                    budget-=f.Length;
                    if(Parse(f,default,true) is not {} snapshot)continue;
                    var item=new AgentSources.Entry("agy",Prefix+d.Name,f.FullName,snapshot.Title,snapshot.Stamp);
                    bindings.Add(item,binding);
                    result.Add(item);
                }catch(Exception e)when(BadFile(e)){}
            }
        }catch(Exception e)when(BadFile(e)){return [];}
        return result.OrderByDescending(x=>x.Stamp).ThenBy(x=>x.Id,StringComparer.Ordinal).ToList();
    }
    static Snapshot? Current(AgentSources.Entry entry,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        if(!IsApp(entry)||!bindings.TryGetValue(entry,out var binding))return null;
        string path=Log(binding.Home,entry.Id[Prefix.Length..]);
        if(!string.Equals(entry.Path,path,PathCase))return null;
        var snapshot=Parse(new FileInfo(path),ct,false);
        return snapshot!=null&&snapshot.Title==entry.Title&&snapshot.Stamp>=entry.Stamp?snapshot:null;
    }
    internal static List<(string Prompt,string Answer,bool Done)> ReadTurns(AgentSources.Entry entry,CancellationToken ct)=>
        AgentAgyWsl.Is(entry.Id)?AgentAgyWsl.Turns(entry,ct):Current(entry,ct)?.Turns??[];
    internal static object Read(AgentSources.Entry entry,CancellationToken token){
        if(AgentAgyWsl.Is(entry.Id))return AgentAgyWsl.Read(entry,token);
        var snapshot=Current(entry,token);
        if(snapshot==null)return new{error="offline"};
        return new{turns=snapshot.Turns.Select(x=>new object[]{x.Prompt,x.Answer,x.Done}).ToArray(),truncated=false,
            revision=snapshot.Stamp.ToString(CultureInfo.InvariantCulture),external=true,sessionSurface="app"};
    }
}
