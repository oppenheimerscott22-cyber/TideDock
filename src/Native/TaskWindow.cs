using System.Runtime.InteropServices;
using static TideDock.Native.Win32;

namespace TideDock.Native;

internal static class TaskWindow
{
    const uint SW_MINIMIZE=6, WM_SYSCOMMAND=0x0112;
    const int SC_RESTORE=0xF120, SC_MINIMIZE=0xF020, ERROR_ACCESS_DENIED=5;
    [DllImport("user32.dll",SetLastError=true)] static extern bool ShowWindowAsync(nint h,uint command);
    [DllImport("user32.dll",SetLastError=true)] static extern bool PostMessageW(nint h,uint msg,nint w,nint l);

    // Preview and menu selections activate only. A second dock click on the
    // foreground window minimizes it. Never launch a second copy on failure.
    internal static WindowCue.Kind? Switch(nint target,bool toggle){
        if(!IsWindowVisible(target))return null;
        if(ModalRecovery.Reveal(target))return null;
        bool restore=IsIconic(target);
        if(!restore && (!toggle || GetForegroundWindow()!=target)){
            SetForegroundWindow(target);
            return null;
        }

        // Some elevated windows reject ShowWindowAsync but handle the ordinary
        // system-menu commands. Send just one request, never both on success.
        if(!ShowWindowAsync(target,restore?SW_RESTORE:SW_MINIMIZE)){
            int error=Marshal.GetLastPInvokeError();
            if(error!=ERROR_ACCESS_DENIED || !IsWindowVisible(target) || IsIconic(target)!=restore ||
               !PostMessageW(target,WM_SYSCOMMAND,restore?SC_RESTORE:SC_MINIMIZE,0)){
                App.Log("window state request failed: "+error);
                return null;
            }
        }
        if(restore)SetForegroundWindow(target);
        return restore?WindowCue.Kind.Restore:WindowCue.Kind.Minimize;
    }
}
