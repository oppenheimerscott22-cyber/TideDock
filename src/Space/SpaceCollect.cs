using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TideDock.Panels;

namespace TideDock.Space;

internal sealed record Intake(SpaceItem Target,string Path);
internal static class SpaceIntake {
    internal const int Limit=200;
    static readonly StringComparer Ignore=StringComparer.OrdinalIgnoreCase;
    static readonly string Root=Path.GetDirectoryName(DesktopPanel.SpaceInbox)!;
    internal static readonly string Shelves=Path.Combine(Root,"分区");
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool CreateDirectoryW(string path,nint security);
    internal static string CreateShelf(string root,string title){
        title=title.Trim();
        if(title.Length is 0 or >46||title.EndsWith('.')||title.IndexOfAny(Path.GetInvalidFileNameChars())>=0||
            System.Text.RegularExpressions.Regex.IsMatch(title,@"^(?:aux|prn|con|nul|com[0-9¹²³]|lpt[0-9¹²³])(?:\.|$)",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase))throw new ArgumentException();
        if(!SpaceLayout.ValidFolder(root))throw new IOException();
        var parent=Path.Combine(root,"分区");
        Directory.CreateDirectory(parent);
        if(!SpaceLayout.ValidFolder(parent))throw new IOException();
        var folder=Path.Combine(parent,title);
        if(!CreateDirectoryW(folder,0)||!SpaceLayout.ValidFolder(folder))throw new IOException();
        return folder;
    }
    internal static string Create(string title){
        if(!SpaceLayout.ValidFolder(Path.GetDirectoryName(Root)))throw new IOException();
        Directory.CreateDirectory(Root);
        return CreateShelf(Root,title);
    }
    internal static bool Local(string path){
        if(!SpaceLayout.Plain(path))return false;
        try{
            string name=Path.GetFileName(path);
            return !name.StartsWith("~$")&&!name.StartsWith('.')&&
                (File.GetAttributes(path)&(FileAttributes.Hidden|FileAttributes.System|FileAttributes.Offline))==0&&
                Path.GetExtension(path).ToLowerInvariant() is not (".partial" or ".tmp" or ".crdownload" or ".part");
        }catch{return false;}
    }
    internal static string[] Desktop(){
        string root=Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if(!SpaceLayout.ValidFolder(root))return [];
        long free=100L*1024*1024;
        List<string> plans=[];
        foreach(var f in new DirectoryInfo(root).EnumerateFiles().Take(4000)){
            try{
                if(!Local(f.FullName)||f.Length>free)continue;
                free-=f.Length;plans.Add(f.FullName);
                if(plans.Count==Limit)break;
            }catch(IOException){}catch(UnauthorizedAccessException){}
        }
        return plans.ToArray();
    }
    internal static string[] Tokens(string s)=>s.Split([',','，',';','；',' '],StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)
        .Select(x=>x.TrimStart('.').ToLowerInvariant()).Where(x=>x!="").Distinct().ToArray();
    internal static SpaceItem? Match(SpaceItem[] targets,string path){
        var ext=Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
        var dir=Directory.Exists(path);
        var specific=targets.FirstOrDefault(x=>!dir&&Tokens(x.Accept).Contains(ext));
        if(specific!=null)return specific;
        var group=SpaceLayout.Category(path,dir);
        return targets.FirstOrDefault(x=>Tokens(x.Accept).Contains(group))??
            targets.FirstOrDefault(x=>x.Accept==""&&x.Title.Contains(group))??
            targets.FirstOrDefault(x=>Tokens(x.Accept).Contains("*"))??
            targets.FirstOrDefault(x=>x.Accept==""&&x.Title is "杂物" or "其他");
    }
    internal static bool Same(string p,string q)=>Ignore.Equals(Path.TrimEndingDirectorySeparator(p),Path.TrimEndingDirectorySeparator(q));
    internal static bool Acceptable(SpaceItem item,string path)=>Local(path)&&!Same(path,item.Folder)&&
        !Same(Path.GetDirectoryName(path)??"",item.Folder)&&!item.Links.Contains(path,Ignore);
    internal static bool Copy(SpaceItem item,string path){
        if(!item.Managed||item.Original!=""||!SpaceLayout.ValidFolder(item.Folder)||
            !Same(Path.GetDirectoryName(Path.GetFullPath(item.Folder))??"",Shelves))return false;
        SpaceLibrary.Deliver(path,item.Folder);
        return true;
    }
}

internal sealed partial class SpaceHost {
    Action<SpaceWindow>? afterOpen;
    bool collecting;
    void Workspace(Action<SpaceWindow> action){afterOpen=action;Open();}
    internal void NewManaged()=>Workspace(w=>w.CreatePartition([]));
    internal void Quick(string[] paths)=>Workspace(w=>w.PrepareQuick(paths));
    internal void Pick(Window owner){
        try{
            var dialog=new Microsoft.Win32.OpenFileDialog{Title="便捷收纳 · 可多选",Multiselect=true,CheckFileExists=true,DereferenceLinks=false};
            if(dialog.ShowDialog(owner)==true)Quick(dialog.FileNames);
        }catch{Tell("未能打开文件选择器");}
    }
    internal void Paste(){
        try{
            if(Clipboard.ContainsFileDropList()){Quick(Clipboard.GetFileDropList().Cast<string>().ToArray());return;}
        }catch{}
        Tell("请先复制文件");
    }
    internal async void QuickDesktop(){
        try{
            var files=await Task.Run(SpaceIntake.Desktop);
            if(!closed)Workspace(w=>w.PrepareQuick(files,true));
        }catch{Tell("桌面暂不可用");}
    }
    internal void Collect(SpaceItem target,string[] paths){
        if(paths.Length>SpaceIntake.Limit){Tell("单次上限 200 项");return;}
        _=Accept(paths.Distinct(StringComparer.OrdinalIgnoreCase).Select(p=>new Intake(target,p)).ToArray());
    }
    internal async Task<string[]> Accept(Intake[] jobs){
        if(closed||collecting||store.Blocked||jobs.Length is 0 or >SpaceIntake.Limit){
            Tell(collecting?"正在收纳":store.Blocked?"配置受保护":"请选择 1–200 项");return [];
        }
        collecting=true;
        List<string> done=[];
        HashSet<SpaceItem> modified=[];
        int copied=0;
        try{
            var live=Model.Groups.SelectMany(g=>g.Tabs).ToHashSet();
            var plan=jobs.DistinctBy(x=>x.Path,StringComparer.OrdinalIgnoreCase).Where(j=>live.Contains(j.Target)).ToArray();
            foreach(var job in plan){
                if(closed)break;
                var target=job.Target;
                try{
                    var path=Path.GetFullPath(job.Path);
                    if(!SpaceIntake.Acceptable(target,path))continue;
                    if(target.Managed&&File.Exists(path)){
                        if(!await Task.Run(()=>SpaceIntake.Copy(target,path)))continue;
                        copied++;
                    }else{
                        if(target.Links.Count>=500)continue;
                        target.Links.Add(path);
                    }
                    modified.Add(target);done.Add(job.Path);
                }catch(IOException){}catch(UnauthorizedAccessException){}catch(ArgumentException){}catch(NotSupportedException){}
            }
            if(!closed){
                foreach(var g in Model.Groups.Where(g=>g.Tabs.Any(modified.Contains)))
                    if(Cards.TryGetValue(g,out var card))card.Render();
                foreach(var changed in modified)Ring?.Refresh(changed);
                if(done.Count>0){
                    Save();Flush();
                    if(Hub!=null&&!Hub.CollectingView)Hub.RefreshHub();
                }
                Tell(dirty?"引用未写入磁盘":$"收纳 {done.Count} 项 · 复制 {copied}，引用 {done.Count-copied}，跳过 {jobs.Length-done.Count}");
            }
        }catch(Exception ex){App.Log("intake "+ex.GetType().Name);Tell("收纳未完成");}
        finally{collecting=false;}
        return done.ToArray();
    }
}

internal sealed partial class SpaceWindow {
    string[] incoming=[];
    bool fromDesk;
    int intakeEpoch;
    SpaceItem? manualTarget;
    readonly HashSet<string> omitted=new(StringComparer.OrdinalIgnoreCase);
    internal bool CollectingView=>page=="quick";
    internal void PrepareQuick(string[] paths,bool desktop=false){
        if(paths.Length>SpaceIntake.Limit){Notify("每次最多 200 项，请分批选择");return;}
        incoming=paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        intakeEpoch++;omitted.Clear();fromDesk=desktop;manualTarget=null;
        Page("quick");
    }
    internal void CreatePartition(string[] pending){
        incoming=pending;Page("newShelf");
    }
    void ShelfEditor(Grid area){
        In(area,Text("  新建独立分区",18,ink,true));
        var form=new StackPanel();
        In(area,Scroll(form),1);
        In(form,Hint("分区名称 · 创建同名本地文件夹"));
        var input=In(form,Input("","分区名称",46));
        In(form,Hint(SpaceIntake.Shelves));
        In(form,Hint("拖入普通文件会复制并校验，重名自动编号；拖入文件夹只建立引用。原文件和原桌面位置不变。"));
        In(form,Hint("接收类型（选填） · 例如 pdf, docx, 文档 或 *"));
        var accept=In(form,Input("","接收类型",160));
        void Create(){
            if(Model.Groups.Count>=128){Notify("组件数量已达上限");return;}
            if(string.IsNullOrWhiteSpace(input.Text)){Notify("请输入分区名称");return;}
            if(!CheckAccept(accept.Text,null))return;
            try{
                string path=SpaceIntake.Create(input.Text);
                var item=Model.Add("File",Path.GetFileName(path),path).Active;
                Model.Focus.Scenes.Add(Model.Mode);
                item.Managed=true;item.Accept=accept.Text.Trim();manualTarget=item;
                page=incoming.Length>0?"quick":"ring";
                host.RingChanged(item.Id);
                if(host.Ring==null)Notify("分区已加入圆环，桌面模式保持不变");
            }catch(ArgumentException){Notify("请换一个有效的分区名称");}
            catch{Notify("创建失败，请检查同名目录或写入权限");}
        }
        var actions=In(area,Row(),2);
        In(actions,Btn("创建并加入圆环",Create,true));
        In(actions,Btn("返回",()=>Page(incoming.Length>0?"quick":"ring")));
        input.KeyDown+=(_,e)=>{if(e.Key==Key.Enter){e.Handled=true;Create();}};
        input.Loaded+=(_,_)=>input.Focus();
    }
    bool CheckAccept(string value,SpaceItem? item){
        var tokens=SpaceIntake.Tokens(value);
        var conflict=Model.Folders().FirstOrDefault(t=>t!=item&&SpaceIntake.Tokens(t.Accept).Intersect(tokens).Any());
        if(conflict==null)return true;
        Notify($"接收类型已分配给「{conflict.Title}」");return false;
    }
    void IntakeView(Grid area){
        var header=In(area,Sheet("48","* a"));
        In(header,Text(fromDesk?"  整理桌面 · 预览":"  便捷收纳",16,ink,true));
        var tools=In(header,Row(),0,1);
        In(tools,Btn("选文件",()=>host.Pick(this)));
        In(tools,Btn("粘贴文件",host.Paste));
        In(tools,Btn("整理桌面",host.QuickDesktop));
        In(tools,Btn("＋ 分区",()=>CreatePartition(incoming)));
        var content=In(area,Sheet("*","* 198"),1);
        var list=new StackPanel();var choices=new StackPanel();
        var drop=In(content,PanelOf(Scroll(list),6));
        drop.AllowDrop=true;
        drop.DragOver+=(_,e)=>{e.Handled=true;e.Effects=e.Data.GetDataPresent(DataFormats.FileDrop)?e.AllowedEffects&DragDropEffects.Copy:DragDropEffects.None;};
        drop.Drop+=(_,e)=>{e.Handled=true;if(e.Data.GetData(DataFormats.FileDrop) is string[] paths)PrepareQuick(paths);};
        In(content,PanelOf(Scroll(choices),5),0,1);
        Divide(content,0);
        var folders=Model.Folders();
        if(manualTarget!=null&&!folders.Contains(manualTarget))manualTarget=null;
        In(choices,Hint("选择目标"));
        In(choices,Btn("按接收规则分配",()=>{manualTarget=null;Render();},manualTarget==null));
        foreach(var item in folders){
            var dest=In(choices,Btn((item.Managed?"复制  ":"引用  ")+item.Title,()=>{manualTarget=item;Render();},item==manualTarget));
            dest.ToolTip=item.Folder;
        }
        if(incoming.Length==0)In(list,Hint(fromDesk?"没有可快速整理的普通文件。":"拖入文件或文件夹，也可多选、粘贴或预览桌面。右边选择目标；编辑分区可指定接收的扩展名。"));
        var plan=new List<Intake>();
        var footer=In(area,Sheet("a","* a a a"),2);
        var caption=In(footer,Hint(""));
        void Status(){
            int count=plan.Count(j=>!omitted.Contains(j.Path));
            caption.Text=$"选中 {count} / {incoming.Length} · 目录只引用 · 不移走原件"+(fromDesk?" · 仅个人桌面前 200 项 / 100 MB":"");
        }
        foreach(var p in incoming){
            var to=manualTarget??SpaceIntake.Match(folders,p);
            var line=Sheet("*","25 * 128");
            bool valid=to!=null&&SpaceIntake.Acceptable(to,p);
            if(valid)plan.Add(new(to!,p));
            var mark=In(line,Text(!valid?"—":omitted.Contains(p)?"○":"✓",14,accent));
            In(line,Text(Path.GetFileName(p)),0,1);
            var verb=to?.Managed==true&&!Directory.Exists(p)?"复制":"引用";
            In(line,Text(to==null?"选择目标":!valid?"已存在或不可用":verb+" → "+to.Title,12,secondary),0,2);
            var button=In(list,ActionTile(line,p,()=>{
                if(!omitted.Add(p))omitted.Remove(p);
                mark.Text=omitted.Contains(p)?"○":"✓";Status();
            }));
            button.IsEnabled=valid;
            if(!valid)button.Opacity=.7;
        }
        Status();
        In(footer,Btn("全选 / 全不选",()=>{
            bool all=plan.Count>0&&plan.All(j=>!omitted.Contains(j.Path));
            omitted.Clear();if(all)foreach(var j in plan)omitted.Add(j.Path);
            Render();
        }),0,1);
        var submit=In(footer,Btn("确认收纳",async()=>{
            var epoch=intakeEpoch;
            var done=await host.Accept(plan.Where(j=>!omitted.Contains(j.Path)).ToArray());
            if(!Alive||page!="quick"||epoch!=intakeEpoch)return;
            incoming=incoming.Except(done,StringComparer.OrdinalIgnoreCase).ToArray();
            Render();
        },true),0,2);
        submit.IsEnabled=plan.Count>0;
        if(fromDesk)In(footer,Btn("移动原件…",async()=>{
            var jobs=plan.Where(j=>!omitted.Contains(j.Path)&&j.Target.Managed&&j.Target.Original=="").ToArray();
            if(jobs.Length==0){Notify("请选择潮汐自建分区；关联目录只支持引用");return;}
            if(MessageBox.Show(this,$"将 {jobs.Length} 个桌面原件移入所选潮汐分区，关联目录项目跳过。可从整理历史撤销。","移动原件",MessageBoxButton.OKCancel,MessageBoxImage.Question,MessageBoxResult.Cancel)!=MessageBoxResult.OK)return;
            var epoch=intakeEpoch;var done=await host.FileBatch(jobs,false);
            if(!Alive||page!="quick"||epoch!=intakeEpoch)return;
            incoming=incoming.Except(done,StringComparer.OrdinalIgnoreCase).ToArray();Render();
        }),0,3);
    }
}
