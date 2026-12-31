using TidePanel;

internal sealed partial class LinkRecovery {
    readonly object pulseGate=new();
    string lastLeg="";
    long nextPulse;
    // Neither public URLs nor stable device identifiers belong in diagnostics.
    // Only paired, authenticated requests pass this point, not health probes.
    internal void Heartbeat(string host,string fingerprint){
        try{
            if(fingerprint.Length!=64)return;
            long now=Environment.TickCount64;
            string leg=host=="lan"?"lan":LatestUrl("https://"+host)!=""?"temporary":
                host.Equals("127.0.0.1",StringComparison.Ordinal)?"loopback":"fixed";
            lock(pulseGate){
                if(lastLeg==leg&&now<nextPulse)return;
                if(FixedDevice(home,out _)!=fingerprint)return;
                string display=leg;
                if(leg=="fixed"&&FixedLink.Read(home)!="https://"+host)display="other";
                SaveSmall("handset.state",instance+"|"+display+"|"+DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                lastLeg=leg;nextPulse=now+10000;
            }
        }catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException){}
    }
    internal async Task WatchDevice(string key,CancellationToken stop){
        // Only unseal on a change. The recovery loop already subscribes to
        // session and network changes; a slow metadata check covers lost events.
        long Modified(string file){
            var f=new FileInfo(PathOf(file));
            return f.Exists?f.LastWriteTimeUtc.Ticks^f.Length:0;
        }
        (long,long,long,long)? previous=null;
        try{
            while(!stop.IsCancellationRequested){
                try{
                    var snapshot=(Modified(DeviceVault.Session),Modified(DeviceVault.Copy),Modified(DeviceVault.Block),Modified("remember.enabled"));
                    if(snapshot!=previous){
                        var result=DeviceVault.Reconcile(home,key);
                        if(result!=DeviceVault.Result.Busy){
                            SaveSmall("binding.state",instance+"|"+result+"|"+DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                            previous=snapshot;
                            if(result==DeviceVault.Result.Restored)previous=(Modified(DeviceVault.Session),snapshot.Item2,snapshot.Item3,snapshot.Item4);
                        }
                    }
                }catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or InvalidDataException){}
                await Task.Delay(5000,stop);
            }
        }catch(OperationCanceledException)when(stop.IsCancellationRequested){}
    }
}
