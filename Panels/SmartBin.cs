using System.Runtime.InteropServices;
namespace TideDock.Panels;

public sealed partial class DesktopPanel {
    // Keep the shell identity separate from the original location. Never open a
    // deleted object as a live file or modify the recycle directory directly.
    sealed record BinRow(Item Row,string Identity,string Kind,string Source);
    static string BinKind(string name,bool folder){
        if(folder)return "文件夹";
        var ext=Path.GetExtension(name).ToLowerInvariant();
        if(PhotoTypes.Contains(ext))return "图片";
        if(MovieTypes.Contains(ext))return "视频";
        return ext switch{
            ".doc" or ".docx" or ".pdf" or ".xlsx" or ".xls" or ".ppt" or ".pptx" or ".txt" or ".md" or ".csv" or ".wps" or ".et" or ".dps" or ".odt"=>"文档",
            ".zip" or ".rar" or ".7z" or ".tar" or ".gz"=>"压缩包",
            ".flac" or ".wav" or ".mp3" or ".m4a" or ".ogg" or ".aac"=>"音频",
            _=>"其他"};
    }
    static Task<T> BinThread<T>(Func<T> read){
        var result=new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread=new Thread(()=>{
            try{result.SetResult(read());}
            catch(OperationCanceledException){result.TrySetCanceled();}
            catch(Exception e){result.TrySetException(e);}
        }){IsBackground=true,Name="TideDock.Recycle"};
        thread.SetApartmentState(ApartmentState.STA);thread.Start();return result.Task;
    }
    static void ReleaseBinObject(object? obj){
        if(obj!=null&&Marshal.IsComObject(obj))Marshal.ReleaseComObject(obj);
    }
    static void VisitBin(CancellationToken token,Func<dynamic,string,bool> visit){
        dynamic? shell=null,folder=null,items=null;
        try{
            shell=Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application",true)!)!;
            folder=shell.NameSpace(10);items=folder.Items();
            int count=items.Count;
            for(int i=0;i<count;i++){
                token.ThrowIfCancellationRequested();
                dynamic? file=null;
                try{
                    file=items.Item(i);
                    if(file==null)continue;
                    string id=file.Path;
                    if(!string.IsNullOrEmpty(id)&&!visit(file,id))break;
                }finally{ReleaseBinObject((object?)file);}
            }
        }finally{
            ReleaseBinObject((object?)items);ReleaseBinObject((object?)folder);ReleaseBinObject((object?)shell);
        }
    }
    static (List<BinRow> Rows,int Skipped) ReadBin(Dictionary<string,string> roots,CancellationToken token){
        var rows=new List<BinRow>();int skipped=0;
        var sources=roots.Where(x=>ValidSource(x.Key)).OrderByDescending(x=>x.Key.Length).ToArray();
        VisitBin(token,(file,id)=>{
            try{
                string name=file.ExtendedProperty("System.FileName") as string??file.Name;
                string from=file.ExtendedProperty("System.Recycle.DeletedFrom") as string??"";
                string path=Path.Combine(from,name);
                DateTime when=file.ExtendedProperty("System.Recycle.DateDeleted") is DateTime dt?dt:default;
                bool dir=file.IsFolder;
                object? size=file.ExtendedProperty("System.Size");
                long bytes=size==null?-1:Convert.ToInt64(size);
                var kind=BinKind(name,dir);
                var source=sources.FirstOrDefault(x=>path.StartsWith(x.Key.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase)).Value??"";
                var row=new Item(name,path,dir,source.Length>0?source:kind,when==default?"未知":when.ToString("yyyy/MM/dd  HH:mm"),
                    bytes<0?"—":SizeText(bytes),when,bytes);
                rows.Add(new(row,id,kind,source));
            }catch(Exception e) when(e is COMException or IOException or ArgumentException or FormatException or OverflowException){skipped++;}
            return true;
        });
        return(rows,skipped);
    }
    static string RestoreBin(BinRow selected,CancellationToken token){
        var target=selected.Row.Path;
        if(!ValidSource(target)||!Directory.Exists(Path.GetDirectoryName(target)))return "原目录不可用，请用系统回收站处理";
        if(Path.Exists(target))return "原位置已有同名项目，未覆盖。请用系统回收站处理";
        string status="项目已变动，请刷新";
        VisitBin(token,(file,id)=>{
            if(!PathOrder.Equals(id,selected.Identity))return true;
            string name=file.ExtendedProperty("System.FileName") as string??file.Name;
            string from=file.ExtendedProperty("System.Recycle.DeletedFrom") as string??"";
            if(!PathOrder.Equals(Path.Combine(from,name),target)||file.ExtendedProperty("System.Recycle.DateDeleted") is not DateTime stamp||
                stamp!=selected.Row.Modified||Path.Exists(target))return false;
            token.ThrowIfCancellationRequested();
            file.InvokeVerb("undelete");
            for(int i=0;i<30&&!Path.Exists(target)&&!token.IsCancellationRequested;i++)Thread.Sleep(70);
            status=Path.Exists(target)&&!Path.Exists(id)?"已还原到原位置":"尚未确认还原，请刷新或打开系统回收站";
            return false;
        });
        return status;
    }
    [ComImport,Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IBinOperation{
        void Advise();void Unadvise();void SetOperationFlags(uint flags);
        void SetProgressMessage();void SetProgressDialog();void SetProperties();void SetOwnerWindow();
        void ApplyPropertiesToItem();void ApplyPropertiesToItems();void RenameItem();void RenameItems();
        void MoveItem(nint item,nint parent,nint name,nint sink);void MoveItems();void CopyItem();void CopyItems();
        void DeleteItem(nint item,nint sink);
        void DeleteItems();void NewItem();void PerformOperations();
    }
    [DllImport("shell32.dll",PreserveSig=false)]
    static extern void SHGetIDListFromObject([MarshalAs(UnmanagedType.IUnknown)]object file,out nint pidl);
    [DllImport("shell32.dll",PreserveSig=false)]
    static extern void SHCreateItemFromIDList(nint pidl,in Guid iid,out nint item);
    static void PurgeSelection(BinRow[] targets,CancellationToken token){
        var wanted=targets.ToDictionary(x=>x.Identity,PathOrder);
        var op=(IBinOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(new("3AD05575-8857-4850-9277-11B85BDB8E09"),true)!)!;
        try{
            op.SetOperationFlags(0x614); // silent; already confirmed in the panel, no undo
            int queued=0;
            VisitBin(token,(file,id)=>{
                if(!wanted.TryGetValue(id,out var b))return true;
                string name=file.ExtendedProperty("System.FileName") as string??file.Name;
                string from=file.ExtendedProperty("System.Recycle.DeletedFrom") as string??"";
                if(!PathOrder.Equals(Path.Combine(from,name),b.Row.Path)||
                   file.ExtendedProperty("System.Recycle.DateDeleted") is not DateTime date||date!=b.Row.Modified)return true;
                SHGetIDListFromObject((object)file,out var pidl);
                try{
                    SHCreateItemFromIDList(pidl,new Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"),out var item);
                    try{op.DeleteItem(item,0);queued++;}finally{Marshal.Release(item);}
                }finally{Marshal.FreeCoTaskMem(pidl);}
                return queued<wanted.Count;
            });
            token.ThrowIfCancellationRequested();
            if(queued>0)op.PerformOperations();
        }finally{ReleaseBinObject(op);}
    }
    static bool BinMatches(BinRow b,string mode,string query,DateTime now){
        var r=b.Row;
        if(!r.Path.Contains(query,StringComparison.OrdinalIgnoreCase)&&!b.Source.Contains(query,StringComparison.OrdinalIgnoreCase)&&
            !b.Kind.Contains(query,StringComparison.OrdinalIgnoreCase))return false;
        return mode switch{
            "全部"=>true,"近 7 天"=>r.Modified>=now.AddDays(-7),"超 30 天"=>r.Modified!=default&&r.Modified<now.AddDays(-30),
            "大文件"=>r.Bytes>=100L*1024*1024,"收件箱"=>b.Source.Length>0,_=>mode==b.Kind};
    }
    void ShowSmartBin(Grid shell,Grid root){
        var (body,_,life)=ToolView(shell,root,"智能回收站   /   Windows 同步");
        var panel=Put(body,Box("*","48 44 36 * 42 44"));
        var bar=Put(panel,Box("* 12 110 100 148"));
        var search=Field(bar,"搜索文件名、原路径、收件软件或类型");
        var tabs=Put(panel,Row(),0,1);
        var head=Put(panel,Box("* 182 125 90"),0,2);
        var list=Put(panel,new ListBox{Background=hit,Foreground=Ink,BorderThickness=new(0),HorizontalContentAlignment=HorizontalAlignment.Stretch},0,3);
        AutomationProperties.SetName(list,"回收站项目");
        ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetVirtualizationMode(list,VirtualizationMode.Recycling);MakeRows(list);
        var empty=Put(panel,Txt("",15,Soft),0,3);empty.HorizontalAlignment=HorizontalAlignment.Center;empty.IsHitTestVisible=false;
        var detail=Put(panel,Txt("",13,Ink),0,4);
        list.SelectionMode=SelectionMode.Extended;
        var bottom=Put(panel,Box("* 78 90 148 128 126"),0,5);
        var status=Put(bottom,Txt("",13,Soft));
        List<BinRow> rows=[];string mode="全部";int sort=1,skipped=0;bool desc=true,busy=false,confirm=false;
        BinRow? Current()=>list.SelectedItem is Item selected?rows.FirstOrDefault(x=>ReferenceEquals(x.Row,selected)):null;
        TextBlock BinCaption(string text,double size,Brush color,bool bold=false){
            var label=Txt(text,size,color,bold);
            label.TextAlignment=TextAlignment.Center;
            label.HorizontalAlignment=HorizontalAlignment.Stretch;
            label.VerticalAlignment=VerticalAlignment.Center;
            return label;
        }
        var actionText=BinCaption("还原到原位置",14,Ink,true);
        string pending="";BinRow[] snapshot=[];
        Button restore=null!,cancel=null!,purge=null!,clear=null!;
        var selectAll=Put(bottom,Btn(BinCaption("全选",14,Ink),"全选当前列表",()=>list.SelectAll(),76,36,Card),1);
        var selectNone=Put(bottom,Btn(BinCaption("全不选",14,Ink),"全不选",()=>list.UnselectAll(),88,36,Card),2);
        restore=Put(bottom,Btn(actionText,"还原到原位置",()=>Ask("还原"),146,36,Card),3);
        cancel=Put(bottom,Btn(BinCaption("取消",14,Soft),"取消还原",Selection,88),2);
        purge=Put(bottom,Btn(BinCaption("彻底删除",14,Ink,true),"彻底删除",()=>Ask("彻底删除"),126),4);
        clear=Put(bottom,Btn(BinCaption("一键清空",14,Ink,true),"一键清空",()=>Ask("清空"),124),5);
        void Selection(){
            pending="";snapshot=[];int n=list.SelectedItems.Count;
            AutomationProperties.SetName(restore,"还原到原位置");restore.ToolTip="还原到原位置";
            selectAll.IsEnabled=!busy&&list.Items.Count>n;
            selectNone.Visibility=Visibility.Visible;
            selectNone.IsEnabled=!busy&&n>0;
            confirm=false;cancel.Visibility=Visibility.Collapsed;actionText.Text=n>1?"批量还原":"还原到原位置";
            restore.IsEnabled=purge.IsEnabled=!busy&&n>0;clear.IsEnabled=!busy&&rows.Count>0;
            detail.Text=n>1?$"已选择 {n} 项  ·  同名冲突将跳过":Current() is {} b?"原位置  ·  "+b.Row.Path:"Ctrl / Shift 多选，Ctrl+A 全选当前列表";
            detail.ToolTip=detail.Text;
        }
        void Paint(){
            if(busy)return;
            var now=DateTime.Now;var query=search.Text.Trim();
            var filtered=rows.Where(x=>BinMatches(x,mode,query,now)).Select(x=>x.Row);
            Func<Item,object> key=sort switch{1=>x=>x.Modified,2=>x=>x.Type,3=>x=>x.Bytes,_=>x=>x.Name};
            var show=(desc?filtered.OrderByDescending(key):filtered.OrderBy(key)).ToArray();
            list.ItemsSource=show;Selection();
            empty.Text=show.Length>0?"":rows.Count==0&&skipped==0?"回收站是空的":"没有符合条件的项目";
            status.Text=$"{mode}   ·   {show.Length:N0} / {rows.Count:N0} 项   ·   已知大小 {SizeText(show.Sum(x=>Math.Max(0,x.Bytes)))}"+
                (skipped>0?$"   ·   {skipped} 项未读取":"")+(mode=="大文件"?"   ·   ≥ 100 MB":"");
        }
        async void Load(BinRow[]? target=null,string operation=""){
            if(busy||life.IsCancellationRequested)return;
            busy=true;list.ItemsSource=null;rows=[];Selection();empty.Text=target==null?"正在读取系统回收站…":"正在"+operation+"…";status.Text="";
            var sources=InboxSources;
            try{
                string message="";
                if(target!=null)message=await BinThread(()=>{
                    if(operation!="还原"){PurgeSelection(target,life);return "";}
                    int done=0;string last="";
                    foreach(var b in target){
                        life.ThrowIfCancellationRequested();
                        try{last=RestoreBin(b,life);if(last.StartsWith("已还原"))done++;}
                        catch(COMException){last="未完成还原，请刷新";}
                    }
                    return target.Length==1?last:$"已还原 {done} 项，跳过或未确认 {target.Length-done} 项";
                });
                if(life.IsCancellationRequested)return;
                var data=await BinThread(()=>ReadBin(PanelInbox(sources,life),life));
                if(life.IsCancellationRequested)return;
                (rows,skipped)=data;busy=false;Paint();
                if(target!=null&&operation!="还原"){
                    var remaining=rows.Select(x=>x.Identity).ToHashSet(PathOrder);
                    message=$"提交 {target.Length} 项，仍在回收站 {target.Count(x=>remaining.Contains(x.Identity))} 项，未读取 {skipped} 项";
                }
                if(message.Length>0){detail.Text=message;detail.ToolTip=message;reload?.Invoke();}
            }catch(OperationCanceledException){}
            catch{if(!life.IsCancellationRequested){busy=false;empty.Text="操作未完成，请刷新或打开系统回收站";status.Text="系统回收站暂不可用";}}
        }
        void Ask(string kind){
            if(busy)return;
            if(confirm&&kind=="还原"){Load(snapshot,pending);return;}
            var selected=list.SelectedItems.Cast<Item>().ToHashSet(ReferenceEqualityComparer.Instance);
            snapshot=rows.Where(x=>kind=="清空"||selected.Contains(x.Row)).ToArray();
            if(snapshot.Length==0)return;
            pending=kind;confirm=true;selectNone.Visibility=Visibility.Collapsed;selectAll.IsEnabled=false;cancel.Visibility=Visibility.Visible;
            purge.IsEnabled=clear.IsEnabled=false;restore.IsEnabled=true;
            actionText.Text="确认"+kind;
            if(kind!="还原"){AutomationProperties.SetName(restore,actionText.Text);restore.ToolTip=actionText.Text;}
            detail.Text=kind=="还原"?(snapshot.Length==1?"确认还原至  ·  "+snapshot[0].Row.Path:$"还原所选 {snapshot.Length} 项到各自原位置，同名跳过"):
                (kind=="清空"?"清空所有磁盘的回收站（包括筛选外）":"彻底删除所选")+$" {snapshot.Length} 项，含文件夹内全部内容，不可撤销！";
            detail.ToolTip=detail.Text;
        }
        void DrawModes(){
            tabs.Children.Clear();
            foreach(var name in new[]{"全部","近 7 天","超 30 天","大文件","收件箱","文档","图片","视频","音频","压缩包","文件夹","其他"})
                Put(tabs,Btn(BinCaption(name,13,mode==name?Ink:Soft,mode==name),name,()=>{mode=name;DrawModes();Paint();},80,32,mode==name?Card:Clear));
        }
        DrawModes();
        Put(bar,Btn(BinCaption("最近删除",13,Ink),"按删除时间倒序",()=>{sort=1;desc=true;Paint();}),2);
        Put(bar,Btn(BinCaption("刷新",13,Ink),"刷新回收站",()=>Load()),3);
        Put(bar,Btn(BinCaption("系统回收站 ↗",14,Ink,true),"打开系统回收站",()=>Open("shell:RecycleBinFolder"),144,34,Card),4);
        string[] titles=["名称","删除时间","来源 / 类型","大小"];
        for(int i=0;i<4;i++){
            int column=i;Put(head,Btn(BinCaption(titles[i],13,Soft,true),titles[i],()=>{desc=sort==column?!desc:column is 1 or 3;sort=column;Paint();},0,32),i);
        }
        list.SelectionChanged+=(_,_)=>Selection();search.TextChanged+=(_,_)=>Paint();
        var prior=filePreviewKey;
        filePreviewKey=e=>{if(e.Key==Key.F5){Load();return true;}if(e.Key==Key.Escape&&confirm){Selection();return true;}return prior?.Invoke(e)??false;};
        Load();
    }
}
