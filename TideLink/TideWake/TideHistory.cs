using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
namespace TidePanel;
internal static class TideHistory {
    static readonly Regex Secret=new(@"(?i)(sk-[a-z0-9_-]{8,}|bearer\s+|api[_ -]?key\s*[:=]|password\s*[:=]|-----BEGIN .*PRIVATE KEY|验证码|密码[:：]|token\s*[:=]|#pair=|[0-9a-z_-]{48,})");
    static string S(JsonElement e,string name)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(name,out var p)&&p.ValueKind==JsonValueKind.String?p.GetString()??"":"";
    internal static string Title(string? text){
        if(string.IsNullOrWhiteSpace(text)||Secret.IsMatch(text)||text.Contains("<INSTRUCTIONS>"))return "";
        return Regex.Replace(text,@"\s+"," ").Trim();
    }
    internal static string? Extract(string line,bool codex){
        if(line.Length>262144||!line.Contains("message"))return null;
        using var doc=JsonDocument.Parse(line);
        var e=doc.RootElement;
        string type=S(e,"type"),body="",role;
        if(codex){
            if(type!="response_item"||!e.TryGetProperty("payload",out var p)||S(p,"type")!="message")return null;
            var who=S(p,"role");
            if(who is not ("user" or "assistant")||S(p,"phase")=="commentary"||!p.TryGetProperty("content",out var blocks)||blocks.ValueKind!=JsonValueKind.Array)return null;
            role=who=="user"?"用户":"Codex";
            body=string.Join("\n",blocks.EnumerateArray().Where(b=>S(b,"type") is "input_text" or "output_text").Select(b=>S(b,"text")));
            if(body.Contains("<INSTRUCTIONS>")||body.Contains("<app-context>")||body.Contains("<turn_aborted>")||body.Contains("<permissions instructions>"))return null;
        }else{
            if(type!="user/message"&&type!="assistant/message"||!e.TryGetProperty("data",out var d))return null;
            if(type=="user/message"&&(!d.TryGetProperty("source",out var src)||S(src,"kind")!="user"))return null;
            role=type=="user/message"?"用户":"DSH";
            if(role=="DSH"){if(!d.TryGetProperty("message",out var m))return null;d=m;}
            if(!d.TryGetProperty("content",out var content))return null;
            if(content.ValueKind==JsonValueKind.String)body=content.GetString()??"";
            if(content.ValueKind==JsonValueKind.Array)body=string.Join("\n",content.EnumerateArray().Where(x=>S(x,"type")=="text").Select(x=>S(x,"text")));
        }
        if(string.IsNullOrWhiteSpace(body)||body.Contains("<environment_context>")||body.Contains("<system-reminder>")||body.Contains("<developer_message>"))return null;
        return "**"+role+"**\n\n"+(Secret.IsMatch(body)?"[可能含敏感内容，已略去]":body)+"\n\n";
    }
    public static int Export(string path){
        string text=Render(out int messages);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path,text);return messages;
    }
    public static string Render(out int messages){
        string home=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string zstd=LocalApps.Find("zstd",@"zstd\zstd.exe",@"Anaconda3\Library\bin\zstd.exe");
        int count=0;
        var output=new StringBuilder("# 潮汐互联 · 对话正文预览\n\n请检查和删除不想发送的段落。自动过滤并不完整。\n\n");
        foreach(bool codex in new[]{false,true}){
            string folder=Path.Combine(home,codex?".codex":".dsh","sessions");
            if(!Directory.Exists(folder)||!codex&&!File.Exists(zstd))continue;
            int bytes=0;
            var options=new EnumerationOptions{RecurseSubdirectories=true,AttributesToSkip=FileAttributes.ReparsePoint};
            foreach(var file in new DirectoryInfo(folder).EnumerateFiles(codex?"rollout-*.jsonl":"session.v3.jsonl.zstd",options).OrderByDescending(f=>f.LastWriteTimeUtc)){
                if(bytes>=6*1024*1024)break;
                using var proc=new Process();
                try{
                    if(!codex){
                        proc.StartInfo=new ProcessStartInfo(zstd){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,StandardOutputEncoding=Encoding.UTF8,ArgumentList={"-q","-dc","--",file.FullName}};
                        proc.Start();
                    }
                    using var input=codex?new StreamReader(File.Open(file.FullName,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)):proc.StandardOutput;
                    if(codex&&input.BaseStream.Length>4*1024*1024){
                        input.BaseStream.Seek(-4*1024*1024,SeekOrigin.End);input.ReadLine();
                    }
                    bool heading=false;int used=0;
                    while(input.ReadLine() is string line){
                        string? item;try{item=Extract(line,codex);}catch(JsonException){continue;}
                        if(item==null)continue;
                        if(!heading){item=$"## {(codex?"Codex":"DSH")} · {file.LastWriteTime:yyyy-MM-dd HH:mm}\n\n"+item;heading=true;}
                        bytes+=Encoding.UTF8.GetByteCount(item);if(bytes>6*1024*1024)break;
                        output.Append(item);count++;used+=Encoding.UTF8.GetByteCount(item);if(used>384*1024)break;
                    }
                }catch(IOException){}finally{if(!codex)try{if(!proc.WaitForExit(250))proc.Kill();}catch{}}
            }
        }
        messages=count;return output.ToString();
    }
}
