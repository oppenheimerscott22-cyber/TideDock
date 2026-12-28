using AI_Island.Native;
using AI_Island.Views;
using Microsoft.Win32;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace AI_Island.Services;

// One entry point for NetEase Windows toasts and the client's separate notification windows.
// Neither feature dismisses Windows notifications, moves the player or opens a supplied URI.
internal static class MusicNotices
{
    internal const string Source="网易云音乐";
    internal static bool Matches(string display,string appId,string first){
        string name=display.Trim().Replace(" ","").ToLowerInvariant();
        string id=Path.GetFileName(appId.Trim()).ToLowerInvariant();
        return name is "网易云音乐" or "neteasecloudmusic" or "cloudmusic" ||
            id is "cloudmusic.exe" or "cloudmusic" or "netease.cloudmusic" or "neteasecloudmusic" ||
            (name.Length==0 && id.Length==0 && first.Trim()==Source);
    }
    internal static Bubble? Format(string[] lines,bool custom){
        var content=lines.Select(s=>ImMonitorService.Clip(s.Trim(),300)).Where(s=>s.Length>0 &&
            s is not (Source or "NetEase Cloud Music" or "查看" or "关闭" or "立即查看" or "去听听" or "×" or "知道了"))
            .Distinct().Take(5).ToArray();
        string body=string.Join(" · ",content);
        string text=Regex.Replace(body,@"\s+","");
        string category=text switch{
            _ when text.Contains("每日推荐") || text.Contains("每日歌曲推荐") || text.Contains("每日30首") ||
                text.Contains("每日为你推荐") || text.Contains("日推已") || text.Contains("每日歌单")=>"每日推荐",
            _ when text.Contains("新歌发布") || text.Contains("新歌上线") || text.Contains("新专辑") ||
                text.Contains("新歌速递") || text.Contains("新歌提醒")=>"新歌动态",
            _ when text.Contains("播客更新") || text.Contains("电台更新") || text.Contains("订阅更新") ||
                text.Contains("歌单更新") || text.Contains("关注的歌手")=>"订阅动态",
            _ when text.Contains("私信") || text.Contains("评论了") || text.Contains("点赞了") ||
                text.Contains("赞了你") || text.Contains("回复了") || text.Contains("关注了你")=>"互动消息",
            _ when text.Contains("为你推荐") || text.Contains("猜你喜欢") || text.Contains("推荐歌单")=>"音乐推荐",
            _=>""
        };
        // A custom tray hover, lyric or transport window is not an incoming message.
        if(custom && (category=="" || text.Contains('�')))return null;
        if(category!="" && content.Length>1 && content[0]==category)body=string.Join(" · ",content.Skip(1));
        string title=category==""?Source:Source+" · "+category;
        return new("toast",title,body==""?"收到一条新通知":ImMonitorService.Clip(body,300),"\uE8D6",Open);
    }
    // Only short-lived fingerprints on the UI thread, no notification history.
    static readonly Dictionary<int,long> recent=[];
    internal static bool Accept(Bubble card,long now){
        var key=card.Title==Source+" · 每日推荐"?card.Title:card.Title+
            Regex.Replace(card.Body,@"[\s\p{P}·]","");
        int id=StringComparer.OrdinalIgnoreCase.GetHashCode(key);
        if(recent.TryGetValue(id,out long prev) && now-prev<12000)return false;
        if(recent.Count>=32)recent.Remove(recent.MinBy(p=>p.Value).Key);
        recent[id]=now;
        return true;
    }
    internal static void Deliver(string[] lines,long at,bool custom){
        if(!SuiteLink.Toasts || at<Interlocked.Read(ref SuiteLink.ToastSince))return;
        var card=Format(lines,custom);
        if(card==null)return;
        System.Windows.Application.Current?.Dispatcher.InvokeAsync(()=>{
            if(!App.ShuttingDown && SuiteLink.Toasts && at>=Interlocked.Read(ref SuiteLink.ToastSince) &&
                Accept(card,Environment.TickCount64))DockBubbleSignals.PostToast(Source,card);
        });
    }

    static string Class(nint h){
        var buf=new StringBuilder(100);
        Win32.GetClassNameW(h,buf,buf.Capacity);return buf.ToString();
    }
    static HashSet<uint> PlayerIds(){
        var ids=new HashSet<uint>();
        foreach(var p in Process.GetProcessesByName("cloudmusic")){
            using(p)ids.Add((uint)p.Id);
        }
        return ids;
    }
    static void Open(){
        try{
            nint main=0;
            var ids=PlayerIds();
            Win32.EnumWindows((h,_)=>{
                Win32.GetWindowThreadProcessId(h,out uint pid);
                if(ids.Contains(pid) && Class(h)=="OrpheusBrowserHost" && Win32.IsWindowVisible(h))main=h;
                return main==0;
            },0);
            if(main!=0){
                if(Win32.IsIconic(main))Win32.ShowWindow(main,9);
                if(Win32.SetForegroundWindow(main))return;
            }
            foreach(var hive in new[]{Registry.CurrentUser,Registry.LocalMachine}){
                using var key=hive.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths\cloudmusic.exe");
                if(key?.GetValue("") is not string raw)continue;
                string path=raw.Trim('"');
                if(Path.GetFileName(path).Equals("cloudmusic.exe",StringComparison.OrdinalIgnoreCase) &&
                    Path.IsPathFullyQualified(path) && File.Exists(path)){
                    using var opened=Process.Start(new ProcessStartInfo(path){UseShellExecute=true});return;
                }
            }
        }catch(Exception){}
        SuiteLink.NotificationCenter();
    }

    internal static bool PopupClass(string cls)=>cls is "SystemHintWindow" or "NotificationWindow" or
        "NotifyWindow" or "MessageTipWindow" or "ToastWindow" or "OrpheusNotifyWindow" or "PushWindow";
    static bool Candidate(nint h,uint owner){
        if(!Win32.IsWindowVisible(h) || Win32.IsIconic(h) || !Win32.GetWindowRect(h,out var rect) ||
           Win32.GetWindowThreadProcessId(h,out var pid)==0 || pid!=owner || !PopupClass(Class(h)))return false;
        double scale=Math.Max(1,Win32.GetDpiForWindow(h)/96d);
        double w=(rect.Right-rect.Left)/scale,height=(rect.Bottom-rect.Top)/scale;
        return w is >=125 and <=560 && height is >=55 and <=410 && Win32.IsCornerNotification(h,rect,scale);
    }
    // Independent of IM/cloud recognition. Scan only *new*, dedicated, visible corner
    // popups of the desktop player. A disabled or re-enabled feed never replays history.
    internal static async Task Watch(){
        HashSet<(nint H,uint Pid)> shown=[];
        long generation=0;
        while(!App.ShuttingDown){
            int delay=3200;
            try{
                if(SuiteLink.Toasts){
                    long enabled=Interlocked.Read(ref SuiteLink.ToastSince);
                    var ids=PlayerIds();
                    HashSet<(nint H,uint Pid)> visible=[];
                    if(ids.Count!=0){
                        delay=700;
                        Win32.EnumWindows((h,_)=>{
                            Win32.GetWindowThreadProcessId(h,out uint pid);
                            if(ids.Contains(pid) && Candidate(h,pid))visible.Add((h,pid));
                            return true;
                        },0);
                    }
                    var fresh=visible.Except(shown).Take(4).ToArray();
                    shown=visible;
                    bool initial=generation!=enabled;generation=enabled;
                    if(!initial && fresh.Length>0){
                        await Task.Delay(200);
                        foreach(var (h,pid) in fresh){
                            if(!SuiteLink.Toasts || enabled!=Interlocked.Read(ref SuiteLink.ToastSince))break;
                            if(!Candidate(h,pid) || WindowCapture.Capture(h) is not {} frame)continue;
                            string? text=await LocalOcrService.ReadAsync(frame.data,frame.w,frame.h);
                            if(!string.IsNullOrWhiteSpace(text))Deliver(text.Split('\n'),enabled,true);
                        }
                    }
                }else{generation=0;shown.Clear();}
            }catch(Exception){/* A transient popup may disappear between enumeration and capture. */}
            await Task.Delay(delay);
        }
    }
}
