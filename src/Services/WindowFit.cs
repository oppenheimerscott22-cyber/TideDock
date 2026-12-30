using System.Runtime.InteropServices;
using TideDock.Native;
using static TideDock.Native.Win32;

namespace TideDock.Services;

// Session only: no captions, documents or window handles written to disk.
internal sealed class WindowFit {
    [DllImport("user32.dll")] static extern bool IsZoomed(nint h);
    [DllImport("user32.dll")] static extern nint MonitorFromWindow(nint h,uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfoW(nint m,ref Desk.MI mi);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] static extern nint GetWindow(nint h,uint cmd);
    readonly record struct Key(nint Window,uint Pid,string App);
    readonly record struct Sample(Desk Screen,RECT Bounds);
    sealed class History {
        public Sample? Last;
        public readonly Dictionary<string,Sample> Saved=new();
        public int Epoch;
    }
    readonly Dictionary<Key,History> live=new();
    readonly Dictionary<string,History> single=new();
    int epoch;
    string layout="";
    long settle;
    bool enabled;
    internal bool Enabled {
        set{
            if(enabled==value)return;
            enabled=value;live.Clear();single.Clear();layout="";epoch=0;
        }
    }
    internal void Changing()=>settle=Environment.TickCount64+1200;
    internal static RECT Fit(RECT r,RECT from,RECT work,double scale){
        int width=work.Right-work.Left,height=work.Bottom-work.Top;
        double w=(r.Right-r.Left)*scale,h=(r.Bottom-r.Top)*scale;
        double fit=Math.Min(1,Math.Min(width/w,height/h));
        int xsize=Math.Clamp((int)Math.Round(w*fit),1,width);
        int ysize=Math.Clamp((int)Math.Round(h*fit),1,height);
        double cx=((r.Left+r.Right)*.5-from.Left)/(from.Right-from.Left);
        double cy=((r.Top+r.Bottom)*.5-from.Top)/(from.Bottom-from.Top);
        int x=Math.Clamp(work.Left+(int)Math.Round(cx*width-xsize*.5),work.Left,work.Right-xsize);
        int y=Math.Clamp(work.Top+(int)Math.Round(cy*height-ysize*.5),work.Top,work.Bottom-ysize);
        return new RECT{Left=x,Top=y,Right=x+xsize,Bottom=y+ysize};
    }
    internal void Observe(Desk[] screens,IEnumerable<DockApp> apps){
        if(!enabled || screens.Length==0)return;
        string id=string.Join(";",screens.OrderBy(s=>s.X).ThenBy(s=>s.Top)
            .Select(s=>$"{s.X},{s.Top},{s.Right},{s.Bottom},{s.Scale},{s.Primary}"));
        if(layout!=id){
            layout=id;
            if(++epoch>1){Changing();return;}
        }
        if(Environment.TickCount64<settle || GetAsyncKeyState(1)<0)return;
        var seen=new HashSet<Key>();
        foreach(var app in apps.Where(a=>a.Windows.Length>0).GroupBy(a=>a.Id)){
            var handles=app.SelectMany(a=>a.Windows).Distinct().ToArray();
            bool unique=handles.Length==1 && app.Key!="";
            if(!unique)single.Remove(app.Key);
            foreach(var hwnd in handles){
                if(GetWindowThreadProcessId(hwnd,out uint pid)==0 || pid==Environment.ProcessId)continue;
                Key key=new(hwnd,pid,app.Key);
                seen.Add(key);
                if(!live.TryGetValue(key,out var history)){
                    history=unique && single.TryGetValue(app.Key,out var old) && old.Epoch!=epoch
                        ?old:new History{Epoch=epoch};
                    live[key]=history;
                }
                if(unique)single[app.Key]=history;
                if(!IsWindowVisible(hwnd)||IsIconic(hwnd))continue;
                long style=GetWindowLongPtrW(hwnd,-16).ToInt64();
                if(IsZoomed(hwnd)||GetWindow(hwnd,4)!=0 || (style&0x00C40000)!=0x00C40000 ||
                   (GetWindowLongPtrW(hwnd,-20).ToInt64()&WS_EX_TOOLWINDOW)!=0)continue;
                var monitor=MonitorFromWindow(hwnd,2);
                var current=Array.Find(screens,s=>s.Monitor==monitor);
                if(current.Width<=0 || !GetWindowRect(hwnd,out var rect) ||
                   rect.Right-rect.Left<120 || rect.Bottom-rect.Top<80 ||
                   (rect.Left<=current.X && rect.Top<=current.Top && rect.Right>=current.Right && rect.Bottom>=current.Bottom))continue;
                if(history.Epoch!=epoch && history.Last is {} prior){
                    history.Epoch=epoch;
                    bool known=history.Saved.TryGetValue(layout,out var sample);
                    if(!known)sample=prior;
                    var src=sample.Screen;
                    var dest=known?Array.Find(screens,s=>s.X==src.X && s.Top==src.Top):current;
                    Desk.MI mi=new(){Size=Marshal.SizeOf<Desk.MI>()};
                    if(dest.Width<=0 || !GetMonitorInfoW(dest.Monitor,ref mi) ||
                       mi.Work.Right<=mi.Work.Left || mi.Work.Bottom<=mi.Work.Top)continue;
                    RECT from=new(){Left=src.X,Top=src.Top,Right=src.Right,Bottom=src.Bottom};
                    bool unchanged=dest.X==src.X && dest.Top==src.Top && dest.Right==src.Right &&
                        dest.Bottom==src.Bottom && dest.Scale==src.Scale;
                    var goal=unchanged ? sample.Bounds : Fit(sample.Bounds,from,mi.Work,dest.Scale/src.Scale);
                    if(unchanged && (goal.Left<mi.Work.Left-12||goal.Top<mi.Work.Top-12||
                        goal.Right>mi.Work.Right+12||goal.Bottom>mi.Work.Bottom+12))
                        goal=Fit(goal,from,mi.Work,1);
                    if(Math.Abs(goal.Left-rect.Left)>8 || Math.Abs(goal.Top-rect.Top)>8 ||
                       Math.Abs(goal.Right-rect.Right)>8 || Math.Abs(goal.Bottom-rect.Bottom)>8){
                        if(GetWindowThreadProcessId(hwnd,out uint owner)!=0 && owner==pid)
                            SetWindowPos(hwnd,0,goal.Left,goal.Top,goal.Right-goal.Left,goal.Bottom-goal.Top,
                                SWP_NOZORDER|SWP_NOACTIVATE|0x4000);
                        continue;
                    }
                }
                history.Epoch=epoch;
                if(history.Saved.Count>=12 && !history.Saved.ContainsKey(layout))history.Saved.Clear();
                history.Last=history.Saved[layout]=new Sample(current,rect);
            }
        }
        foreach(var key in live.Keys.Where(k=>!seen.Contains(k)).ToArray())live.Remove(key);
        if(single.Count>256)single.Clear();
    }
}
