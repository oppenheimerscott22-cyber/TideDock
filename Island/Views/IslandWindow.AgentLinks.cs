using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using AI_Island.Native;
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
        foreach(var name in names){
            foreach(var p in Process.GetProcessesByName(name)){
                using(p)try{
                    nint h=p.MainWindowHandle;
                    if(h==0 || p.SessionId!=Process.GetCurrentProcess().SessionId)continue;
                    string title=p.MainWindowTitle;
                    entries.Add(new(h,(uint)p.Id,title.Length>64?title[..63]+"…":title));
                }catch(Exception){}
            }
        }
        return entries.DistinctBy(t=>t.H).ToArray();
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
            Destination[] targets=item.App switch {
                "WorkBuddy"=>Targets("WorkBuddyAI-app","WorkBuddy"),
                "Antigravity"=>Targets("Antigravity"),
                "Claude Code"=>Targets("Claude","ClaudeCode","claude-code"),
                _=>[]
            };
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
            string id=item.App switch{
                "WorkBuddy"=>"WorkBuddy.WorkBuddyAI",
                "Antigravity"=>"electron.app.Antigravity",
                _=>""
            };
            if(id!=""){
                using var launch=Process.Start(new ProcessStartInfo("explorer.exe",@"shell:AppsFolder\"+id){UseShellExecute=true});
                return true;
            }
            AgentDetails(cell,item,null,"未找到对应窗口，未新建会话");
        }catch(Exception){AgentDetails(cell,item,null,"未能打开，请检查对应应用是否可用");}
        return false;
    }
}
