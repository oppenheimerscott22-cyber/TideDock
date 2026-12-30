using Microsoft.Win32.SafeHandles;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Forms=System.Windows.Forms;
using static TideDock.Native.Win32;

namespace TideDock.Views;

// Bind the command to the process owning this window, never a name or a process tree.
internal sealed record TaskEndTarget(nint Window,int Pid,long Created,string Name)
{
    [DllImport("user32.dll")] static extern bool IsHungAppWindow(nint hwnd);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int MessageBoxW(nint owner,string body,string title,uint flags);
    [DllImport("kernel32.dll")] static extern SafeProcessHandle OpenProcess(uint access,bool inherit,int pid);
    [DllImport("kernel32.dll")] static extern bool IsProcessCritical(SafeProcessHandle process,out bool critical);
    [DllImport("kernel32.dll")] static extern bool GetProcessTimes(SafeProcessHandle process,out long start,out long exit,out long kernel,out long user);
    [DllImport("kernel32.dll")] static extern bool TerminateProcess(SafeProcessHandle process,uint code);

    static readonly HashSet<string> Protected=new(StringComparer.OrdinalIgnoreCase){
        "explorer","TideDock","TideGuard","AI-Island","dwm","csrss","winlogon","svchost",
        "ShellExperienceHost","StartMenuExperienceHost","ApplicationFrameHost","sihost","lsass","services"
    };
    internal static TaskEndTarget? Capture(nint window){
        if(GetWindowThreadProcessId(window,out uint id)==0 || id<=4 || id>int.MaxValue || id==Environment.ProcessId)return null;
        try{
            using var handle=OpenProcess(0x1000,false,(int)id);
            if(handle.IsInvalid || !IsProcessCritical(handle,out bool critical) || critical ||
                !GetProcessTimes(handle,out long start,out _,out _,out _))return null;
            using var process=Process.GetProcessById((int)id);
            using var self=Process.GetCurrentProcess();
            string name=process.ProcessName;
            if(process.SessionId!=self.SessionId || Protected.Contains(name) || string.IsNullOrEmpty(name))return null;
            return new(window,(int)id,start,name);
        }catch(Exception e) when(e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception){return null;}
    }
    internal bool End(){
        using var handle=OpenProcess(0x1001,false,Pid);
        return !handle.IsInvalid && GetProcessTimes(handle,out long start,out _,out _,out _) && start==Created &&
            Capture(Window)==this && TerminateProcess(handle,1);
    }
    void Confirm(){
        if(MessageBoxW(0,$"强制结束 {Name}.exe（PID {Pid}）？\n\n该进程的所有窗口都会关闭，未保存的内容将丢失。","潮汐坞 · 强制结束任务",0x40134)!=6)return;
        if(!End())MessageBoxW(0,"窗口已变化、程序已退出或权限不足。请重新右键查看。","未结束任务",0x40030);
    }
    internal static void AddActions(Forms.ContextMenuStrip menu,nint[] windows){
        var targets=new Dictionary<int,(TaskEndTarget Target,int Index,bool Hung)>();
        for(int i=0;i<windows.Length;i++){
            if(Capture(windows[i]) is not {} target)continue;
            bool hung=IsHungAppWindow(target.Window);
            if(!targets.TryGetValue(target.Pid,out var old) || (hung && !old.Hung))targets[target.Pid]=(target,i+1,hung);
        }
        foreach(var (target,index,hung) in targets.Values){
            string label="强制结束任务"+(targets.Count>1?$" · 窗口 {index}":"")+(hung?"（未响应）":"");
            menu.Items.Add(label,null,(_,_)=>target.Confirm());
        }
    }
}
