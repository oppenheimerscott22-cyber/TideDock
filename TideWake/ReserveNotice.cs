// The active phone learns a secondary address over authenticated state reads.
// During cold recovery the first proven route can also wake a disconnected
// phone. Only the primary recovery loop publishes to the paired rendezvous.
internal sealed partial class LinkRecovery {
    TaskCompletionSource reserveReady=new(TaskCreationOptions.RunContinuationsAsynchronously);
    string announcedReserve="";
    long renewReserveAt;
    void SignalReserveReady()=>Interlocked.Exchange(ref reserveReady,
        new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();
    bool ReserveDue(string session){
        var s=spare;
        long now=Environment.TickCount64;
        if(s==null||verified!=""||networkChanged.Task.IsCompleted||!schedule.CanPublish(now))return false;
        string route=session+s.Url;
        return route!=lastRoute&&(route!=announcedReserve||now>=renewReserveAt)&&
               ReadyStandby(session)==s.Url&&ReferenceEquals(s,spare)&&!networkChanged.Task.IsCompleted;
    }
    async Task<Proof?> ProbePrimary(HttpClient http,string session,string url,CancellationToken stop){
        // Let a healthy primary answer first. During a blackhole, a newly
        // verified reserve must not wait for the full HTTP timeout. Interrupt
        // just one probe; subsequent probes keep the full discovery budget.
        if(verified!=""||!schedule.CanPublish(Environment.TickCount64))
            return await CheckAddress(http,session,url,stop);
        var signal=Volatile.Read(ref reserveReady).Task;
        using var check=CancellationTokenSource.CreateLinkedTokenSource(stop);
        var probe=CheckAddress(http,session,url,check.Token);
        if(!probe.IsCompleted&&(ReserveDue(session)||await Task.WhenAny(probe,signal)==signal)
           &&!probe.IsCompleted&&await Task.WhenAny(probe,Task.Delay(1200,stop))!=probe&&ReserveDue(session))
            check.Cancel();
        try{return await probe;}
        catch(OperationCanceledException)when(!stop.IsCancellationRequested&&check.IsCancellationRequested){return null;}
    }
    async Task PublishReserve(HttpClient http,CancellationToken stop){
        // This runs after the main probe, never concurrently with publication
        // of a verified primary. Keep the same Retry-After / backoff budget.
        var s=spare;
        if(s==null||!ReserveDue(s.Session)||!ReferenceEquals(s,spare))return;
        string route=s.Session+s.Url;
        stop.ThrowIfCancellationRequested();
        int retry=await Locator.Publish(http,home,s.Session,s.Url,stop);
        long now=Environment.TickCount64;
        schedule.Published(now,retry);
        if(retry!=0)return;
        announcedReserve=route;
        renewReserveAt=now+600000;
        // The next successful primary check must replace this announcement.
        schedule.NextPublish=0;
    }
    volatile Handset? reserveHandset;
    bool LiveOnReserve(long now){
        var last=reserveHandset;
        if(last==null||now-last.At>16000||last.Route.Length<=72)return false;
        string id=last.Route[..64];
        try{return Session(home,instance)==id&&ServingStandby(last.Route[72..],id);}
        catch(Exception e)when(e is IOException or UnauthorizedAccessException){return false;}
    }
    internal static string Alternate(string source,string id,string primary,string backup,bool onBackup){
        if(id.Length!=64||!primary.StartsWith(id,StringComparison.Ordinal)||primary.Length==64)return "";
        string main=primary[64..];
        if(main==backup||main!=LatestUrl(main)||backup==""||backup!=LatestUrl(backup))return "";
        if(source!=(onBackup?backup:main))return "";
        return onBackup?main:backup;
    }
    internal string ReserveNotice(string host,string id){
        // A missing entry explicitly retires stale hints. Authentication and
        // stable host binding are checked again on the phone, even on timeout.
        try{
            if(networkChanged.Task.IsCompleted||id.Length!=64)return "off";
            bool onBackup=ServingStandby(host,id);
            string source="https://"+host;
            if(onBackup)reserveHandset=new(id+source,Environment.TickCount64);
            var main=verified;
            // Alternate transports carry the same authenticated state. Keep
            // the spare bound to the canonical public route, not a private IP.
            if(!onBackup&&main.StartsWith(id,StringComparison.Ordinal)&&main.Length>id.Length&&
               (host=="lan"||source==TidePanel.PathOptions.Read(home)))source=main[id.Length..];
            // Offer, never redirect: the phone may use this address only after
            // a failed request and a fresh check against the paired computer.
            if(!onBackup&&main==id+source&&main==lastRoute&&TidePanel.FixedLink.TryNormalize(source,out var canonical)
               &&canonical==source&&TidePanel.FixedLink.Read(home)==source){
                var backup=ReadyStandby(id);
                return backup==""?"off":Locator.Seal(id,"warm-v1:"+source+"|"+backup);
            }
            var proc=tunnel;
            if(proc is null||proc.HasExited||main!=lastRoute)return "off";
            if(!onBackup&&main!=id+source)return "off";
            string other=Alternate(source,id,main,ReadyStandby(id),onBackup);
            if(other==""||Session(home,instance)!=id)return "off";
            return Locator.Seal(id,"warm-v1:"+source+"|"+other);
        }catch(Exception ex)when(ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception){
            return "off";
        }
    }
}
