using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using AI_Island.Native;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace AI_Island.Services;

public static class ImMonitorService
{
    private sealed class ImState(string label, string[] processes, string? path)
    {
        public string Label => label;
        public string[] Processes => processes;
        public string? ExePath => path;
        public nint Hwnd;
        public DateTimeOffset BaselineUntil;
        public string? Frame;
        public string? AiBaseline;
        public LocalOcrService.SessionPreview[]? Sessions;
        public readonly HashSet<nint> ToastWindows = [];
        public bool Scanned;
        public readonly List<(long At, string Source, string Sender, string Body)> Recent = [];

        public void Reset()
        {
            Frame = AiBaseline = null;
            Sessions = null;
            BaselineUntil = DateTimeOffset.Now.AddSeconds(2);
        }
    }

    private static readonly ImState[] Ims =
    [
        new("微信", ["Weixin", "WeChat"], FindWeChatExe()),
        new("QQ", ["QQ", "TIM", "QQNT"], FindQQExe())
    ];
    private const string Prompt = "这是{IM}窗口的截图。请按聊天窗口从上到下读取当前可见的每条消息，每条单独一行，格式：发送者: 消息内容。只输出消息行，不要总结；忽略会话列表、未读红点、标题、时间和其他界面文字。";
    private static bool _started;
    private static bool _toastsStarted;
    private static readonly SemaphoreSlim ToastWake=new(0,1);
    static void Wake(){
        try{ToastWake.Release();}catch(SemaphoreFullException){}
    }
    // A transient toast can leave the notification center before the next
    // list snapshot. Keep a bounded in-memory handoff, never dismiss the item.
    static readonly Queue<(UserNotification Item,DateTimeOffset Received)> arrivals=new();
    static void ToastChanged(UserNotificationListener sender, UserNotificationChangedEventArgs args){
        try{
            if(args.ChangeKind==UserNotificationChangedKind.Added && (Enabled || SuiteLink.Toasts) &&
               sender.GetNotification(args.UserNotificationId) is {} item){
                lock(arrivals){
                    if(arrivals.Count>=64)arrivals.Dequeue();
                    arrivals.Enqueue((item,DateTimeOffset.UtcNow));
                }
            }
        }catch{ /* The list snapshot remains the fallback. */ }
        Wake();
    }
    static string[] Lines(UserNotification toast){
        try{
            var visual=toast.Notification.Visual;
            if(visual==null)return [];
            static string[] Text(NotificationBinding? binding)=>binding?.GetTextElements()
                .Select(e=>e.Text?.Trim()??"").Where(t=>t.Length>0).Take(8).ToArray()??[];
            try{
                var generic=Text(visual.GetBinding(KnownNotificationBindings.ToastGeneric));
                if(generic.Length!=0)return generic;
            }catch{}
            foreach(var binding in visual.Bindings){
                try{var lines=Text(binding);if(lines.Length!=0)return lines;}catch{}
            }
        }catch{}
        return [];
    }
    internal static async void RequestAccess(){
        try{
            var listener=UserNotificationListener.Current;
            var state=listener.GetAccessStatus();
            if(state!=UserNotificationListenerAccessStatus.Allowed)state=await listener.RequestAccessAsync();
            bool ok=state==UserNotificationListenerAccessStatus.Allowed;
            SuiteLink.ToastStatus(!ok?"denied":SuiteLink.Toasts?"checking":"off");
            Views.MsgPopupWindow.Post(new("preview","Windows 通知",!ok?"未获得权限，请检查系统的通知访问设置。":
                SuiteLink.Toasts?"权限已允许，正在连接新通知。":"权限已允许，请开启「Windows 通知气泡」。","\uE7E7"),true);
            Wake();
        }catch{SuiteLink.ToastStatus("error");}
    }
    private static bool Enabled => SuiteLink.Messages;

    public static void Start()
    {
        if(!_toastsStarted && (SuiteLink.Toasts || SuiteLink.Messages)){
            _toastsStarted=true;
            var since=DateTimeOffset.Now;
            _=Task.Run(()=>WatchToastsAsync(since));
            _=Task.Run(MusicNotices.Watch);
        }
        Wake();
        if (!SuiteLink.Messages || _started) return;
        _started = true;
        foreach (var im in Ims) _ = Task.Run(() => WatchWindowsAsync(im));
        App.Log("im: preview monitor started; native notifications + local row OCR");
    }

    // Share the native listener across all sources. No history replay or dismissal.
    private static async Task WatchToastsAsync(DateTimeOffset since)
    {
        var seen = new Dictionary<(uint Id,long Time),int>();
        bool warned = false,subscribed=false;
        UserNotificationListener? source=null;
        while (!App.ShuttingDown)
        {
            try
            {
                if (!Enabled && !SuiteLink.Toasts)
                {
                    lock(arrivals)arrivals.Clear();
                    seen.Clear();
                    if(subscribed && source!=null){source.NotificationChanged-=ToastChanged;subscribed=false;}
                    since = DateTimeOffset.Now;
                    await ToastWake.WaitAsync();
                    since=DateTimeOffset.Now;
                    continue;
                }
                var listener = source??=UserNotificationListener.Current;
                if (listener.GetAccessStatus() != UserNotificationListenerAccessStatus.Allowed)
                {
                    lock(arrivals)arrivals.Clear();
                    if(SuiteLink.Toasts)SuiteLink.ToastStatus("denied");
                    await ToastWake.WaitAsync(30000);
                    since=DateTimeOffset.Now;
                    continue;
                }
                if(!subscribed)try{listener.NotificationChanged+=ToastChanged;subscribed=true;}catch{}
                (UserNotification Item,DateTimeOffset Received)[] events;
                lock(arrivals){events=arrivals.ToArray();arrivals.Clear();}
                // Deliver transient events before waiting on a shell snapshot.
                var toasts=events.Length==0
                    ? await listener.GetNotificationsAsync(NotificationKinds.Toast).AsTask().WaitAsync(TimeSpan.FromSeconds(4))
                    : Array.Empty<UserNotification>();
                if(SuiteLink.Toasts)SuiteLink.ToastStatus("ready");
                var now = DateTimeOffset.Now;
                var retained = new HashSet<(uint, long)>();
                foreach (var entry in events.Concat(toasts.Select(t=>(Item:t,Received:default(DateTimeOffset)))))
                {
                    try
                    {
                        var toast=entry.Item;
                        var created=toast.CreationTime;
                        var at=entry.Received==default?created:entry.Received;
                        if (at < since || now - at > TimeSpan.FromMinutes(2)) continue;
                        var key = (toast.Id, created.UtcTicks);
                        retained.Add(key);
                        // AppInfo is not implemented for some unpackaged notifications.
                        string name="",id="";
                        try{name=toast.AppInfo.DisplayInfo.DisplayName??"";}catch{}
                        try{id=toast.AppInfo.AppUserModelId??"";}catch{}
                        var im=Identify(name,id);
                        bool forward=SuiteLink.Toasts && at.UtcTicks>=Interlocked.Read(ref SuiteLink.ToastSince);
                        if(!forward && !(im!=null && Enabled))continue;
                        var lines=Lines(toast);
                        var text=string.Join(" · ",lines.Distinct());
                        int fingerprint=HashCode.Combine(id,name,text);
                        if(seen.TryGetValue(key,out var last) && last==fingerprint)continue;
                        seen[key]=fingerprint;
                        if(im!=null && Enabled){
                            // A foreground conversation is deliberately silent. Don't
                            // fall through and repeat it as a generic Windows card.
                            if(im.Hwnd!=0 && Win32.GetForegroundWindow()==im.Hwnd)continue;
                            if(FromLines(im,lines,"通知"))continue;
                        }
                        if(forward && MusicNotices.Matches(name,id,lines.FirstOrDefault()??""))
                            MusicNotices.Deliver(lines,at.UtcTicks,false);
                        else if(forward){
                            string label=DockBubbleSignals.Sender(name,id);
                            string body=text.Length==0?"收到一条新通知":Clip(text,300);
                            System.Windows.Application.Current?.Dispatcher.InvokeAsync(()=>{
                                if(SuiteLink.Toasts && at.UtcTicks>=Interlocked.Read(ref SuiteLink.ToastSince))
                                    DockBubbleSignals.Toast(label,body,id,HashCode.Combine(id,key));
                            });
                        }
                    }
                    catch (Exception) { /* One unsupported toast must not suppress the rest. */ }
                }
                if(events.Length!=0){Wake();continue;}
                foreach(var stale in seen.Keys.Where(k=>!retained.Contains(k)).ToArray())seen.Remove(stale);
                await ToastWake.WaitAsync(subscribed?1800:1000);
            }
            catch (Exception ex)
            {
                if(subscribed && source!=null)try{source.NotificationChanged-=ToastChanged;}catch{}
                source=null;subscribed=false;
                if (!warned) App.Log($"im: notifications unavailable ({ex.GetType().Name}); local OCR active");
                warned = true;
                if(SuiteLink.Toasts)SuiteLink.ToastStatus("error");
                await ToastWake.WaitAsync(2000);
            }
        }
    }

    private static ImState? Identify(string display, string appId)
    {
        string name = display.Trim().ToLowerInvariant();
        string id = Path.GetFileName(appId).ToLowerInvariant();
        if (name is "微信" or "weixin" or "wechat" || id is "weixin.exe" or "wechat.exe" or "tencent.weixin")
            return Ims[0];
        if (name is "qq" or "tim" or "腾讯qq" || id is "qq" or "qq.exe" or "tim.exe" or "tencent.qq")
            return Ims[1];
        return null;
    }

    private static async Task WatchWindowsAsync(ImState im)
    {
        bool warned = false;
        while (!App.ShuttingDown)
        {
            try
            {
                if (Enabled) await TickAsync(im);
                else { im.Reset(); im.Scanned = false; }
            }
            catch (Exception ex)
            {
                if (!warned) App.Log($"im: {im.Label} preview unavailable ({ex.GetType().Name})");
                warned = true;
                im.Reset();
            }
            await Task.Delay(800);
        }
    }

    private static async Task TickAsync(ImState im)
    {
        // Monitoring is passive: never reopen, unminimize, move or park a client.
        var (hwnd, popups) = FindWindows(im);
        if (hwnd != im.Hwnd)
        {
            im.Hwnd = hwnd;
            im.Reset();
        }
        im.ToastWindows.IntersectWith(popups);
        foreach (var popup in popups)
        {
            if (!im.ToastWindows.Add(popup) || !im.Scanned) continue;
            await Task.Delay(160); // Let the client's toast finish sliding in.
            if (!Win32.IsWindowVisible(popup) || WindowCapture.Capture(popup) is not { } toast) continue;
            var clip = WindowCapture.CropScale(toast.data, toast.w, toast.h, 0.12, 2);
            var lines = await LocalOcrService.ReadAsync(clip.data, clip.w, clip.h);
            if (lines != null) FromLines(im, lines.Split('\n'), "弹窗");
        }
        im.Scanned = true;
        if (hwnd == 0 || !Win32.GetWindowRect(hwnd, out var rect)) return;
        if (Win32.GetForegroundWindow() == hwnd)
        {
            im.Reset();
            return;
        }

        var onScreen = Win32.OnVirtualScreen(rect.Left, rect.Top, rect.Right, rect.Bottom);
        // Respect the native close-to-tray and minimize behavior for both clients.
        if (!onScreen || Win32.IsIconic(hwnd) || !Win32.IsWindowVisible(hwnd)) return;

        if (WindowCapture.Capture(hwnd) is not { } cap) return;
        var hash = WindowCapture.Md5(cap.data);
        if (hash == im.Frame) return;
        var now = DateTimeOffset.Now;
        if (SuiteLink.Cloud && Enabled)
        {
            // Preserve the existing explicit opt-in only. The default path never uploads a window.
            var jpeg = await WindowCapture.ToJpegBase64Async(cap.data, cap.w, cap.h, 768, 70);
            if (jpeg == null) return;
            var ai = (await VisionService.AnalyzeAsync(jpeg, Prompt.Replace("{IM}", im.Label))).Item1?.Trim();
            if (string.IsNullOrEmpty(ai)) return;
            if (im.AiBaseline != null && now >= im.BaselineUntil)
                foreach (var line in LocalOcrService.NewLines(im.AiBaseline, ai)) QueuePreview(im, line, "AI");
            im.AiBaseline = ai;
        }
        else
        {
            double dpi = Math.Max(1, Win32.GetDpiForWindow(hwnd) / 96.0);
            var sessions = await LocalOcrService.ReadSessionsAsync(cap.data, cap.w, cap.h, dpi);
            if (sessions == null) return;
            if (im.Sessions != null && now >= im.BaselineUntil)
            {
                foreach (var row in NewSessions(im.Sessions, sessions, now))
                    QueuePreview(im, $"{row.Title}：{row.Body}", "列表");
            }
            im.Sessions = sessions;
        }
        im.Frame = hash;
    }

    internal static IEnumerable<LocalOcrService.SessionPreview> NewSessions(
        LocalOcrService.SessionPreview[] previous, LocalOcrService.SessionPreview[] current, DateTimeOffset now)
    {
        int minute = now.Hour * 60 + now.Minute;
        // Allow a few seconds at a minute boundary, not the previous minute's entire backlog.
        return current.Reverse().Where(row => (minute - row.Minute + 1440) % 1440 <= (now.Second < 8 ? 1 : 0) &&
            !previous.Any(p => p.Title == row.Title && p.Body == row.Body));
    }

    private static (nint Main, List<nint> Popups) FindWindows(ImState im)
    {
        var pids = new HashSet<uint>();
        foreach (var name in im.Processes)
        foreach (var process in Process.GetProcessesByName(name))
        {
            using (process) pids.Add((uint)process.Id);
        }
        var popups = new List<nint>();
        if (pids.Count == 0) return (0, popups);

        nint main = 0;
        long best = 0;
        nint foreground = Win32.GetForegroundWindow();
        Win32.EnumWindows((h, unused) =>
        {
            Win32.GetWindowThreadProcessId(h, out var pid);
            if (!pids.Contains(pid) || !Win32.GetWindowRect(h, out var rect)) return true;
            // A minimized main window can temporarily report a tiny icon-sized rectangle.
            if (Win32.IsIconic(h) && (h == im.Hwnd || (im.Label == "微信" && IsWeixinMain(h))))
            {
                if (best < long.MaxValue - 1) { main = h; best = long.MaxValue - 1; }
                return true;
            }
            double dpi = Math.Max(1, Win32.GetDpiForWindow(h) / 96.0);
            int w = rect.Right - rect.Left, height = rect.Bottom - rect.Top;
            if (w < 190 || height < 60) return true;
            var title = new char[128];
            var name = new string(title, 0, Math.Max(0, Win32.GetWindowTextW(h, title, title.Length)));
            bool appTitle = name == im.Label || (im.Label == "微信" ? name is "WeChat" or "Weixin" : name == "TIM");
            // Process[0] often belongs to a 296x388 login panel. Never park or read those windows.
            if (appTitle && w >= 490 && w / dpi >= 420 && height >= 350)
            {
                long score = h == foreground ? long.MaxValue : h == im.Hwnd ? long.MaxValue - 1 : (long)w * height;
                if (score > best) { main = h; best = score; }
            }
            else if ((appTitle || name is "" or "新消息" or "消息提醒") &&
                w / dpi is >= 205 and <= 480 && height / dpi is >= 65 and <= 200 &&
                Win32.IsWindowVisible(h) && Win32.IsCornerNotification(h, rect, dpi))
            {
                popups.Add(h);
            }
            return true;
        }, 0);
        return (main, popups);
    }

    private static bool FromLines(ImState im, IEnumerable<string> lines, string source)
    {
        var parts = lines.Select(s => s.Trim()).Where(s => s.Length > 0 &&
            s != im.Label && !Regex.IsMatch(s, @"^(?:\d{1,2}:\d{2}|关闭|查看|回复|×|WeChat|Weixin)$")).ToArray();
        if (parts.Length == 0) return false;
        var body = parts.Length == 1 ? parts[0] : string.Join(" ", parts.Skip(1));
        if (!Readable(body)) return false;
        QueuePreview(im, parts.Length > 1 ? $"{parts[0]}：{body}" : body, source);
        return true;
    }

    private static bool Readable(string text)
    {
        var s = Regex.Replace(text, @"\s+", "");
        return s.Length > 0 && !Regex.IsMatch(s, @"^(?:(?:你|您)?(?:已)?(?:收到|有)了?)?(?:[一\d]+条)?(?:微信|QQ)?(?:新)?消息[。！!…]*$") &&
            !Regex.IsMatch(s, @"^(?:[□�?\p{Co}]+|查看详情|点击查看|消息通知|新消息提醒)$") &&
            !s.Contains('�') && !s.Contains("锟斤拷");
    }

    internal static string Clip(string text, int length)
    {
        if (text.Length <= length) return text;
        var boundaries = StringInfo.ParseCombiningCharacters(text);
        return boundaries.Length <= length ? text : text[..boundaries[length]] + "…";
    }

    private static void QueuePreview(ImState im, string raw, string source)
    {
        var one = Regex.Replace(raw, @"[\p{Cc}\u200B\uFEFF]+", " ").Trim();
        int split = one.IndexOf('：');
        var sender = split > 0 ? one[..split] : "";
        var body = Regex.Replace(one[(split + 1)..], @"^\[\s*\d+\s*条\s*\]\s*", "").Trim();
        if (!Readable(body)) return;
        _ = DeliverAsync(im, sender, body, source);
    }

    private static async Task DeliverAsync(ImState im, string sender, string body, string source)
    {
        // Give original text precedence over the client's popup OCR, then the truncated list row.
        if (source != "通知") await Task.Delay(source == "弹窗" ? 260 : 550);
        if (App.ShuttingDown || !Enabled || (im.Hwnd != 0 && Win32.GetForegroundWindow() == im.Hwnd)) return;
        long now = Environment.TickCount64;
        string compact = Regex.Replace(body, @"[\s…\.。]", "");
        if (compact.Length == 0) compact = body;
        lock (im.Recent)
        {
            im.Recent.RemoveAll(x => now - x.At > 6500);
            // Distinct system notifications may legitimately have identical content.
            if (im.Recent.Any(x => (x.Source != source || source == "列表") &&
                (sender.Length == 0 || x.Sender.Length == 0 || sender == x.Sender) &&
                (x.Body == compact || (Math.Min(x.Body.Length, compact.Length) >= 3 &&
                 (compact.Contains(x.Body) || x.Body.Contains(compact)))))) return;
            im.Recent.Add((now, source, sender, compact));
        }
        string text = Clip(sender.Length == 0 ? body : $"{sender}：{body}", 320);
        App.Log($"im: {im.Label} {source} 预览 ({text.Length} 字)");
        UIBridge.ImAlert?.Invoke(im.Label, text);
    }

    private static bool IsWeixinMain(nint hwnd)
    {
        if(hwnd==0 || Win32.GetWindowThreadProcessId(hwnd,out var pid)==0)return false;
        try {
            using var p=Process.GetProcessById((int)pid);
            if(!Ims[0].Processes.Contains(p.ProcessName,StringComparer.OrdinalIgnoreCase))return false;
        } catch { return false; }
        char[] title = new char[64];
        return new string(title,0,Math.Max(0,Win32.GetWindowTextW(hwnd,title,title.Length))) is "微信" or "WeChat" or "Weixin";
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShowWindowAsync(nint hWnd, int command);

    [System.Runtime.InteropServices.DllImport("user32.dll",EntryPoint="PostMessageW")]
    private static extern bool RequestClose(nint hwnd,uint message,nint wParam,nint lParam);

    internal static bool CloseWeixinWindow(nint hwnd) =>
        hwnd!=0 && Win32.IsWindowVisible(hwnd) && IsWeixinMain(hwnd) &&
        (TideDock.Native.ModalRecovery.Reveal(hwnd) || RequestClose(hwnd,0x0112,0xF060,0));

    // Lookup on demand: reading the popup must not start the client.
    internal static (nint Hwnd,string Caption,bool Minimize) WeixinAction()
    {
        try
        {
            var h = Ims[0].Hwnd;
            if (h == 0 || !IsWeixinMain(h)) h = FindWindows(Ims[0]).Main;
            if (h == 0 || !Win32.IsWindowVisible(h)) return (h, "打开微信 ›", false);
            if (Win32.IsIconic(h)) return (h, "还原微信 ›", false);
            return (h, "最小化微信 ›", true);
        }
        catch { return (0,"打开微信 ›",false); }
    }

    internal static bool ShowWeixin(nint h, bool minimize)
    {
        try
        {
            if (h == 0)
            {
                if (minimize || Ims[0].ExePath is not string path || !File.Exists(path)) return false;
                Process.Start(new ProcessStartInfo(path){UseShellExecute=true})?.Dispose();
                return true;
            }
            if (!IsWeixinMain(h)) return false;
            if (TideDock.Native.ModalRecovery.Reveal(h)) return true;
            if (minimize) return Win32.IsWindowVisible(h) && !Win32.IsIconic(h) && ShowWindowAsync(h,7);
            if (Win32.IsIconic(h)) { if (!ShowWindowAsync(h,9)) return false; }
            else if (!Win32.IsWindowVisible(h) && !ShowWindowAsync(h,5)) return false;
            Win32.SetForegroundWindow(h);
            return true;
        }
        catch { return false; }
    }

	public static void Restore(string label)
	{
		if (label == "微信") { ShowWeixin(WeixinAction().Hwnd,false); return; }
		ImState? imState = Ims.FirstOrDefault(im => im.Label == label);
		if (imState == null || imState.Hwnd == 0 || Win32.GetWindowThreadProcessId(imState.Hwnd,out uint pid)==0)
		{
			return;
		}
		try
		{
            using var proc=Process.GetProcessById((int)pid);
            if (!imState.Processes.Contains(proc.ProcessName,StringComparer.OrdinalIgnoreCase)) return;
			Win32.ShowWindow(imState.Hwnd, 9u);
			int systemMetrics = Win32.GetSystemMetrics(0);
			int systemMetrics2 = Win32.GetSystemMetrics(1);
			int val = Math.Max(1200, (int)((double)systemMetrics * 0.62));
			int val2 = Math.Max(800, (int)((double)systemMetrics2 * 0.8));
			val = Math.Min(val, systemMetrics - 60);
			val2 = Math.Min(val2, systemMetrics2 - 90);
			int x = Math.Max(10, (systemMetrics - val) / 2);
			int y = Math.Max(10, (systemMetrics2 - val2) / 2);
			Win32.SetWindowPos(imState.Hwnd, 0, x, y, val, val2, 16u);
			Win32.HideFromTaskbar(imState.Hwnd, hide: false);
			Win32.SetForegroundWindow(imState.Hwnd);
		}
		catch
		{
		}
	}

	private static string? FindWeChatExe()
	{
		string[] array = new string[] { "C:\\Program Files\\Tencent\\Weixin\\Weixin.exe", "C:\\Program Files (x86)\\Tencent\\Weixin\\Weixin.exe", "C:\\Program Files\\Tencent\\WeChat\\WeChat.exe" };
		foreach (string text in array)
		{
			if (File.Exists(text))
			{
				return text;
			}
		}
		return null;
	}

	internal static bool OpenQQ()
    {
        foreach(var name in new[]{"QQ","QQNT"})
        foreach(var proc in Process.GetProcessesByName(name))
        using(proc){
            try{
                var h=proc.MainWindowHandle;
                if(h==0||!Win32.IsWindowVisible(h))continue;
                if(Win32.IsIconic(h))Win32.ShowWindow(h,9u);
                Win32.SetForegroundWindow(h);
                return true;
            }catch{}
        }
        foreach(var folder in new[]{Environment.SpecialFolder.Programs,Environment.SpecialFolder.CommonPrograms}){
            try{
                var path=Environment.GetFolderPath(folder);
                if(string.IsNullOrEmpty(path))continue;
                var link=Directory.EnumerateFiles(path,"QQ.lnk",new EnumerationOptions{RecurseSubdirectories=true,IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint}).FirstOrDefault();
                if(link!=null){Process.Start(new ProcessStartInfo(link){UseShellExecute=true})?.Dispose();return true;}
            }catch{}
        }
        try{
            var exe=FindQQExe();
            if(exe!=null){Process.Start(new ProcessStartInfo(exe){UseShellExecute=true})?.Dispose();return true;}
        }catch{}
        return false;
    }

    private static string? FindQQExe()
	{
		string[] array = new string[] { "C:\\Program Files\\Tencent\\QQNT\\QQ.exe", "C:\\Program Files\\Tencent\\QQ\\Bin\\QQScLauncher.exe", "C:\\Program Files (x86)\\Tencent\\QQ\\Bin\\QQScLauncher.exe" };
		foreach (string text in array)
		{
			if (File.Exists(text))
			{
				return text;
			}
		}
		return null;
	}
}
