using System.Diagnostics;
using System.Runtime.InteropServices;
using AI_Island.Native;
using AI_Island.Views;

namespace AI_Island.Services;

// Incoming dock events only carry a window, its owning process, and a percentage.
// Never take a path, executable, URI or window title from the pipe.
internal static class DockBubbleSignals {
    static readonly Dictionary<uint,long> flashes=[];
    static readonly Dictionary<string,long> native=new(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<nint,(uint Pid,int Step,long At)> progress=[];
    [DllImport("user32.dll")]static extern bool ShowWindowAsync(nint h,uint cmd);
    static bool Valid(nint h,uint pid)=>h!=0 && pid!=0 && pid!=Environment.ProcessId &&
        Win32.IsWindowVisible(h) && Win32.GetWindowThreadProcessId(h,out uint actual)!=0 && actual==pid;
    static void Activate(nint h,uint pid){
        if(!Valid(h,pid))return;
        if(Win32.IsIconic(h))ShowWindowAsync(h,9);
        Win32.SetForegroundWindow(h);
    }
    static string Label(string name)=>name.ToLowerInvariant() switch{
        "chatgpt" or "codex" or "openai.codex" or "openai.chatgpt-desktop"=>"ChatGPT",
        "workbuddyai-app" or "workbuddy"=>"WorkBuddy",
        "weixin" or "wechat"=>"微信","qq" or "qqnt" or "tim"=>"QQ",
        "msedge"=>"Microsoft Edge","chrome"=>"Chrome","firefox"=>"Firefox","quark"=>"夸克",
        "discord"=>"Discord","telegram"=>"Telegram","slack"=>"Slack","feishu" or "lark"=>"飞书",
        "dingtalk"=>"钉钉","ms-teams" or "teams"=>"Microsoft Teams","outlook" or "olk"=>"Outlook",
        "explorer"=>"资源管理器","steam"=>"Steam","idman"=>"IDM","thunder"=>"迅雷",
        "winword"=>"Word","excel"=>"Excel","wps"=>"WPS","code"=>"VS Code",
        "cloudmusic" or "neteasecloudmusic"=>MusicNotices.Source,
        "applicationframehost"=>"Windows 应用",_=>name
    };
    internal static string Sender(string name,string id){
        if(!string.IsNullOrWhiteSpace(name))return ImMonitorService.Clip(name.Trim(),48);
        if(id.StartsWith("OpenAI.Codex_",StringComparison.OrdinalIgnoreCase) ||
           id.StartsWith("OpenAI.ChatGPT-Desktop_",StringComparison.OrdinalIgnoreCase))return "ChatGPT";
        string category=TideNotices.BannerLease.Category(id);
        return category.Length>0?category:"Windows 通知";
    }
    internal static void Toast(string label,string body,string id,int eventId){
        if(id.StartsWith("Microsoft.SecHealthUI_",StringComparison.OrdinalIgnoreCase) ||
           id.StartsWith("Microsoft.Windows.SecHealthUI_",StringComparison.OrdinalIgnoreCase) ||
           id.Equals("Windows.SystemToast.SecurityAndMaintenance",StringComparison.OrdinalIgnoreCase)){
            PostToast(label,new("toast",label,body,"\uEA18",SuiteLink.NotificationCenter,Duration:8500,Alert:true){EventId=eventId});
            return;
        }
        string glyph=TideNotices.BannerLease.Category(id) switch{
            "AI 助手"=>"\uE945","即时消息" or "协作"=>"\uE8BD","浏览器"=>"\uE774",
            "影音社交"=>"\uE8D6","文件工具"=>"\uE8B7","游戏"=>"\uE7FC","开发工具"=>"\uE943",_=>"\uE715"
        };
        PostToast(label,new("toast",label,body,glyph,SuiteLink.NotificationCenter){EventId=eventId});
    }
    internal static void PostToast(string label,Bubble card){
        if(native.Count>=96)native.Remove(native.MinBy(x=>x.Value).Key);
        native[Label(label)]=Environment.TickCount64;
        MsgPopupWindow.RemoveKey("flash:"+Label(label));
        MsgPopupWindow.Post(card);
    }
    internal static void Receive(string value){
        var parts=value.Split(':');
        if(parts.Length is not (3 or 4) || !long.TryParse(parts[1],out var raw) ||
            !uint.TryParse(parts[2],out uint pid))return;
        nint h=(nint)raw;
        if(!Valid(h,pid))return;
        long now=Environment.TickCount64;
        if(parts[0]=="flash" && parts.Length==3 && SuiteLink.Flashes){
            if(flashes.TryGetValue(pid,out var prev) && now-prev<9000)return;
            if(flashes.Count>=96)flashes.Remove(flashes.MinBy(x=>x.Value).Key);
            flashes[pid]=now;
            Flash(h,pid,now);return;
        }
        if(!SuiteLink.Tasks || parts.Length!=4 || parts[0]!="progress" ||
           !int.TryParse(parts[3],out int pct) || pct is <0 or >100)return;
        string key=$"progress:{h}:{pid}";
        int step=pct/25;
        if(progress.TryGetValue(h,out var previous) && previous.Pid==pid && previous.Step==step &&
           now-previous.At<30000 && (pct==100 || !MsgPopupWindow.HasKey(key)))return;
        if(progress.Count>=96)progress.Remove(progress.MinBy(x=>x.Value.At).Key);
        progress[h]=(pid,step,now);
        try{
            using var p=Process.GetProcessById((int)pid);
            string label=Label(p.ProcessName);
            string what=label=="资源管理器"?"文件传输":"下载";
            MsgPopupWindow.Post(new("progress",label,pct==100?what+"完成":$"{what}进度   {pct}%",
                pct==100?"\uE73E":"\uE896",()=>Activate(h,pid),key,3100,pct/100d));
        }catch{}
    }
    static async void Flash(nint h,uint pid,long at){
        try{
            using var p=Process.GetProcessById((int)pid);
            string label=Label(p.ProcessName);
            if(label is "AI-Island" or "TideDock" or "TideDock.Settings" or "ShellExperienceHost" ||
               (SuiteLink.Messages && label is ("微信" or "QQ")) ||
               (SuiteLink.Agents && p.ProcessName.Equals("Codex",StringComparison.OrdinalIgnoreCase)))return;
            await Task.Delay(SuiteLink.Toasts?1600:300);
            if(!SuiteLink.Flashes || App.ShuttingDown || !Valid(h,pid) || Win32.GetForegroundWindow()==h ||
               (native.TryGetValue(label,out long seen) && seen>=at-4000))return;
            MsgPopupWindow.Post(new("flash",label,"有新动态，点击切换到应用。","\uE7F4",()=>Activate(h,pid),"flash:"+label,4000));
        }catch{}
    }
}
