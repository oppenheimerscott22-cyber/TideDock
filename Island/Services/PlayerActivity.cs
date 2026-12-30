using System.Diagnostics;
using System.Runtime.InteropServices;
using AI_Island.Native;
using AI_Island.Views;
using System.Windows.Threading;

namespace AI_Island.Services;

internal static partial class IslandMedia {
    static DispatcherTimer? localClock;
    static PlayerActivity.Found? localPlayer;
    static bool localReading,requestedLocal;
    static long toggleUntil;
    static int toggleVersion;
    static void ReflectToggle(PlayerActivity.Found owner,MediaCard before){
        if(!enabled || target!=null || localPlayer?.Pid!=owner.Pid ||
           !CurrentTrack(before) || last is not {} current || current.Playing!=before.Playing)return;
        toggleVersion++;
        // The peak meter retains sound for 1850 ms after a pause.
        toggleUntil=Environment.TickCount64+(before.Playing?2200:1100);
        localPlayer=owner with {Playing=!before.Playing};
        last=current with {Playing=!before.Playing};
        ChangedSong?.Invoke(last);
    }
    static void WatchPlayers(bool on){
        if(!on){
            localClock?.Stop();localPlayer=null;requestedLocal=false;toggleUntil=0;toggleVersion++;
            if(!localReading)_=Task.Run(PlayerActivity.Clear);
            return;
        }
        if(localClock==null){
            localClock=new(DispatcherPriority.Background);
            localClock.Tick+=(_,_)=>{LyricConductor.CheckLease();ScanWindows();SampleOutput(false);};
        }
        localClock.Interval=TimeSpan.FromMilliseconds(400);localClock.Start();
    }
    static async void SampleOutput(bool requested){
        if(!enabled || localClock==null || App.ShuttingDown)return;
        requestedLocal|=requested;
        bool OtherPlaying()=>target!=null && last is {Playing:true};
        if(localReading || (OtherPlaying() && !PreferLocal(LyricConductor.HasStrips,true,last?.Source,true)))return;
        localReading=true;
        var token=revision;
        uint previous=localPlayer?.Pid??0;
        int sampledVersion=toggleVersion;
        try{
            var output=await Task.Run(()=>PlayerActivity.Probe(previous));
            if(sampledVersion!=toggleVersion)return;
            if(output is {} measured && localPlayer is {} held && held.Pid==measured.Pid &&
                held.Title==measured.Title && held.Artist==measured.Artist && Environment.TickCount64<toggleUntil){
                if(measured.Playing==held.Playing)toggleUntil=0;
                else output=measured with {Playing=held.Playing};
            }else toggleUntil=0;
            if(!enabled || token!=revision || App.ShuttingDown)return;
            bool promoting=OtherPlaying();
            if(promoting && (output is not {Playing:true} music || PlayerWords.Player(music.App)=="" ||
                !PreferLocal(LyricConductor.HasStrips,true,last?.Source,true)))return;
            bool show=requestedLocal;requestedLocal=false;
            localClock.Interval=TimeSpan.FromMilliseconds(output is {Playing:true}?400:output!=null?500:950);
            if(output is not {} item){
                if(localPlayer!=null){
                    localPlayer=null;last=null;ChangedSong?.Invoke(null);MsgPopupWindow.Forget("media");Queue();
                }
                if(show)Empty("没有活动的播放器。请先播放音乐。");
                return;
            }
            bool control=item.Main!=0;
            var card=new MediaCard(item.App,item.Title,item.Artist,item.Playing,control,control,control,null);
            bool wasPlaying=localPlayer is {Playing:true};
            localPlayer=item;target=null;
            bool changed=card!=last;
            if(changed){last=card;ChangedSong?.Invoke(card);}
            if(promoting || (wasPlaying && !item.Playing))Queue();
            if(show)LyricConductor.OpenControls(true);
        }catch(Exception ex){App.Log("audio activity "+ex.GetType().Name);}
        finally{
            localReading=false;
            if(!enabled)_=Task.Run(PlayerActivity.Clear);
        }
    }
}

// Some Win32 players never register a Windows transport session. Look up their
// render sessions, not the system mix. No loopback, microphone, or recording.
internal static class PlayerActivity {
    internal readonly record struct Found(string App,uint Pid,nint Main,string Title,string Artist,bool Playing);
    static readonly string[] Supported=TideMusic.HeartWindow.Players;
    static readonly Guid Devices=new("bcde0395-e52f-467c-8e3d-c4579291692e");

    [ComImport,Guid("a95664d2-9614-4f35-a746-de8db63617e6"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDevices {void EnumAudioEndpoints(int flow,int states,out IListOfDevices list);}
    [ComImport,Guid("0bd7a1be-7a1a-44db-8397-cc5392387b5e"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IListOfDevices {void GetCount(out uint count);void Item(uint index,out IDevice device);}
    [ComImport,Guid("d666063f-1587-4e43-81f1-b948e807363f"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDevice {void Activate(ref Guid id,uint context,nint parameters,[MarshalAs(UnmanagedType.IUnknown)]out object manager);}
    [ComImport,Guid("77aa99a0-1bd6-484f-8bc7-2c654c9a9b6f"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IManager {void GetAudioSessionControl();void GetSimpleAudioVolume();void GetSessionEnumerator(out ISessions list);}
    [ComImport,Guid("e2f5bb11-0570-40ca-acdd-3aa01277dee8"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISessions {void GetCount(out int count);void GetSession(int index,[MarshalAs(UnmanagedType.IUnknown)]out object session);}
    [ComImport,Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISession {
        void GetState(out int state);
        void GetDisplayName();void SetDisplayName();void GetIconPath();void SetIconPath();
        void GetGroupingParam();void SetGroupingParam();void RegisterAudioSessionNotification();
        void UnregisterAudioSessionNotification();void GetSessionIdentifier();void GetSessionInstanceIdentifier();
        void GetProcessId(out uint pid);
    }
    [ComImport,Guid("c02216f6-8c67-4b5b-9d00-d008e73e0064"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMeter {void GetPeakValue(out float level);}
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]
    static extern nint SendMessageTimeoutW(nint window,uint message,nint sender,nint parameter,uint flags,uint timeout,out nint result);

    static void Free(object? value){
        if(value!=null && Marshal.IsComObject(value))Marshal.ReleaseComObject(value);
    }
    internal static (string Title,string Artist)? CaptionSong(string label,string caption){
        caption=caption.Trim();
        foreach(string app in new[]{label,label.Replace(" ","")}){
            string suffix=" - "+app;
            if(caption.EndsWith(suffix,StringComparison.OrdinalIgnoreCase)){
                caption=caption[..^suffix.Length].TrimEnd();break;
            }
        }
        int split=caption.LastIndexOf(" - ",StringComparison.Ordinal);
        if(split<1)return null;
        string title=caption[..split].Trim(),artist=caption[(split+3)..].Trim();
        return title.Length==0 || artist.Length==0?null:(title,artist);
    }
    // Use only top-level titles of a matched audio PID. Reject lyrics, tool
    // windows and unrelated applications. Never enumerate a player's UI tree.
    static Found Describe(string app,uint id,bool playing){
        var label=IslandMedia.Label(app);
        nint best=0;(string Title,string Artist)? song=null;
        Win32.EnumWindows((w,_)=>{
            Win32.GetWindowThreadProcessId(w,out uint owner);
            if(owner!=id || !Win32.IsWindowVisible(w) || (Win32.GetWindowLongPtrW(w,-20)&128)!=0 ||
                LyricStrip.Match(w,id))return true;
            var buffer=new char[256];
            int n=Win32.GetWindowTextW(w,buffer,buffer.Length);
            if(n<=0)return true;
            var title=new string(buffer,0,n).Trim();
            if(title==label || title==label.Replace(" ",""))best=w;
            if(CaptionSong(label,title) is not {} track)return true;
            best=w;song=track;return false;
        },0);
        return new(app,id,best,song?.Title??label,song?.Artist??"本机音乐",playing);
    }

    // Called serially, off the UI thread. Read endpoints again after an output
    // change, and keep a paused record only for an already selected player.
    static object? recent;
    static uint recentPid;
    static string recentApp="";
    static long audible;
    static bool Active(object raw,uint pid){
        var session=(ISession)raw;
        session.GetProcessId(out uint actual);session.GetState(out int state);
        if(actual!=pid || state!=1)return false;
        if(raw is IMeter meter){
            meter.GetPeakValue(out float peak);
            if(peak>.00004f)audible=Environment.TickCount64;
            else if(pid!=recentPid || Environment.TickCount64-audible>1850)return false;
        }
        return true;
    }
    static readonly object sync=new();
    internal static void Clear(){lock(sync)Reset();}
    static void Reset(){
        Free(recent);recent=null;recentPid=0;recentApp="";audible=0;
    }
    internal static Found? Probe(uint previous=0){lock(sync)return Read(previous);}
    static Found? Read(uint previous){
        if(recent!=null){
            try{if(Active(recent,recentPid))return Describe(recentApp,recentPid,true);}catch(COMException){}
            Reset();
        }
        // Resolve just the owners of render sessions and the paused player,
        // rather than walking the full process list for every supported app.
        var players=new Dictionary<uint,string?>();
        string? Owner(uint pid){
            if(pid==0 || pid>int.MaxValue)return null;
            if(players.TryGetValue(pid,out var cached))return cached;
            try{
                using var process=Process.GetProcessById((int)pid);
                string name=process.ProcessName;
                return players[pid]=Array.Find(Supported,x=>string.Equals(x,name,StringComparison.OrdinalIgnoreCase));
            }catch{return players[pid]=null;}
        }
        IDevices? devices=null;IListOfDevices? list=null;
        try{
            devices=(IDevices)Activator.CreateInstance(Type.GetTypeFromCLSID(Devices,true)!)!;
            devices.EnumAudioEndpoints(0,1,out list);
            list.GetCount(out uint count);
            for(uint i=0;i<count;i++){
                IDevice? dev=null;object? raw=null;ISessions? all=null;
                try{
                    list.Item(i,out dev);var iid=typeof(IManager).GUID;
                    dev.Activate(ref iid,23,0,out raw);
                    ((IManager)raw).GetSessionEnumerator(out all);
                    all.GetCount(out int size);
                    for(int j=0;j<size;j++){
                        object? obj=null;
                        try{
                            all.GetSession(j,out obj);
                            ((ISession)obj).GetProcessId(out uint pid);
                            if(Owner(pid) is not {} name || !Active(obj,pid))continue;
                            recent=obj;obj=null;recentPid=pid;recentApp=name;
                            return Describe(name,pid,true);
                        }catch(COMException){}finally{Free(obj);}
                    }
                }catch(COMException){}finally{Free(all);Free(raw);Free(dev);}
            }
        }finally{Free(list);Free(devices);}
        return Owner(previous) is {} player?Describe(player,previous,false):null;
    }
    [StructLayout(LayoutKind.Explicit,Size=40)]
    struct MediaInput {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public ushort Key;
        [FieldOffset(12)] public uint Flags;
    }
    [DllImport("user32.dll")]
    static extern uint SendInput(uint count,MediaInput[] events,int size);
    static bool Solo(Found player){
        foreach(var name in Supported){
            var processes=Process.GetProcessesByName(name);
            try{
                if(processes.Any(p=>p.Id!=player.Pid &&
                    (!name.Equals(player.App,StringComparison.OrdinalIgnoreCase)||p.MainWindowHandle!=0)))return false;
            }finally{foreach(var p in processes)p.Dispose();}
        }
        return true;
    }
    internal static bool Control(Found player,int direction,bool exclusive){
        if(player.Main==0 || Win32.GetWindowThreadProcessId(player.Main,out uint pid)==0 || pid!=player.Pid)return false;
        // Local-only players may ignore WM_APPCOMMAND. Use a single media key pair,
        // never a second toggle after an ambiguous response.
        if(exclusive && IntPtr.Size==8 && Supported.Contains(player.App,StringComparer.OrdinalIgnoreCase)
           && Solo(player) && Probe(player.Pid) is {} live && live.Pid==player.Pid && live.Main==player.Main){
            ushort key=(ushort)(direction switch{-1=>0xB1,1=>0xB0,_=>0xB3});
            MediaInput[] pair=[new(){Type=1,Key=key,Flags=1},new(){Type=1,Key=key,Flags=3}];
            var sent=SendInput(2,pair,40);
            if(sent==1)SendInput(1,[pair[1]],40);
            return sent==2;
        }
        int command=direction switch{-1=>12,1=>11,_=>14};
        return SendMessageTimeoutW(player.Main,0x319,player.Main,command<<16,2,350,out var accepted)!=0 && accepted!=0;
    }
}
