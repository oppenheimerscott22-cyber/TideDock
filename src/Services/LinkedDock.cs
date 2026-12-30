using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;

namespace TideDock.Services;

// Mirror only taskbar apps, never captions, command lines, paths or raw handles.
internal sealed class LinkedDock : IDisposable {
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint h,out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(nint h);
    [DllImport("user32.dll")] static extern bool IsIconic(nint h);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint h);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(nint h,int state);
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    record Slot(string Key,string Name,BitmapSource? Icon,nint Window,uint Pid,string Channel);
    readonly CancellationTokenSource end=new();
    readonly Dictionary<(nint,uint),string> ids=new();
    readonly Dictionary<string,string> icons=new();
    volatile Slot[] snapshot=[];
    internal LinkedDock(){_=Task.Run(Serve);}
    internal void Update(DockApp[] apps){
        var rows=new List<Slot>();var keep=new HashSet<(nint,uint)>();
        foreach(var app in apps){
            if(app.Windows.Length==0)continue;
            var h=app.Windows[0];
            if(GetWindowThreadProcessId(h,out uint pid)==0||pid==0)continue;
            if(!ids.TryGetValue((h,pid),out var key))ids[(h,pid)]=key=Guid.NewGuid().ToString("N");
            keep.Add((h,pid));
            string label=app.Label;
            if(string.IsNullOrWhiteSpace(label)||label.Length>65||label.Contains('\\')||label.Contains('/'))label=app.Key;
            string channel=app.Key switch {
                "antigravity"=>"agy","workbuddy"=>"buddycn","workbuddyai"=>"buddyglobal",
                "github" when label.Contains("GitHub Copilot",StringComparison.OrdinalIgnoreCase)=>"copilot",
                "xiaomimimo" or "mimocode"=>"mimo",
                "codex" when label.Contains("Codex",StringComparison.OrdinalIgnoreCase)=>"codex",
                "claude" or "zcode" or "opencode" or "dsh"=>app.Key,_=>""
            };
            rows.Add(new(key,label,app.Icon,h,pid,channel));
        }
        foreach(var old in ids.Keys.Where(k=>!keep.Contains(k)).ToArray())ids.Remove(old);
        snapshot=rows.ToArray();
    }
    string Icon(Slot slot){
        if(icons.TryGetValue(slot.Key,out string? text))return text;
        if(icons.Count>128)icons.Clear();
        try{
            if(slot.Icon is {IsFrozen:true,PixelWidth:<=128,PixelHeight:<=128} icon){
                var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(icon));
                using var stream=new MemoryStream();encoder.Save(stream);
                if(stream.Length<12500)return icons[slot.Key]=Convert.ToBase64String(stream.ToArray());
            }
        }catch{}
        return icons[slot.Key]="";
    }
    async Task Serve(){
        while(!end.IsCancellationRequested){
            try{
                using var pipe=new NamedPipeServerStream("TideLink.Dock.01."+Environment.UserName,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(end.Token);
                using var cancel=CancellationTokenSource.CreateLinkedTokenSource(end.Token);cancel.CancelAfter(2200);
                using var rd=new StreamReader(pipe,Encoding.UTF8,false,256,true);
                using var wr=new StreamWriter(pipe,new UTF8Encoding(false),4096,true);
                var op=await rd.ReadLineAsync(cancel.Token);var rows=snapshot;var fg=GetForegroundWindow();
                string reply="no";
                if(op=="list"||op=="icons"){
                    reply=JsonSerializer.Serialize(rows.Take(70).Select(row=>new{id=row.Key,label=row.Name,agent=row.Channel,active=row.Window==fg,tray=false,icon=op=="icons"?Icon(row):""}));
                }else if(rows.FirstOrDefault(x=>x.Key==op) is {} row&&GetWindowThreadProcessId(row.Window,out var pid)!=0&&pid==row.Pid&&IsWindowVisible(row.Window)){
                    if(GetForegroundWindow()!=row.Window){
                        TideDock.Native.TaskWindow.Switch(row.Window,false);
                        await Task.Delay(140,cancel.Token);
                    }
                    reply=GetForegroundWindow()==row.Window?"ok":"blocked";
                }
                await wr.WriteLineAsync(reply.AsMemory(),cancel.Token);await wr.FlushAsync(cancel.Token);
            }catch(OperationCanceledException){}catch{await Task.Delay(300);}
        }
    }
    public void Dispose(){end.Cancel();snapshot=[];}
}
