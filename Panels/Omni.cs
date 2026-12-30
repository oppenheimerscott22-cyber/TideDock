namespace TideDock.Panels;

public sealed partial class DesktopPanel {
    sealed record Choice(string Name,string Group,string Link,int Rank);
    static readonly Entry[] QuickLinks=[
        new("显示设置","ms-settings:display"),new("蓝牙","ms-settings:bluetooth"),
        new("声音","ms-settings:sound"),new("网络和 Internet","ms-settings:network"),
        new("Windows 更新","ms-settings:windowsupdate"),new("应用和功能","ms-settings:appsfeatures"),
        new("电源和电池","ms-settings:powersleep"),new("存储","ms-settings:storagesense"),
        new("设置","ms-settings:"),new("桌面",Folder(Environment.SpecialFolder.DesktopDirectory)),
        new("文档",Folder(Environment.SpecialFolder.MyDocuments))];
    static List<Choice> Lookup(string q,string? home,List<Entry> apps,CancellationToken cancel){
        using var match=new NameMatch(q);
        var all=new List<Choice>();
        void Add(string name,string group,string target){
            int score=match.Score(name);
            if(score>=0)all.Add(new(name,group,target,score));
        }
        Add("空间分析","工具","@space");Add("文件索引","工具","@index");
        Add("下载","目录",DownloadsFolder());Add("智能收件箱","目录",Inbox);
        foreach(var x in QuickLinks)Add(x.Name,x.Link.StartsWith("ms-settings:")?"设置":"目录",x.Link);
        if(q.Length>0)foreach(var x in apps){cancel.ThrowIfCancellationRequested();Add(x.Name,"应用",x.Link);}
        var rows=all.OrderBy(x=>x.Rank).Take(12).ToList();
        if(q.Length==0)return rows;
        var seen=new HashSet<string>(PathOrder);
        bool FileResult(FileSystemInfo f){
            cancel.ThrowIfCancellationRequested();
            if(seen.Add(f.FullName))rows.Add(new(f.Name,f is DirectoryInfo?"文件夹":"文件",f.FullName,0));
            return seen.Count<24;
        }
        if(home!=null)QueryNames(home,q,24,cancel,FileResult);
        if(seen.Count==0)Indexed(q,FixedRoots().ToHashSet(PathOrder),FileResult,cancel);
        rows.Add(new("在文件面板继续查找："+q,"搜索","@more",0));
        return rows;
    }
    void ShowOmni(Grid shell,Grid root,Action<string> go,Action space){
        var (body,end,life)=ToolView(shell,root,"超级搜索    /    应用、文件、设置与工具");
        var area=Put(body,Pad(Box("*","56 36 * 32"),94,4,94,12));
        var input=Field(area,"输入名称或拼音，例如「微信」「蓝牙」「空间分析」");
        var state=Put(area,Txt("常用入口",13,Soft),0,1);
        var list=Put(area,new ListBox{Background=Clear,Foreground=Ink,BorderThickness=new(0),
            HorizontalContentAlignment=HorizontalAlignment.Stretch},0,2);
        ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);
        Put(area,Txt("↑ ↓ 选择    ·    Enter 打开    ·    双击打开    ·    Esc 返回    ·    Ctrl + K 文件搜索",13,Soft),0,3);
        List<Choice> rows=[];
        var apps=new Lazy<Task<List<Entry>>>(()=>Task.Run(Installed,life));
        CancellationTokenSource? active=null;
        void Launch(){
            if(list.SelectedIndex is var i&&i>=0&&i<rows.Count){
                var x=rows[i];end();
                if(x.Link=="@space")space();
                else if(x.Link=="@index")ShowCatalog(shell,root);
                else if(x.Link=="@more"){go(Global);setQuery?.Invoke(input.Text);}
                else if(x.Group is "目录" or "文件夹")go(x.Link);
                else Open(x.Link);
            }
        }
        async void Find(){
            active?.Cancel();
            using var next=CancellationTokenSource.CreateLinkedTokenSource(life);
            active=next;var token=next.Token;
            string q=input.Text.Trim();var home=workHome;
            list.Items.Clear();rows=[];state.Text="正在匹配…";
            try{
                if(q.Length>0)await Task.Delay(165,token);
                var installed=q.Length==0?new List<Entry>():await apps.Value.WaitAsync(token);
                var found=await Task.Run(()=>Lookup(q,home,installed,token),token);
                if(token.IsCancellationRequested)return;
                rows=found;
                foreach(var x in rows){
                    var row=Box("74 *");
                    Put(row,Txt(x.Group,13,Soft));
                    var label=Put(row,new StackPanel{Margin=new(0,5,0,5)},1);
                    Put(label,Txt(x.Name,15,Ink,true));
                    if(x.Group is "文件" or "文件夹")Put(label,Txt(x.Link,13,Soft));
                    list.Items.Add(row);
                }
                list.SelectedIndex=0;
                state.Text=q.Length==0?"常用入口":"名称匹配   ·   本地快照与 Windows 索引";
            }catch(OperationCanceledException){}
            catch{if(active==next)state.Text="搜索暂时不可用";}
            finally{if(active==next)active=null;}
        }
        input.TextChanged+=(_,_)=>Find();
        area.PreviewKeyDown+=(_,e)=>{
            if(e.Key==Key.Enter){e.Handled=true;Launch();}
            else if(e.Key==Key.K&&Keyboard.Modifiers==ModifierKeys.Control){e.Handled=true;end();go(Global);setQuery?.Invoke(input.Text);}
            else if(e.Key is Key.Down or Key.Up && rows.Count>0){
                e.Handled=true;
                list.SelectedIndex=Math.Clamp(list.SelectedIndex+(e.Key==Key.Down?1:-1),0,rows.Count-1);
                list.ScrollIntoView(list.SelectedItem);
            }
        };
        list.MouseDoubleClick+=(_,e)=>{if(ItemsControl.ContainerFromElement(list,e.OriginalSource as DependencyObject)!=null)Launch();};
        Find();input.Focus();
        Dispatcher.BeginInvoke(DispatcherPriority.Input,()=>{if(!life.IsCancellationRequested)input.Focus();});
    }
    Action<string>? setQuery;
}
