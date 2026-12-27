using System.Runtime.InteropServices;
using TideDock.Services;

namespace TideDock.Native;

// Short-lived STA job. The native view and all PIDLs stay in their creating apartment.
internal sealed class DesktopIconView {
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    delegate int Plan(nint rows,int count,int autoArrange,int dx,int dy);
    [DllImport("TideLayout.dll",ExactSpelling=true)]
    static extern int TideDesktopIcons(Plan visitor,int apply);
    internal readonly Dictionary<string,IconPoint> Points=new();
    internal int StepX,StepY,Changed;
    internal bool Automatic,GridChanged,Hidden;

    // A new, unrecognised icon stays where Explorer put it. Propagate conflicts so
    // that no other icon is pushed into that cell. Cyclic permutations are valid.
    internal static Dictionary<string,IconPoint> Targets(Dictionary<string,IconPoint> current,
        Dictionary<string,IconPoint> saved,ScreenProfile profile,int dx,int dy){
        Dictionary<string,IconPoint> moves=new();
        var occupied=new HashSet<IconPoint>();
        var unique=new HashSet<IconPoint>();
        foreach(var (id,at) in current){
            if(saved.TryGetValue(id,out var goal) && at!=goal && profile.Inside(goal,dx,dy) && unique.Add(goal))
                moves[id]=goal;
            else occupied.Add(at);
        }
        var byGoal=moves.ToDictionary(p=>p.Value,p=>p.Key);
        var blocked=new Queue<IconPoint>(occupied);
        while(blocked.TryDequeue(out var at)){
            if(byGoal.Remove(at,out string? key) && moves.Remove(key))blocked.Enqueue(current[key]);
        }
        return moves;
    }

    internal static DesktopIconView Run(ScreenProfile screen,LayoutSnapshot? restore,Func<bool> valid){
        DesktopIconView result=new();
        if(!valid())throw new OperationCanceledException();
        if(!ShellAdapter.IconsVisible()){result.Hidden=true;return result;}
        Exception? failure=null;
        int PlanRows(nint data,int count,int automatic,int dx,int dy){
            try{
                if(data==0 || count is <1 or >8192 || !valid())return -1;
                result.Automatic=automatic!=0;result.StepX=dx;result.StepY=dy;
                var rows=new Dictionary<string,nint>();
                for(int i=0;i<count;i++){
                    nint p=data+i*(IntPtr.Size+8);
                    var name=Marshal.PtrToStringUni(Marshal.ReadIntPtr(p));
                    if(string.IsNullOrEmpty(name))return -1;
                    string key=ScreenProfile.Token(name);
                    if(!rows.TryAdd(key,p))return -1;
                    result.Points.Add(key,new(Marshal.ReadInt32(p,IntPtr.Size),Marshal.ReadInt32(p,IntPtr.Size+4)));
                }
                if(result.Automatic || restore==null || restore.Icons.Count==0)return 0;
                if(restore.StepX!=dx || restore.StepY!=dy){result.GridChanged=true;return 0;}
                var moves=Targets(result.Points,restore.Icons,screen,dx,dy);
                if(moves.Count==0)return 0;
                foreach(var (key,goal) in moves){
                    var ptr=rows[key];
                    Marshal.WriteInt32(ptr,IntPtr.Size,goal.X);
                    Marshal.WriteInt32(ptr,IntPtr.Size+4,goal.Y);
                }
                if(!valid() || !screen.Matches(Desk.List()) || !ShellAdapter.IconsVisible() ||
                   ScreenProfile.Identify(Desk.List()).Key!=screen.Key)return -1;
                result.Changed=moves.Count;
                return 1;
            }catch(Exception ex){failure=ex;return -1;}
        }
        int hr=TideDesktopIcons(PlanRows,restore==null?0:1);
        if(failure!=null)throw failure;
        if(hr!=0)throw new COMException("Desktop shell view unavailable",hr);
        return result;
    }
    internal static Task<DesktopIconView> Query(ScreenProfile screen,LayoutSnapshot? restore,Func<bool> valid){
        var promise=new TaskCompletionSource<DesktopIconView>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread=new Thread(()=>{
            try{promise.TrySetResult(Run(screen,restore,valid));}
            catch(Exception e){promise.TrySetException(e);}
        }){IsBackground=true,Name="Tide · desktop layout"};
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return promise.Task;
    }
}
