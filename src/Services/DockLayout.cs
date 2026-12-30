using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using static TideDock.Native.Win32;

namespace TideDock.Services;

// All geometry is in physical pixels, including negative virtual desktop coordinates.
// Only the worker enumerates Shell UIA peers. Never call Explorer from a render callback.
internal sealed record DockItem(string Key,string App,Rect Box,int Count,nint[] Windows,double? Progress) {
    public double Center=>Box.Left+Box.Width*.5;
}
internal sealed record DockBar(nint Handle,Rect Bounds,Rect Frame,double Scale,DockItem[] Items,DockItem[] Running,Rect Overflow);
internal static class DockLayout
{
    [DllImport("user32.dll", CharSet=CharSet.Unicode)]static extern nint FindWindowW(string? name,string title);
    internal static bool AntigravityTag(){
        try{
            var h=FindWindowW(null,"AI 岛");
            if(h==0 || !IsWindowVisible(h))return false;
            GetWindowThreadProcessId(h,out var id);
            using var process=Process.GetProcessById((int)id);
            if(!process.ProcessName.Equals("AI-Island",StringComparison.OrdinalIgnoreCase))return false;
            var root=AutomationElement.FromHandle(h);
            var query=new CacheRequest{AutomationElementMode=AutomationElementMode.None};
            query.Add(AutomationElement.NameProperty);
            using(query.Activate()){
                var nodes=root.FindAll(TreeScope.Descendants,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Text));
                foreach(AutomationElement n in nodes){
                    var name=n.Cached.Name;
                    if(name=="Antigravity" || name.StartsWith("Antigravity  ·  ",StringComparison.Ordinal))return true;
                }
            }
        }catch(Exception){ }
        return false;
    }
    [DllImport("user32.dll")] static extern nint GetWindow(nint w,uint cmd);
    [DllImport("user32.dll")] static extern nint MonitorFromWindow(nint w,uint flags);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(nint w,int attr,out int value,int size);
    [DllImport("user32.dll")] static extern nint SetThreadDpiAwarenessContext(nint ctx);
    internal static string Class(nint w){
        StringBuilder b=new(96);GetClassNameW(w,b,b.Capacity);return b.ToString();
    }
    static readonly Regex running=new(@"(?:-|,|，|:|：)\s*(\d+)\s*(?:个运行窗口|个窗口|running windows?|windows? open)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    static readonly Regex percent=new(@"(?<![.\d])(\d{1,3}(?:\.\d+)?)\s*[％%]",RegexOptions.CultureInvariant);
    internal static double? Progress(string? text,bool labelled=false){
        if(string.IsNullOrWhiteSpace(text) || text.Length>512)return null;
        if(!labelled && !text.Contains("下载") && !text.Contains("download",StringComparison.OrdinalIgnoreCase)
            && !text.Contains("正在复制") && !text.Contains("copying",StringComparison.OrdinalIgnoreCase))return null;
        var m=percent.Match(text);
        if(m.Success && double.TryParse(m.Groups[1].Value,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var n) && n>=0 && n<=100)return n/100;
        return null;
    }
    internal static string Canon(string? s) {
        if(string.IsNullOrWhiteSpace(s))return "";
        s=s[(s.LastIndexOf('\\')+1)..].ToLowerInvariant();
        if(s.EndsWith(".exe"))s=s[..^4];
        if(s.Contains("openai.codex") || s is "codex" or "chatgpt")return "codex";
        if(s.Contains("workbuddyai")||s.Contains("workbuddy ai")||s.Contains("workbuddy 国际"))return "workbuddyai";
        if(s.Contains("workbuddy"))return "workbuddy";
        if(s.Contains("antigravity"))return "antigravity";
        if(s is "claude" or "claudecode" or "claude code" || s.Contains("anthropic.claude"))return "claude";
        if(s.StartsWith("microsoft.windowsterminal") || s is "windowsterminal" or "终端")return "terminal";
        if(s is "微信" or "weixin" or "wechat" || s.Contains("tencent.wechat"))return "wechat";
        if(s is "microsoft.windows.explorer" or "文件资源管理器" or "explorer")return "explorer";
        if(IsSettingsId(s))return "systemsettings";
        if(s is "wallpaper engine" or "wallpaperui" or "wallpaper32" or "wallpaper64" or "kristjanskutta.wallpaperengine")return "wallpaper";
        if(s is "msedge" or "microsoft edge")return "msedge";
        if(s is "google chrome" or "chrome")return "chrome";
        if(s is "夸克" or "quark")return "quark";
        if(s is "网易云音乐" or "cloudmusic")return "cloudmusic";
        if(s is "qq音乐" or "qqmusic")return "qqmusic";
        if(s.Contains("spotify"))return "spotify";
        if(s is "unity hub" or "com.unity3d.unityhub")return "unityhub";
        if(s is "wps office" or "kingsoft.office.kprometheus")return "wps";
        if(s.StartsWith("microsoft.autogenerated."))return "";
        if(s.Contains('!'))s=s.Split('_')[0].Split('.').Last();
        return s.Replace(" ","");
    }

    readonly record struct Candidate(nint Hwnd,nint Monitor,string Key,double? Progress);
    internal static bool IsSettingsId(string id)=>string.Equals(id,"windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel",StringComparison.OrdinalIgnoreCase);
    internal static DockBar[] Scan(bool adaptive=true){
        nint previous=SetThreadDpiAwarenessContext(-4);
        try {
            List<nint> bars=new();
            List<Candidate> windows=new();
            Dictionary<uint,string> processes=new();
            EnumWindows((h,_)=>{
                try{
                    if(!IsWindowVisible(h))return true;
                    var cls=Class(h);
                    if(cls is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd"){bars.Add(h);return true;}
                    if(cls is "Progman" or "WorkerW" or "Windows.UI.Core.CoreWindow" or "TaskListThumbnailWnd")return true;
                    long ex=GetWindowLongPtrW(h,-20);
                    if((ex&(WS_EX_TOOLWINDOW|WS_EX_NOACTIVATE))!=0 || ((ex&WS_EX_APPWINDOW)==0 && GetWindow(h,4)!=0))return true;
                    if(GetWindowTextLengthW(h)==0 || (DwmGetWindowAttribute(h,14,out int cloak,4)==0 && cloak!=0))return true;
                    GetWindowThreadProcessId(h,out uint pid);
                    if(pid==0 || pid==Environment.ProcessId)return true;
                    if(!processes.TryGetValue(pid,out var key)){
                        using var proc=Process.GetProcessById((int)pid);
                        processes[pid]=key=Canon(proc.ProcessName);
                    }
                    if(key=="explorer" && cls is not ("CabinetWClass" or "ExploreWClass"))return true;
                    if(key.Length==0)return true;
                    // Retain only the numeric value of explicitly labelled transfers.
                    double? progress=null;
                    if(key is "explorer" or "chrome" or "msedge" or "quark" or "firefox" or "idm" or "idman" or "thunder" or "steam"){
                        char[] title=new char[260];
                        int len=GetWindowTextW(h,title,title.Length);
                        if(len>0)progress=Progress(new string(title,0,len));
                    }
                    windows.Add(new(h,MonitorFromWindow(h,2),key,progress));
                }catch(Exception){ /* a window exited while enumerating */ }
                return true;
            },0);
            List<DockBar> result=new();
            foreach(var bar in bars){
                try{
                    if(!adaptive && Class(bar)!="Shell_TrayWnd")continue;
                    var monitor=MonitorFromWindow(bar,2);
                    if(!GetWindowRect(bar,out var r) || r.Right-r.Left<160 || r.Bottom-r.Top<15)continue;
                    Rect bounds=new(r.Left,r.Top,r.Right-r.Left,r.Bottom-r.Top);
                    var scale=Math.Max(1,GetDpiForWindow(bar)/96d);
                    var root=AutomationElement.FromHandle(bar);
                    var req=new CacheRequest{TreeScope=TreeScope.Element,AutomationElementMode=AutomationElementMode.None};
                    foreach(var prop in new[]{AutomationElement.AutomationIdProperty,AutomationElement.ClassNameProperty,
                            AutomationElement.BoundingRectangleProperty,AutomationElement.NameProperty,AutomationElement.ItemStatusProperty,
                            RangeValuePattern.ValueProperty,RangeValuePattern.MinimumProperty,RangeValuePattern.MaximumProperty})req.Add(prop);
                    AutomationElementCollection peers;
                    using(req.Activate())peers=root.FindAll(TreeScope.Descendants,System.Windows.Automation.Condition.TrueCondition);
                    List<DockItem> buttons=new();
                    Rect frame=bounds,overflow=Rect.Empty;
                    foreach(AutomationElement peer in peers){
                        var c=peer.Cached;
                        var box=c.BoundingRectangle;
                        if(box.IsEmpty || box.Width<3 || box.Height<3 || !bounds.IntersectsWith(box))continue;
                        if(c.AutomationId=="TaskbarFrame"){frame=Rect.Intersect(bounds,box);continue;}
                        if(c.AutomationId=="OverflowButton"){overflow=box;continue;}
                        if(c.AutomationId=="StartButton"){
                            buttons.Add(new("start","start",box,0,[],null));continue;
                        }
                        if(!c.ClassName.Contains("TaskListButton") || !c.AutomationId.StartsWith("Appid:",StringComparison.OrdinalIgnoreCase))continue;
                        string id=c.AutomationId[6..].Trim();
                        var match=running.Match(c.Name);
                        int count=match.Success && int.TryParse(match.Groups[1].Value,out int n)?n:0;
                        var caption=match.Success?c.Name[..match.Index].Trim():c.Name.Replace("已固定","").Trim();
                        var app=Canon(id);var named=Canon(caption);
                        if(app=="" || (!windows.Any(x=>x.Key==app) && windows.Any(x=>x.Key==named)))app=named;
                        var group=windows.Where(x=>x.Key==app && (bars.Count==1 || x.Monitor==monitor)).ToArray();
                        var handles=group.Select(x=>x.Hwnd).ToArray();
                        if(count==0 && !c.Name.Contains("已固定") && !c.Name.Contains("pinned",StringComparison.OrdinalIgnoreCase))count=handles.Length;
                        double? value=Progress(c.ItemStatus,true) ?? Progress(c.Name);
                        if(peer.GetCachedPropertyValue(RangeValuePattern.ValueProperty,true) is double raw &&
                           peer.GetCachedPropertyValue(RangeValuePattern.MinimumProperty,true) is double low &&
                           peer.GetCachedPropertyValue(RangeValuePattern.MaximumProperty,true) is double high &&
                           high>low && raw>=low && raw<=high)value=(raw-low)/(high-low);
                        value??=group.Select(x=>x.Progress).FirstOrDefault(p=>p.HasValue);
                        buttons.Add(new(id,app,box,count,handles,value));
                    }
                    var ordered=buttons.OrderBy(x=>x.Box.Left).ToArray();
                    var apps=ordered.Where(x=>x.Windows.Length>0).DistinctBy(x=>x.App).ToList();
                    foreach(var group in windows.Where(x=>!overflow.IsEmpty && x.Monitor==monitor).GroupBy(x=>x.Key)){
                        if(apps.Any(x=>x.App==group.Key))continue;
                        var handles=group.Select(x=>x.Hwnd).ToArray();
                        apps.Add(new(group.Key,group.Key,Rect.Empty,handles.Length,handles,group.Select(x=>x.Progress).FirstOrDefault(x=>x.HasValue)));
                    }
                    if(ordered.Length>0)result.Add(new(bar,bounds,frame,scale,ordered,apps.ToArray(),overflow));
                }catch(Exception e)when(e is COMException or ElementNotAvailableException or InvalidOperationException or ArgumentException or UnauthorizedAccessException){
                    // Ignore this root only; Explorer may be moving it to another screen.
                }
            }
            return result.ToArray();
        }finally{if(previous!=0)SetThreadDpiAwarenessContext(previous);}
    }
}
