using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using AI_Island.Services;
namespace AI_Island.Views;

// These records belong to the paired device. Never put a prompt or answer in a desktop notification.
internal sealed record PhonePulse(string Owner,string Request,string Agent,string Status,string Prompt,string Answer,string Detail,long Stamp,string Thread="",string Challenge="",string Question="",string Diff="",bool FromPc=false){
    static readonly string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"TideWake","AgentActivity");
    internal static string Marker=>Path.Combine(Root,"current");
    static bool Valid(string? id)=>id is {Length:32} && id.All(char.IsAsciiHexDigit);
    internal static PhonePulse? Read(string? id=null){
        try{
            if(!Directory.Exists(Root)||File.GetAttributes(Root).HasFlag(FileAttributes.ReparsePoint))return null;
            if(id==null){
                var pointer=new FileInfo(Marker);
                if(!pointer.Exists||pointer.Length>64||pointer.Attributes.HasFlag(FileAttributes.ReparsePoint))return null;
                id=File.ReadAllText(Marker);
            }
            if(!Valid(id))return null;
            var file=new FileInfo(Path.Combine(Root,id+".bin"));
            if(!file.Exists||file.Length>4000000||file.Attributes.HasFlag(FileAttributes.ReparsePoint))return null;
            var bytes=ProtectedData.Unprotect(File.ReadAllBytes(file.FullName),null,DataProtectionScope.CurrentUser);
            var task=JsonSerializer.Deserialize<PhonePulse>(bytes);
            return task!=null&&task.Request==id&&task.Owner==LinkSession.Device()&&task.Owner!=""?task:null;
        }catch{return null;}
    }
    internal bool Busy=>Status is "waiting" or "starting" or "running";
    internal bool Fresh=>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()-Stamp<(Busy?86400000:45000);
    internal string Label=>Agent switch{
        "buddycn"=>"WorkBuddy 国内版","buddyglobal"=>"WorkBuddy 国际版","zcode"=>"ZCode","mimo"=>"MiMo Code","openclaw"=>"OpenClaw","pi"=>"Pi",
        "codex"=>"Codex","dsh"=>"DSH","agy"=>"Antigravity","claude"=>"Claude Code",
        "opencode"=>"OpenCode","copilot"=>"Copilot","mini"=>"Qwen 1.7B","qwen"=>"Qwen 8B",_=>"智能体"
    };
    internal string State=>!string.IsNullOrEmpty(Challenge)&&Busy?"待审批":Status switch{
        "waiting"=>"等待确认","starting"=>"启动中","running"=>"正在执行","done"=>"已完成",
        "cancelled"=>"已停止","interrupted"=>"执行中断","declined"=>"未获授权","partial"=>"部分失败",_=>"执行失败"
    };
    internal static string? Selected;
    static string SpaceFile=>Path.Combine(Path.GetDirectoryName(Root)!,"AgentProject.bin");
    internal static PhonePulse[] Recent(){
        try{
            if(!Directory.Exists(Root))return [];
            return new DirectoryInfo(Root).EnumerateFiles("lane-*").Where(f=>f.Length==32&&!f.Attributes.HasFlag(FileAttributes.ReparsePoint)&&f.LastWriteTimeUtc>DateTime.UtcNow.AddDays(-1))
                .Select(f=>Read(File.ReadAllText(f.FullName))).OfType<PhonePulse>().Where(x=>x.Fresh)
                .OrderByDescending(x=>x.Busy).ThenByDescending(x=>x.Stamp).Take(8).ToArray();
        }catch{return [];}
    }
    static async Task<string> Submit(object data){
        try{
            using var pipe=new System.IO.Pipes.NamedPipeClientStream(".","TideLink.Tasks.04."+Environment.UserName,System.IO.Pipes.PipeDirection.InOut,System.IO.Pipes.PipeOptions.Asynchronous);
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await pipe.ConnectAsync(timeout.Token);
            using var writer=new StreamWriter(pipe,new System.Text.UTF8Encoding(false),4096,true){AutoFlush=true};
            using var reader=new StreamReader(pipe);
            await writer.WriteLineAsync(JsonSerializer.Serialize(data));
            return await reader.ReadLineAsync(timeout.Token)??"offline";
        }catch{return "offline";}
    }
    internal static Action Panel(StackPanel parent){
        var note=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(4,3,4,6)};
        var projects=new System.Windows.Controls.Primitives.UniformGrid{Columns=2};parent.Children.Add(projects);
        Button Btn(Panel row,string text){
            var b=new Button{Content=text,Height=38,Margin=new Thickness(3),FontSize=13};
            b.SetResourceReference(FrameworkElement.StyleProperty,"MacButtonStyle");row.Children.Add(b);return b;
        }
        var choose=Btn(projects,"选择项目");var clear=Btn(projects,"撤销项目授权");
        parent.Children.Add(note);
        note.Text="所有已接入智能体共用「对话同步」，手机打开会话即可续聊。";
        choose.Click+=(_,_)=>{
            try{
                string owner=LinkSession.Device();if(owner==""){note.Text="请先配对手机";return;}
                var dlg=new Microsoft.Win32.OpenFolderDialog{Title="仅选择要共享的项目文件夹",Multiselect=false};
                if(dlg.ShowDialog(Window.GetWindow(parent))!=true)return;
                var dir=new DirectoryInfo(dlg.FolderName);
                if(dir.Parent==null||dir.FullName.StartsWith(@"\\")||dir.FullName.Equals(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),StringComparison.OrdinalIgnoreCase)){note.Text="请选择本地项目子文件夹";return;}
                for(var p=dir;p!=null;p=p.Parent)if(p.Attributes.HasFlag(FileAttributes.ReparsePoint)){note.Text="请选择实际目录，不使用重定向路径";return;}
                var answer=MessageBox.Show(Window.GetWindow(parent),"授权已配对手机在此项目中使用智能体？\n\n"+dir.FullName+"\n\n是：Codex 可在项目内写入，额外操作单次审批。\n否：仅作为受限工作区。\n取消：不授权。","项目访问",MessageBoxButton.YesNoCancel,MessageBoxImage.Question,MessageBoxResult.Cancel);
                if(answer==MessageBoxResult.Cancel||owner!=LinkSession.Device())return;
                bool write=answer==MessageBoxResult.Yes;
                var project=new{Owner=owner,Key=Guid.NewGuid().ToString("N").ToUpperInvariant(),Label=dir.Name,Root=dir.FullName,Write=write};
                File.WriteAllBytes(SpaceFile+".new",ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(project),null,DataProtectionScope.CurrentUser));
                File.Move(SpaceFile+".new",SpaceFile,true);
                note.Text=dir.Name+(write?" · Codex 项目可写":" · 受限")+"。手机点 ＋ 选择。";
            }catch{note.Text="项目授权未写入";}
        };
        clear.Click+=(_,_)=>{try{File.Delete(SpaceFile);note.Text="已撤销项目授权";}catch{note.Text="撤销失败，请重试";}};
        var panel=new StackPanel{Visibility=Visibility.Collapsed,Margin=new Thickness(0,0,0,10)};
        var heading=new TextBlock{FontSize=15,FontWeight=FontWeights.SemiBold,Margin=new Thickness(4,2,0,6)};
        panel.Children.Add(heading);
        var buttons=new System.Windows.Controls.Primitives.UniformGrid{Columns=3};panel.Children.Add(buttons);
        var prev=Btn(buttons,"上一条");var next=Btn(buttons,"下一条");var action=Btn(buttons,"查看详情");
        var details=new StackPanel{Visibility=Visibility.Collapsed};panel.Children.Add(details);
        TextBox Field(bool read,int height){
            var t=new TextBox{IsReadOnly=read,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MaxHeight=height,MinHeight=44,Margin=new Thickness(3,6,3,0)};
            t.SetResourceReference(FrameworkElement.StyleProperty,"LinkField");details.Children.Add(t);return t;
        }
        var detail=Field(true,210);var reply=Field(false,100);reply.MaxLength=32768;
        var actions=new System.Windows.Controls.Primitives.UniformGrid{Columns=2};details.Children.Add(actions);
        var send=Btn(actions,"继续此会话");var stop=Btn(actions,"停止任务");var allow=Btn(actions,"仅允许一次");var decline=Btn(actions,"拒绝");
        parent.Children.Add(panel);
        string[] list=[];int index=0;bool expanded=false;
        DateTime last=DateTime.MinValue,identity=DateTime.MinValue;
        PhonePulse? shown=null;
        var drafts=new Dictionary<string,string>();
        void Update(PhonePulse? target){
            if(shown?.Thread!=target?.Thread){
                if(shown?.Thread is {Length:>0} old)drafts[old]=reply.Text;
                reply.Text=drafts.GetValueOrDefault(target?.Thread??"","");
            }
            shown=target;
            panel.Visibility=shown==null?Visibility.Collapsed:Visibility.Visible;
            if(shown==null){detail.Text="";return;}
            heading.Text=(shown.FromPc?"电脑":"手机")+" · "+shown.Label+"  /  "+shown.State+"   "+DateTimeOffset.FromUnixTimeMilliseconds(shown.Stamp).LocalDateTime.ToString("MM-dd HH:mm");
            prev.IsEnabled=index+1<list.Length;next.IsEnabled=index>0;
            action.Content=expanded?"收起详情":"查看详情";
            details.Visibility=expanded?Visibility.Visible:Visibility.Collapsed;
            bool waiting=!string.IsNullOrEmpty(shown.Challenge)&&shown.Busy;
            var body=waiting?"待审批 · "+shown.Question:shown.Prompt+"\n\n"+(shown.Detail.Length==0?"":shown.Detail+"\n")+(shown.Answer==""?shown.State:shown.Answer)+(string.IsNullOrEmpty(shown.Diff)?"":"\n\n文件差异\n"+shown.Diff);
            if(expanded&&detail.Text!=body){bool bottom=detail.VerticalOffset+detail.ViewportHeight>=detail.ExtentHeight-6;detail.Text=body;if(bottom&&!waiting)detail.ScrollToEnd();}
            send.IsEnabled=!shown.Busy;stop.IsEnabled=shown.Busy;
            allow.Visibility=decline.Visibility=waiting?Visibility.Visible:Visibility.Collapsed;
        }
        void Move(int step){
            for(int k=index+step;k>=0&&k<list.Length;k+=step)if(Read(list[k]) is {} row){index=k;Update(row);return;}
        }
        prev.Click+=(_,_)=>Move(1);next.Click+=(_,_)=>Move(-1);
        action.Click+=(_,_)=>{expanded=!expanded;Update(shown);};
        stop.Click+=(_,_)=>{
            try{
                if(shown is not {Busy:true} job||Read(job.Request)?.Busy!=true)return;
                using var f=new FileStream(Path.Combine(Root,job.Request+".cancel"),FileMode.CreateNew,FileAccess.Write);
                stop.IsEnabled=false;note.Text="正在停止 "+job.Label;
            }catch{note.Text="请核对任务状态";}
        };
        async Task Click(bool? decision){
            var job=shown;if(job==null)return;
            var value=reply.Text.Trim();
            if(decision==null&&(value==""||job.Busy))return;
            send.IsEnabled=allow.IsEnabled=decline.IsEnabled=false;
            var result=await Submit(decision==null?(object)new{id=job.Request,text=value}:new{id=job.Request,ticket=job.Challenge,allow=decision.Value});
            if(result=="ok"&&decision==null&&job.Request==shown?.Request&&reply.Text.Trim()==value)reply.Clear();
            note.Text=result switch{"ok"=>"已提交","no-sync"=>"请在设备与权限中允许对话同步","429"=>"当前智能体正忙","expired"=>"审批已结束",_=>"连接失效或任务未送达，请核对后重试"};
            allow.IsEnabled=decline.IsEnabled=true;send.IsEnabled=shown?.Busy==false;last=DateTime.MinValue;
        }
        allow.Click+=async (_,_)=>await Click(true);decline.Click+=async (_,_)=>await Click(false);send.Click+=async (_,_)=>await Click(null);
        return ()=>{
            try{
                var time=File.GetLastWriteTimeUtc(Marker);
                var peer=File.GetLastWriteTimeUtc(Path.Combine(Path.GetDirectoryName(Root)!,"phone.session"));
                var selected=Selected;Selected=null;
                if(time==last&&identity==peer&&selected==null)return;
                if(peer!=identity){expanded=false;drafts.Clear();reply.Clear();}
                var latest=Read();
                if(latest==null){Update(null);return;}
                last=time;identity=peer;
                if(selected!=null)expanded=true;
                var row=selected!=null?Read(selected):expanded&&shown!=null&&shown.Thread!=latest.Thread?Read(shown.Request):latest;
                list=new DirectoryInfo(Root).EnumerateFiles("*.bin").OrderByDescending(f=>f.LastWriteTimeUtc).Take(2000).Select(f=>Path.GetFileNameWithoutExtension(f.Name)).Where(Valid).ToArray();
                index=Math.Max(0,Array.IndexOf(list,row?.Request));Update(row);
            }catch{Update(null);}
        };
    }
}
