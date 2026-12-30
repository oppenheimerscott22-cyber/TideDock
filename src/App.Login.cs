using System.Diagnostics;
using System.Runtime.InteropServices;

namespace TideDock;

internal sealed partial class App {
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]
    static extern nint FindWindowW(string cls,string? name);
    static void WaitForShell(){
        // The login trigger can precede Explorer. Wait only for our desktop,
        // not for network availability, tray apps or an arbitrary startup delay.
        long start=Environment.TickCount64;
        while(FindWindowW("Shell_TrayWnd",null)==0 && Environment.TickCount64-start<15000)
            Thread.Sleep(100);
        Log($"login shell wait={Environment.TickCount64-start}ms");
    }
    static void LogStartup(string stage){
        try{
            using var process=Process.GetCurrentProcess();
            var ms=(DateTime.UtcNow-process.StartTime.ToUniversalTime()).TotalMilliseconds;
            Log($"startup {stage} elapsed={ms:0}ms");
        }catch(System.ComponentModel.Win32Exception){}
    }
#if TIDE_DEVELOPMENT
    // The local developer channel optionally uses a per-user task instead of Run.
    // Do not create tasks here or touch another install's startup configuration.
    static bool? LoginTask(bool? enable,string executable){
        try{
            using var user=System.Security.Principal.WindowsIdentity.GetCurrent();
            dynamic scheduler=Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service",true)!)!;
            scheduler.Connect();
            dynamic root=scheduler.GetFolder("\\");
            dynamic task=root.GetTask("TideDock.Logon."+user.User!.Value);
            dynamic actions=task.Definition.Actions;
            if(actions.Count!=1)return null;
            dynamic action=actions.Item(1);
            if(action.Type!=0 || (string)action.Arguments!="--login" ||
               !string.Equals((string)action.Path,executable,StringComparison.OrdinalIgnoreCase))return null;
            if(enable.HasValue)task.Enabled=enable.Value;
            return (bool)task.Enabled;
        }catch(FileNotFoundException){return null;}
        catch(COMException ex) when(ex.HResult==unchecked((int)0x80070002)){return null;}
        catch(Exception ex) when(!enable.HasValue){Log("login query "+ex.GetType().Name);return null;}
    }
#endif
}
