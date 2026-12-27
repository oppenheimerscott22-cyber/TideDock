using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using AI_Island.Native;

namespace AI_Island.Services;

// NetEase 3.1 renders the transport as one Chromium surface with no UIA
// children. The heart moves with title length. Never assume an x coordinate.
internal static class NetEaseBar {
    internal readonly record struct Button(nint Renderer,int X,int Y,bool Liked);
    [StructLayout(LayoutKind.Sequential)]
    struct Point { public int X,Y; }
    [DllImport("user32.dll")] static extern nint ChildWindowFromPointEx(nint window,Point pt,uint flags);
    [DllImport("user32.dll")] static extern bool ScreenToClient(nint window,ref Point pt);
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(nint window);
    [DllImport("user32.dll")] static extern nint SendMessageTimeoutW(nint window,uint message,nint wparam,
        nint lparam,uint flags,uint ms,out nint value);

    static bool Is(nint h,uint pid,string name){
        if(h==0 || !Win32.IsWindowVisible(h) || !IsWindowEnabled(h) ||
           Win32.GetWindowThreadProcessId(h,out var owner)==0 || owner!=pid)return false;
        var cls=new StringBuilder(96);
        return Win32.GetClassNameW(h,cls,cls.Capacity)>0 && cls.ToString()==name;
    }
    static nint Surface(nint h,uint pid,int x,int y,out Point client){
        client=default;
        if(!Is(h,pid,"OrpheusBrowserHost") || Win32.IsIconic(h) || !Win32.GetWindowRect(h,out var r))return 0;
        var screen=new Point{X=r.Left+x,Y=r.Top+y};
        foreach(var cls in new[]{"CefBrowserWindow","Chrome_WidgetWin_0"}){
            client=screen;
            if(!ScreenToClient(h,ref client))return 0;
            h=ChildWindowFromPointEx(h,client,7);
            if(!Is(h,pid,cls))return 0;
        }
        client=screen;
        if(!ScreenToClient(h,ref client) || client.X<0 || client.Y<0 ||
            ChildWindowFromPointEx(h,client,7)!=h)return 0;
        return h;
    }

    internal static bool Supported(nint h,uint pid){
        if(!Is(h,pid,"OrpheusBrowserHost"))return false;
        using var process=Process.GetProcessById(checked((int)pid));
        return process.ProcessName.Equals("cloudmusic",StringComparison.OrdinalIgnoreCase) &&
            process.MainModule?.FileVersionInfo is {FileMajorPart:3,FileMinorPart:1};
    }
    internal static Button? Read(nint h,uint pid){
        if(!Supported(h,pid) || Win32.IsIconic(h) || !Win32.GetWindowRect(h,out var r))return null;
        double scale=Win32.GetDpiForWindow(h)/96d;
        int height=r.Bottom-r.Top;
        if(scale<1 || scale>4 || r.Right-r.Left<740*scale || height<300*scale)return null;
        if(WindowCapture.TransportStrip(h,(int)Math.Ceiling(68*scale)) is not {} buf ||
           buf.w!=r.Right-r.Left || Detect(buf.data,buf.w,buf.h,scale) is not {} heart)return null;
        int y=height-heart.FromBottom;
        var renderer=Surface(h,pid,heart.X,y,out _);
        return renderer==0?null:new(renderer,heart.X,y,heart.Liked);
    }

    // Only invoked on explicit user action. No desktop cursor movement, focus
    // change, global shortcut, or click through to a window above the player.
    internal static bool Activate(nint h,uint pid,Button button){
        if(Surface(h,pid,button.X,button.Y,out var client)!=button.Renderer || button.Renderer==0)return false;
        int point=(client.Y<<16)|(client.X&0xffff);
        var down=SendMessageTimeoutW(button.Renderer,0x201,1,point,0x22,175,out _);
        var up=SendMessageTimeoutW(button.Renderer,0x202,0,point,0x22,175,out _);
        return down!=0 && up!=0;
    }

    // Design-space landmark tests, not a generic red-pixel detector. In
    // particular, an outline with a red popularity badge is NOT a liked song.
    internal static (int X,int FromBottom,bool Liked)? Detect(byte[] b,int w,int rows,double s){
        if(s<1 || s>4 || w<740*s || w>8192 || rows<64*s || rows>320 || b.Length!=w*rows*4)return null;
        int mid=w/2, y=(int)Math.Round(40*s), x=mid;
        int At(double dx,double dy)=>((y-1-(int)Math.Floor(dy*s))*w+x+(int)Math.Floor(dx*s))*4;
        bool Red(int i)=>b[i+2]>=180 && b[i+2]-b[i+1]>92 && b[i+2]-b[i]>65;
        int Delta(int i,int j)=>Math.Max(Math.Abs(b[i]-b[j]),
            Math.Max(Math.Abs(b[i+1]-b[j+1]),Math.Abs(b[i+2]-b[j+2])));
        // Both sides of the main disc plus the flanking previous/next marks.
        foreach(int side in new[]{-1,1}){
            if(!Red(At(side*14,0)) || !Red(At(side*11,12)) || !Red(At(side*11,-12)) ||
               Red(At(side*23,0)) || Delta(At(side*49,0),At(side*38,0))<55 ||
               Delta(At(side*55,0),At(side*38,0))<55)return null;
        }
        int backdrop=0;
        bool Edge(double a,double c){
            int i=At(a,c), step=w*4;
            return Delta(i,backdrop)>54 || Delta(i-4,backdrop)>54 || Delta(i+4,backdrop)>54 ||
                Delta(i-step,backdrop)>54 || Delta(i+step,backdrop)>54;
        }
        int left=-1,right=-1;
        bool liked=false;
        for(x=(int)(128*s);x<Math.Min(520*s,mid-130*s);x++){
            backdrop=At(-14,3);
            if(Delta(At(14,3),backdrop)>16 || Delta(At(0,12),backdrop)>16 ||
               !Edge(0,8.5) || !Edge(-8.5,.5) || !Edge(8.5,.5))continue;
            bool filled=Red(At(0,0));
            bool Inner(double a,double c)=>filled?Red(At(a,c)):Delta(At(a,c),backdrop)<22;
            if(!Inner(0,0) || !Inner(-4,-3) || !Inner(-4,1) || !Inner(4,1) ||
               !Inner(0,4) || !Edge(-8.8,-4) || !Edge(-6,-8) || !Edge(-2,-8) ||
               !Edge(-5,5.5) || !Edge(5,5.5) || !Edge(-2,7.5) || !Edge(2,7.5) ||
               Delta(At(8,7),backdrop)>30 || Delta(At(-8,7),backdrop)>30)continue;
            // The comment bubble immediately to the right has a flat base,
            // two internal strokes, and two curved sides; the count varies.
            if(!Edge(33.5,0) || !Edge(49.5,2) || !Edge(38,7.5) || !Edge(43,7.5) ||
                !Edge(38,-1.5) || !Edge(40,1.5))continue;
            if(left>=0 && (x-left>4*s || liked!=filled))return null;
            if(left<0)left=x;
            right=x;liked=filled;
        }
        if(left<0)return null;
        return ((left+right)/2,y,liked);
    }
}
