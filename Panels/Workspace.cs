using System.Text.Json;
namespace TideDock.Panels;

public sealed partial class DesktopPanel {
    sealed record Workspace(string[] Paths,int Selected,string[] Extra,int Mode,double X,double Y,int Active);
    string? workHome;
    string? fixedStart;
    static bool StartFolder(string path){
        try{return Path.IsPathFullyQualified(path)&&!path.StartsWith(@"\\")&&
            new DriveInfo(path).DriveType==DriveType.Fixed&&Directory.Exists(path);}
        catch{return false;}
    }
    void ShowStartOptions(Grid shell,Grid root,string currentPath){
        if(workHome is not {} home){Note("请从潮汐坞打开文件面板");return;}
        var (body,end,_)=ToolView(shell,root,"打开偏好");
        var stack=Put(body,new StackPanel{Margin=new(12)});
        Put(stack,Txt("每次打开文件管理器时",16,Ink,true));
        Put(stack,Pad(Txt("当前："+(fixedStart??"记住上次工作区"),13,Soft),0,12,0,18));
        void Pick(string label,string? value){
            Put(stack,Btn(Txt((fixedStart==value?"✓  ":"    ")+label,14,Ink),label,()=>{
                try{
                    Directory.CreateDirectory(home);
                    var file=Path.Combine(home,"file-start.json");
                    File.WriteAllText(file+".new",JsonSerializer.Serialize(value));
                    File.Move(file+".new",file,true);
                }catch(Exception e)when(e is IOException or UnauthorizedAccessException){Note("保存失败，请检查磁盘空间");return;}
                fixedStart=value;end();Note("已保存，下次打开生效");
            },0,44,fixedStart==value?Card:Clear));
        }
        Pick("记住上次工作区（标签、路径和布局）",null);
        Pick("始终打开此电脑",Computer);
        foreach(var d in DriveInfo.GetDrives().Where(d=>d.DriveType==DriveType.Fixed&&d.IsReady))
            Pick("始终打开本地磁盘 "+d.Name,d.Name);
        if(StartFolder(currentPath)&&Path.GetPathRoot(currentPath)!=currentPath)Pick("固定当前文件夹："+currentPath,currentPath);
        Put(stack,Pad(Txt("固定位置将以单栏打开，不覆盖原来的工作区记录。",13,Soft),0,14,0,0));
    }
    Action<Workspace>? restoreWorkspace;
    Action? openOmni;
    public void OpenOmni(){if(page==0&&!dead)openOmni?.Invoke();}
    public void ConfigureWorkspace(string home){
        if(page!=0)return;
        workHome=home;
        try{
            var file=new FileInfo(Path.Combine(home,"file-start.json"));
            if(file.Exists&&file.Length<65536)fixedStart=JsonSerializer.Deserialize<string>(File.ReadAllText(file.FullName));
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException or JsonException){fixedStart=null;}
        if(fixedStart!=null)return;
        if(ReadWorkspace(home) is {} prior)restoreWorkspace?.Invoke(prior);
    }
    static Workspace? ReadWorkspace(string home){
        try{
            var f=new FileInfo(Path.Combine(home,"file-workspace.json"));
            if(!f.Exists||f.Length>65536)return null;
            var w=JsonSerializer.Deserialize<Workspace>(File.ReadAllText(f.FullName));
            if(w==null||w.Paths is not {Length:>=1 and <=7}||w.Extra is not {Length:3}||
               (uint)w.Selected>=w.Paths.Length||w.Mode is <1 or >4||w.Active is <0 or >3)return null;
            string Valid(string path){
                if(Virtual(path))return path;
                if(!string.IsNullOrEmpty(path)&&Path.IsPathFullyQualified(path)&&!path.StartsWith(@"\\")&&
                    new DriveInfo(path).DriveType==DriveType.Fixed&&Directory.Exists(path))return path;
                return Folder(Environment.SpecialFolder.UserProfile);
            }
            return w with{Paths=w.Paths.Select(Valid).ToArray(),Extra=w.Extra.Select(Valid).ToArray(),
                X=Math.Clamp(w.X,.26,.74),Y=Math.Clamp(w.Y,.32,.68)};
        }catch{return null;}
    }
    static void SaveWorkspace(string home,Workspace w){
        try{
            var path=Path.Combine(home,"file-workspace.json");
            var body=JsonSerializer.Serialize(w);
            if(File.Exists(path)&&new FileInfo(path).Length<65536&&File.ReadAllText(path)==body)return;
            Directory.CreateDirectory(home);
            File.WriteAllText(path+".new",body);
            File.Move(path+".new",path,true);
        }catch(IOException){}catch(UnauthorizedAccessException){}
    }
    (Grid body,Action end,CancellationToken token) ToolView(Grid shell,Grid root,string title){
        closePreview?.Invoke();
        var layer=Put(shell,Pad(Box("*","52 *"),22,10,22,18));
        root.Visibility=Visibility.Hidden;
        var header=Put(layer,Box("44 * 42"));
        var body=Put(layer,Box(),0,1);
        var life=new CancellationTokenSource();
        var token=life.Token;
        void End(){
            if(token.IsCancellationRequested)return;
            life.Cancel();life.Dispose();
            shell.Children.Remove(layer);root.Visibility=Visibility.Visible;
            filePreviewKey=null;closePreview=null;
        }
        closePreview=End;
        filePreviewKey=e=>{
            if(e.Key==Key.Escape){End();return true;}
            return e.Key is Key.F5 or Key.F6 || Keyboard.Modifiers==ModifierKeys.Control&&e.Key is Key.W or Key.T or Key.L or Key.Tab;
        };
        var back=Put(header,Tool("\uE72B","返回文件",End));
        Put(header,Txt(title,17,Ink,true),1);Put(header,Tool("\uE711","关闭",End),2);
        FileReveal(layer);back.Focus();
        return(body,End,token);
    }
    void ShowCatalog(Grid shell,Grid root){
        if(workHome is not {} home){Note("请从潮汐坞打开文件面板");return;}
        var (body,end,token)=ToolView(shell,root,"本地文件索引");
        var stack=Put(body,Pad(new StackPanel(),28,54,28,0));
        Put(stack,Txt("跨盘查找，不必每次遍历文件夹",23,Ink,true));
        Put(stack,Pad(Txt("仅记录本机固定磁盘上可访问的名称与路径，不读取正文。跳过系统属性、脱机文件和链接。",14,Soft),0,18,0,8));
        Put(stack,Txt("快照保存在本机，不自动扫描。新增文件可按 Enter 深搜，或手动重建。关闭面板会取消构建。",14,Soft));
        var state=Put(stack,Pad(Txt("",16,Ink,true),0,38,0,18));
        var row=Put(stack,Row());
        var cancel=Put(row,Btn(Txt("取消并返回"),"取消并返回",end,130,40));
        Button build=null!,clear=null!;
        build=Put(row,Btn(Txt("建立 / 更新索引"),"扫描本地固定磁盘",Build,160,40,Card));
        clear=Put(row,Btn(Txt("清除索引"),"仅删除潮汐创建的名称快照",ClearIndex,140,40));
        void Summary(){
            var f=new FileInfo(IndexName(home));
            state.Text=f.Exists?$"最近更新  {f.LastWriteTime:g}   ·   {SizeText(f.Length)}":"尚未建立快照 · Windows 搜索仍可用";
            clear.IsEnabled=f.Exists;cancel.Visibility=Visibility.Collapsed;
            if(File.Exists(IndexName(home)+".building")){
                state.Text+="   ·   检测到临时索引，正在构建时请勿重复操作";
            }
        }
        void ClearIndex(){
            if(!ScanSlot.Wait(0)){state.Text="请等待上一项扫描结束";return;}
            try{File.Delete(IndexName(home));Summary();}catch{state.Text="索引正在使用，请稍后再试";}finally{ScanSlot.Release();}
        }
        async void Build(){
            if(!ScanSlot.Wait(0)){state.Text="已有任务在扫描磁盘";return;}
            build.IsEnabled=clear.IsEnabled=false;cancel.Visibility=Visibility.Visible;
            state.Text="正在读取目录…";
            try{
                var progress=new Progress<long>(n=>{if(!token.IsCancellationRequested&&!build.IsEnabled)state.Text=$"已扫描 {n:N0} 项";});
                var n=await Task.Run(()=>BuildNames(home,FixedRoots(),((IProgress<long>)progress).Report,token),token);
                if(!token.IsCancellationRequested){Summary();state.Text+=$"   ·   {n:N0} 项";}
            }catch(OperationCanceledException){}
            catch(Exception ex){state.Text=ex.Message switch{"space"=>"可用空间不足 320 MiB","limit"=>"已达到 192 MiB 限额，保留原索引",_=>"构建中断，保留原索引"};}
            finally{ScanSlot.Release();build.IsEnabled=true;clear.IsEnabled=File.Exists(IndexName(home));cancel.Visibility=Visibility.Collapsed;}
        }
        Summary();
    }
}
