using System.Text.Json;
namespace TideDock.Panels;

public sealed partial class DesktopPanel {
    sealed class InboxMap():Dictionary<string,string>(PathOrder){
        public readonly HashSet<string> Deep=new(PathOrder);
    }
    const string ChannelPrefix="收件 · ";
    public static string SpaceInbox=>Path.Combine(Folder(Environment.SpecialFolder.UserProfile),"TideSpace","收件箱");
    static bool IsChannel(string p)=>p!=null&&p.StartsWith(ChannelPrefix,StringComparison.Ordinal)&&p.Length>ChannelPrefix.Length;
    (DateTime Stamp,string[] Bases)? inboxSnapshot;
    readonly object inboxLock=new();
    Dictionary<string,string> PanelInbox(string[] manual,CancellationToken stop){
        var home=workHome;
        if(Directory.Exists(SpaceInbox))manual=[..manual,"潮汐栖境|"+SpaceInbox];
        if(home==null||!File.Exists(IndexName(home)))return ReceiveFolders(manual);
        string[] bases;
        lock(inboxLock){
            stop.ThrowIfCancellationRequested();
            var stamp=File.GetLastWriteTimeUtc(IndexName(home));
            if(inboxSnapshot is {} cached&&cached.Stamp==stamp)bases=cached.Bases;
            else{
                var found=new HashSet<string>(PathOrder);
                foreach(var key in new[]{"Tencent Files","xwechat_files","WeChat Files","WXWork","FileRecv","nt_data"}
                    .Concat(KnownInboxFolders.Select(x=>x.Folder))){
                    QueryNames(home,key,64,stop,f=>{
                        if(f is DirectoryInfo d&&PathOrder.Equals(d.Name,key)&&d.Parent is {} parent&&
                            (d.Attributes&FileAttributes.ReparsePoint)==0){
                            if(key=="nt_data"&&PathOrder.Equals(parent.Name,"nt_qq")&&parent.Parent?.Parent?.Parent is {} top)
                                found.Add(top.FullName);
                            else if(key=="FileRecv"&&parent.Parent?.Parent is {} owner&&PathOrder.Equals(parent.Parent.Name,"Tencent Files"))
                                found.Add(owner.FullName);
                            else if(key is not ("nt_data" or "FileRecv"))found.Add(parent.FullName);
                        }
                        return true;
                    });
                }
                bases=found.ToArray();inboxSnapshot=(stamp,bases);
            }
        }
        return ResolveInbox(manual,bases);
    }
    static (string Name,string Path) ReadInboxSource(string entry){
        int split=entry.IndexOf('|');
        return split>0?(entry[..split],entry[(split+1)..]):("手动添加",entry);
    }
    static readonly (string Folder,string Tag)[] KnownInboxFolders=[
        ("QQ接收文件","QQ"),("QQ接收","QQ"),("微信接收文件","微信"),
        ("BaiduNetdiskDownload","百度网盘"),("迅雷下载","迅雷"),("Telegram Desktop","Telegram"),
        ("DingTalk Files","钉钉"),("DingTalkDownloads","钉钉"),("FeishuDownloads","飞书"),
        ("飞书下载","飞书"),("LarkDownloads","Lark"),("夸克网盘下载","夸克网盘"),
        ("WeCom Files","企业微信"),("TIM Files Download","TIM")];
    IEnumerable<string> InboxNames()=>new[]{"微信","QQ","企业微信","钉钉","飞书","下载","夸克","Edge","Chrome",
        "Firefox","QQ浏览器","Brave","Opera","Vivaldi","Chromium"}
        .Concat(KnownInboxFolders.Select(x=>x.Tag)).Concat(InboxSources.Select(x=>ReadInboxSource(x).Name))
        .Concat(Directory.Exists(SpaceInbox)?new[]{"潮汐栖境"}:Array.Empty<string>()).Distinct(PathOrder);
    static IEnumerable<string> InboxBases(string home,string docs){
        var bases=new HashSet<string>(PathOrder){home,docs,Path.Combine(home,"Documents"),DownloadsFolder(),Path.Combine(home,"Downloads")};
        try{
            if(Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Tencent\WeChat","FileSavePath",null) is string wx
                &&ValidSource(wx))bases.Add(wx);
        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.Security.SecurityException){}
        foreach(var d in DriveInfo.GetDrives().Where(d=>d.DriveType==DriveType.Fixed&&d.IsReady)){
            bases.Add(d.Name);
            foreach(var sub in new[]{"Documents","Downloads","下载","WeChatData","QQData","Tencent","用户文件"})
                bases.Add(Path.Combine(d.Name,sub));
        }
        return bases.Where(p=>!string.IsNullOrEmpty(p)&&!p.StartsWith(@"\\")&&Directory.Exists(p));
    }
    static string? FirefoxInbox(string profile){
        const string start="user_pref(\"browser.download.dir\", ";
        try{
            foreach(var line in File.ReadLines(Path.Combine(profile,"prefs.js")))
                if(line.StartsWith(start,StringComparison.Ordinal)&&line.EndsWith(");",StringComparison.Ordinal))
                    return JsonSerializer.Deserialize<string>(line[start.Length..^2]);
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException){}
        return null;
    }
}
