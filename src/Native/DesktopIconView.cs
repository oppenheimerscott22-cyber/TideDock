using System.Runtime.InteropServices;
using TideDock.Services;
using static TideDock.Native.Win32;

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
    // Explorer may reject a partial last grid row even when the entire visible
    // icon and its label fit. Use the exact grid point one row below the drop;
    // don't approximate the grid origin or change spacing for the whole desktop.
    internal static bool Fits(RECT item,RECT side,POINT end,int dy)=>
        dy>0 && item.Left>=side.Left && item.Right<=side.Right &&
        end.X>=item.Left && end.X<item.Right && end.Y>=side.Top && end.Y<side.Bottom &&
        item.Top<item.Bottom && item.Bottom<=side.Top && item.Top+dy<=end.Y &&
        item.Bottom+dy>side.Top && item.Bottom+dy<=side.Bottom && item.Bottom+2*dy>side.Bottom;

    internal static bool Lower(RECT view,RECT item,RECT side,POINT end,Func<bool> valid){
        bool moved=false;
        int Place(nint data,int count,int automatic,int dx,int dy){
            if(data==0 || count is <1 or >8192 || automatic!=0 || dx<=0 || !Fits(item,side,end,dy))return 0;
            nint at=0;
            int stride=IntPtr.Size+8;
            for(int i=0;i<count;i++){
                var pt=data+i*stride+IntPtr.Size;
                int x=Marshal.ReadInt32(pt)+view.Left,y=Marshal.ReadInt32(pt,4)+view.Top;
                if(x<item.Left || x>=item.Right || Math.Abs(y-item.Top)>dy/5)continue;
                if(at!=0)return 0;
                at=pt;
            }
            if(at==0)return 0;
            int goalX=Marshal.ReadInt32(at),goalY=Marshal.ReadInt32(at,4)+dy;
            for(int i=0;i<count;i++){
                var pt=data+i*stride+IntPtr.Size;
                if(pt!=at && Math.Abs(Marshal.ReadInt32(pt)-goalX)<dx &&
                   Math.Abs(Marshal.ReadInt32(pt,4)-goalY)<dy)return 0;
            }
            if(!valid())return 0;
            Marshal.WriteInt32(at,4,goalY);
            moved=true;
            return 1;
        }
        return TideDesktopIcons(Place,1)==0 && moved;
    }
    internal static Task<DesktopIconView> Query(ScreenProfile screen,LayoutSnapshot? restore,Func<bool> valid)=>
        OnDesktop(()=>Run(screen,restore,valid));
    internal static Task<T> OnDesktop<T>(Func<T> work){
        var promise=new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread=new Thread(()=>{
            try{promise.TrySetResult(work());}
            catch(Exception e){promise.TrySetException(e);}
        }){IsBackground=true,Name="Tide · desktop layout"};
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return promise.Task;
    }
}
