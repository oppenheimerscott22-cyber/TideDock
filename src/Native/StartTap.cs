using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace TideDock.Native;

// Only keep a two-key bit mask and a possible solo tap. Non-Win keys cancel
// the gesture: never translate, buffer or log any input. The real Win-down
// passes straight through so shortcuts and holding Win still work.
internal sealed class StartTap : IDisposable {
    internal sealed class Gesture {
        int held;
        bool solo;
        internal void Cancel(){solo=false;}
        internal void Reset(){held=0;solo=false;}
        internal bool Step(int key,bool up,bool modified){
            int bit=key==0x5b?1:key==0x5c?2:0;
            if(bit==0){Cancel();return false;}
            if(!up){
                if((held&bit)==0)solo=held==0&&!modified;
                held|=bit;
                return false;
            }
            bool tap=held==bit&&solo&&!modified;
            held&=~bit;solo=false;
            return tap;
        }
    }

    [StructLayout(LayoutKind.Explicit,Size=40)]
    struct Input {
        [FieldOffset(0)] public uint Kind;
        [FieldOffset(8)] public ushort Key;
        [FieldOffset(12)] public uint Flags;
    }
    delegate nint Callback(int code,nint msg,nint data);
    [DllImport("user32.dll",SetLastError=true)]static extern nint SetWindowsHookExW(int id,Callback fn,nint module,uint tid);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]static extern nint GetModuleHandle(string? name);
    [DllImport("user32.dll")]static extern nint CallNextHookEx(nint hook,int code,nint msg,nint data);
    [DllImport("user32.dll")]static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")]static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")]static extern uint SendInput(uint n,Input[] input,int size);
    readonly Gesture gesture=new();
    readonly Action toggle;
    readonly Dispatcher ui;
    readonly Callback onKey;
    volatile Dispatcher? pump;
    volatile bool closing,enabled;
    internal bool Enabled {set=>enabled=value;}
    internal bool Attached=>pump!=null&&!closing;
    internal StartTap(Dispatcher ui,Action toggle){
        this.ui=ui;this.toggle=toggle;onKey=Key;
        new Thread(Run){Name="TideDock.StartTap",IsBackground=true}.Start();
    }
    void Run(){
        var dispatcher=Dispatcher.CurrentDispatcher;
        var hook=SetWindowsHookExW(13,onKey,GetModuleHandle(null),0);
        if(hook==0){App.Log("Start tap unavailable: "+Marshal.GetLastWin32Error());return;}
        try{
            pump=dispatcher;
            if(!closing)Dispatcher.Run();
        }finally{pump=null;UnhookWindowsHookEx(hook);GC.KeepAlive(onKey);}
    }
    static bool Down(int key)=>GetAsyncKeyState(key)<0;
    nint Key(int code,nint msg,nint data){
        nint Next()=>CallNextHookEx(0,code,msg,data);
        if(code<0 || closing)return Next();
        try{
            if(!enabled){gesture.Reset();return Next();}
            int key=Marshal.ReadInt32(data);
            if(key is not (0x5b or 0x5c)){gesture.Cancel();return Next();}
            int flags=Marshal.ReadInt32(data,8);
            if((flags&0x10)!=0){gesture.Cancel();return Next();} // synthetic or accessibility shortcut
            bool up=(flags&0x80)!=0;
            if(!up&&!Down(key)&&!Down(key==0x5b?0x5c:0x5b))gesture.Reset();
            if(!gesture.Step(key,up,Down(16)||Down(17)||Down(18)||Down(1)||Down(2)||Down(4)))return Next();
            // Keep the up event paired with its down. Insert the unassigned
            // menu mask before releasing Win, never swallow a failed release.
            Input[] sequence=[new(){Kind=1,Key=0xe8},new(){Kind=1,Key=0xe8,Flags=2},
                              new(){Kind=1,Key=(ushort)key,Flags=3}];
            if(SendInput(3,sequence,40)!=3)return Next();
            ui.BeginInvoke(DispatcherPriority.Input,toggle);
            return 1;
        }catch{return Next();}
    }
    public void Dispose(){
        closing=true;enabled=false;
        pump?.BeginInvokeShutdown(DispatcherPriority.Send);
    }
}
