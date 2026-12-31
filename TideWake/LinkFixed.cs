using System.Net.NetworkInformation;
using System.Security.Cryptography;
using TidePanel;

internal sealed partial class LinkRecovery {
    string fixedOrigin="";
    long checkAt,notifyAt,closeQuickAt,connectorAt;
    int namedFailures;
    bool confirmedPhone,publishedFixed;
    internal static bool CanAdvertiseBackup(string origin,int failures)=>origin==""||failures>=2;
    // A paired phone on a reserve should not spend a full minute waiting
    // for another primary check. An idle, unpaired PC keeps its backoff.
    internal static int FixedDelay(int failures,bool paired)=>Math.Min(paired?15:60,Backoff(failures));
    internal static bool FreshProof(long age)=>age is >=0 and <12000;
    internal static bool RecentPhone(long age)=>age is >=0 and <45000;
    void FixedUnavailable(){
        verified="";confirmedPhone=publishedFixed=false;
        notifyAt=0;handset=null;
        if(++namedFailures==2)announcedReserve="";
        State(namedFailures>=2&&ReadyStandby(FixedDevice(home,out _))!=""?"fixed-backup":"fixed-offline");
    }
    // An active handset confirms the move immediately. If the notification
    // provider is down, allow two more attempts, never run two relays forever.
    internal static bool ReleaseQuick(bool received,bool advertised,bool noDevice,long pastGrace)=>
        received||noDevice||pastGrace>=(advertised?0:120000);
    // Use the existing, authenticated state read for a live handoff. A phone
    // already on the correct host gets no header and performs no extra work.
    internal string RouteNotice(string host,string id){
        if(networkChanged.Task.IsCompleted)return "";
        string route=verified;
        if(route.StartsWith(id,StringComparison.Ordinal)&&LatestUrl(route[id.Length..])!=""&&ServingStandby(host,id))return "";
        return Notice(route,host,id);
    }
    internal static string Notice(string route,string host,string id){
        if(id.Length!=64||route.Length<=64||!route.StartsWith(id,StringComparison.Ordinal))return "";
        string url=route[64..];
        if(("https://"+host).Equals(url,StringComparison.OrdinalIgnoreCase))return "";
        if(FixedLink.TryNormalize(url,out var canonical)&&canonical==url)return Locator.Seal(id,"fixed-v1:"+url);
        if(url.Length>0&&LatestUrl(url)==url)return Locator.Seal(id,url);
        return "";
    }
    void LeaveFixed(){
        fixedOrigin=lastRoute=lastSession=verified=proven=hinted="";
        checkAt=notifyAt=closeQuickAt=connectorAt=0;
        handset=null;confirmedPhone=publishedFixed=false;namedFailures=0;
        schedule.Reconnect();nextStart=0;attempts=0;
    }
    // Only a valid device receives a notification. A boot-only device can
    // follow the existing HTTPS channel, never the persistent discovery feed.
    internal static string FixedDevice(string dir,out bool remembered){
        remembered=false;
        string file=Path.Combine(dir,"phone.session");
        if(DeviceVault.Blocked(dir)||!Regular(file,160))return "";
        var part=File.ReadAllText(file).Trim().Split(':');
        if(part.Length is not (2 or 3)||!long.TryParse(part[0],out var expiry)||
           expiry<=DateTimeOffset.UtcNow.ToUnixTimeSeconds()||
           part[1].Length!=64||part[1].AsSpan().IndexOfAnyExcept("0123456789ABCDEF")>=0)return "";
        if(part.Length==3&&(!OperatingSystem.IsWindows()||part[2]!=Microsoft.Win32.Registry.GetValue(
           @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management\PrefetchParameters","BootId",null)?.ToString()))return "";
        remembered=part.Length==2&&expiry==long.MaxValue&&Regular(Path.Combine(dir,"remember.enabled"),32);
        return part[1];
    }
    async Task<int> FixedTick(HttpClient http,bool changed,CancellationToken stop){
        string url;
        try{url=FixedLink.Read(home);}
        catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException){
            verified="";checkAt=0;State("fixed-invalid");return 15;
        }
        if(url=="")return 1;
        long now=Environment.TickCount64;
        string id=FixedDevice(home,out bool remember);
        bool coldStart=fixedOrigin==""&&tunnel==null&&lastRoute=="";
        if(url!=fixedOrigin){
            // Keep the already-owned quick path only during the handoff.
            // Settings may itself be preparing the next temporary connection:
            // never adopt or stop that process when in fixed mode.
            LeaveFixed();fixedOrigin=url;
            closeQuickAt=now+90000;changed=true;
        }
        if(!NetworkInterface.GetIsNetworkAvailable()){
            verified="";handset=null;checkAt=connectorAt=0;
            State("network");return 15;
        }
        if(changed||lastRoute!=id+url){
            checkAt=connectorAt=notifyAt=0;namedFailures=0;verified="";
            if(lastRoute!=id+url){
                confirmedPhone=publishedFixed=false;handset=null;
                // On login an already paired phone can use yesterday's fixed
                // address immediately. Give it time to check in before notifying.
                if(coldStart)notifyAt=now+20000;
            }
            lastRoute=id+url;State("fixed-checking");
        }
        var seen=handset;
        long age=id!=""&&seen!=null&&seen.Route==lastRoute?now-seen.At:long.MaxValue;
        bool recent=RecentPhone(age);
        if(recent)confirmedPhone=true;
        if(now>=connectorAt){
            try{
                NamedLink.Ensure(home,url,stop);
                connectorAt=now+12000;
            }catch(Exception e)when(e is CryptographicException or InvalidDataException or InvalidOperationException or
                UnauthorizedAccessException or IOException or System.ComponentModel.Win32Exception or System.Text.Json.JsonException){
                FixedUnavailable();int seconds=FixedDelay(namedFailures,id!="");
                connectorAt=now+seconds*1000L;checkAt=0;
                return seconds;
            }
        }
        if(now>=checkAt||FreshProof(age)&&verified==""){
            // A verified phone check-in is a stronger liveness signal than a
            // request through the desktop's potentially different DNS proxy.
            bool live=FreshProof(age)||await FixedLink.VerifyAsync(url,stop)=="";
            if(networkChanged.Task.IsCompleted||FixedLink.Read(home)!=url||FixedDevice(home,out _)!=id){
                verified="";checkAt=0;return 1;
            }
            now=Environment.TickCount64;
            if(!live){
                FixedUnavailable();
                int delay=FixedDelay(namedFailures,id!="");
                checkAt=now+delay*1000L;
                return Math.Min(12,delay);
            }
            if(namedFailures>0)announcedReserve="";
            namedFailures=0;verified=id==""?"":lastRoute;
            checkAt=Environment.TickCount64+30000;
        }
        if(id!=""&&verified=="")return 8;
        if(id==""&&namedFailures>0)return 8;
        if(tunnel!=null&&ReleaseQuick(confirmedPhone,publishedFixed,id=="",now-closeQuickAt)){
            // Reset also clears the temporary route cache; restore only the
            // previously checked destination, not a temporary hint.
            Reset(true);lastRoute=id+url;verified=id==""?"":lastRoute;
        }
        if(id!=""&&remember&&!confirmedPhone&&now>=notifyAt&&schedule.CanPublish(now)&&verified==id+url){
            if(FixedDevice(home,out bool valid)!=id||!valid||FixedLink.Read(home)!=url)return 1;
            int retry=await Locator.Publish(http,home,id,"fixed-v1:"+url,stop);
            now=Environment.TickCount64;
            schedule.Published(now,retry);
            if(retry==0){publishedFixed=true;notifyAt=now+600000;}
            else notifyAt=now+60000;
        }
        seen=handset;
        recent=id!=""&&seen!=null&&seen.Route==lastRoute&&RecentPhone(Environment.TickCount64-seen.At);
        State(FixedStatus(id!="",recent,confirmedPhone,publishedFixed));
        return confirmedPhone||id==""?12:5;
    }
    internal static string FixedStatus(bool paired,bool recent,bool previouslySeen,bool announced)=>
        !paired?"fixed-unpaired":recent?"fixed-online":previouslySeen?"fixed-idle":announced?"fixed-pending":"fixed-ready";
}
