using System.ComponentModel;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

// A second quick tunnel is opt-in, and only exists for a remembered temporary
// connection. It is not another listener, account, credential or pairing.
internal sealed partial class LinkRecovery {
    internal const string StandbyFlag="fast-reconnect.enabled";
    internal static string? StandbySession(string root,string instance){
        var flag=Path.Combine(root,StandbyFlag);
        if(!Regular(flag,1)||new FileInfo(flag).Length!=1)return null;
        var id=Session(root,instance);
        return id!=null&&File.ReadAllBytes(flag) is [(byte)'1']?id:null;
    }
    sealed record Spare(Process Child,string Session,string Url,long Until,long Epoch);
    volatile Spare? spare;
    long lastSpareUse;
    TaskCompletionSource standbyPulse=new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal void WakeStandby()=>Interlocked.Exchange(ref standbyPulse,
        new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();
    internal static bool EligibleSpare(string device,string expected,string url,long expiry,long now)=>
        device.Length==64&&device==expected&&now<expiry&&url.Length>0&&LatestUrl(url)==url;
    static bool LiveChild(Process p){
        try{return !p.HasExited;}
        catch(Exception e)when(e is Win32Exception or InvalidOperationException){return false;}
    }
    internal string ReadyStandby(string session){
        var s=spare;
        if(s==null||s.Epoch!=Volatile.Read(ref networkEpoch)||
           !EligibleSpare(session,s.Session,s.Url,s.Until,Environment.TickCount64)||!LiveChild(s.Child))return "";
        try{return StandbySession(home,instance)==session&&ReferenceEquals(spare,s)?s.Url:"";}
        catch(Exception e)when(e is IOException or UnauthorizedAccessException){return "";}
    }
    // Invoked only on an authenticated phone request. A temporary failure of
    // this PC's DNS must not evict an already working path on the handset.
    internal bool ServingStandby(string host,string session){
        var s=spare;
        if(s==null||s.Session!=session||!s.Url.Equals("https://"+host,StringComparison.OrdinalIgnoreCase)||!LiveChild(s.Child))return false;
        Interlocked.Exchange(ref lastSpareUse,Environment.TickCount64);
        return true;
    }
    internal static bool ReplaceSpare(long elapsed,bool registered,bool wasReady,long sincePhone,bool connected)=>
        connected&&sincePhone>=120000&&elapsed>=(registered&&!wasReady?1200000:180000);
    sealed class SpareSchedule{
        internal long Next {get;private set;}
        long epoch=-1,since;
        int failures;
        bool warmed;
        internal void Refresh(long current,long now,bool network){
            if(network&&epoch==current)return;
            epoch=network?current:-1;
            Next=0;since=now;failures=0;
        }
        internal void Verified(long now){
            warmed=true;failures=0;Next=now+90000;
        }
        internal bool Failed(long now,bool registered,long sincePhone,bool network){
            // Sleeping for several minutes is not evidence of an outage.
            // Count only the *observed* loss of a once-healthy relay.
            if(failures++==0&&warmed)since=now;
            Next=now+(registered?1000*VerifyDelay(failures):1000);
            return ReplaceSpare(now-since,registered,warmed,sincePhone,network);
        }
    }

    // No public host, pair token or device ID in status/owner records.
    string spareStatus="";
    long spareStatusAt;
    void ReportSpare(string status){
        long now=Environment.TickCount64;
        if(spareStatus==status&&(status=="off"||now<spareStatusAt))return;
        try{
            SaveSmall("standby.state",instance+"|"+status+"|"+DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            spareStatus=status;spareStatusAt=now+90000;
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException){}
    }
    internal static void CheckStandbyPath(string path){
        var f=new FileInfo(path);
        if(f.LinkTarget!=null||Directory.Exists(path)||(f.Exists&&f.Attributes.HasFlag(FileAttributes.ReparsePoint)))
            throw new InvalidDataException();
    }
    static FileStream PinnedSpare(string path){
        CheckStandbyPath(path);
        var src=File.OpenRead(path);
        try{
            if(src.Length>128*1024*1024||Convert.ToHexString(SHA256.HashData(src))!=Pin)throw new InvalidDataException();
            src.Position=0;return src;
        }catch{src.Dispose();throw;}
    }
    internal static FileStream PrepareSpare(string root,string dir){
        var file=Path.Combine(dir,"cloudflared.exe");
        CheckStandbyPath(file);
        if(!File.Exists(file)){
            using var src=PinnedSpare(Path.Combine(root,"cloudflared.exe"));
            string stage=Path.Combine(dir,Guid.NewGuid().ToString("N")+".stage");
            try{
                using(var dst=new FileStream(stage,FileMode.CreateNew,FileAccess.Write,FileShare.None))src.CopyTo(dst);
                File.Move(stage,file);
            }finally{if(File.Exists(stage))File.Delete(stage);}
        }
        return PinnedSpare(file);
    }
    static void SpareFile(string dest,string contents){
        CheckStandbyPath(dest);
        string stage=dest+"."+Guid.NewGuid().ToString("N")+".stage";
        try{
            using(var f=new FileStream(stage,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                f.Write(Encoding.ASCII.GetBytes(contents));
            File.Move(stage,dest,true);
        }finally{if(File.Exists(stage))File.Delete(stage);}
    }
    FileSystemWatcher? WatchStandby(){
        FileSystemWatcher? w=null;
        try{
            w=new FileSystemWatcher(home){NotifyFilter=NotifyFilters.FileName|NotifyFilters.LastWrite};
            w.Filters.Clear();
            foreach(var name in new[]{StandbyFlag,"origin.txt","phone.session","connection.paused","remember.enabled","restore.enabled"})
                w.Filters.Add(name);
            w.Created+=Changed;w.Changed+=Changed;w.Deleted+=Changed;w.Renamed+=Changed;w.Error+=Changed;
            w.EnableRaisingEvents=true;
            return w;
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException or Win32Exception or ArgumentException){
            w?.Dispose();return null;
        }
        void Changed(object? sender,EventArgs e)=>WakeStandby();
    }
    internal async Task RunStandby(CancellationToken stop){
        if(!OperatingSystem.IsWindowsVersionAtLeast(10))return;
        using var watcher=WatchStandby();
        using var http=new HttpClient(new SocketsHttpHandler{AllowAutoRedirect=false,UseCookies=false,
            ConnectTimeout=TimeSpan.FromSeconds(5),PooledConnectionLifetime=TimeSpan.FromMinutes(2)}){
            Timeout=TimeSpan.FromSeconds(7),MaxResponseContentBufferSize=1024};
        int retries=0;
        try{
            while(!stop.IsCancellationRequested){
                var pulse=Volatile.Read(ref standbyPulse).Task;
                int delay;
                try{
                    var session=StandbySession(home,instance);
                    if(session==null){ReportSpare("off");delay=watcher!=null?60:5;retries=0;}
                    else if(!NetworkInterface.GetIsNetworkAvailable()){ReportSpare("network");delay=5;}
                    else{
                        await RunSpare(http,session,stop);
                        if(StandbySession(home,instance)!=session)continue;
                        ReportSpare("retry");delay=Backoff(Math.Min(6,++retries));
                    }
                }catch(Exception e)when(!stop.IsCancellationRequested&&e is not OutOfMemoryException){
                    ReportSpare("retry");delay=Backoff(Math.Min(6,++retries));
                }
                await Task.WhenAny(Task.Delay(TimeSpan.FromSeconds(delay),stop),pulse);
            }
        }catch(OperationCanceledException)when(stop.IsCancellationRequested){}
        finally{spare=null;ReportSpare("off");}
    }
    async Task RunSpare(HttpClient http,string session,CancellationToken stop){
        string dir=PathOf("standby");
        if(new DirectoryInfo(dir).LinkTarget!=null)throw new InvalidDataException();
        if(Directory.CreateDirectory(dir).Attributes.HasFlag(FileAttributes.ReparsePoint))throw new InvalidDataException();
        using var guard=TryStartLock(dir);
        if(guard==null)return;
        var file=Path.Combine(dir,"cloudflared.exe");
        using(var existing=Existing(file))if(existing!=null)return; // never adopt or terminate someone else's child
        string log=Path.Combine(dir,"phone-tunnel.log"),owner=Path.Combine(dir,"connection.owner");
        using var pin=PrepareSpare(home,dir);
        SpareFile(log,"");CheckStandbyPath(owner);
        stop.ThrowIfCancellationRequested();
        if(StandbySession(home,instance)!=session)return;
        ReportSpare("starting");
        using var job=SpareJob.Create();
        using var child=SpareJob.Start(job,file,log,dir);
        string stamp=Stamp(child);
        SpareFile(owner,stamp);
        if(!Owned(dir,child))return;
        var timer=new SpareSchedule();
        Interlocked.Exchange(ref lastSpareUse,0);
        Task exit=child.WaitForExitAsync(stop);
        try{
            while(!stop.IsCancellationRequested&&!exit.IsCompleted){
                var pulse=Volatile.Read(ref standbyPulse).Task;
                long epoch=Volatile.Read(ref networkEpoch);
                if(StandbySession(home,instance)!=session||!MatchesOwner(dir,stamp,file))return;
                long now=Environment.TickCount64;
                bool network=NetworkInterface.GetIsNetworkAvailable();
                timer.Refresh(epoch,now,network);
                if(!network){
                    if(spare is {} current)spare=current with{Until=0};
                    ReportSpare("network");
                }else if(now>=timer.Next){
                    var (url,registered)=ReadRoute(log);
                    if(spare is {} prev&&prev.Url!=url)return;
                    Proof proof=Proof.Unavailable;
                    if(registered&&url.Length!=0){
                        using var c=CancellationTokenSource.CreateLinkedTokenSource(stop);
                        var probe=CheckAddress(http,session,url,c.Token);
                        if(await Task.WhenAny(probe,exit,pulse)!=probe)c.Cancel();
                        try{proof=await probe;}catch(OperationCanceledException)when(c.IsCancellationRequested){}
                        if(exit.IsCompleted||stop.IsCancellationRequested)return;
                        if(pulse.IsCompleted||epoch!=Volatile.Read(ref networkEpoch))continue;
                    }
                    now=Environment.TickCount64;
                    if(proof==Proof.Verified){
                        if(StandbySession(home,instance)!=session)return;
                        bool newlyReady=spare is not {} previous||previous.Epoch!=epoch||previous.Until<=now;
                        spare=new(child,session,url,now+150000,epoch);
                        timer.Verified(now);
                        ReportSpare("ready");
                        if(newlyReady)SignalReserveReady();
                    }else{
                        if(spare is {} bad)spare=bad with{Until=0};
                        long latest=Interlocked.Read(ref lastSpareUse);
                        if(timer.Failed(now,registered,latest==0?long.MaxValue:now-latest,NetworkInterface.GetIsNetworkAvailable()))return;
                        ReportSpare("checking");
                    }
                }
                int wait=timer.Next==0?3000:(int)Math.Clamp(timer.Next-Environment.TickCount64,100,10000);
                await Task.WhenAny(Task.Delay(wait,stop),exit,pulse);
            }
        }finally{
            spare=null;
            job.Dispose(); // the job includes only this child and its descendants
            try{if(MatchesOwner(dir,stamp,file))File.Delete(owner);}
            catch(Exception e)when(e is IOException or UnauthorizedAccessException){}
        }
    }

    // Assign at CreateProcess time: a crash between Start and AssignProcessToJobObject
    // would otherwise leave an independent tunnel behind. Windows 10+ only.
    internal static class SpareJob {
        [StructLayout(LayoutKind.Sequential)]
        struct Limits {
            public long ProcessTime,JobTime;public uint Flags;
            public nuint MinWorkingSet,MaxWorkingSet;public uint Active;public nuint Affinity;
            public uint Priority,Scheduling;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct ExtendedLimits {
            public Limits Basic;public ulong Reads,Writes,Other,ReadBytes,WrittenBytes,OtherBytes;
            public nuint ProcessMemory,JobMemory,ProcessPeak,JobPeak;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct Startup {
            public int Size;public nint Reserved,Desktop,Title;
            public uint X,Y,Width,Height,Columns,Rows,Fill,Flags;
            public short Show,ReservedSize;public nint Reserved2,Input,Output,Error,Attributes;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct ChildInfo { public nint Process,Thread;public int Pid,Tid; }
        const string Kernel="kernel32.dll";
        [DllImport(Kernel,SetLastError=true)]static extern SafeFileHandle CreateJobObjectW(nint security,nint name);
        [DllImport(Kernel,SetLastError=true)]static extern bool SetInformationJobObject(SafeFileHandle job,int type,ref ExtendedLimits info,int size);
        [DllImport(Kernel,SetLastError=true)]static extern bool InitializeProcThreadAttributeList(nint list,int count,int flags,ref nuint size);
        [DllImport(Kernel,SetLastError=true)]static extern bool UpdateProcThreadAttribute(nint list,int flags,nuint attr,ref nint value,nuint size,nint prev,nint returned);
        [DllImport(Kernel)]static extern void DeleteProcThreadAttributeList(nint list);
        [DllImport(Kernel,SetLastError=true,CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern bool CreateProcessW(string exe,StringBuilder command,nint p,nint t,bool inherit,uint flags,nint env,string cwd,ref Startup startup,out ChildInfo info);
        [DllImport(Kernel)]static extern bool CloseHandle(nint handle);
        internal static SafeFileHandle Create(){
            var job=CreateJobObjectW(0,0);
            var info=new ExtendedLimits{Basic=new Limits{Flags=0x2000}}; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
            if(!job.IsInvalid&&SetInformationJobObject(job,9,ref info,Marshal.SizeOf<ExtendedLimits>()))return job;
            int code=Marshal.GetLastWin32Error();job.Dispose();throw new Win32Exception(code);
        }
        internal static string EnvironmentFor(string dir){
            var values=new SortedDictionary<string,string>(StringComparer.OrdinalIgnoreCase){{"USERPROFILE",dir},{"HOME",dir}};
            foreach(var key in new[]{"SystemRoot","WINDIR","TEMP","TMP","HTTP_PROXY","HTTPS_PROXY","NO_PROXY"})
                if(Environment.GetEnvironmentVariable(key) is {Length:>0} value)values[key]=value;
            return string.Join('\0',values.Select(pair=>pair.Key+"="+pair.Value))+"\0\0";
        }
        internal static Process Start(SafeFileHandle job,string exe,string log,string dir){
            var command=new StringBuilder($"\"{exe}\" tunnel --no-autoupdate --protocol http2 --logfile \"{log}\" --url http://127.0.0.1:48176");
            nuint bytes=0;
            InitializeProcThreadAttributeList(0,1,0,ref bytes);
            if(bytes is 0 or >65536)throw new Win32Exception(Marshal.GetLastWin32Error());
            nint attrs=Marshal.AllocHGlobal((int)bytes),env=0;
            bool initialized=false;
            try{
                var info=new Startup{Size=Marshal.SizeOf<Startup>(),Attributes=attrs};
                nint handle=job.DangerousGetHandle();
                initialized=InitializeProcThreadAttributeList(attrs,1,0,ref bytes);
                // PROC_THREAD_ATTRIBUTE_JOB_LIST; no inherited handles, no console.
                if(!initialized||!UpdateProcThreadAttribute(attrs,0,0x2000D,ref handle,(nuint)IntPtr.Size,0,0))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                env=Marshal.StringToHGlobalUni(EnvironmentFor(dir));
                const uint flags=0x08000000|0x00080000|0x400; // NO_WINDOW | EXTENDED_STARTUPINFO_PRESENT | UNICODE_ENVIRONMENT
                if(!CreateProcessW(exe,command,0,0,false,flags,env,dir,ref info,out var proc))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                try{return Process.GetProcessById(proc.Pid);}
                finally{CloseHandle(proc.Thread);CloseHandle(proc.Process);}
            }finally{
                if(initialized)DeleteProcThreadAttributeList(attrs);
                if(env!=0)Marshal.FreeHGlobal(env);
                Marshal.FreeHGlobal(attrs);GC.KeepAlive(job);
            }
        }
    }
}
