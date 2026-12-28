using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Microsoft.Win32;

namespace TideNotices;

// One sender at a time, never the master notifications switch. The suite and
// its child share recovery so a crashed island cannot strand a silent desktop.
internal sealed class BannerLease(RegistryKey user)
{
    const string Senders=@"Software\Microsoft\Windows\CurrentVersion\Notifications\Settings";
    const string Ledger=@"Software\TideDock\BannerLease.v1";
    const string Banner="ShowBanner",Owner=":owner";
    const int Missing=-1;
    readonly HashSet<string> manual=new(StringComparer.OrdinalIgnoreCase);

    const string Generated="NotifyIconGeneratedAumid_";
    static bool IsTrayId(string id)=>id.StartsWith(Generated,StringComparison.OrdinalIgnoreCase) &&
        ulong.TryParse(id.AsSpan(Generated.Length),System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture,out _);

    // A legacy tray sender can have a numeric AUMID. Match that exact tray
    // registration, never the icon tooltip, notification text or a live window.
    internal static string Resolve(RegistryKey user,string id){
        if(!IsTrayId(id))return id;
        using var icon=user.OpenSubKey(@"Control Panel\NotifyIconSettings\"+id[Generated.Length..]);
        if(icon?.GetValue("ExecutablePath",null,RegistryValueOptions.DoNotExpandEnvironmentNames) is not string path)return "";
        string exe=System.IO.Path.GetFileName(path);
        if(!exe.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))return "";
        return exe[..^4].ToLowerInvariant() switch{
            "chatgpt" or "claude" or "codex" or "weixin" or "wechat" or "qq" or "tim" or
            "thunder" or "qqmusic" or "cloudmusic" or "spotify" or "steam" or "telegram" or
            "discord" or "slack" or "dingtalk" or "feishu" or "wxwork" or "quark" or
            "zoom" or "teams" or "onedrive" or "outlook" or "baidunetdisk"=>exe[..^4],
            "ollama app"=>"Ollama","copilotapp"=>"Microsoft.Copilot","m365copilot"=>"Microsoft.M365Copilot",
            "workbuddy" or "workbuddy-app"=>"WorkBuddy.WorkBuddy",
            "workbuddyai" or "workbuddyai-app"=>"WorkBuddy.WorkBuddyAI",
            "doubaowork"=>"DoubaoWork.ChatApp","antigravity"=>"electron.app.Antigravity",
            "geminiapplauncher"=>"com.google.gemini.windows","kimi"=>"com.moonshot.kimichat",
            "qqlive"=>"腾讯视频","wemeetapp"=>"腾讯会议","douyin_tray"=>"抖音",
            "wpscloudsvr"=>"WPS","baidunetdiskunite"=>"BaiduNetdisk",_=>""
        };
    }
    // A sender can have many templates. Keep security, clocks, calls from
    // system components, opaque tray IDs and unrecognised senders native.
    internal static string Category(string id){
        if(string.IsNullOrWhiteSpace(id) || id.Length>256 || id.IndexOfAny(['\\','/',':','\0'])>=0)return "";
        string key=id.ToLowerInvariant();
        int bang=key.IndexOf('!');
        int publisher=bang>0?key.LastIndexOf('_',bang):-1;
        if(publisher>0)key=key[..publisher];
        if(key.StartsWith("chrome.",StringComparison.Ordinal) ||
           key.StartsWith("msedge.",StringComparison.Ordinal) ||
           key.StartsWith("quark._crx_",StringComparison.Ordinal) ||
           key.StartsWith("firefoxtoast-",StringComparison.Ordinal))return "浏览器";
        if(key.StartsWith("quarkclouddrive_",StringComparison.Ordinal))return "文件工具";
        return key switch {
            "openai.codex" or "openai.chatgpt-desktop" or "openai.chatgpt" or "chatgpt" or "codex" or
            "workbuddy.workbuddy" or "workbuddy.workbuddyai" or "com.google.gemini.windows" or
            "com.moonshot.kimichat" or "com.anthropic.claudefordesktop" or "claude" or
            "electron.app.antigravity" or "bytedance.traecn" or "bytedance.trae" or "electron.app.zcode" or
            "com.bytedance.doubao" or "doubaowork.chatapp" or "com.bytedance.coze" or
            "microsoft.copilot" or "microsoft.m365copilot" or "ollama" or "com.todesktop.230313mzl4w4u92"=>"AI 助手",
            "qq" or "qqnt" or "qq.exe" or "tim" or "tim.exe" or "tencent.qq" or "tencent.tim" or
            "wechat" or "wechat.exe" or "weixin" or "weixin.exe" or "tencent.weixin" or "tencent.wechat" or
            "tencent.wechatwindows" or "tencent.wechatdesktop" or "tencent.wechatforwindows" or
            "telegram" or "telegramdesktop" or "telegrammessengerllp.telegramdesktop" or "telegram.desktop" or
            "com.squirrel.discord.discord" or "discord" or "5319275a.whatsappdesktop" or
            "org.whispersystems.signal-desktop" or "line" or "microsoft.yourphone"=>"即时消息",
            "slack" or "teams" or "com.squirrel.slack.slack" or "slacktechnologies.slack" or "msteams" or "microsoftteams" or
            "com.squirrel.teams.teams" or "com.bytedance.feishu" or "com.bytedance.lark" or "feishu" or
            "lark" or "dingtalk" or "alibaba.dingtalk" or "wxwork" or "tencent.wxwork" or
            "腾讯会议" or "zoom.us" or "zoom" or "notion.id" or "com.squirrel.notion.notion"=>"协作",
            "microsoft.outlookforwindows" or "microsoft.office.outlook.exe.15" or "outlook" or
            "microsoft.windowscommunicationsapps" or "microsoft.todos" or "thunderbird" or
            "microsoft.office.onenote" or "microsoft.microsoftofficehub" or "wps" or "kingsoft.wps" or "kingsoft.office.kprometheus"=>"邮件办公",
            "chrome" or "msedge" or "firefox" or "brave" or "opera" or "com.operasoftware.opera" or
            "microsoft.microsoftedge" or "vivaldi" or "quark"=>"浏览器",
            "cloudmusic" or "cloudmusic.exe" or "netease.cloudmusic" or "neteasecloudmusic" or
            "qqmusic" or "tencent.qqmusic" or "spotify" or "spotifyab.spotifymusic" or
            "com.bilibili.bilibilipc" or "com.bytedance.douyin" or "douyin" or "bilibili" or "抖音" or "腾讯视频"=>"影音社交",
            "microsoft.skydrive.desktop" or "microsoft.onedrivesync" or "microsoft.onedrive" or "onedrive" or
            "megalimited.megasync" or "dropbox" or "baidunetdisk" or "thunder" or "xunlei.thunder" or
            "microsoft.screensketch" or "deskbox.deskbox"=>"文件工具",
            "microsoft.visualstudiocode" or "microsoft.visualstudiocode.insiders" or "code" or
            "com.squirrel.githubdesktop.githubdesktop" or "docker.dockerforwindows.settings" or
            "githubdesktop" or "com.microsoft.vscode"=>"开发工具",
            "valve.steam.client" or "steam" or "epicgameslauncher" or "microsoft.gamingapp" or
            "com.epicgames.launcher" or "microsoft.xboxapp"=>"游戏",
            _=>""
        };
    }

    static string Alias(string id){
        var app=id.Split('!')[0];
        int split=app.LastIndexOf('_');
        if(id.Contains('!') && split>0)app=app[..split];
        return app.ToLowerInvariant() switch{
            "openai.codex"=>"ChatGPT / Codex","openai.chatgpt-desktop"=>"ChatGPT",
            "workbuddy.workbuddy"=>"WorkBuddy","workbuddy.workbuddyai"=>"WorkBuddy AI",
            "electron.app.antigravity"=>"Antigravity","bytedance.traecn"=>"TRAE CN",
            "com.google.gemini.windows"=>"Gemini","com.moonshot.kimichat"=>"Kimi",
            "doubaowork.chatapp"=>"豆包工作","com.bilibili.bilibilipc"=>"哔哩哔哩",
            "microsoft.yourphone"=>"手机连接","microsoft.skydrive.desktop"=>"OneDrive",
            "microsoft.microsoftofficehub"=>"Microsoft 365","deskbox.deskbox"=>"DeskBox",
            "docker.dockerforwindows.settings"=>"Docker Desktop","megalimited.megasync"=>"MEGA",
            "microsoft.screensketch"=>"截图工具","kingsoft.office.kprometheus"=>"WPS",
            _ when app.StartsWith("quarkclouddrive_",StringComparison.OrdinalIgnoreCase)=>"夸克网盘",
            _ when Category(id)=="浏览器"=>app.Split('.','-')[0],
            _=>app
        };
    }
    // Read only active leases on demand. No message history or titles in Settings.
    internal static string Summary(RegistryKey user){
        using var journal=user.OpenSubKey(Ledger);
        using var apps=user.OpenSubKey(Senders);
        if(journal==null || apps==null)return "";
        var grouped=new SortedDictionary<string,List<string>>();
        foreach(string id in journal.GetValueNames()){
            string resolved=Resolve(user,id);
            string group=Category(resolved);
            if(group.Length==0)continue;
            using var app=apps.OpenSubKey(id);
            if(app?.GetValue(Banner) is not 0)continue;
            if(!grouped.TryGetValue(group,out var labels))grouped[group]=labels=[];
            labels.Add(Alias(resolved));
        }
        return string.Join("\n",grouped.Select(e=>e.Key+"　"+string.Join("、",e.Value.Distinct().Order())));
    }

    // Don't overwrite an explicit opt-out, a recipient that drops its history,
    // priority notifications, or a sender that has not posted a notification.
    static bool Eligible(RegistryKey app)=>
        app.GetValue("LastNotificationAddedTime") is long and >0 &&
        app.GetValue("Enabled",1) is 1 && app.GetValue("ShowInActionCenter",1) is 1 &&
        app.GetValue("AllowUrgentNotifications",0) is 0;

    static bool Restore(RegistryKey apps,RegistryKey journal,string id){
        if((Category(id)=="" && !IsTrayId(id)) || journal.GetValue(id) is not int prior || prior is not (1 or Missing))return false;
        using var app=apps.OpenSubKey(id,true);
        // The user may have changed the switch or uninstalled the sender.
        if(app!=null && app.GetValue(Banner) is 0){
            if(prior==Missing)app.DeleteValue(Banner,false);
            else app.SetValue(Banner,1,RegistryValueKind.DWord);
        }
        journal.DeleteValue(id,false);
        return true;
    }
    internal int Refresh(){
        using var apps=user.OpenSubKey(Senders);
        if(apps==null)return 0;
        using var journal=user.CreateSubKey(Ledger,true);
        if(journal.GetValue(Owner) is int other){
            if(other!=Environment.ProcessId)return 0;
        }else journal.SetValue(Owner,Environment.ProcessId,RegistryValueKind.DWord);
        int count=0;
        foreach(string id in apps.GetSubKeyNames()){
            if(manual.Contains(id))continue;
            try{
                if(Category(Resolve(user,id))==""){
                    if(IsTrayId(id) && journal.GetValue(id)!=null)Restore(apps,journal,id);
                    continue;
                }
                using var app=apps.OpenSubKey(id,true);
                if(app==null)continue;
                var value=app.GetValue(Banner);
                if(journal.GetValue(id)!=null){
                    if(value is not 0){
                        manual.Add(id);
                        journal.DeleteValue(id,false);
                    }else if(!Eligible(app))Restore(apps,journal,id);
                    else count++;
                    continue;
                }
                if(value is not (null or 1) || !Eligible(app))continue;
                // Journal first. Never create a missing Windows sender key.
                journal.SetValue(id,value??Missing,RegistryValueKind.DWord);
                app.SetValue(Banner,0,RegistryValueKind.DWord);
                if(app.GetValue(Banner) is 0)count++;
            }catch(Exception e) when(e is System.IO.IOException or UnauthorizedAccessException or System.Security.SecurityException){}
        }
        return count;
    }
    // A zero pid is startup recovery only. Do not reclaim another live session.
    internal static bool Recover(int pid)=>RestoreOwned(Registry.CurrentUser,pid);
    internal static bool RestoreOwned(RegistryKey user,int pid){
        try{
            using var journal=user.OpenSubKey(Ledger,true);
            if(journal==null || journal.GetValue(Owner) is not int owner)return true;
            if(pid!=0 && owner!=pid)return false;
            if(pid==0 && owner!=Environment.ProcessId){
                try{using var process=Process.GetProcessById(owner);if(!process.HasExited)return false;}
                catch(ArgumentException){}
            }
            using var apps=user.OpenSubKey(Senders);
            if(apps==null)return false;
            foreach(var id in journal.GetValueNames()){
                if(id==Owner)continue;
                try{Restore(apps,journal,id);}catch(Exception){/* retain for the next recovery */}
            }
            if(journal.ValueCount!=1)return false;
            journal.DeleteValue(Owner,false);
            return true;
        }catch(Exception){return false;}
    }
}
