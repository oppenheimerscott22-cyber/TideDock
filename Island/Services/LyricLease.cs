using System;
using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text;

namespace TideLyrics {

// The only windows eligible for replacement are dedicated player lyric strips
// for which the island already has a readable line. Never minimise the player.
// Restoration data lives on the HWND itself; destroying the HWND clears the lease.
internal static class LyricLease {
    const string Owner="TideDesktop.Lyrics.Island.v1";
    const string Clip="TideDesktop.Lyrics.Region.v1";
    const string Hidden="TideDesktop.Lyrics.Hidden.v1";
    const uint Preserve=1|2|4|16|512; // no move, resize, z changes or activation
    const int Cloak=13,Cloaked=14;
    static nint current;
    static uint currentPid;
    static nint avoidCloak,avoidHide,unavailable;
    internal static string Mode=>current==0?"idle":GetPropW(current,Hidden)!=0?"hidden":GetPropW(current,Clip)!=0?"clipped":"cloak";
    internal static bool Ours(nint h)=>GetPropW(h,Owner)==Environment.ProcessId && GetPropW(h,Hidden)!=0;
    const int Limit=256*1024;
    static string Buffer(int pid)=>@"Local\TideDesktop.Lyrics.Outline."+pid;
    // Only the original outline, not the window contents, is shared with the
    // parent so that it can restore even a shaped player after a child crash.
    internal static MemoryMappedFile? Protect(int pid){
        try{return MemoryMappedFile.CreateNew(Buffer(pid),Limit+16);}
        catch(Exception){return null;}
    }
    [StructLayout(LayoutKind.Sequential)] struct Box{public int Left,Top,Right,Bottom;}
    [DllImport("user32")]static extern bool GetWindowRect(nint h,out Box result);
    [DllImport("user32")]static extern bool IsWindowVisible(nint h);
    [DllImport("user32")]static extern bool IsHungAppWindow(nint h);
    [DllImport("user32")]static extern bool SetWindowPos(nint h,nint z,int x,int y,int w,int height,uint flags);
    [DllImport("user32")]static extern uint GetWindowThreadProcessId(nint h,out uint pid);
    [DllImport("user32")]static extern int GetWindowRgn(nint h,nint r);
    [DllImport("user32")]static extern int SetWindowRgn(nint h,nint r,bool update);
    [DllImport("gdi32")]static extern nint CreateRectRgn(int x1,int y1,int x2,int y2);
    [DllImport("gdi32")]static extern int GetRgnBox(nint r,out Box bounds);
    [DllImport("gdi32")]static extern uint GetRegionData(nint r,uint length,byte[]? buffer);
    [DllImport("gdi32")]static extern nint ExtCreateRegion(nint transform,uint length,byte[] buffer);
    [DllImport("gdi32")]static extern bool DeleteObject(nint h);
    [DllImport("dwmapi")]static extern int DwmFlush();
    [DllImport("user32",CharSet=CharSet.Unicode)]static extern bool SetPropW(nint h,string key,nint value);
    [DllImport("user32",CharSet=CharSet.Unicode)]static extern nint GetPropW(nint h,string key);
    [DllImport("user32",CharSet=CharSet.Unicode)]static extern nint RemovePropW(nint h,string key);
    delegate bool Each(nint h,nint p);
    [DllImport("user32")]static extern bool EnumWindows(Each callback,nint p);
    [DllImport("dwmapi")]static extern int DwmSetWindowAttribute(nint h,int attr,ref int val,int size);
    [DllImport("dwmapi")]static extern int DwmGetWindowAttribute(nint h,int attr,out int val,int size);
    static bool Player(nint h,uint pid){
        if(h==0 || GetWindowThreadProcessId(h,out uint actual)==0 || actual!=pid)return false;
        try{
            using var proc=Process.GetProcessById((int)pid);
            return proc.ProcessName.ToLowerInvariant() is "cloudmusic" or "qqmusic" or "kugou" or "kwmusic";
        }catch{return false;}
    }
    static bool Mask(nint h,bool hidden){
        int value=hidden?1:0;
        if(DwmSetWindowAttribute(h,Cloak,ref value,4)<0)return false;
        DwmFlush();
        return DwmGetWindowAttribute(h,Cloaked,out int state,4)>=0 &&
            ((state & 1)!=0)==hidden;
    }
    // A clipped lyric strip keeps its exact position, title, DPI and playback state.
    // An app-specific outline is eligible only once an exact copy exists.
    static int Shape(nint h){
        nint r=CreateRectRgn(0,0,0,0);
        if(r==0)return -1;
        try{
            int kind=GetWindowRgn(h,r);
            if(kind!=2)return kind;
            return GetWindowRect(h,out var w) && GetRgnBox(r,out var b)==2 && b.Left==0 && b.Top==0 &&
                b.Right==w.Right-w.Left && b.Bottom==w.Bottom-w.Top?2:3;
        }finally{DeleteObject(r);}
    }
    static bool SaveOutline(nint h){
        nint copy=CreateRectRgn(0,0,0,0);
        if(copy==0)return false;
        try{
            if(GetWindowRgn(h,copy)<2)return false;
            uint n=GetRegionData(copy,0,null);
            if(n is <32 or >Limit)return false;
            var bytes=new byte[n];
            if(GetRegionData(copy,n,bytes)!=n)return false;
            using var map=MemoryMappedFile.OpenExisting(Buffer(Environment.ProcessId));
            using var a=map.CreateViewAccessor();
            a.Write(0,(long)h);a.Write(8,n);a.WriteArray(16,bytes,0,(int)n);
            return true;
        }catch(Exception){return false;}
        finally{DeleteObject(copy);}
    }
    static nint Outline(nint h,int pid){
        try{
            using var map=MemoryMappedFile.OpenExisting(Buffer(pid),MemoryMappedFileRights.Read);
            using var a=map.CreateViewAccessor(0,0,MemoryMappedFileAccess.Read);
            int n=a.ReadInt32(8);
            if(a.ReadInt64(0)!=(long)h || n is <32 or >Limit)return 0;
            var bytes=new byte[n];
            if(a.ReadArray(16,bytes,0,n)!=n || BitConverter.ToInt32(bytes,0)!=32 ||
                BitConverter.ToInt32(bytes,4)!=1 || BitConverter.ToUInt32(bytes,8)>(n-32)/16)return 0;
            return ExtCreateRegion(0,(uint)n,bytes);
        }catch(Exception){return 0;}
    }
    static bool Crop(nint h,bool undo,int pid=0){
        if(undo && GetPropW(h,Clip)==1)return SetWindowRgn(h,0,true)!=0;
        nint region=undo?Outline(h,pid):CreateRectRgn(0,0,0,0);
        if(undo && region==0)return SetWindowRgn(h,0,true)!=0;
        if(region==0)return false;
        if(SetWindowRgn(h,region,true)!=0)return true; // Windows now owns this HRGN.
        DeleteObject(region);return false;
    }
    static bool Covered(nint h){
        if(GetPropW(h,Hidden)!=0)return !IsWindowVisible(h);
        if(GetPropW(h,Clip)!=0)return Shape(h)==1;
        return DwmGetWindowAttribute(h,Cloaked,out var attr,4)>=0 && (attr&1)!=0;
    }
    static void Restore(nint h,int islandPid){
        if(h==0 || GetPropW(h,Owner)!=islandPid || GetWindowThreadProcessId(h,out uint id)==0 || !Player(h,id))return;
        if(GetPropW(h,Hidden)!=0){
            if(!IsWindowVisible(h) && !SetWindowPos(h,0,0,0,0,0,Preserve|64))return;
        }else if(GetPropW(h,Clip)!=0){
            if(Covered(h) && !Crop(h,true,islandPid))return;
        }else if(Covered(h) && !Mask(h,false))return;
        RemovePropW(h,Hidden);RemovePropW(h,Clip);RemovePropW(h,Owner);
    }
    // The parent dock also calls this on unexpected child termination.
    internal static void Recover(int islandPid){
        if(islandPid<=0)return;
        EnumWindows((h,_)=>{if(GetPropW(h,Owner)==islandPid)Restore(h,islandPid);return true;},0);
    }
    internal static void Release(bool lost=false){
        if(current==0)return;
        if(lost){
            if(GetPropW(current,Hidden)!=0)avoidHide=current;
            else if(GetPropW(current,Clip)==0)avoidCloak=current;
            else unavailable=current;
        }
        Restore(current,Environment.ProcessId);
        current=0;currentPid=0;
    }
    internal static void Restart(){Release();avoidCloak=avoidHide=unavailable=0;}
    internal static bool TryAgain(nint window)=>unavailable!=window;
    internal static bool InUse=>current!=0 && GetPropW(current,Owner)==Environment.ProcessId && Covered(current);
    internal static bool Take(nint h,uint id){
        if(current==h && h!=0 && currentPid==id && InUse)return true;
        if(current==h && h!=0)unavailable=h;
        Release();
        if(h==0 || h==unavailable || !Player(h,id) || !IsWindowVisible(h) || IsHungAppWindow(h) || GetPropW(h,Owner)!=0 ||
           !AI_Island.Services.LyricStrip.Match(h,id))return false;
        if(DwmGetWindowAttribute(h,Cloaked,out int state,4)<0 || state!=0)return false;
        if(!SetPropW(h,Owner,Environment.ProcessId))return false;
        current=h;currentPid=id;
        if(h!=avoidCloak && Mask(h,true))return true;
        if(Covered(h)){Release();return false;}
        if(h!=avoidHide && SetPropW(h,Hidden,1)){
            if(SetWindowPos(h,0,0,0,0,0,Preserve|128) && !IsWindowVisible(h))return true;
            RemovePropW(h,Hidden);
        }
        int shape=Shape(h);
        if((shape==0 || (shape>=2 && SaveOutline(h))) &&
           SetPropW(h,Clip,shape==0?1:2) && Crop(h,false) && Covered(h))return true;
        unavailable=h;Release();return false;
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
            return cls.Contains("lyric",StringComparison.OrdinalIgnoreCase) ||
                cls.Contains("DesKLrc",StringComparison.OrdinalIgnoreCase) ||
                title.Contains("桌面歌词") || title.Contains("Desktop Lyric",StringComparison.OrdinalIgnoreCase) ||
                title is "歌词" or "歌词秀" or "QQ音乐歌词" or "网易云音乐歌词";
        }
        internal static bool Match(nint h,uint id){
            if((!IsWindowVisible(h) && !TideLyrics.LyricLease.Ours(h)) || IsIconic(h) || GetWindowThreadProcessId(h,out uint pid)==0 ||
                pid!=id || !GetWindowRect(h,out var r))return false;
            var cls=new StringBuilder(140);var title=new StringBuilder(140);
            GetClassNameW(h,cls,cls.Capacity);GetWindowTextW(h,title,title.Capacity);
            return Signature(cls.ToString(),title.ToString(),r.Right-r.Left,r.Bottom-r.Top);
        }
    }
}
