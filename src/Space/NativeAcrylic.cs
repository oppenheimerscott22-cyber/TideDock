using System.Runtime.InteropServices;
using Windows.UI;
using System.Diagnostics;
using System.Windows.Threading;
using static TideDock.Native.Win32;





namespace TideDock.Space;

// Normal Acrylic (not AcrylicBase). Parameter curve: DeskBox 1.6.5,
// Services/WidgetMaterialVisualCalculator.cs. The ink is a separate WPF layer.
internal readonly record struct AcrylicProfile(bool Light,double Opacity,double Intensity) {
    double Strength=>.08+.92*Math.Clamp(Opacity,0,1);
    public float Tint=>(float)(Strength*(Light?.02+.32*Intensity:.04+.38*Intensity));
    public float Luminosity=>(float)(Strength*(Light?.22+.42*Intensity:.16+.40*Intensity));
    public Color Color {
        get{
            var accent=new Windows.UI.ViewManagement.UISettings().GetColorValue(Windows.UI.ViewManagement.UIColorType.Accent);
            bool light=Light;
            byte Mix(byte channel,int dark,int overlay){
                double c=light?255:dark;
                double mixed=Math.Round(c+(channel-c)*(light?.16:.08));
                return (byte)Math.Round(mixed+((light?255:overlay)-mixed)*(light?.08:.04));
            }
            return Windows.UI.Color.FromArgb(255,Mix(accent.R,32,43),Mix(accent.G,34,47),Mix(accent.B,38,54));
        }
    }
}

internal sealed class NativeAcrylic:IDisposable {
    [DllImport("gdi32")]static extern nint CreateRoundRectRgn(int x,int y,int right,int bottom,int w,int h);
    [DllImport("gdi32")]static extern nint CreateRectRgn(int x,int y,int right,int bottom);
    [DllImport("gdi32")]static extern bool DeleteObject(nint obj);
    [DllImport("user32")]static extern int SetWindowRgn(nint h,nint r,bool repaint);
    [DllImport("user32")]static extern bool ShowWindowAsync(nint h,int cmd);
    static Process? peer;
    static int serial;
    static readonly Dictionary<int,NativeAcrylic> requests=new();
    readonly int id=++serial;
    Action? changed;
    internal nint Handle {get;private set;}
    internal bool Ready=>Handle!=0&&peer!=null&&GetWindowThreadProcessId(Handle,out var pid)!=0&&pid==peer.Id;
    static async Task Read(Process p){
        try{
            while(await p.StandardOutput.ReadLineAsync() is {} line){
                var fields=line.Split(' ');
                if(peer!=p||fields.Length!=2||!int.TryParse(fields[0],out int key)||!long.TryParse(fields[1],out long value))continue;
                if(!requests.TryGetValue(key,out var plate))continue;
                plate.Handle=(nint)value;
                plate.changed?.Invoke();
            }
        }catch(Exception e){App.Log("acrylic channel "+e.GetType().Name);}
        finally{
            if(p==peer){
                peer=null;
                foreach(var a in requests.Values.ToArray()){a.Handle=0;a.changed?.Invoke();}
                requests.Clear();
            }
            p.Dispose();
        }
    }
    public void Attach(AcrylicProfile profile,Action refresh){
        var c=profile.Color;
        if(peer==null){
            var file=Path.Combine(Path.GetDirectoryName(typeof(NativeAcrylic).Assembly.Location)!,"Settings","TideDock.Settings.exe");
            peer=Process.Start(new ProcessStartInfo(file,"--space-glass"){UseShellExecute=false,
                RedirectStandardInput=true,RedirectStandardOutput=true,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden})
                ??throw new IOException("acrylic host");
            _=Read(peer);
        }
        changed=refresh;
        requests.Add(id,this);
        peer.StandardInput.WriteLine($"{id} {(profile.Light?1:0)},{Math.Round(profile.Tint*1000000)},{Math.Round(profile.Luminosity*1000000)},{(c.R<<16)|(c.G<<8)|c.B}");
    }
    (int,int,int,int) shape;
    public bool Place(nint front,int x,int y,int w,int h,double radius,int pad){
        if(!Ready)return false;
        int d=(int)Math.Round(radius*2);
        // Crop the physical edge of the backing window, not the foreground
        // or its hit area. The visible region stays at (x,y,w,h) at any DPI.
        if(shape!=(w,h,d,pad)){
            var r=d<=1?CreateRectRgn(pad,pad,w+pad,h+pad):
                CreateRoundRectRgn(pad,pad,w+pad+1,h+pad+1,d,d);
            if(r==0)return false;
            if(SetWindowRgn(Handle,r,true)==0){DeleteObject(r);return false;}
            shape=(w,h,d,pad);
        }
        return SetWindowPos(Handle,front,x-pad,y-pad,w+2*pad,h+2*pad,SWP_NOACTIVATE|0x40|0x4000);
    }
    public void Hide(){if(Ready)ShowWindowAsync(Handle,0);}
    public void Dispose(){
        Hide();changed=null;
        if(!requests.Remove(id)||peer==null)return;
        try{peer.StandardInput.WriteLine(id);}catch(IOException){}
        if(requests.Count==0)Idle(peer,serial);
    }
    static async void Idle(Process p,int expected){
        await Task.Delay(3500);
        if(peer!=p||expected!=serial||requests.Count!=0)return;
        peer=null;try{p.StandardInput.Close();}catch(IOException){}
    }
}
