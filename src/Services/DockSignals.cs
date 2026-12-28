using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System;
using Windows.Media.Control;
using Manager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;

namespace TideDock.Services;

// Read-only inputs for the taskbar. No audio capture, track metadata, message
// buffering, new notification permissions or timer on the UI thread.
internal sealed class DockSignals : IDisposable
{
    readonly CancellationTokenSource _stop = new();
    readonly SemaphoreSlim _wake = new(0, 1);
    long _weChatAt;
    int _disposed;
    volatile string _playingApp = "", _playingProcess = "";
    volatile float _peak;

    public long WeChatAt => Interlocked.Read(ref _weChatAt);
    internal Action<nint,uint>? Flash;
    public string PlayingApp => _playingApp;
    public string PlayingProcess => _playingProcess;
    public float Peak => _peak;

    // Listen only for the shell's taskbar flash message on a hidden window.
    // No keyboard/mouse hooks, window titles, notification text or reading application data.
    const int HSHELL_FLASH = 0x8006;
    HwndSource? _receiver;
    uint _shellMessage;

    [DllImport("user32.dll", CharSet=CharSet.Unicode)]
    static extern uint RegisterWindowMessage(string text);
    [DllImport("user32.dll")]
    static extern bool RegisterShellHookWindow(nint window);
    [DllImport("user32.dll")]
    static extern bool DeregisterShellHookWindow(nint window);
    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(nint window, out uint pid);

    public DockSignals()
    {
        // Construct and dispose on the dock dispatcher. UIA can independently
        // call NotifyWeChat if shell notifications are unavailable.
        try {
            _shellMessage=RegisterWindowMessage("SHELLHOOK");
            if (_shellMessage!=0 && Thread.CurrentThread.GetApartmentState()==ApartmentState.STA) {
                _receiver=new HwndSource(new HwndSourceParameters("TideDock.AlertSink") {
                    WindowStyle=unchecked((int)0x80000000),
                    ExtendedWindowStyle=0x08000080, Width=0, Height=0
                });
                _receiver.AddHook(OnShellMessage);
                if (!RegisterShellHookWindow(_receiver.Handle)) Detach();
            }
        } catch (Exception) { Detach(); }
        _ = Task.Run(Watch);
    }

    nint OnShellMessage(nint window, int message, nint code, nint target, ref bool handled) {
        if (message!=_shellMessage || code!=HSHELL_FLASH || target==0 || Volatile.Read(ref _disposed)!=0) return 0;
        try {
            if (GetWindowThreadProcessId(target,out uint pid)==0 || pid==0) return 0;
            using var process=Process.GetProcessById((int)pid);
            string name=process.ProcessName;
            if(pid!=Environment.ProcessId)Flash?.Invoke(target,pid);
            if (name.Equals("Weixin",StringComparison.OrdinalIgnoreCase) ||
                name.Equals("WeChat",StringComparison.OrdinalIgnoreCase)) NotifyWeChat();
        } catch (Exception) { /* The flashing window may already have closed. */ }
        return 0;
    }

    public void NotifyWeChat() {
        if (Volatile.Read(ref _disposed)!=0) return;
        long now=TideDock.Native.WindowCue.Now;
        long last=Interlocked.Read(ref _weChatAt);
        if (last==0 || now-last>=1500) Interlocked.CompareExchange(ref _weChatAt,now,last);
    }

    void Detach() {
        var receiver=_receiver;
        _receiver=null;
        if (receiver==null) return;
        void Close() {
            try { DeregisterShellHookWindow(receiver.Handle); } catch { }
            try { receiver.RemoveHook(OnShellMessage); receiver.Dispose(); } catch { }
        }
        if (receiver.Dispatcher.CheckAccess()) Close();
        else if (!receiver.Dispatcher.HasShutdownStarted) receiver.Dispatcher.BeginInvoke(new Action(Close));
    }

    public void Dispose() {
        if (Interlocked.Exchange(ref _disposed,1)!=0) return;
        _stop.Cancel();
        Detach();
    }

    void Wake() {
        if (Volatile.Read(ref _disposed)!=0 || _wake.CurrentCount!=0) return;
        try { _wake.Release(); } catch (SemaphoreFullException) { }
    }
    void OnSessions(Manager sender, SessionsChangedEventArgs args) => Wake();
    void OnCurrent(Manager sender, CurrentSessionChangedEventArgs args) => Wake();
    void OnPlayback(Session sender, PlaybackInfoChangedEventArgs args) => Wake();

    // Normalize common playback identifiers. Match exact process names when
    // looking up the meter; never fall back to the whole system's audio.
    internal static string ProcessName(string id) {
        string value = id[(id.LastIndexOf('\\')+1)..];
        var key = value.ToLowerInvariant();
        if (key.Contains("cloudmusic") || key.Contains("neteasemusic")) return "cloudmusic";
        if (key.Contains("qqmusic")) return "QQMusic";
        if (key.Contains("spotify")) return "Spotify";
        if (key.Contains("kugou")) return "KuGou";
        if (key.Contains("kuwo")) return "KwMusic";
        if (key.Contains("applemusic")) return "AppleMusic";
        if (key.Contains("zunemusic")) return "Microsoft.Media.Player";
        if (key.Contains("potplayer")) return "PotPlayerMini64";
        if (key.Contains("chrome")) return "chrome";
        if (key.Contains("msedge") || key.Contains("microsoftedge")) return "msedge";
        if (key.Contains("firefox")) return "firefox";
        if (key.Contains("!")) return "";
        return key.EndsWith(".exe",StringComparison.Ordinal) ? value[..^4] : value;
    }

    async Task Watch()
    {
        var token = _stop.Token;
        while (!token.IsCancellationRequested) {
            Manager? manager = null;
            var sessions = new List<Session>();
            using var meters = new AppMeters();
            try {
                manager = await Manager.RequestAsync().AsTask(token).ConfigureAwait(false);
                manager.SessionsChanged += OnSessions;
                manager.CurrentSessionChanged += OnCurrent;
                bool refresh=true;
                long scanAt=0, checkAt=0;
                while (!token.IsCancellationRequested) {
                    long now=Environment.TickCount64;
                    if (refresh || now>=checkAt) {
                        refresh=false;
                        foreach(var session in sessions) {
                            try { session.PlaybackInfoChanged -= OnPlayback; } catch { }
                        }
                        sessions.Clear();
                        var current=manager.GetCurrentSession();
                        string selected="";
                        foreach(var session in manager.GetSessions()) {
                            try {
                                session.PlaybackInfoChanged += OnPlayback;
                                sessions.Add(session);
                                if (session.GetPlaybackInfo()?.PlaybackStatus!=GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                                    continue;
                                if (selected.Length==0 || session==current)
                                    selected=session.SourceAppUserModelId ?? "";
                            } catch (COMException) { }
                        }
                        if (_playingApp!=selected) {
                            meters.Clear();
                            _peak=0;
                            _playingProcess=ProcessName(selected);
                            _playingApp=selected;
                            scanAt=0;
                        }
                        // Playback transitions are event driven. Slow recovery
                        // handles a missed notification or changed render device.
                        checkAt=now+(selected.Length==0 ? 45000 : 5000);
                    }
                    if (_playingProcess.Length>0 && now>=scanAt) {
                        meters.Scan(_playingProcess);
                        scanAt=now+5000;
                    }
                    _peak=meters.Read();
                    int delay=meters.Available ? 55 :
                        (int)Math.Clamp(Math.Min(checkAt,_playingProcess.Length==0 ? checkAt : scanAt)-now,100,45000);
                    refresh=await _wake.WaitAsync(delay,token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception) { /* Media service unavailable: keep IM notifications independent. */ }
            finally {
                _playingApp=_playingProcess="";
                _peak=0;
                foreach(var session in sessions) {
                    try { session.PlaybackInfoChanged -= OnPlayback; } catch { }
                }
                if (manager!=null) {
                    try { manager.SessionsChanged -= OnSessions; } catch { }
                    try { manager.CurrentSessionChanged -= OnCurrent; } catch { }
                }
            }
            try { await Task.Delay(30000,token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    // Core Audio's per-session peak scalar, not a microphone, loopback stream
    // or FFT. All COM work stays on the MTA worker. Never open an audio client.
    sealed class AppMeters : IDisposable
    {
        readonly List<IMeter> _meters=[];
        public bool Available => _meters.Count>0;
        public void Dispose() => Clear();
        public void Clear() {
            foreach(var meter in _meters) Release(meter);
            _meters.Clear();
        }
        static void Release(object? obj) {
            try { if (obj!=null && Marshal.IsComObject(obj)) Marshal.ReleaseComObject(obj); } catch { }
        }

        public float Read() {
            float peak=0;
            foreach(var meter in _meters) {
                try {
                    meter.GetPeakValue(out var value);
                    if (float.IsFinite(value)) peak=Math.Max(peak,value);
                } catch (COMException) { }
            }
            return Math.Clamp(peak,0,1);
        }

        public void Scan(string app) {
            Clear();
            IDevices? devices=null;
            IDevice? device=null;
            object? manager=null;
            ISessions? sessions=null;
            try {
                devices=(IDevices)new DeviceEnumerator();
                devices.GetDefaultAudioEndpoint(0,1,out device); // render / multimedia
                Guid id=typeof(ISessionManager).GUID;
                device.Activate(ref id,1,0,out manager);
                ((ISessionManager)manager).GetSessionEnumerator(out sessions);
                sessions.GetCount(out int count);
                for(int i=0;i<count;i++) {
                    IControl? control=null;
                    try {
                        sessions.GetSession(i,out control);
                        var details=(IControl2)control;
                        details.GetState(out int state);
                        if (state!=1) continue;
                        details.GetProcessId(out uint pid);
                        if (pid==0) continue;
                        using var process=Process.GetProcessById((int)pid);
                        if (!string.Equals(process.ProcessName,app,StringComparison.OrdinalIgnoreCase)) continue;
                        if (control is IMeter meter) {
                            _meters.Add(meter);
                            control=null; // retain this RCW until the next scan
                        }
                    } catch (Exception) { /* The process or session may already be closed. */ }
                    finally { Release(control); }
                }
            } catch (Exception) { Clear(); }
            finally { Release(sessions); Release(manager); Release(device); Release(devices); }
        }

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        class DeviceEnumerator { }
        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDevices {
            void EnumAudioEndpoints();
            void GetDefaultAudioEndpoint(int flow,int role,out IDevice device);
        }
        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDevice {
            void Activate(ref Guid id, uint context, nint parameters,[MarshalAs(UnmanagedType.IUnknown)] out object manager);
        }
        [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ISessionManager {
            void GetAudioSessionControl();
            void GetSimpleAudioVolume();
            void GetSessionEnumerator(out ISessions sessions);
        }
        [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ISessions {
            void GetCount(out int count);
            void GetSession(int index,out IControl control);
        }
        [ComImport, Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IControl { }
        [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IControl2 {
            void GetState(out int state);
            void GetDisplayName(); void SetDisplayName(); void GetIconPath(); void SetIconPath();
            void GetGroupingParam(); void SetGroupingParam();
            void RegisterAudioSessionNotification(); void UnregisterAudioSessionNotification();
            void GetSessionIdentifier(); void GetSessionInstanceIdentifier();
            void GetProcessId(out uint pid);
        }
        [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMeter { void GetPeakValue(out float value); }
    }
}
