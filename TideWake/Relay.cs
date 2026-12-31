using System.Security.Cryptography;
using Microsoft.AspNetCore.Http.Features;
using System.Text.RegularExpressions;

internal static class Relay {
    sealed record Desk(string Key,string Text,bool Media,string? Stats,string? Path,string? Name,long Size,long Stamp,string Ticket);
    static Desk? OpenDesk(string dir,string key){
        try{
            var path=Path.Combine(dir,"desk.json");
            if(File.GetLastWriteTimeUtc(path)<DateTime.UtcNow.AddSeconds(-4))return null;
            var desk=System.Text.Json.JsonSerializer.Deserialize<Desk>(File.ReadAllText(path));
            return desk?.Key==key?desk:null;
        }catch{return null;}
    }
    const long Limit=32*1024*1024;
    static readonly SemaphoreSlim busy=new(1);
    static readonly Regex Names=new(@"^(?!CON\.|PRN\.|AUX\.|NUL\.|COM\d\.|LPT\d\.)[\p{L}\p{N}_ ()-]{1,100}\.(jpg|jpeg|png|webp|heic|pdf|txt|md|docx|xlsx|pptx|mp4|m4a|csv)$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    public static async Task Handle(HttpContext c,string id,string home){
        var r=c.Request;var res=c.Response;
        if(r.Method=="POST"&&r.Path=="/link/file")c.Features.Get<IHttpMaxRequestBodySizeFeature>()!.MaxRequestBodySize=Limit;
        string dir=Path.Combine(home,"Link"), invite=Path.Combine(dir,"invite"),accepted=Path.Combine(dir,"accepted");
        Directory.CreateDirectory(dir);
        bool Valid(string path){
            try{return File.GetLastWriteTimeUtc(path)>DateTime.UtcNow.AddHours(-8)&&File.ReadAllText(path)==id;}catch(IOException){return false;}
        }
        bool On()=>Valid(accepted);
        var consent=Path.Combine(dir,"history-allow");
        bool History()=>On()&&Valid(consent)&&File.GetLastWriteTimeUtc(consent)>=File.GetLastWriteTimeUtc(accepted);
        var epoch=id+"-"+File.GetLastWriteTimeUtc(accepted).Ticks;
        var pending=Path.Combine(dir,"mobile.req");
        string[]? Request(){
            try{
                if(!On()||File.GetLastWriteTimeUtc(pending)<DateTime.UtcNow.AddMinutes(-5))return null;
                var fields=File.ReadAllText(pending).Split('\n',3);
                return fields.Length==3&&fields[0]==epoch&&Regex.IsMatch(fields[1],"^[a-f0-9]{32}$")&&!File.Exists(Path.Combine(dir,"reply-"+fields[1]))?fields:null;
            }catch(IOException){return null;}
        }
        if(r.Path=="/link/mobile"&&r.Method=="POST"){
            var job=Request();
            if(job==null||job[1]!=r.Query["id"]){res.StatusCode=403;return;}
            c.Features.Get<IHttpMaxRequestBodySizeFeature>()!.MaxRequestBodySize=65536;
            if(r.ContentLength is not (>0 and <=65536)){res.StatusCode=413;return;}
            using var reader=new StreamReader(r.Body);
            var reply=await reader.ReadToEndAsync(c.RequestAborted);
            if(Request()?[1]!=job[1]||File.GetLastWriteTimeUtc(accepted).Ticks.ToString()!=epoch.Split('-')[1]){res.StatusCode=403;return;}
            var path=Path.Combine(dir,"reply-"+job[1]);
            var temp=path+Guid.NewGuid().ToString("N");
            try{File.WriteAllText(temp,reply);File.Move(temp,path);res.StatusCode=204;}
            catch(IOException){res.StatusCode=409;}finally{File.Delete(temp);}
            return;
        }
        if(r.Path=="/link/state"&&r.Method=="GET"){
            var job=Request();var d=On()?OpenDesk(dir,epoch):null;
            await res.WriteAsJsonAsync(new{remembered=c.Items["remembered"] is true,paths=c.Items["paths"],activity=c.Items["activity"],sync=c.Items["sync"] is true,locator=c.Items["locator"],peerId=c.Items["peerId"],mobile=job==null?null:new{id=job[1],prompt=job[2]},active=On(),trusted=c.Items["agentTrust"] is true,history=History(),desk=d==null?null:new{text=d.Text,media=d.Media,stats=d.Stats,file=d.Name,ticket=d.Ticket},invite=Valid(invite)&&File.GetLastWriteTimeUtc(invite)>DateTime.UtcNow.AddMinutes(-2)});return;
        }
        if(r.Path=="/link/request"&&r.Method=="POST"){
            string request=Path.Combine(dir,"request");
            if(File.GetLastWriteTimeUtc(request)<DateTime.UtcNow.AddSeconds(-10))File.WriteAllText(request,id);
            res.StatusCode=202;return;
        }
        if(r.Path=="/link/accept"&&r.Method=="POST"&&Valid(invite)&&File.GetLastWriteTimeUtc(invite)>DateTime.UtcNow.AddMinutes(-2)){
            File.Delete(invite);File.WriteAllText(accepted,id);res.StatusCode=204;return;
        }
        bool CanSendConversation(){
            if(r.Path!="/link/file"||r.Method!="POST"||r.Query["kind"]!="history"||r.Query["uploadOnly"]!="1")return false;
            try{return File.ReadAllText(Path.Combine(dir,"history-device"))==id&&c.Items["isCurrent"] is Func<bool> live&&live();}catch(IOException){return false;}
        }
        if(!On()&&!CanSendConversation()){res.StatusCode=403;return;}
        if(r.Path=="/link/music"||r.Path=="/link/text"||r.Path=="/link/offer"){
            var d=OpenDesk(dir,epoch);
            if(d==null){res.StatusCode=403;return;}
            if(r.Method=="GET"&&r.Path=="/link/offer"&&d.Path!=null&&r.Query["ticket"]==d.Ticket){
                var f=new FileInfo(d.Path);
                if(!f.Exists||f.Length!=d.Size||f.Length>67108864||f.LastWriteTimeUtc.Ticks!=d.Stamp||f.Attributes.HasFlag(FileAttributes.ReparsePoint)){res.StatusCode=409;return;}
                res.ContentType="application/octet-stream";res.ContentLength=f.Length;
                await res.SendFileAsync(f.FullName,c.RequestAborted);return;
            }
            string action=r.Query["dir"].ToString();
            if(r.Method=="POST"&&r.Path=="/link/music"&&d.Media&&action is "-1" or "0" or "1"){
                File.WriteAllText(Path.Combine(dir,"desk.music"),epoch+"\n"+action);res.StatusCode=204;return;
            }
            if(r.Method=="POST"&&r.Path=="/link/text"&&r.ContentLength is >0 and <=1024){
                using var reader=new StreamReader(r.Body);
                File.WriteAllText(Path.Combine(dir,"desk.text"),epoch+"\n"+await reader.ReadToEndAsync());res.StatusCode=204;return;
            }
            res.StatusCode=403;return;
        }
        if(r.Path=="/link/close"&&r.Method=="POST"){File.Delete(consent);File.Delete(Path.Combine(dir,"agent-native"));File.Delete(Path.Combine(dir,"agent-allow"));File.Delete(accepted);AgentWindow.ForgetAll(dir);res.StatusCode=204;return;}
        bool history=r.Query["kind"]=="history";
        bool uploadOnly=history&&r.Path=="/link/file"&&r.Method=="POST"&&r.Query["uploadOnly"]=="1";
        if(history&&!uploadOnly&&!History()){res.StatusCode=403;return;}
        string snapshot=history&&r.Method=="GET"?File.ReadAllText(Path.Combine(dir,"history-current")):"";
        string folder=Path.Combine(dir,history?"History":r.Query["kind"]=="memory"?"Memory":"Files");
        Directory.CreateDirectory(folder);
        if(File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint)){res.StatusCode=403;return;}
        bool Safe(string n)=>Names.IsMatch(n)&&!n.Any(char.IsControl)&&(!history||(r.Method=="GET"?n==snapshot&&Regex.IsMatch(n,@"^Desktop-\d+\.md$"):Regex.IsMatch(n,@"^Phone-\d+\.md$")))&&(r.Query["kind"]!="memory"||n.EndsWith(".md",StringComparison.OrdinalIgnoreCase));
        bool Share(FileInfo f)=>Safe(f.Name)&&f.Length is >0 and <=Limit&&(f.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Hidden|FileAttributes.System))==0;
        if(r.Path=="/link/list"&&r.Method=="GET"){
            await res.WriteAsJsonAsync(new DirectoryInfo(folder).EnumerateFiles().Where(Share).OrderByDescending(x=>x.LastWriteTimeUtc).Take(300).Select(x=>new{name=x.Name,size=x.Length,stamp=x.LastWriteTimeUtc.Ticks.ToString()}));return;
        }
        string name=r.Query["name"].ToString();
        if(r.Path!="/link/file"||!Safe(name)){res.StatusCode=400;return;}
        var file=new FileInfo(Path.Combine(folder,name));
        if(r.Method=="GET"&&file.Exists&&Share(file)){
            res.ContentType="application/octet-stream";res.Headers["X-Content-Type-Options"]="nosniff";
            await res.SendFileAsync(file.FullName,c.RequestAborted);return;
        }
        if(r.Method!="POST"||r.ContentLength is not (>0 and <=Limit)){res.StatusCode=413;return;}
        if(!await busy.WaitAsync(0)){res.StatusCode=429;return;}
        string tmp=Path.Combine(folder,Guid.NewGuid()+".part");
        try{
            if(new DirectoryInfo(dir).EnumerateFiles("*",SearchOption.TopDirectoryOnly).Count()>1000||new DirectoryInfo(folder).EnumerateFiles().Sum(x=>x.Length)+r.ContentLength>1024L*1024*1024){res.StatusCode=507;return;}
            if(file.Exists){res.StatusCode=409;return;}
            await using(var stream=File.Open(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                await r.Body.CopyToAsync(stream,c.RequestAborted);
                if(stream.Length!=r.ContentLength){res.StatusCode=400;return;}
            }
            if((!On()&&!CanSendConversation())||(history&&!uploadOnly&&!History())){res.StatusCode=403;return;}
            if(OperatingSystem.IsWindows())File.WriteAllText(tmp+":Zone.Identifier","[ZoneTransfer]\r\nZoneId=3\r\n");
            File.Move(tmp,file.FullName,false);res.StatusCode=201;
            if(folder==Path.Combine(dir,"Files")&&OpenDesk(dir,epoch)!=null)File.WriteAllText(Path.Combine(dir,"desk.in"),epoch+"\n"+name);
        }finally{busy.Release();File.Delete(tmp);}
    }
}
