// Event and placement counters only; no audio, screenshots, or window titles.
using System;
using System.Runtime.InteropServices;
using System.Threading;

public sealed class HeartWatch : IDisposable {
    [StructLayout(LayoutKind.Sequential)] struct Box { public int l,t,r,b; }
    [StructLayout(LayoutKind.Sequential)] struct Pos { public int size,flags,mode,mx,my,x,y;public Box normal; }
    [StructLayout(LayoutKind.Sequential)] struct Gui {public int len,flags;public nint active,focus,capture,menu,move,caret;public Box box;}
    [StructLayout(LayoutKind.Sequential)] struct Msg {public nint hwnd;public uint code;public nuint wp;public nint lp;public uint time;public int x,y,priv;}
    delegate void Event(nint hook,uint ev,nint h,int obj,int child,uint thread,uint time);
    delegate bool Walk(nint w,nint param);
    [DllImport("user32")] static extern nint SetWinEventHook(uint lo,uint hi,nint mod,Event cb,uint pid,uint thread,uint flags);
    [DllImport("user32")] static extern bool UnhookWinEvent(nint hook);
    [DllImport("user32")] static extern bool PeekMessageW(out Msg msg,nint w,uint lo,uint hi,uint remove);
    [DllImport("user32")] static extern nint DispatchMessageW(ref Msg msg);
    [DllImport("user32")] static extern bool EnumWindows(Walk fn,nint data);
    [DllImport("user32")] static extern bool GetWindowPlacement(nint h,ref Pos p);
    [DllImport("user32")] static extern nint GetWindowLongPtrW(nint h,int k);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern nint GetPropW(nint h,string key);
    [DllImport("user32")] static extern bool IsIconic(nint h);
    [DllImport("user32")] static extern bool IsWindowVisible(nint h);
    [DllImport("user32")] static extern bool GetLayeredWindowAttributes(nint h,out uint c,out byte a,out uint f);
    [DllImport("user32")] static extern nint MonitorFromWindow(nint h,uint flags);
    [DllImport("user32")] static extern nint GetForegroundWindow();
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(nint h,out uint pid);
    [DllImport("user32")] static extern bool GetGUIThreadInfo(uint tid,ref Gui info);
    static nint Focus(){var g=new Gui{len=Marshal.SizeOf<Gui>()};return GetGUIThreadInfo(0,ref g)?g.focus:0;}
    readonly nint main,style;
    readonly uint pid;
    readonly Pos saved;
    readonly Thread thread;
    readonly ManualResetEventSlim ready=new ManualResetEventSlim();
    volatile bool stop;
    public int Samples,RestoredSamples,Visible,Foreground,FocusEvents,HoverMoves,HoverCommands,OutsideFocus,Hooks,Masked;
    public volatile bool Hover=true;
    bool Own(nint h)=>h!=0 && GetWindowThreadProcessId(h,out var p)!=0 && p==pid;
    bool VisibleOnScreen(nint h)=>IsWindowVisible(h) && !IsIconic(h) && MonitorFromWindow(h,0)!=0 &&
        !(GetLayeredWindowAttributes(h,out _,out var a,out var f) && (f&2)!=0 && a==0);
    public bool Unchanged{
        get{
            var p=new Pos{size=Marshal.SizeOf<Pos>()};
            return Own(main) && IsIconic(main) && GetWindowPlacement(main,ref p) && p.mode==saved.mode &&
                p.flags==saved.flags && p.normal.Equals(saved.normal) && GetWindowLongPtrW(main,-20)==style &&
                GetPropW(main,"TideDesktop.Heart.Owner.1")==0;
        }
    }
    public string Initial=>$"mode={saved.mode} size={saved.normal.r-saved.normal.l}x{saved.normal.b-saved.normal.t} ex={style:X}";
    public HeartWatch(nint h,uint id){
        main=h;pid=id;style=GetWindowLongPtrW(h,-20);
        var pos=new Pos{size=Marshal.SizeOf<Pos>()};
        if(!Own(h) || !IsIconic(h) || !GetWindowPlacement(h,ref pos))throw new Exception("fixture is not minimized");
        saved=pos;
        thread=new Thread(Poll){IsBackground=true};thread.Start();
        if(!ready.Wait(2500))throw new TimeoutException();
    }
    void Poll(){
        Event cb=(_,ev,w,obj,child,tid,stamp)=>{
            if(!Own(w))return;
            if(ev==3)Foreground++;
            if(ev==0x8005)FocusEvents++;
            if(ev==0x8002 && obj==0 && VisibleOnScreen(w))Visible++;
            if(w==main && (ev==0x16 || ev==0x17) && Hover)HoverMoves++;
        };
        var hooks=new[]{SetWinEventHook(3,3,0,cb,0,0,0),SetWinEventHook(0x8005,0x8005,0,cb,0,0,0),
            SetWinEventHook(0x8002,0x8002,0,cb,pid,0,0),SetWinEventHook(0x16,0x17,0,cb,pid,0,0)};
        var fg=GetForegroundWindow();var focus=Focus();
        try{
            foreach(var h in hooks)if(h!=0)Hooks++;
            ready.Set();
            while(!stop){
                while(PeekMessageW(out var m,0,0,0,1))DispatchMessageW(ref m);
                if(!IsIconic(main)){RestoredSamples++;if(Hover)HoverMoves++;}
                if(GetPropW(main,"TideDesktop.Heart.Owner.1")!=0){Masked++;if(Hover)HoverCommands++;}
                var f=GetForegroundWindow();var key=Focus();
                if(fg!=f || key!=focus)OutsideFocus++;
                if(Own(f))Foreground++;
                if(Own(key))FocusEvents++;
                if(VisibleOnScreen(main))Visible++;
                if(++Samples%8==0)EnumWindows((w,_)=>{if(w!=main && Own(w) && VisibleOnScreen(w))Visible++;return true;},0);
                Thread.Sleep(2);
            }
        }finally{foreach(var h in hooks)if(h!=0)UnhookWinEvent(h);GC.KeepAlive(cb);}
    }
    public void Dispose(){stop=true;thread.Join(1800);}
}
