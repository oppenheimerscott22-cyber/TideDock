using System.Diagnostics;
using System.Text;
using System.Text.Json;

// Only the current, explicitly trusted phone can request a view. Local PC settings
// and the picker decide which window; the phone never supplies HWNDs, paths or keys.
internal static class AgentWindow {
    static void Trace(string state){
        if(Environment.GetEnvironmentVariable("TIDE_WINDOW_CHECK")!="1")return;
        try{
            string file=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"TideWake","window-health.txt");
            if(!File.Exists(file)||!File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint))
                File.WriteAllText(file,DateTime.Now.ToString("HH:mm:ss")+" "+state);
        }catch(IOException){}catch(UnauthorizedAccessException){}
    }
    static readonly SemaphoreSlim serial=new(1);
    static View? current;
    static long nextPrompt;
    internal static bool Supported(string id)=>id is "agy" or "buddycn" or "buddyglobal";
    internal static string Binding(string owner,string agent,string path){
        if(!Supported(agent)||owner.Length!=64||!owner.All(Uri.IsHexDigit)||!Path.IsPathFullyQualified(path))throw new ArgumentException();
        var key=Encoding.UTF8.GetBytes("TideWindow/v1\0"+owner+"\0"+agent+"\0"+Path.GetFullPath(path).ToUpperInvariant());
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(key));
    }
    internal static void ForgetAll(string link){
        try{File.Delete(Path.Combine(link,"window-allow"));}
        catch(IOException){}catch(UnauthorizedAccessException){}
        foreach(string id in new[]{"agy","buddycn","buddyglobal"}){
            try{File.Delete(Path.Combine(link,"window-"+id+".policy"));}
            catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }
    internal static bool StandaloneAllowed(string owner,long epoch){
        try{
            var file=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"TideWake","Link","window-allow");
            return new DateTime(epoch,DateTimeKind.Utc)>DateTime.UtcNow.AddHours(-8)&&File.ReadAllText(file)==owner+":"+epoch;
        }catch{return false;}
    }
    sealed class View(Process child,string owner,long epoch,string agent):IDisposable {
        internal readonly string Id=AgentLedger.NewId();
        internal long Last=Environment.TickCount64;
        internal readonly Task<string?> Consent=child.StandardOutput.ReadLineAsync();
        internal string ticket="";
        string panel="";
        internal bool InPanel=>panel.Length>0;
        internal bool Alive=>!child.HasExited&&Environment.TickCount64-Last<24000;
        internal bool Mine(string who,long when,string which)=>owner==who&&epoch==when&&which==agent;
        public void Dispose(){
            try{child.StandardInput.Close();if(!child.HasExited&&!child.WaitForExit(350))child.Kill();}catch{}
            child.Dispose();
        }
        internal async Task<object> Request(string action,string value,CancellationToken ct){
            if(!Consent.IsCompleted)return new{state="prompt"};
            if(await Consent!="ready")return new{state="ended"};
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(4200);
            if(action is "input" or "select"){
                ticket="";panel="";
                await child.StandardInput.WriteLineAsync(value.AsMemory(),timeout.Token);
                string? reply=await child.StandardOutput.ReadLineAsync(timeout.Token);
                if(reply=="ok")return new{state="applied"};
                if(reply is "stale" or "inactive" or "verify" or "draft")return new{state=reply};
                throw new IOException();
            }
            await child.StandardInput.WriteLineAsync((action=="panel"?"panel":action=="refresh"?"full":"view").AsMemory(),timeout.Token);
            string line=await child.StandardOutput.ReadLineAsync(timeout.Token)??throw new IOException();
            if(line is "inactive" or "blank" or "paused"){ticket="";panel="";return new{state=line};}
            if(action=="panel"){
                if(!line.StartsWith("panel:")||line.Length>450000)throw new IOException();
                if(panel!=line||ticket=="")ticket=AgentLedger.NewId();
                panel=line;
                var info=JsonSerializer.Deserialize<JsonElement>(Convert.FromBase64String(line[6..]));
                return new{state="panel",ticket,info};
            }
            panel="";
            if(line=="same"&&ticket!="")return new{state="same",ticket};
            if(!line.StartsWith("jpg:")||line.Length is <80 or >2400000)throw new IOException();
            ticket=AgentLedger.NewId();
            return new{state="frame",ticket,jpeg=line[4..]};
        }
    }
    static void Close(){current?.Dispose();current=null;}
    static async Task Expire(View v,Func<bool> live){
        while(true){
            await Task.Delay(1000);
            await serial.WaitAsync();
            try{
                if(v!=current)return;
                if(!live()||!v.Alive||v.Consent.IsCompleted&&(!v.Consent.IsCompletedSuccessfully||v.Consent.Result!="ready")){Close();return;}
            }catch{if(v==current)Close();return;}
            finally{serial.Release();}
        }
    }
    internal static string? Parse(JsonElement e,string ticket,bool panel=false){
        if(e.ValueKind!=JsonValueKind.Object||!AgentLedger.Valid(ticket)||!e.TryGetProperty("ticket",out var t)||
           t.ValueKind!=JsonValueKind.String||t.GetString()!=ticket||!e.TryGetProperty("op",out var op)||op.ValueKind!=JsonValueKind.String)return null;
        int count=e.EnumerateObject().Count();
        string? k=op.GetString();
        if(panel){
            if(!e.TryGetProperty("id",out var number)||number.ValueKind!=JsonValueKind.Number||!number.TryGetInt32(out var id)||id<0||id>=70)return null;
            if(count==3&&k is "tap" or "enter")return $"choose {id} {k}";
            if(count==4&&(k is "text" or "submit")&&e.TryGetProperty("text",out var body)&&body.ValueKind==JsonValueKind.String&&
               body.GetString() is {Length:>0 and <=512} value&&!value.Any(char.IsControl)&&AgentJobs.ValidPrompt(value))
                return $"choose {id} "+(k=="submit"?"submit:":"")+Convert.ToBase64String(Encoding.UTF8.GetBytes(value));
            return null;
        }
        if(k is "enter" or "erase")return count==2?k:null;
        if(k=="text"&&count==3&&e.TryGetProperty("text",out var msg)&&msg.ValueKind==JsonValueKind.String&&
           msg.GetString() is {Length:>0 and <=512} text&&!text.Any(char.IsControl)&&AgentJobs.ValidPrompt(text))
            return "text "+Convert.ToBase64String(Encoding.UTF8.GetBytes(text));
        if(k is "tap" or "up" or "down"&&count==4&&e.TryGetProperty("x",out var x)&&e.TryGetProperty("y",out var y)&&
           x.ValueKind==JsonValueKind.Number&&y.ValueKind==JsonValueKind.Number&&x.TryGetInt32(out var u)&&y.TryGetInt32(out var v)
           &&u is >=0 and <10000&&v is >=0 and <10000)return $"{k} {u} {v}";
        return null;
    }
    internal static async Task Handle(HttpContext c,string owner,long epoch,Func<bool> live){
        var q=c.Request.Query;var res=c.Response;
        string agent=q["agent"].ToString(),op=q["window"].ToString(),sid=q["sid"].ToString();
        var ct=c.RequestAborted;
        if(op=="begin")Trace("begin length="+(c.Request.ContentLength?.ToString()??"unset"));
        bool input=op is "input" or "select";
        if(c.Request.Method!="POST"||!Supported(agent)||op is not ("begin" or "poll" or "refresh" or "panel" or "end" or "input" or "select")||
           (op=="begin"?q.Count!=2:q.Count!=3||!AgentLedger.Valid(sid))||
           (input?c.Request.ContentLength is not (>0 and <=4096):c.Request.ContentLength is >0)){res.StatusCode=400;return;}
        if(!live()){res.StatusCode=403;return;}
        // Some relays omit Content-Length for zero-byte POSTs. Reject actual payloads, not missing headers.
        if(!input&&c.Request.ContentLength==null&&await c.Request.Body.ReadAsync(new byte[1],ct)!=0){res.StatusCode=400;return;}
        JsonElement payload=default;
        if(input){
            try{payload=await JsonSerializer.DeserializeAsync<JsonElement>(c.Request.Body,cancellationToken:ct);}
            catch(JsonException){res.StatusCode=400;return;}
        }
        if(!await serial.WaitAsync(3200,ct)){res.StatusCode=429;return;}
        object result;
        try{
            if(!live()){res.StatusCode=403;return;}
            if(current!=null&&!current.Alive)Close();
            if(op=="begin"){
                if(current!=null){res.StatusCode=409;return;}
                {
                    if(Environment.TickCount64<nextPrompt){res.StatusCode=429;return;}
                    string bin=Path.Combine(AppContext.BaseDirectory,"TideWindow.exe");
                    var target=Target.All[agent];
                    if(!File.Exists(bin)||!File.Exists(target.File)){res.StatusCode=404;return;}
                    var status=target.Status();
                    if(status=="未运行")target.Launch();
                    else if(status=="已运行"&&agent is "buddycn" or "buddyglobal"){
                        string name=agent=="buddycn"?"WorkBuddy":"WorkBuddyAI";
                        bool visible=false;
                        foreach(var child in Process.GetProcessesByName(name+"-app")){
                            using(child)try{visible|=child.MainWindowHandle!=0;}catch(InvalidOperationException){}
                        }
                        if(!visible&&Path.GetFileName(target.File).Equals(name+".exe",StringComparison.OrdinalIgnoreCase)&&live()){
                            using var restored=Process.Start(new ProcessStartInfo(target.File){UseShellExecute=true,WorkingDirectory=Path.GetDirectoryName(target.File)!});
                        }
                    }
                    if(!live()){res.StatusCode=403;return;}
                    var info=new ProcessStartInfo(bin){UseShellExecute=false,RedirectStandardInput=true,RedirectStandardOutput=true,
                        StandardInputEncoding=new UTF8Encoding(false),StandardOutputEncoding=new UTF8Encoding(false)};
                    info.ArgumentList.Add(agent);info.ArgumentList.Add(target.File);
                    // A device/app-specific digest, never a bearer token or a phone-provided flag.
                    info.Environment["TIDE_WINDOW_BINDING"]=Binding(owner,agent,target.File);
                    current=new View(Process.Start(info)??throw new IOException(),owner,epoch,agent);
                    nextPrompt=Environment.TickCount64+3500;
                    _=Expire(current,live);
                }
                current.ticket="";
                result=new{state="prompt",sid=current.Id};
            }else if(current==null||!current.Mine(owner,epoch,agent)||sid!=current.Id){res.StatusCode=410;return;}
            else if(op=="end"){Close();result=new{state="ended"};}
            else{
                string? command=input?(current.InPanel==(op=="select")?Parse(payload,current.ticket,current.InPanel):null):"";
                if(command==null){res.StatusCode=409;return;}
                current.Last=Environment.TickCount64;
                result=await current.Request(op,command,ct);
                if(input||op=="refresh")Trace(op+" "+JsonSerializer.SerializeToElement(result).GetProperty("state").GetString());
            }
            if(!live()){Close();res.StatusCode=403;return;}
        }catch(Exception ex){Trace("error "+ex.GetType().Name);Close();res.StatusCode=503;return;}
        finally{serial.Release();}
        if(live())await res.WriteAsJsonAsync(result,ct);else res.StatusCode=403;
    }
}
