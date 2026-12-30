using System.Runtime.InteropServices;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Windowing;
using WinRT;
namespace TidePanel;

// One lazy WinUI host, no app content, no persistent service. Only anonymous
// inherited stdin/stdout. Closing the dock or idle timeout closes all targets.
internal static class AcrylicServer {
    [DllImport("dwmapi.dll")]static extern int DwmSetWindowAttribute(nint h,int key,ref int value,int length);
    [DllImport("user32.dll")]static extern nint GetWindowLongPtrW(nint h,int index);
    [DllImport("user32.dll")]static extern nint SetWindowLongPtrW(nint h,int index,nint value);
    [DllImport("user32.dll")]static extern bool SetWindowPos(nint h,nint after,int x,int y,int cx,int cy,uint flags);
    sealed class Slot {
        public readonly DesktopAcrylicController Brush=new();
        public readonly SystemBackdropConfiguration Theme=new(){IsInputActive=true};
        public int Count;
    }
    sealed record Plate(Window Window,ICompositionSupportsSystemBackdrop Target,string Key);
    static readonly Dictionary<int,Plate> windows=new();
    static readonly Dictionary<string,Slot> slots=new();
    static long Create(int id,string key){
        if(!DesktopAcrylicController.IsSupported()||windows.ContainsKey(id)||windows.Count>=48)return 0;
        var p=key.Split(',');
        if(p.Length!=4)return 0;
        if(!slots.TryGetValue(key,out var slot)){
            var c=uint.Parse(p[3]);
            slot=new();
            slot.Theme.Theme=p[0]=="1"?SystemBackdropTheme.Light:SystemBackdropTheme.Dark;
            slot.Brush.SetSystemBackdropConfiguration(slot.Theme);
            slot.Brush.TintColor=Windows.UI.Color.FromArgb(255,(byte)(c>>16),(byte)(c>>8),(byte)c);
            slot.Brush.FallbackColor=slot.Brush.TintColor;
            slot.Brush.TintOpacity=int.Parse(p[1])/1000000f;
            slot.Brush.LuminosityOpacity=int.Parse(p[2])/1000000f;
            slots.Add(key,slot);
        }
        var window=new Window{Title="潮汐栖境 · Acrylic"};
        window.AppWindow.IsShownInSwitchers=false;
        var presenter=(OverlappedPresenter)window.AppWindow.Presenter;
        presenter.IsResizable=presenter.IsMaximizable=presenter.IsMinimizable=false;
        presenter.SetBorderAndTitleBar(false,false);
        var h=WinRT.Interop.WindowNative.GetWindowHandle(window);
        var target=window.As<ICompositionSupportsSystemBackdrop>();
        if(!slot.Brush.AddSystemBackdropTarget(target)){window.Close();return 0;}
        // WinUI can leave WS_DLGFRAME and WS_EX_WINDOWEDGE on the acrylic HWND
        // even with the presenter border off. Refresh its non-client metrics.
        const int frame=0x00C40000,exFrame=0x00060301;
        SetWindowLongPtrW(h,-16,GetWindowLongPtrW(h,-16)&~frame);
        SetWindowLongPtrW(h,-20,(GetWindowLongPtrW(h,-20)|0x080000a0)&~exFrame);
        SetWindowPos(h,0,0,0,0,0,0x37); // FRAMECHANGED | NOMOVE | NOSIZE | NOZORDER | NOACTIVATE
        int none=-2,square=1;
        DwmSetWindowAttribute(h,34,ref none,4);
        DwmSetWindowAttribute(h,33,ref square,4);
        slot.Count++;windows[id]=new(window,target,key);
        return h;
    }
    static void Remove(int id){
        if(!windows.Remove(id,out var w))return;
        var s=slots[w.Key];
        s.Brush.RemoveSystemBackdropTarget(w.Target);
        if(--s.Count==0){slots.Remove(w.Key);s.Brush.Dispose();}
        w.Window.Close();
    }
    public static async void Run(){
        // A hidden anchor keeps the XAML thread alive across rapid card changes.
        var anchor=new Window();
        try{
            using var input=new StreamReader(Console.OpenStandardInput());
            using var output=new StreamWriter(Console.OpenStandardOutput(),new System.Text.UTF8Encoding(false)){AutoFlush=true};
            while(await input.ReadLineAsync() is {} line){
                var parts=line.Split(' ',2);
                if(!int.TryParse(parts[0],out var id))break;
                if(parts.Length==1){Remove(id);continue;}
                long handle=0;
                try{handle=Create(id,parts[1]);}catch(Exception ex){Program.Log(ex);}
                await output.WriteLineAsync($"{id} {handle}");
            }
        }catch(IOException){}
        finally{
            foreach(var id in windows.Keys.ToArray())Remove(id);
            anchor.Close();Application.Current.Exit();
        }
    }
}
