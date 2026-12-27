using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;

namespace TideMusic;

// Shared by the island and its supervising dock. A normal close, a timeout and
// loss of the island all use the same restore order. No global animation /
// focus setting is changed. Never overwrite an existing app-owned alpha mask.
internal static class HeartWindow {
    // Only these dedicated desktop players may take a lease. Browsers, helpers
    // and arbitrary SMTC clients must not inherit it from a similar title.
    internal static readonly string[] Players=["cloudmusic","QQMusic","KuGou","KwMusic","SodaMusic",
        "Spotify","AppleMusic","foobar2000","MusicBee","AIMP","MiguMusic","TIDAL","Deezer"];
    const string Owner="TideDesktop.Heart.Owner.1",Corner="TideDesktop.Heart.Origin.1",
        End="TideDesktop.Heart.End.1",Options="TideDesktop.Heart.Options.1",Finished="TideDesktop.Heart.Motion.1";
    const int Ex=-20,MinNoActivate=7;
    const long Layer=0x80000,NoActivate=0x08000000,Mask=Layer|NoActivate;
    [StructLayout(LayoutKind.Sequential)]
    internal struct Placement {
        public int Size,Flags,Mode,MinX,MinY,MaxX,MaxY,Left,Top,Right,Bottom;
    }
    delegate bool Walk(nint h,nint data);
    [DllImport("user32")]static extern bool EnumWindows(Walk cb,nint data);
    [DllImport("user32")]static extern bool IsWindowVisible(nint h);
    [DllImport("user32")]static extern bool IsIconic(nint h);
    [DllImport("user32")]static extern bool IsHungAppWindow(nint h);
    [DllImport("user32")]static extern nint GetForegroundWindow();
    [DllImport("user32")]static extern nint MonitorFromWindow(nint h,uint flags);
    [DllImport("user32")]static extern uint GetWindowThreadProcessId(nint h,out uint pid);
    [DllImport("user32",CharSet=CharSet.Unicode)]static extern int GetClassNameW(nint h,StringBuilder b,int n);
    [DllImport("user32",CharSet=CharSet.Unicode)]static extern nint GetPropW(nint h,string name);
    [DllImport("user32",CharSet=CharSet.Unicode)]static extern bool SetPropW(nint h,string name,nint data);
    [DllImport("user32",CharSet=CharSet.Unicode)]static extern nint RemovePropW(nint h,string name);
    [DllImport("user32")]static extern nint GetWindowLongPtrW(nint h,int index);
    [DllImport("user32",SetLastError=true)]static extern nint SetWindowLongPtrW(nint h,int index,nint value);
    [DllImport("user32")]static extern bool SetLayeredWindowAttributes(nint h,uint key,byte alpha,uint flags);
    [DllImport("user32")]static extern bool GetLayeredWindowAttributes(nint h,out uint key,out byte alpha,out uint flags);
    [DllImport("user32")]internal static extern bool GetWindowPlacement(nint h,ref Placement p);
    [DllImport("user32")]internal static extern bool SetWindowPlacement(nint h,ref Placement p);
    [DllImport("user32")]static extern bool ShowWindow(nint h,int mode);
    [DllImport("dwmapi")]static extern int DwmFlush();

    internal static bool IsInternalMotion(nint h,uint at){
        if(GetPropW(h,Owner)!=0)return true;
        // The shell may deliver the minimize event just after cleanup.
        nint ended=GetPropW(h,Finished);
        return ended!=0 && unchecked((int)((uint)ended-at)) is >=0 and <=250;
    }
    static async Task ClearMotion(nint h,nint time){
        await Task.Delay(300).ConfigureAwait(false);
        if(GetPropW(h,Finished)==time)RemovePropW(h,Finished);
    }
    static void ReleaseTags(nint h){
        RemovePropW(h,Corner);RemovePropW(h,End);RemovePropW(h,Options);RemovePropW(h,Owner);
    }
    static bool Masked(nint h,byte opacity)=>
        ((long)GetWindowLongPtrW(h,Ex)&Mask)==Mask &&
        GetLayeredWindowAttributes(h,out _,out byte actual,out var mode) && (mode&2)!=0 && actual==opacity;
    internal static bool Active(nint h)=>GetPropW(h,Owner)==Environment.ProcessId && Masked(h,1);
    internal static bool Covered(nint h)=>GetPropW(h,Owner)==Environment.ProcessId &&
        IsIconic(h) && ((long)GetWindowLongPtrW(h,Ex)&NoActivate)!=0;
    internal static bool Available(nint h,bool inPlace=false)=>IsIconic(h) && IsWindowVisible(h) &&
        ((long)GetWindowLongPtrW(h,Ex)&(inPlace?NoActivate:Mask))==0 && GetPropW(h,Owner)==0;
    internal static bool Known(nint h,uint id,string? expected=null){
        if(h==0 || id==0 || GetWindowThreadProcessId(h,out var actual)==0 || actual!=id)return false;
        try{
            using var p=Process.GetProcessById(checked((int)id));
            string name=p.ProcessName;
            if((expected!=null && !name.Equals(expected,StringComparison.OrdinalIgnoreCase)) ||
               !Array.Exists(Players,x=>x.Equals(name,StringComparison.OrdinalIgnoreCase)))return false;
            var cls=new StringBuilder(96);
            if(GetClassNameW(h,cls,cls.Capacity)<=0 || cls.ToString()=="#32770")return false;
            return !name.Equals("cloudmusic",StringComparison.OrdinalIgnoreCase) || cls.ToString()=="OrpheusBrowserHost";
        }catch{return false;}
    }
    internal static bool Begin(nint h,Placement p,bool inPlace){
        long style=GetWindowLongPtrW(h,Ex);
        if(!Available(h,inPlace))return false;
        var top=TideLyrics.LyricLease.SavePoint(p.Left,p.Top);
        var bottom=TideLyrics.LyricLease.SavePoint(p.Right,p.Bottom);
        if(top==0 || bottom==0 || !SetPropW(h,Owner,Environment.ProcessId))return false;
        if(!SetPropW(h,Corner,top) || !SetPropW(h,End,bottom) || !SetPropW(h,Options,1|(p.Flags&2)|(inPlace?8:0))){
            ReleaseTags(h);return false;
        }
        if(!IsIconic(h) || GetWindowLongPtrW(h,Ex)!=style){ReleaseTags(h);return false;}
        bool applied=false;
        try{
            // A normal top-level player can have no extended styles. Zero
            // is also the return value for a successful change in that case.
            // In-place means no show or move, even at cleanup. Some providers
            // reject WS_EX_LAYERED but support a direct semantic Toggle.
            if(SetWindowLongPtrW(h,Ex,(nint)(style|(inPlace?NoActivate:Mask)))==0 && Marshal.GetLastWin32Error()!=0)return false;
            applied=inPlace?Covered(h):SetLayeredWindowAttributes(h,0,0,2) && Masked(h,0);
            return applied;
        }finally{
            if(!applied){Unmask(h,inPlace);ReleaseTags(h);}
        }
    }
    // At alpha zero user32 cannot resolve ChildWindowFromPointEx. Permit hit
    // testing only after the entire surface is beyond all monitor bounds.
    internal static bool EnableOffscreenRead(nint h)=>GetPropW(h,Owner)==Environment.ProcessId &&
        !IsIconic(h) && GetForegroundWindow()!=h && MonitorFromWindow(h,0)==0 && Masked(h,0) &&
        SetLayeredWindowAttributes(h,0,1,2) && Active(h);

    static void Unmask(nint h,bool inPlace){
        long style=GetWindowLongPtrW(h,Ex);
        long ours=inPlace?NoActivate:Mask;
        if((style&ours)!=0)SetWindowLongPtrW(h,Ex,(nint)(style&~ours));
        // A rare failed style restore must not leave an invisible player.
        if(!inPlace && ((long)GetWindowLongPtrW(h,Ex)&Layer)!=0)SetLayeredWindowAttributes(h,0,255,2);
    }
    internal static void Finish(nint h,int island,Placement saved,bool stayedMinimized=false){
        if(GetPropW(h,Owner)!=island)return;
        try{
            if(!IsWindowVisible(h))return;
            if(stayedMinimized)return;
            if(GetForegroundWindow()==h && MonitorFromWindow(h,0)!=0 && !IsIconic(h))return;
            SetLayeredWindowAttributes(h,0,0,2);
            // SW_SHOWMINNOACTIVE in SetWindowPlacement alone first moves a
            // normal window ON SCREEN. Minimize it where it is, THEN write the
            // saved normal rectangle while the player is already iconic.
            bool hung=IsHungAppWindow(h);
            if(!hung && !IsIconic(h))ShowWindow(h,MinNoActivate);
            saved.Mode=MinNoActivate;
            if(hung)saved.Flags|=4;
            if(!SetWindowPlacement(h,ref saved) && !hung && !IsIconic(h))ShowWindow(h,MinNoActivate);
            if(!hung)DwmFlush();
        }finally{
            if(GetPropW(h,Owner)==island){
                Unmask(h,stayedMinimized);
                nint time=(nint)(0x100000000L|(uint)Environment.TickCount64);
                if(SetPropW(h,Finished,time))_=ClearMotion(h,time);
                ReleaseTags(h);
            }
        }
    }
    // The parent can still undo the temporary layer if the child is killed.
    internal static void Recover(int island){
        if(island<=0)return;
        EnumWindows((h,_)=>{
            if(GetPropW(h,Owner)!=island || GetWindowThreadProcessId(h,out var id)==0)return true;
            try{
                if(!Known(h,id))return true;
                nint a=GetPropW(h,Corner),b=GetPropW(h,End),flags=GetPropW(h,Options);
                if(a==0 || b==0 || flags==0){ReleaseTags(h);return true;}
                var saved=new Placement{Size=Marshal.SizeOf<Placement>()};
                GetWindowPlacement(h,ref saved);
                (saved.Left,saved.Top)=TideLyrics.LyricLease.ReadPoint(a);
                (saved.Right,saved.Bottom)=TideLyrics.LyricLease.ReadPoint(b);
                saved.Flags=(int)flags&2;
                Finish(h,island,saved,((int)flags&8)!=0);
            }catch(ArgumentException){}catch(InvalidOperationException){}
            return true;
        },0);
    }
}
