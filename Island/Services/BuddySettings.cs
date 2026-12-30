using AI_Island.Native;
using System.Windows.Threading;
using System.Globalization;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.IO;
using System.Text.Json;

namespace AI_Island.Services;

// Only the official WorkBuddy credits pane or the open account menu. No browser storage, sessions or model-price estimates.
internal static class BuddySettings
{
    delegate bool EnumProc(nint h,nint p);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb,nint p);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint h,out int pid);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(nint h,StringBuilder t,int size);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(nint h);
    [DllImport("user32.dll")] static extern bool IsIconic(nint h);
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    // Opt-in local diagnostics: only counts, no application text, identifiers or quota values.
    internal static void Trace(string message){
        try{
            var dir=System.IO.Path.GetDirectoryName(typeof(SuiteLink).Assembly.Location)!;
            var path=System.IO.Path.Combine(dir,"..","..","plan-read.trace");
            if(System.IO.File.Exists(System.IO.Path.Combine(dir,"..","dev-build.txt")) &&
                new System.IO.FileInfo(path) is {Exists:true,Length:<32768})
                System.IO.File.AppendAllText(path,$"{DateTime.Now:HH:mm:ss} {message}\n");
        }catch(Exception){}
    }
    static readonly Regex settings=new(@"^(?:WorkBuddy(?: AI)?|(?:(?:WorkBuddy(?: AI)?)\s*[-·|—:]\s*)?(?:设置|Settings|套餐与积分|Plans? & Credits)(?:\s*[-·|—:]\s*WorkBuddy(?: AI)?)?)$",RegexOptions.IgnoreCase);
    const string Number=@"(?:[0-9]{1,3}(?:,[0-9]{3}){1,3}|[0-9]{1,10})(?:\.[0-9]{1,4})?";
    static readonly Regex numeric=new("^"+Number+"$");
    static readonly Regex refresh=new(@"^(?:下次刷新时间|下次重置时间|Next reset(?: time)?|Next refresh(?: time)?)\s*[:：]?\s*(\d{4}[-/]\d{1,2}[-/]\d{1,2}\s+\d{1,2}:\d{2}(?::\d{2})?)$",RegexOptions.IgnoreCase);
    static readonly Regex menuValue=new(@"^(?:积分余额|Credit balance)\s*("+Number+@")\s*(?:刷新\s*(?:加购|购买)积分|Refresh\s+(?:Buy|Purchase|Add) credits)$",RegexOptions.IgnoreCase);
    internal sealed record Balance(string Label,DateTimeOffset? Reset=null,string? Base=null);
    // The two official clients put the decimal total on opposite sides of its label.
    // Reward expiry and paid top-ups are NOT the subscription renewal.
    internal static Balance? ParsePage(string[] labels){
        var amounts=new HashSet<string>();
        var bases=new HashSet<string>();
        var dates=new HashSet<DateTimeOffset>();
        string? At(int i)=>i>=0 && i<labels.Length && numeric.IsMatch(labels[i])?labels[i]:null;
        for(int i=0;i<labels.Length;i++){
            var text=labels[i];
            if(text is "可用积分" or "Available credits" or "Available Credits"){
                if((At(i-1)??At(i+1)) is {} n)amounts.Add(n);
            }
            if(text is "剩余可用积分" or "Remaining credits" or "Remaining Credits" or "Remaining available credits"){
                if(At(i+1) is {} n)amounts.Add(n);
            }
            if(text is "套餐基础积分" or "套餐积分" or "Plan credits" or "Plan Credits" or "Base credits"){
                if(At(i+1) is {} n)bases.Add(n);
            }
            var m=refresh.Match(text);
            if(m.Success && DateTime.TryParse(m.Groups[1].Value,CultureInfo.InvariantCulture,DateTimeStyles.None,out var at)
                && at.Year is >=2020 and <2100)dates.Add(new DateTimeOffset(at));
        }
        if(amounts.Count!=1)return null;
        return new("剩余 "+amounts.Single()+" 积分",dates.Count==1?dates.Single():null,
            bases.Count==1?"剩余 "+bases.Single()+" 积分":null);
    }
    static readonly int[] busy=new int[2];
    // Native callbacks are restricted to the foreground WorkBuddy process. They carry no
    // client text. An account menu can be opened long after the window was activated.
    static BuddyWatch? watch;
    internal static void Stop(){
        watch?.Dispose();
        watch=null;
    }
    internal static void Activated(nint h){
        if(watch?.Window==h && !App.ShuttingDown)return;
        Stop();
        if(h==0 || App.ShuttingDown || SuiteLink.Parked)return;
        try{
            var title=new StringBuilder(96);
            if(GetWindowText(h,title,title.Capacity)==0 || !settings.IsMatch(title.ToString().Trim()))return;
            GetWindowThreadProcessId(h,out int id);
            using var process=Process.GetProcessById(id);
            var source=process.ProcessName.ToLowerInvariant() switch{
                "workbuddy-app"=>AccountResetService.Buddy,
                "workbuddyai-app"=>AccountResetService.BuddyAI,
                _=>null
            };
            if(source!=null)watch=new BuddyWatch(h,(uint)id,source);
        }catch(Exception){Stop();}
    }
    // Loading a remote credit pane often takes several seconds. Stop probing an idle chat
    // after the initial check. Pending pages get bounded backoff, not permanent polling.
    internal static int DelayAfter(int attempt,bool loading)=> (attempt,loading) switch{
        (0,true)=>850, (1,true)=>1800, (2,true)=>3300, (3,true)=>5500,
        (4,true)=>8500, (5,true)=>13000, (6,true)=>20000, (7,true)=>30000, _=>0
    };
    static readonly int[] waiting=new int[2];
    sealed class BuddyWatch : IDisposable {
        internal readonly nint Window;
        readonly AccountResetService source;
        readonly DispatcherTimer delay=new(DispatcherPriority.Background);
        readonly List<nint> hooks=[];
        static readonly Win32.WinEventProc callback=Changed;
        int attempt;
        long last;
        bool reading,pending;
        internal BuddyWatch(nint window,uint pid,AccountResetService account){
            Window=window;source=account;
            delay.Tick+=Tick;
            foreach(uint ev in new uint[]{0x8005,0x8013,0x0006}){ // focus, invoked, popup opened
                var hook=Win32.SetWinEventHook(ev,ev,0,callback,pid,0,Win32.WINEVENT_SKIPOWNPROCESS);
                if(hook!=0)hooks.Add(hook);
            }
            Arm(530);
        }
        static void Changed(nint hook,uint kind,nint window,int obj,int child,uint thread,uint time){
            var current=watch;
            if(current==null || !current.hooks.Contains(hook))return;
            // Never inspect the object that gained focus. Only re-check the known quota controls.
            current.Pulse();
        }
        internal void Pulse(){
            if(reading){pending=true;return;}
            attempt=0;
            if(delay.IsEnabled && delay.Interval.TotalMilliseconds<=500)return;
            Arm(270);
        }
        void Arm(int ms){
            delay.Stop();
            delay.Interval=TimeSpan.FromMilliseconds(Math.Max(ms,1000-(Environment.TickCount64-last)));
            delay.Start();
        }
        bool Active()=>this==watch && !App.ShuttingDown && !SuiteLink.Parked &&
            IsWindowVisible(Window) && !IsIconic(Window) && Window==GetForegroundWindow();
        async void Tick(object? sender,EventArgs args){
            delay.Stop();
            if(!Active())return;
            if(source.IsRefreshing){Arm(400);return;}
            try{
                reading=true;last=Environment.TickCount64;
                var start=DateTimeOffset.UtcNow;
                await source.Detect();
                if(!Active())return;
                if(pending){pending=false;attempt=0;Arm(320);return;}
                if(source.Accounts.Any(a=>a.AccountKey==source.CurrentKey && a.Credits!=null &&
                    a.CheckedAt>=start))return;
                int status=Volatile.Read(ref waiting[source==AccountResetService.BuddyAI?1:0]);
                int ms=DelayAfter(attempt,status==2 || status==1 && attempt<2);
                attempt++;
                if(ms>0)Arm(ms);
            }catch(Exception){ /* The app may have exited during a foreground change. */ }
            finally{reading=false;}
        }
        public void Dispose(){
            delay.Stop();delay.Tick-=Tick;
            foreach(var h in hooks)Win32.UnhookWinEvent(h);
            hooks.Clear();
        }
    }
    internal static Balance? FromMenu(string text){
        var m=menuValue.Match(text.Trim());
        return m.Success?new Balance("剩余 "+m.Groups[1].Value+" 积分"):null;
    }
    internal static Balance? FromAdjacent(string value)=>numeric.IsMatch(value.Trim())?
        new Balance("剩余 "+value.Trim()+" 积分"):null;
    // Isolate UI Automation from the taskbar process. A non-responsive Chromium provider
    // must not keep the dock alive when the desktop is restarted or updated.
    static Balance? ReadOnce(bool international,string name){
        string dir=Path.GetDirectoryName(typeof(SuiteLink).Assembly.Location)!;
        string exe=Path.Combine(dir,"AI-Island.exe");
        if(!File.Exists(exe))return null;
        var start=new ProcessStartInfo(exe,international?"--buddy-plan-global":"--buddy-plan-cn"){
            UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=dir,
            RedirectStandardInput=true,RedirectStandardOutput=true,
            StandardInputEncoding=new UTF8Encoding(false),StandardOutputEncoding=Encoding.UTF8
        };
        using var child=Process.Start(start);
        if(child==null)return null;
        try{
            child.StandardInput.WriteLine(JsonSerializer.Serialize(name));
            child.StandardInput.Close();
            var answer=child.StandardOutput.ReadToEndAsync();
            if(!child.WaitForExit(4750)){Trace("read timeout");return null;}
            if(child.ExitCode!=0 || !answer.Wait(300) || answer.Result.Length>500){
                Trace("reader exit="+child.ExitCode);return null;
            }
            return JsonSerializer.Deserialize<Balance>(answer.Result);
        }finally{
            try{if(!child.HasExited)child.Kill();}catch(Exception){}
        }
    }
    internal static int RunReader(bool international){
        try{
            using var input=new StreamReader(Console.OpenStandardInput(),Encoding.UTF8);
            if(input.ReadLine() is not {Length:>0 and <2048} line)return 2;
            string? name=JsonSerializer.Deserialize<string>(line);
            var result=Task.Run(()=>TryRead(international,name,true));
            if(!result.Wait(3750))return 3;
            using var output=Console.OpenStandardOutput();
            JsonSerializer.Serialize(output,result.Result);
            output.Flush();return 0;
        }catch(Exception e){Trace("worker "+e.GetType().Name);return 1;}
    }
    // An inactive Chromium main window cannot show the transient account
    // menu. A separate visible settings page, however, can stay open.
    internal static bool ReadableSurface(bool settingsVisible,bool foreground,bool closing)=>
        !closing && (settingsVisible || foreground);
    internal static Balance? TryRead(bool international,string? name,bool reader=false){
        if(name is not {Length:>=1 and <=128})return null;
        try{
            var targets=new List<(int id,nint h)>();
            bool settingsVisible=false;
            EnumWindows((h,_)=>{
                if(!IsWindowVisible(h)||IsIconic(h))return true;
                GetWindowThreadProcessId(h,out var id);
                if(id==Environment.ProcessId)return true;
                StringBuilder title=new(96);
                if(GetWindowText(h,title,title.Capacity)==0 || !settings.IsMatch(title.ToString().Trim()))return true;
                try{
                    using var p=Process.GetProcessById(id);
                    if(p.ProcessName.Equals(international?"WorkBuddyAI-app":"WorkBuddy-app",StringComparison.OrdinalIgnoreCase)){
                        targets.Add((id,h));
                        string caption=title.ToString().Trim();
                        settingsVisible|=!caption.Equals("WorkBuddy",StringComparison.OrdinalIgnoreCase) &&
                                         !caption.Equals("WorkBuddy AI",StringComparison.OrdinalIgnoreCase);
                    }
                }catch(Exception){} // The window may close during enumeration.
                return true;
            },0);
            // The settings window is linked to the account menu in the SAME instance only.
            if(!reader)Trace("windows="+targets.Count+" global="+international);
            if(targets.Count==0 || targets.Select(x=>x.id).Distinct().Count()!=1)return null;
            var handles=targets.Select(x=>x.h).ToArray();
            // Both the main and settings windows in 5.13 are titled "WorkBuddy" / "WorkBuddy AI".
            // This is only a candidate; require the actual embedded credits pane in the reader.
            settingsVisible|=handles.Length>1;
            long deadline=Environment.TickCount64+2800;
            // Wait() alone does not cancel a synchronous UI Automation call.
            // Never start the next traversal once focus or the time budget is lost.
            bool Live()=>Environment.TickCount64<deadline &&
                ReadableSurface(settingsVisible,Array.IndexOf(handles,GetForegroundWindow())>=0,App.ShuttingDown);
            if(!Live())return null;
            if(reader){
                var page=QuietPattern.Credits(handles,name,Live);
                if(page==null && handles.Length>1 && Live() &&
                    Array.IndexOf(handles,GetForegroundWindow())>=0){
                    Thread.Sleep(300);
                    if(Live())page=QuietPattern.Credits(handles,name,Live);
                }
                return page;
            }
            int slot=international?1:0;
            if(Interlocked.Exchange(ref busy[slot],1)!=0)return null;
            try{
                var result=ReadOnce(international,name);
                Volatile.Write(ref waiting[slot],result?.Label==""?2:result==null && settingsVisible?1:0);
                return result?.Label is {Length:>0}?result:null;
            }
            finally{Interlocked.Exchange(ref busy[slot],0);}
        }catch(Exception ex){Trace("read "+ex.GetType().Name);return null;}
    }
}
