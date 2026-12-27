using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace TideLyrics {

// Only a verified, dedicated lyric strip is eligible. Some players immediately
// undo SW_HIDE, and applying a region also blacks out their PrintWindow output.
// Park the strip once, without altering its opacity, shape, size or playback.
// The bundled parent and child both use per-monitor coordinates and can restore
// the original point, even if the child exits before running its OnExit handler.
internal static class LyricLease {
    const string Owner="TideDesktop.Lyrics.Island.v1",Home="TideDesktop.Lyrics.Origin.v2";
    const uint Place=1|4|16|512|1024; // no size, z, activate, owner z or pre-move
    const int VirtualTop=77;
    static nint current,backoff;
    static uint currentPid;
    static long retryAt,started;
    [StructLayout(LayoutKind.Sequential)] struct Box{public int Left,Top,Right,Bottom;}
    [StructLayout(LayoutKind.Sequential)] struct MonitorInfo{public int Size;public Box Bounds,Work;public uint Flags;}
    [DllImport("user32")]static extern bool GetWindowRect(nint h,out Box result);
    [DllImport("user32")]static extern int GetSystemMetrics(int metric);
    [DllImport("user32")]static extern nint MonitorFromRect(ref Box rect,uint flags);
    [DllImport("user32",CharSet=CharSet.Unicode)]static extern bool GetMonitorInfoW(nint monitor,ref MonitorInfo info);
    [DllImport("user32")]static extern bool IsHungAppWindow(nint h);
    [DllImport("user32")]static extern bool SetWindowPos(nint h,nint z,int x,int y,int w,int height,uint flags);
    [DllImport("user32")]static extern uint GetWindowThreadProcessId(nint h,out uint pid);
    [DllImport("user32",CharSet=CharSet.Unicode)]static extern bool SetPropW(nint h,string key,nint value);
    [DllImport("user32",CharSet=CharSet.Unicode)]static extern nint GetPropW(nint h,string key);
    [DllImport("user32",CharSet=CharSet.Unicode)]static extern nint RemovePropW(nint h,string key);
    delegate bool Each(nint h,nint p);
    [DllImport("user32")]static extern bool EnumWindows(Each callback,nint p);
    [DllImport("dwmapi")]static extern int DwmGetWindowAttribute(nint h,int attr,out int val,int size);

    internal static nint SavePoint(int x,int y)=>(nint)~(((long)x<<32)|(uint)y);
    internal static (int X,int Y) ReadPoint(nint saved){
        long p=~(long)saved;
        return ((int)(p>>32),unchecked((int)p));
    }
    internal static int ParkTop(int desktopTop,int height)=>desktopTop-height-8;
    static bool Player(nint h,uint pid){
        if(h==0 || GetWindowThreadProcessId(h,out uint actual)==0 || actual!=pid)return false;
        try{
            using var proc=Process.GetProcessById((int)pid);
            return proc.ProcessName.ToLowerInvariant() is "cloudmusic" or "qqmusic" or "kugou" or "kwmusic";
        }catch{return false;}
    }
    internal static bool Ours(nint h)=>h!=0 && GetPropW(h,Owner)==Environment.ProcessId && GetPropW(h,Home)!=0;
    static bool Parked(nint h)=>GetWindowRect(h,out var r) && r.Bottom<=GetSystemMetrics(VirtualTop);
    internal static bool InUse=>Ours(current) && Parked(current);
    internal static string Mode=>InUse?"parked":"idle";
    static void Restore(nint h,int islandPid){
        if(h==0 || GetPropW(h,Owner)!=islandPid || GetWindowThreadProcessId(h,out uint id)==0 || !Player(h,id))return;
        nint saved=GetPropW(h,Home);
        if(saved!=0 && GetWindowRect(h,out var r)){
            var (x,y)=ReadPoint(saved);
            int w=r.Right-r.Left, height=r.Bottom-r.Top;
            var original=new Box{Left=x,Top=y,Right=x+w,Bottom=y+height};
            // On monitor removal don't restore onto the disconnected display.
            if(MonitorFromRect(ref original,0)==0){
                var info=new MonitorInfo{Size=Marshal.SizeOf<MonitorInfo>()};
                if(GetMonitorInfoW(MonitorFromRect(ref original,2),ref info)){
                    var area=info.Work;
                    x=area.Left+Math.Max(0,(area.Right-area.Left-w)/2);
                    y=Math.Max(area.Top,area.Bottom-height-20);
                }
            }
            if(!SetWindowPos(h,0,x,y,0,0,Place))return;
        }
        RemovePropW(h,Home);RemovePropW(h,Owner);
    }
    internal static void Recover(int islandPid){
        if(islandPid<=0)return;
        EnumWindows((h,_)=>{if(GetPropW(h,Owner)==islandPid)Restore(h,islandPid);return true;},0);
    }
    static void Delay(nint h){backoff=h;retryAt=Environment.TickCount64+15000;}
    internal static void Release(bool lost=false){
        if(current==0)return;
        // Avoid an endless show/hide cycle if the player stops drawing off-screen.
        // A normal break in lyrics after successful handover can resume immediately.
        if(lost && (!InUse || Environment.TickCount64-started<3800))Delay(current);
        Restore(current,Environment.ProcessId);
        current=0;currentPid=0;
    }
    internal static void Restart(){Release();backoff=0;retryAt=0;}
    internal static bool TryAgain(nint h)=>h!=backoff || Environment.TickCount64>=retryAt;
    internal static bool Take(nint h,uint id){
        if(current==h && h!=0 && currentPid==id && InUse)return true;
        Release(current==h && h!=0 && currentPid==id);
        if(h==0 || !TryAgain(h) || !Player(h,id) || IsHungAppWindow(h) || GetPropW(h,Owner)!=0 ||
           !AI_Island.Services.LyricStrip.Match(h,id) || !GetWindowRect(h,out var w) ||
           DwmGetWindowAttribute(h,14,out int state,4)<0 || state!=0 || MonitorFromRect(ref w,0)==0)return false;
        var saved=SavePoint(w.Left,w.Top);
        if(saved==0 || !SetPropW(h,Owner,Environment.ProcessId))return false;
        if(!SetPropW(h,Home,saved)){RemovePropW(h,Owner);return false;}
        current=h;currentPid=id;started=Environment.TickCount64;
        int y=ParkTop(GetSystemMetrics(VirtualTop),w.Bottom-w.Top);
        if(SetWindowPos(h,0,w.Left,y,0,0,Place) && InUse)return true;
        Delay(h);Release();return false;
    }
}

}

namespace AI_Island.Services {
    internal static class LyricStrip {
        [DllImport("user32",CharSet=CharSet.Unicode)]static extern int GetClassNameW(nint h,StringBuilder name,int cap);
        [DllImport("user32",CharSet=CharSet.Unicode)]static extern int GetWindowTextW(nint h,StringBuilder text,int cap);
        [DllImport("user32")]static extern bool IsWindowVisible(nint h);
        [DllImport("user32")]static extern bool IsIconic(nint h);
        [DllImport("user32")]static extern uint GetWindowThreadProcessId(nint h,out uint pid);
        [StructLayout(LayoutKind.Sequential)] struct Box{public int Left,Top,Right,Bottom;}
        [DllImport("user32")]static extern bool GetWindowRect(nint h,out Box result);
        internal static bool Signature(string cls,string title,int width,int height){
            if(width<160 || height<35 || height>560 || width>7680 || width<height*2)return false;
            return cls.Equals("DesktopLyrics",StringComparison.OrdinalIgnoreCase) ||
                cls.Contains("DesktopLyric",StringComparison.OrdinalIgnoreCase) ||
                cls.Contains("DesKLrc",StringComparison.OrdinalIgnoreCase) ||
                title is "歌词" or "桌面歌词" or "歌词秀" or "QQ音乐歌词" or "网易云音乐歌词" ||
                title.Equals("Desktop Lyrics",StringComparison.OrdinalIgnoreCase);
        }
        internal static bool Match(nint h,uint id){
            if(!IsWindowVisible(h) || IsIconic(h) || GetWindowThreadProcessId(h,out uint pid)==0 ||
                pid!=id || !GetWindowRect(h,out var r))return false;
            var cls=new StringBuilder(140);var title=new StringBuilder(140);
            GetClassNameW(h,cls,cls.Capacity);GetWindowTextW(h,title,title.Capacity);
            return Signature(cls.ToString(),title.ToString(),r.Right-r.Left,r.Bottom-r.Top);
        }
    }
}
