using System.Buffers;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

// Only the existing, explicitly remembered Tide link is recoverable. This runs
// in the logged-in user's existing TideWake process, after the loopback bind.
internal sealed partial class LinkRecovery(string home) : IDisposable {
    const string Pin="6957105ACAF646BD45A85F651057BDE93738A7124DC41D6324F8ABFE530A7264";
    readonly string instance=Instance();
    string PathOf(string name)=>Path.Combine(home,name);
    Process? tunnel;
    Task? tunnelExit;
    bool startedHere,directChild;
    long nextStart, statusAt;
    int attempts;
    readonly Schedule schedule=new();
    volatile TaskCompletionSource networkChanged=new(TaskCreationOptions.RunContinuationsAsynchronously);
    long networkEpoch;
    void WakeOnChange(object? sender,EventArgs args){
        // One edge wakes both workers. Probes started on the previous adapter
        // must not mark the standby ready after a Wi-Fi or DHCP change.
        Interlocked.Increment(ref networkEpoch);
        networkChanged.TrySetResult();
        WakeStandby();
    }
    volatile string verified="";
    string lastState="",lastSession="",hinted="",proven="";
    long renewHintAt;
    volatile string lastRoute="";
    sealed record Handset(string Route,long At);
    volatile Handset? handset;
    internal enum Proof { Unavailable, Rejected, Verified, Gateway }
    internal static bool GatewayError(int code)=>code is 408 or 502 or 503 or 504 or 520 or 521 or 522 or 523 or 524 or 530;
    internal static bool LiveRoute(Proof proof,bool registered,bool recentAuthenticated)=>
        proof==Proof.Verified||(proof is Proof.Unavailable or Proof.Gateway)&&registered&&recentAuthenticated;
    static string Instance(){
        using var self=Process.GetCurrentProcess();
        return self.Id+":"+self.StartTime.ToUniversalTime().Ticks;
    }
    internal static string Stamp(Process process)=>process.Id+":"+process.StartTime.ToUniversalTime().Ticks;
    static bool Regular(string path,long max){
        var f=new FileInfo(path);
        return f.Exists&&f.Length<=max&&!f.Attributes.HasFlag(FileAttributes.ReparsePoint);
    }
    internal static string? Session(string home,string instance,bool reserve=false){
        string FileAt(string file)=>Path.Combine(home,file);
        if(!Directory.Exists(home)||File.GetAttributes(home).HasFlag(FileAttributes.ReparsePoint)||
           !Regular(FileAt("restore.enabled"),32)||!Regular(FileAt("remember.enabled"),32)||
           TidePanel.DeviceVault.Blocked(home)||Directory.Exists(FileAt("origin.txt"))||!Regular(FileAt("phone.session"),128))return null;
        if(File.Exists(FileAt("origin.txt"))){
            if(!reserve)return null;
            try{if(TidePanel.FixedLink.Read(home)=="")return null;}
            catch(Exception ex)when(ex is InvalidDataException or IOException or UnauthorizedAccessException){return null;}
        }
        string pause=FileAt("connection.paused");
        if(Directory.Exists(pause)||File.Exists(pause)&&(!Regular(pause,100)||File.ReadAllText(pause).Trim()==instance))return null;
        var fields=File.ReadAllText(FileAt("phone.session")).Trim().Split(':');
        if(fields.Length!=2||fields[0]!=long.MaxValue.ToString()||!Regex.IsMatch(fields[1],@"\A[A-F0-9]{64}\z"))return null;
        return fields[1];
    }
    internal static int Backoff(int attempts)=>attempts switch{<=0=>2,1=>5,2=>10,3=>20,4=>40,_=>60};
    // New hostnames can take a while to propagate. Retry verification sooner
    // than process restarts, without cycling a newly allocated address.
    internal static int VerifyDelay(int failures)=>failures switch{<=1=>2,2=>4,3=>6,4=>8,_=>12};
    internal static string LatestUrl(string log){
        var matches=Regex.Matches(log,@"https://[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?(?:\.z1)?\.trycloudflare\.com(?=[""'\s|/]|$)",RegexOptions.CultureInvariant);
        return matches.Count==0?"":matches[^1].Value;
    }
    internal static bool ShouldRotate(long elapsed,int failures,bool network,bool hasUrl)=>
        network&&(hasUrl?elapsed>=120000&&failures>=7:elapsed>=90000);
    // A long-running healthy process gets the same recovery window as a new
    // one. Losing the network is not evidence that its public route is dead.
    internal sealed class Schedule {
        internal long NextProof,NextPublish,RetryPublishAt;
        internal int Failures {get;private set;}
        int publishFailures;
        long failedSince;
        bool hadUrl,awaitingDns;
        internal void Reconnect(){
            NextProof=NextPublish=0;Failures=0; // respect an outstanding publish rate limit
        }
        internal void Healthy()=>Failures=0;
        internal bool Failed(long now,bool hasUrl,bool dnsPending=false){
            if(Failures==0||hadUrl!=hasUrl){failedSince=now;hadUrl=hasUrl;Failures=0;awaitingDns=false;}
            // The public DNS name can be negative-cached longer than the edge
            // registration. Rotating every two minutes can restart that delay.
            // A single gateway response just as DNS begins to resolve is not
            // a persistent gateway failure. Do not lose the grace window.
            if(dnsPending)awaitingDns=true;
            bool expired=ShouldRotate(now-failedSince,++Failures,true,hasUrl);
            return expired&&(!awaitingDns||now-failedSince>=720000);
        }
        internal bool CanPublish(long now)=>now>=RetryPublishAt;
        internal void Published(long now,int retry){
            if(retry==0){publishFailures=0;RetryPublishAt=0;return;}
            // A blocked discovery feed does not imply that the tunnel is bad.
            int wait=Math.Max(retry,Backoff(publishFailures));
            publishFailures=Math.Min(6,publishFailures+1);
            RetryPublishAt=now+1000L*wait;
        }
        internal void AwaitPublish(long now)=>NextProof=Math.Min(RetryPublishAt,now+30000);
        internal int UntilProof(long now)=>(int)Math.Clamp((NextProof-now+999)/1000,1,30);
    }
    internal static bool Registered(string log,string url){
        if(url.Length==0)return false;
        int pos=log.LastIndexOf(url,StringComparison.Ordinal);
        return pos>=0&&log.IndexOf("Registered tunnel connection",pos+url.Length,StringComparison.Ordinal)>=0;
    }
    internal static (string Url,bool Registered) ReadRoute(string log){
        if(!Regular(log,long.MaxValue))return ("",false);
        using var f=File.Open(log,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        // The assignment is near the start; the first registration may arrive
        // much later after a disconnect. Never scan a day of retry logs.
        const int limit=96*1024,tail=16*1024;
        long length=f.Length;
        int size=(int)Math.Min(length,limit);
        var data=ArrayPool<byte>.Shared.Rent(size);
        try{
            int read=f.ReadAtLeast(data.AsSpan(0,size),size,false);
            string text=Encoding.UTF8.GetString(data,0,read),url=LatestUrl(text);
            bool registered=Registered(text,url);
            if(length>limit){
                f.Position=length-tail;
                read=f.ReadAtLeast(data.AsSpan(0,tail),tail,false);
                var late=Encoding.UTF8.GetString(data,0,read);
                var newer=LatestUrl(late);
                if(newer.Length>0&&newer!=url)return (newer,Registered(late,newer));
                registered|=url!=""&&late.Contains("Registered tunnel connection",StringComparison.Ordinal);
            }
            return (url,registered);
        }finally{ArrayPool<byte>.Shared.Return(data,clearArray:true);}
    }
    (string Url,bool Registered) Route()=>ReadRoute(PathOf("phone-tunnel.log"));
    void SaveSmall(string file,string value){
        var dest=PathOf(file);
        if(File.Exists(dest)&&!Regular(dest,512))return;
        var tmp=PathOf("connection."+Guid.NewGuid().ToString("N")+".stage");
        try{
            File.WriteAllText(tmp,value);
            File.Move(tmp,dest,true);
        }finally{if(File.Exists(tmp))File.Delete(tmp);}
    }
    internal static bool MatchesOwner(string home,string stamp,string? binary){
        string path=Path.Combine(home,"connection.owner");
        return Regular(path,100)&&File.ReadAllText(path).Trim()==stamp&&
            string.Equals(binary,Path.Combine(home,"cloudflared.exe"),StringComparison.OrdinalIgnoreCase);
    }
    internal static bool Owned(string home,Process process){
        // A service update can leave our tunnel alive. A matching name or even
        // a recycled process ID alone must never grant permission to stop it.
        try{
            return !process.HasExited&&MatchesOwner(home,Stamp(process),process.MainModule?.FileName);
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception){return false;}
    }
    void State(string state){
        long now=Environment.TickCount64;
        if(state is "starting" or "checking" or "retry" or "publishing" && LiveOnReserve(now))state="online";
        if(lastState==state&&(state=="off"||now<statusAt))return;
        try{
            SaveSmall("connection.state",instance+"|"+state+"|"+DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            lastState=state;statusAt=now+90000;
        }catch(IOException){}catch(UnauthorizedAccessException){}
    }
    static Process? Existing(string exe){
        Process? hit=null;
        foreach(var p in Process.GetProcessesByName("cloudflared")){
            try{
                if(hit==null&&!p.HasExited&&string.Equals(p.MainModule?.FileName,exe,StringComparison.OrdinalIgnoreCase)){
                    hit=p;continue;
                }
            }catch(Exception e)when(e is InvalidOperationException or System.ComponentModel.Win32Exception){}
            p.Dispose();
        }
        return hit;
    }
    void Reset(bool stopOurChild){
        var p=tunnel; tunnel=null;
        try{
            if(p!=null&&startedHere&&stopOurChild&&!p.HasExited&&(directChild||Owned(home,p))){
                p.Kill();p.WaitForExit(1500);
            }
        }finally{
            p?.Dispose();tunnelExit=null;startedHere=directChild=false;lastSession=lastRoute=verified=hinted=proven="";handset=null;
            schedule.Reconnect();
        }
    }
    void DelayStart(){
        nextStart=Environment.TickCount64+1000L*Backoff(attempts);
        attempts=Math.Min(6,attempts+1);
    }
    internal static FileStream? TryStartLock(string home){
        string path=Path.Combine(home,"connection.starting");
        if(new FileInfo(path).LinkTarget!=null||Directory.Exists(path))throw new InvalidDataException();
        try{return new FileStream(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
        catch(IOException e)when((e.HResult&0xffff) is 32 or 33 or 11){return null;}
    }
    bool EnsureTunnel(string session){
        long now=Environment.TickCount64;
        if(tunnel!=null&&!tunnel.HasExited){
            // Settings writes the exact child stamp just after Process.Start.
            // Finding it in that gap must not permanently lose ownership.
            if(!startedHere)startedHere=Owned(home,tunnel);
            return true;
        }
        if(tunnel!=null){Reset(false);DelayStart();}
        if(now<nextStart){State("retry");return false;}
        var exe=PathOf("cloudflared.exe");
        tunnel=Existing(exe);
        if(tunnel==null){
            if(!Regular(exe,128*1024*1024)){State("component");DelayStart();return false;}
            using var bin=File.OpenRead(exe);
            if(Convert.ToHexString(SHA256.HashData(bin))!=Pin){State("component");DelayStart();return false;}
            string log=PathOf("phone-tunnel.log");
            if(File.Exists(log)&&!Regular(log,long.MaxValue)){State("component");DelayStart();return false;}
            // The settings window can be creating a pairing tunnel at the same time.
            using var guard=TryStartLock(home);
            // The settings window owns startup. Re-discover its process on
            // the next tick rather than charging a failed launch to backoff.
            if(guard==null){nextStart=Environment.TickCount64+2000;State("starting");return false;}
            tunnel=Existing(exe);
            if(tunnel==null){
                if(Session(home,instance)!=session)return false;
                File.WriteAllText(log,"");
                tunnel=Process.Start(new ProcessStartInfo(exe){
                    CreateNoWindow=true,UseShellExecute=false,WorkingDirectory=home,
                    ArgumentList={"tunnel","--no-autoupdate","--protocol","http2","--logfile",log,"--url","http://127.0.0.1:48176"}});
                if(tunnel==null){DelayStart();return false;}
                startedHere=directChild=true;
                try{SaveSmall("connection.owner",Stamp(tunnel));}
                catch(Exception e)when(e is IOException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception){}
            }
        }
        if(!startedHere)startedHere=Owned(home,tunnel);
        tunnelExit=tunnel.WaitForExitAsync();
        State("starting");return true;
    }
    internal static async Task<Proof> CheckAddress(HttpClient http,string session,string url,CancellationToken stop){
        if(string.IsNullOrEmpty(url)||url!=LatestUrl(url))return Proof.Rejected;
        string nonce=Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        try{
            using var res=await http.GetAsync(url+"/locator/"+nonce,HttpCompletionOption.ResponseHeadersRead,stop);
            if(GatewayError((int)res.StatusCode))return Proof.Gateway;
            if(res.StatusCode!=System.Net.HttpStatusCode.OK)return Proof.Rejected;
            if(res.Content.Headers.ContentLength is long length&&length!=64)return Proof.Rejected;
            // ResponseHeadersRead ends HttpClient.Timeout at the headers.
            // Bound the body separately, including an unbounded chunked reply.
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop);
            timeout.CancelAfter(TimeSpan.FromSeconds(4));
            using var stream=await res.Content.ReadAsStreamAsync(timeout.Token);
            var proof=new byte[65];
            if(await stream.ReadAtLeastAsync(proof,proof.Length,false,timeout.Token)!=64)return Proof.Rejected;
            return Encoding.ASCII.GetString(proof,0,64)==Convert.ToHexString(Locator.Derive(session,"proof:"+nonce))?Proof.Verified:Proof.Rejected;
        }catch(Exception ex)when(!stop.IsCancellationRequested&&ex is HttpRequestException or OperationCanceledException or IOException){
            // A certificate failure or a contradictory HTTP reply is not a DNS delay.
            if(ex.GetBaseException() is System.Security.Authentication.AuthenticationException)return Proof.Rejected;
            return Proof.Unavailable;
        }
    }
    internal static bool CanSuggest(Proof status,bool registered,bool owned,int failures)=>
        status==Proof.Unavailable&&registered&&owned&&failures>=2;
    internal static bool RenewHint(bool same,long now,long due)=>!same||now>=due;
    // Called only for an authenticated paired phone, never for a local admin,
    // route challenge, anonymous request, or an arbitrary request Host.
    internal void Received(string host,string fingerprint){
        Heartbeat(host,fingerprint);
        string route=fingerprint+"https://"+host;
        if(route==lastRoute)handset=new(route,Environment.TickCount64);
        else if(ServingStandby(host,fingerprint))reserveHandset=new(route,Environment.TickCount64);
    }
    async Task<bool> Announce(HttpClient http,string session,string url,bool probe,CancellationToken stop){
        if(networkChanged.Task.IsCompleted||Session(home,instance)!=session||tunnel==null||tunnel.HasExited){
            verified="";return false;
        }
        var (current,registered)=Route();
        if(current!=url){verified="";return false;}
        if(probe&&(!registered||!startedHere||!Owned(home,tunnel)||ReadyStandby(session)!=""))return false;
        // Older phones discard probe-v1; the new phone performs its own
        // credential-free proof before it can store or use this host.
        int retry=await Locator.Publish(http,home,session,probe?"probe-v1:"+url:url,stop);
        schedule.Published(Environment.TickCount64,retry);
        if(retry==0&&!probe)announcedReserve="";
        return retry==0;
    }
    internal async Task<int> Tick(HttpClient http,CancellationToken stop){
        bool changed=networkChanged.Task.IsCompleted;
        if(changed)networkChanged=new(TaskCreationOptions.RunContinuationsAsynchronously);
        return await InterruptibleTick(http,changed,networkChanged.Task,NetworkInterface.GetIsNetworkAvailable(),stop);
    }
    async Task<int> InterruptibleTick(HttpClient http,bool changed,Task pulse,bool network,CancellationToken stop){
        using var work=CancellationTokenSource.CreateLinkedTokenSource(stop);
        var run=RecoverAndPublish(http,changed,network,work.Token);
        if(!run.IsCompleted&&await Task.WhenAny(run,pulse)==pulse)work.Cancel();
        try{return await run;}
        catch(OperationCanceledException)when(!stop.IsCancellationRequested&&pulse.IsCompleted){
            verified="";return 1; // Run consumes the pending pulse after the debounce.
        }
    }
    async Task<int> RecoverAndPublish(HttpClient http,bool changed,bool network,CancellationToken stop){
        int delay=await Recover(http,changed,network,stop);
        if(verified==""&&spare!=null&&!networkChanged.Task.IsCompleted&&network&&
           CanAdvertiseBackup(fixedOrigin,namedFailures)){
            await PublishReserve(http,stop);
        }
        return delay;
    }
    async Task<int> Recover(HttpClient http,bool changed,bool network,CancellationToken stop){
        stop.ThrowIfCancellationRequested();
        // Some adapters resume without a second address-change notification.
        // A polling recovery must also invalidate the old verification delay.
        if(lastState=="network")changed=true;
        if(changed){nextStart=0;attempts=0;}
        if(File.Exists(PathOf("origin.txt"))||Directory.Exists(PathOf("origin.txt"))){
            return await FixedTick(http,changed,stop);
        }
        if(fixedOrigin.Length>0){LeaveFixed();changed=true;}
        string? session=Session(home,instance);
        if(session==null){
            Reset(true);attempts=0;nextStart=0;State("off");return 60;
        }
        if(changed||!network){
            handset=null;verified=hinted="";schedule.Reconnect();
            if(!network){State("network");return 3;}
            State("checking");
        }
        if(!EnsureTunnel(session))return (int)Math.Clamp((nextStart-Environment.TickCount64+999)/1000,1,10);
        long now=Environment.TickCount64;
        if(lastSession!=session){lastSession=session;schedule.Reconnect();}
        if(now<schedule.NextProof)return schedule.UntilProof(now);
        var (url,registered)=Route();
        if(url==""){
            verified="";
            if(schedule.Failed(now,false)&&startedHere&&!networkChanged.Task.IsCompleted&&NetworkInterface.GetIsNetworkAvailable()){
                Reset(true);DelayStart();State("retry");
            }
            return 3;
        }
        string route=session+url;
        if(lastRoute!=route){schedule.Reconnect();handset=null;verified=proven=hinted="";lastRoute=route;}
        if(await ProbePrimary(http,session,url,stop) is not Proof proof)return 1;
        if(networkChanged.Task.IsCompleted||tunnel==null||tunnel.HasExited||Session(home,instance)!=session){
            verified="";return 1;
        }
        now=Environment.TickCount64;
        var recent=handset;
        bool active=recent!=null&&recent.Route==route&&now-recent.At<90000;
        bool confirmed=LiveRoute(proof,registered,active);
        if(!confirmed){
            // Never send a stale handoff on the authenticated state channel.
            // Preserve the previous proof separately for the DNS grace policy.
            verified="";
            if(proof==Proof.Rejected)handset=null;
            bool expired=schedule.Failed(now,true,proof==Proof.Unavailable&&registered&&proven!=route);
            State("checking");
            // A candidate is valid for 180 s. Keep it discoverable during the
            // registration grace period, without publishing a verified host.
            if(!expired&&schedule.CanPublish(now)&&RenewHint(hinted==route,now,renewHintAt)&&proven!=route&&
               CanSuggest(proof,registered,startedHere,schedule.Failures)&&await Announce(http,session,url,true,stop)){
                hinted=route;renewHintAt=Environment.TickCount64+120000;
            }
            if(expired&&startedHere&&!networkChanged.Task.IsCompleted&&NetworkInterface.GetIsNetworkAvailable()){
                Reset(true);DelayStart();State("retry");return 5;
            }
            return VerifyDelay(schedule.Failures);
        }
        schedule.Healthy();attempts=0;
        // The direct, authenticated handoff is usable even if the separate
        // notification service is down. Retry delivery, not the tunnel.
        proven=verified=route;
        if(now>=schedule.NextPublish){
            if(!schedule.CanPublish(now)||!await Announce(http,session,url,false,stop)){
                now=Environment.TickCount64;
                schedule.AwaitPublish(now);
                State(active?"online":"publishing");
                return schedule.UntilProof(now);
            }
            schedule.NextPublish=Environment.TickCount64+600000;
        }
        State("online");schedule.NextProof=Environment.TickCount64+(proof==Proof.Verified?120000:30000);
        return schedule.UntilProof(Environment.TickCount64);
    }
    internal static FileSystemWatcher? WatchConnection(string home,EventHandler wake){
        FileSystemWatcher? watcher=null;
        try{
            watcher=new FileSystemWatcher(home){
                NotifyFilter=NotifyFilters.FileName|NotifyFilters.LastWrite
            };
            watcher.Filters.Clear();
            // Include atomic replacements. Exclude our own health writes,
            // chat history and relay logs to avoid self-triggered reconnects.
            foreach(var name in new[]{"origin.txt","phone.session","phone.revoked","connection.paused","restore.enabled","remember.enabled",TidePanel.PathOptions.Direct,TidePanel.PathOptions.Alternate})
                watcher.Filters.Add(name);
            watcher.Created+=wake.Invoke;
            watcher.Deleted+=wake.Invoke;
            watcher.Changed+=wake.Invoke;
            watcher.Renamed+=wake.Invoke;
            watcher.Error+=wake.Invoke;
            watcher.EnableRaisingEvents=true;
            return watcher;
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or PlatformNotSupportedException or ArgumentException){
            watcher?.Dispose();return null;
        }
    }
    internal async Task Run(CancellationToken stop){
        using var http=new HttpClient(new SocketsHttpHandler{AllowAutoRedirect=false,UseCookies=false,
            ConnectTimeout=TimeSpan.FromSeconds(6),PooledConnectionLifetime=TimeSpan.FromMinutes(2)}){
            Timeout=TimeSpan.FromSeconds(10),MaxResponseContentBufferSize=65536};
        // Give older TideDock launchers a chance to start their initial tunnel.
        try{
            NetworkChange.NetworkAvailabilityChanged+=WakeOnChange;
            NetworkChange.NetworkAddressChanged+=WakeOnChange;
            using var modeChanges=WatchConnection(home,WakeOnChange);
            await Task.Delay(TimeSpan.FromSeconds(4),stop);
            while(!stop.IsCancellationRequested){
                int delay=10;
                var reserveSignal=Volatile.Read(ref reserveReady).Task;
                try{delay=await Tick(http,stop);}
                catch(Exception e)when(!stop.IsCancellationRequested&&e is not OutOfMemoryException){State("retry");DelayStart();}
                if(modeChanges?.EnableRaisingEvents!=true)delay=Math.Min(delay,8);
                var interval=Task.Delay(TimeSpan.FromSeconds(delay),stop);
                // Wake immediately on a child exit, even during a publish rate limit.
                var pulse=networkChanged.Task;
                if(tunnelExit is {} exit){
                    await Task.WhenAny(interval,exit,pulse,reserveSignal);
                    // An exit during the probe must wake us too. Consume it
                    // once to avoid a spin if the network is still absent.
                    if(exit.IsCompleted)tunnelExit=null;
                }
                else await Task.WhenAny(interval,pulse,reserveSignal);
                if(pulse.IsCompleted)await Task.Delay(500,stop); // coalesce adapter/DHCP event bursts
            }
        }catch(OperationCanceledException)when(stop.IsCancellationRequested){}
        finally{
            NetworkChange.NetworkAvailabilityChanged-=WakeOnChange;
            NetworkChange.NetworkAddressChanged-=WakeOnChange;
            Dispose();
        }
    }
    public void Dispose(){Reset(false);}
}
