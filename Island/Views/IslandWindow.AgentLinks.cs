using System.Diagnostics;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using AI_Island.Native;
using AI_Island.Services;
namespace AI_Island.Views;

public partial class IslandWindow
{
    [DllImport("user32.dll")] static extern bool IsIconic(nint h);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(nint h,int cmd);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint h,out uint pid);
    readonly record struct Destination(nint H,uint Pid,string Caption) {
        public bool Activate(){
            if(GetWindowThreadProcessId(H,out uint actual)==0 || actual!=Pid)return false;
            if(IsIconic(H))ShowWindowAsync(H,9);
            return Win32.SetForegroundWindow(H);
        }
    }
    static Destination[] Targets(params string[] names){
        var entries=new List<Destination>();
        using var current=Process.GetCurrentProcess();
        int session=current.SessionId;
        foreach(var name in names){
            foreach(var p in Process.GetProcessesByName(name)){
                using(p)try{
                    nint h=p.MainWindowHandle;
                    if(h==0 || p.SessionId!=session)continue;
                    string title=p.MainWindowTitle;
                    entries.Add(new(h,(uint)p.Id,title.Length>64?title[..63]+"…":title));
                }catch(Exception){}
            }
        }
        return entries.DistinctBy(t=>t.H).ToArray();
    }
    // Both clients have Electron renderers and a separate launcher. Never
    // search by a shared title or fall back to the other region's AppID.
    static (string[] Processes,string AppId) AgentRoute(string app)=>app switch {
        LocalTokenStats.BuddyCN=>(["WorkBuddy-app","WorkBuddy"],"WorkBuddy.WorkBuddy"),
        LocalTokenStats.BuddyAI=>(["WorkBuddyAI-app","WorkBuddyAI"],"WorkBuddy.WorkBuddyAI"),
        _ when ByteClients.All.FirstOrDefault(c=>c.App==app) is {Process:not null} client=>([client.Process],client.AppId),
        "Antigravity"=>(["Antigravity"],"electron.app.Antigravity"),
        "Claude Code"=>(["Claude","ClaudeCode","claude-code"],""),
        _=>([],"")
    };
    static bool DshTitle(string caption)=>caption.Contains("DeepSeek Harness",StringComparison.OrdinalIgnoreCase) ||
        caption.Equals("DSH",StringComparison.OrdinalIgnoreCase) ||
        caption.StartsWith("DSH ",StringComparison.OrdinalIgnoreCase) ||
        caption.StartsWith("DSH ·",StringComparison.OrdinalIgnoreCase);
    static void OpenAgentNotice(string app){
        if(app==DshJournal.App){_=OpenDsh(null,null);return;}
        var route=AgentRoute(app);
        if(route.Processes.Length>0 && Targets(route.Processes).Any(x=>x.Activate()))return;
        SuiteLink.NotificationCenter();
    }
    static async Task OpenDsh(ContentControl? cell,Caption? item){
        try{
            var targets=Targets("msedge","chrome","firefox","brave","dsh","WindowsTerminal","wezterm-gui",
                "ConEmu64","alacritty","pwsh","powershell","cmd").Where(t=>DshTitle(t.Caption)).ToArray();
            if((targets.Length==1 || cell==null) && targets.Any(t=>t.Activate()))return;
            if(targets.Length>0 && cell!=null && item!=null){AgentDetails(cell,item,targets,"选择 DSH 窗口");return;}
            // Only reconnect to a running loopback instance, never start a second server.
            const string address="http://127.0.0.1:3080/";
            using var timeout=new CancellationTokenSource(1400);
            using var client=new HttpClient(new HttpClientHandler{UseProxy=false,UseCookies=false,AllowAutoRedirect=false});
            using var response=await client.GetAsync(address,HttpCompletionOption.ResponseHeadersRead,timeout.Token);
            if(response.IsSuccessStatusCode){
                using var body=await response.Content.ReadAsStreamAsync(timeout.Token);
                var header=new byte[4096];
                int count=await body.ReadAtLeastAsync(header,header.Length,false,timeout.Token);
                if(Encoding.UTF8.GetString(header,0,count).Contains("DeepSeek Harness",StringComparison.OrdinalIgnoreCase)){
                    using var launch=Process.Start(new ProcessStartInfo(address){UseShellExecute=true});return;
                }
            }
        }catch(Exception ex) when(ex is HttpRequestException or System.IO.IOException or OperationCanceledException or System.ComponentModel.Win32Exception){}
        if(cell==null){SuiteLink.NotificationCenter();return;}
        if(cell.IsVisible && item!=null && cell.Content is Caption {App:DshJournal.App})
            AgentDetails(cell,item,null,"未找到运行中的 DSH 网页或终端，未新建会话");
    }
    static void AgentDetails(ContentControl cell,Caption label,Destination[]? choices=null,string? note=null){
        var menu=new ContextMenu{PlacementTarget=cell,Placement=PlacementMode.Bottom};
        menu.Items.Add(new MenuItem{Header=label.Tag+"   ·   "+label.Rate,IsEnabled=false});
        menu.Items.Add(new MenuItem{Header=label.Summary,IsEnabled=false,MaxWidth=416});
        if(note!=null)menu.Items.Add(new MenuItem{Header=note,IsEnabled=false});
        if(choices!=null)foreach(var target in choices){
            var row=new MenuItem{Header=target.Caption.Length==0?label.App:target.Caption,MaxWidth=440};
            row.Click+=(_,_)=>target.Activate();menu.Items.Add(row);
        }
        GlassDrag.ShowChoices(cell,menu,"Agent 详情",430);
    }
    static bool VisitAgent(ContentControl cell,Caption item){
        try{
            if(item.App=="Codex" && item.Thread!=Guid.Empty){
                using var opener=Process.Start(new ProcessStartInfo($"codex://threads/{item.Thread:D}"){UseShellExecute=true});
                return true;
            }
            if(item.App==DshJournal.App){_=OpenDsh(cell,item);return true;}
            var route=AgentRoute(item.App);
            var targets=Targets(route.Processes);
            if(item.App=="Claude Code"){
                var terminals=Targets("WindowsTerminal","wezterm-gui","Code","Cursor","ConEmu64","alacritty");
                var named=terminals.Where(x=>x.Caption.Contains("claude",StringComparison.OrdinalIgnoreCase)).ToArray();
                if(named.Length>0)targets=named;
                else if(terminals.Length>0){
                    AgentDetails(cell,item,terminals.Concat(targets).ToArray(),"选择 Claude Code 所在窗口");
                    return false;
                }
            }
            if(targets.Length==1 && targets[0].Activate())return true;
            if(targets.Length!=0){
                AgentDetails(cell,item,targets,"选择要打开的窗口");return false;
            }
            string id=route.AppId;
            if(id!=""){
                using var launch=Process.Start(new ProcessStartInfo("explorer.exe",@"shell:AppsFolder\"+id){UseShellExecute=true});
                return true;
            }
            AgentDetails(cell,item,null,"未找到对应窗口，未新建会话");
        }catch(Exception){AgentDetails(cell,item,null,"未能打开，请检查对应应用是否可用");}
        return false;
    }
}
