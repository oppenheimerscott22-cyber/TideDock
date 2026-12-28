using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Data;
namespace TideDock.Panels;

public sealed partial class DesktopPanel {
    record Item(string Name,string Path,bool Folder,string Type,string Stamp,string Size,DateTime Modified,long Bytes){
        public long FreeBytes {get;init;}
    }
    sealed class FolderTab(string path){
        public string Path=path;
        public string Query="";
        public readonly Stack<string> Back=new(),Next=new();
    }
    static string Folder(Environment.SpecialFolder key)=>Environment.GetFolderPath(key);
    readonly List<FolderTab> tabs=[new(Folder(Environment.SpecialFolder.UserProfile))];
    int current,folderGeneration;
    Action? reload;
    Action? stopFiles,resumeFiles;
    Func<KeyEventArgs,bool>? filePreviewKey;
    ListBox? dragOrigin;
    static string SizeText(long bytes){
        double val=bytes;int i=0;while(val>=1024&&i<4){i++;val/=1024;}
        return val.ToString(i==0?"0":"0.#")+" "+new[]{"B","KB","MB","GB","TB"}[i];
    }
    static List<Item> Items(string path,CancellationToken cancel){
        var rows=new List<Item>();
        var opts=new EnumerationOptions{IgnoreInaccessible=true,AttributesToSkip=FileAttributes.System|FileAttributes.Hidden};
        foreach(var file in new DirectoryInfo(path).EnumerateFileSystemInfos("*",opts)){
            cancel.ThrowIfCancellationRequested();
            try{
                var stamp=file.LastWriteTime;long length=file is FileInfo f?f.Length:-1;
                var type=length<0?"文件夹":string.IsNullOrEmpty(file.Extension)?"文件":file.Extension.TrimStart('.').ToUpperInvariant()+" 文件";
                rows.Add(new(file.Name,file.FullName,length<0,type,stamp.ToString("yyyy/M/d  HH:mm"),length<0?"":SizeText(length),stamp,length));
            }catch(IOException){}catch(UnauthorizedAccessException){}
        }
        return rows;
    }
    void EnableFileDrag(ListBox list){
        list.SelectionMode=SelectionMode.Extended;
        Item? anchor=null;
        Point start=default;
        bool preserve=false;
        list.PreviewMouseLeftButtonDown+=(_,e)=>{
            anchor=null;
            if(e.ClickCount!=1 || e.OriginalSource is not DependencyObject hit ||
                ItemsControl.ContainerFromElement(list,hit) is not ListBoxItem {Content:Item item} row)return;
            anchor=item;
            start=e.GetPosition(list);
            // Keep an existing Ctrl/Shift selection until the gesture is known
            // to be a plain click rather than the start of a group drag.
            preserve=row.IsSelected && list.SelectedItems.Count>1 && Keyboard.Modifiers==ModifierKeys.None;
            if(preserve){list.CaptureMouse();e.Handled=true;}
        };
        list.PreviewMouseLeftButtonUp+=(_,e)=>{
            var item=anchor;anchor=null;
            if(item==null || !preserve)return;
            list.ReleaseMouseCapture();
            list.UnselectAll();list.SelectedItem=item;e.Handled=true;
        };
        list.LostMouseCapture+=(_,_)=>anchor=null;
        list.PreviewMouseMove+=(_,e)=>{
            if(anchor==null || e.LeftButton!=MouseButtonState.Pressed){anchor=null;return;}
            var pt=e.GetPosition(list);
            if(Math.Abs(pt.X-start.X)<SystemParameters.MinimumHorizontalDragDistance &&
               Math.Abs(pt.Y-start.Y)<SystemParameters.MinimumVerticalDragDistance)return;
            var item=anchor;anchor=null;
            if(!list.SelectedItems.Contains(item))return;
            string[] paths=list.SelectedItems.Cast<Item>().Select(row=>row.Path).ToArray();
            list.ReleaseMouseCapture();
            e.Handled=true;
            try{
                // Copy only. Moving/deleting originals is not a panel operation.
                var data=new DataObject(DataFormats.FileDrop,paths,false);
                dragOrigin=list;
                DragDrop.DoDragDrop(list,data,DragDropEffects.Copy);
            }catch(COMException){Note("未能开始拖放，原文件未改动");}
            finally{dragOrigin=null;}
        };
    }
    sealed class FileSide(Func<FolderTab> tab){
        public FolderTab Tab=>tab();
        public string Path=>Tab.Path;
        public Grid Body=null!,Nav=null!;
        public StackPanel Tools=null!;
        public ListBox List=null!;
        public Border DropCue=null!,Header=null!;
        public TextBlock Status=null!;
        public TextBox Location=null!,Search=null!;
        public Action Refresh=null!,Cancel=null!;
        public Action<string> Go=null!;
    }
    void FileReveal(FrameworkElement visual){
        if(!PanelEntrance.Enabled(MotionEnabled))return;
        var offset=new TranslateTransform();
        visual.RenderTransform=offset;
        offset.BeginAnimation(TranslateTransform.YProperty,new System.Windows.Media.Animation.DoubleAnimation(9,0,TimeSpan.FromMilliseconds(145)){
            EasingFunction=new System.Windows.Media.Animation.CubicEase{EasingMode=System.Windows.Media.Animation.EasingMode.EaseOut}});
        visual.BeginAnimation(OpacityProperty,new System.Windows.Media.Animation.DoubleAnimation(.5,1,TimeSpan.FromMilliseconds(110)));
    }

    FrameworkElement FilesPage(){
        var shell=Box();
        var root=Put(shell,Box("*","46 54 48 * 36"));
        var first=Put(root,Box("a * 134"));
        var strip=Put(first,Row());
        DragGrip(first,1);
        var frame=Put(root,Box("186 1 * 0 0"),0,3);
        var shortcuts=new StackPanel();
        Put(frame,Pad(Scroll(shortcuts),8,6,8,6));
        Put(frame,new Border{Background=Line},1);
        Put(frame,new Border{Background=Line},3);
        var rules=book.Get("Explorer","Grid#CommandBarControlRootGrid");
        Put(root,new Border{Background=B(rules["BorderBrush"]),Height=1,VerticalAlignment=VerticalAlignment.Bottom},0,2);
        var other=new FolderTab(DownloadsFolder());
        if(!Directory.Exists(other.Path))other.Path=Folder(Environment.SpecialFolder.UserProfile);
        var leftSide=new FileSide(()=>tabs[current]);
        var rightSide=new FileSide(()=>other);
        var active=leftSide;
        bool split=false;
        var splitText=Txt("双栏  F6",13.5,Ink,true);
        var label=Box("32 *");Put(label,Glyph("\uE89F",16));Put(label,splitText,1);
        Put(first,Btn(label,"切换双栏 · F6",ToggleSplit,126,34),2);
        void Activate(FileSide side){
            active=side;
            foreach(var s in new[]{leftSide,rightSide}){
                s.Nav.Visibility=s.Tools.Visibility=s.Status.Visibility=s==side?Visibility.Visible:Visibility.Collapsed;
                s.Header.Background=s==side?selectedTab:Clear;
            }
        }
        void ToggleSplit(){
            split=!split;
            splitText.Text=split?"单栏  F6":"双栏  F6";
            frame.ColumnDefinitions[3].Width=new GridLength(split?1:0);
            frame.ColumnDefinitions[4].Width=split?new GridLength(1,GridUnitType.Star):new GridLength(0);
            rightSide.Body.Visibility=leftSide.Header.Visibility=split?Visibility.Visible:Visibility.Collapsed;
            Activate(leftSide);
            if(split){rightSide.Refresh();FileReveal(rightSide.Body);}
            else rightSide.Cancel();
        }
        void AddTab(){
            if(tabs.Count==7){Note("最多同时打开 7 个标签页");return;}
            tabs.Add(new(active.Path){Query=active.Tab.Query});current=tabs.Count-1;
            Activate(leftSide);leftSide.Refresh();
        }
        void RemoveTab(int k){
            if(tabs.Count==1){Note("至少保留一个标签页");return;}
            tabs.RemoveAt(k);if(k<current||current==tabs.Count)current--;
            Activate(leftSide);leftSide.Refresh();
        }
        void DrawTabs(){
            strip.Children.Clear();strip.Margin=new(10,2,0,0);
            for(int j=0;j<tabs.Count;j++){
                int k=j;string dir=tabs[k].Path,title=Virtual(dir)?dir:new DirectoryInfo(dir).Name;
                var tab=Box("* 32");
                Put(tab,Btn(Label("\uE8B7",title),dir,()=>{current=k;Activate(leftSide);leftSide.Refresh();},0,34));
                Put(tab,Tool("\uE711","关闭标签页",()=>RemoveTab(k),30),1);
                var wrap=Put(strip,Pad(Tile(tab,k==current?selectedTab:Clear,8),0,0,4,0));wrap.Width=Math.Min(206,822d/tabs.Count-4);
            }
            Put(strip,Tool("\uE710","新标签页",AddTab));
        }
        SetupSide(leftSide,false);
        SetupSide(rightSide,true);
        Activate(leftSide);
        rightSide.Body.Visibility=leftSide.Header.Visibility=Visibility.Collapsed;
        reload=()=>leftSide.Refresh();
        stopFiles=()=>{leftSide.Cancel();rightSide.Cancel();closePreview?.Invoke();};
        resumeFiles=()=>{leftSide.Refresh();if(split)rightSide.Refresh();};
        fileKey=key=>{
            switch(key){
                case Key.F5:active.Refresh();break;
                case Key.F6:ToggleSplit();break;
                case Key.K:active.Go(Global);break;
                case Key.T:AddTab();break;
                case Key.W:RemoveTab(current);break;
                case Key.Tab:current=(current+1)%tabs.Count;Activate(leftSide);leftSide.Refresh();break;
                case Key.L:active.Location.Focus();active.Location.SelectAll();break;
                case Key.F:active.Search.Focus();active.Search.SelectAll();break;
            }
        };
        void Place(string icon,string name,string p){
            if(!string.IsNullOrEmpty(p))Put(shortcuts,Btn(Label(icon,name),name,()=>active.Go(p),0,36));
        }
        Place("\uE721","全局搜索   Ctrl+K",Global);
        Place("\uE715",Inbox,Inbox);
        Place("\uE770",Computer,Computer);
        Place("\uE80F","主页",Folder(Environment.SpecialFolder.UserProfile));
        Place("\uE7F4","桌面",Folder(Environment.SpecialFolder.DesktopDirectory));
        Place("\uE896","下载",DownloadsFolder());Place("\uE8A5","文档",Folder(Environment.SpecialFolder.MyDocuments));
        Place("\uEB9F",Pictures,Pictures);Place("\uE8D6","音乐",Folder(Environment.SpecialFolder.MyMusic));Place("\uE714",Videos,Videos);
        Place("\uE8B7",Sources,Sources);Place("\uE8B7",InboxRoots,InboxRoots);
        Put(shortcuts,Pad(new Border{Height=1,Background=Line},8,8,8,8));
        foreach(var drive in DriveInfo.GetDrives().Where(d=>d.DriveType==DriveType.Fixed))Place("\uEDA2","本地磁盘 ("+drive.Name[..2]+")",drive.Name);
        leftSide.Refresh();
        return Pane(shell,book.ExplorerGlass());

        void SetupSide(FileSide side,bool right){
            var address=side.Nav=Put(root,Pad(Box("38 38 38 38 * 12 290"),12,0,14,0),0,1);
            var location=side.Location=Field(address,"文件夹路径",4);
            var search=side.Search=Field(address,"筛选当前列表 · Ctrl+K 全局搜索",6);
            var toolbar=side.Tools=Put(root,Pad(Row(),12,0,12,0),0,2);
            var status=side.Status=Put(root,Pad(Txt("",12,Soft),18,0,458,0),0,4);
            var body=side.Body=Put(frame,Box("*","a 36 *"),right?4:2);
            var badge=Box("38 38 *");
            var caption=Put(badge,Pad(Txt("",13,Ink,true),4,0,4,0),2);
            side.Header=Put(body,Pad(Tile(badge,Clear,8),6,0,6,0));
            body.PreviewMouseDown+=(_,_)=>{if(active!=side)Activate(side);};
            body.GotKeyboardFocus+=(_,_)=>{if(active!=side)Activate(side);};
            var head=Put(body,Box("* 182 125 90"),0,1);
            var list=side.List=Put(body,new ListBox{Background=hit,BorderThickness=new(0),HorizontalContentAlignment=HorizontalAlignment.Stretch,Foreground=Ink},0,2);
            AutomationProperties.SetName(list,right?"右栏内容":"当前文件夹内容");
            side.DropCue=Put(body,new Border{BorderBrush=Accent,BorderThickness=new(1.5),CornerRadius=new(10),Margin=new(3),
                IsHitTestVisible=false,Visibility=Visibility.Collapsed},0,2);
            EnableFileDrag(list);EnableTransfer(side,()=>split);
            ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);
            VirtualizingPanel.SetVirtualizationMode(list,VirtualizationMode.Recycling);
            var hint=Put(body,Txt("",14,Soft),0,2);
            hint.HorizontalAlignment=HorizontalAlignment.Center;hint.IsHitTestVisible=false;
            static void Fit(Grid row,bool narrow){
                row.ColumnDefinitions[1].Width=new(narrow?0:182);
                row.ColumnDefinitions[2].Width=new(narrow?100:125);
                row.ColumnDefinitions[3].Width=new(narrow?0:90);
            }
            head.SizeChanged+=(_,_)=>Fit(head,head.ActualWidth<620);
            MakeRows(list);
            var headings=new List<TextBlock>();
            string[] columns=["名称","修改日期","类型","大小"];
            List<Item> data=[];
            int sort=0;bool reverse=false,changing=false;
            string? loaded=null;
            CancellationTokenSource? reading=null;
            Put(badge,Tool("\uE72B","后退",()=>Move(true)));
            Put(badge,Tool("\uE74A","向上",Up),1);
            for(int i=0;i<4;i++){
                int col=i;var text=Txt(columns[i],13,Ink,true);headings.Add(text);
                Put(head,Btn(Pad(text,8,0,0,0),columns[i],()=>{reverse=sort==col&&!reverse;sort=col;Paint();},0,32),i);
            }
            void Cancel(){
                reading?.Cancel();reading=null;
                side.DropCue.Visibility=Visibility.Collapsed;
            }
            side.Cancel=Cancel;
            void Paint(){
                var term=search.Text.Trim();
                var rows=side.Path==Global?data:data.Where(x=>(side.Path is Pictures or Videos or Inbox?x.Path:x.Name)
                    .Contains(term,StringComparison.CurrentCultureIgnoreCase)||x.Type.Contains(term,StringComparison.CurrentCultureIgnoreCase));
                Func<Item,object> key=sort switch{
                    1 when side.Path==Computer=>x=>x.FreeBytes,
                    1 when side.Path is Sources or InboxRoots=>x=>x.Stamp,
                    1=>x=>x.Modified,2=>x=>x.Type,3=>x=>x.Bytes,_=>x=>x.Name};
                var group=rows.OrderByDescending(x=>x.Folder);
                var array=sort<0?rows.ToArray():(reverse?group.ThenByDescending(key):group.ThenBy(key)).ToArray();
                list.ItemsSource=array;
                status.Text=$"{array.Length:N0} 个项目    ·    "+(split?"拖至另一栏复制，同名保留两份":"空格预览    ·    F6 双栏    ·    Ctrl+K 全局搜索");
                hint.Text=array.Length==0?"没有符合条件的项目":"";
            }
            void ShowResults(List<Item> rows,bool complete,bool deep){
                if(dragOrigin==list&&!complete)return;
                var selected=list.SelectedItems.Cast<Item>().ToArray();
                data=rows;Paint();
                foreach(var prior in selected)if(rows.Contains(prior))list.SelectedItems.Add(prior);
                hint.Text=rows.Count==0?(complete?"未找到匹配项":"正在搜索…"):"";
                status.Text=(complete?"":"搜索中   ·   ")+(rows.Count>=SearchLimit?"已显示前 500 项，请细化关键词":$"{rows.Count} 项")+
                    (deep?"   ·   本地固定磁盘":"   ·   系统索引和常用目录   ·   按 Enter 深搜本地磁盘");
            }
            async void Find(bool deep){
                Cancel();
                string query=side.Tab.Query=search.Text.Trim();
                data=[];list.ItemsSource=null;sort=-1;
                if(query.Length==0){
                    hint.Text="输入文件名、拼音或首字母";
                    status.Text="即时搜索常用目录和系统索引    ·    Enter 深搜本地磁盘";
                    return;
                }
                var read=reading=new CancellationTokenSource();
                var token=read.Token;var sources=MediaSources;var inbox=InboxSources;
                hint.Text="正在搜索…";status.Text=deep?"正在跨盘查找…":"正在匹配…";
                try{
                    if(!deep)await Task.Delay(245,token);
                    void Publish(List<Item> rows){
                        if(token.IsCancellationRequested||Dispatcher.HasShutdownStarted)return;
                        Dispatcher.BeginInvoke(DispatcherPriority.Background,()=>{
                            if(!dead&&reading==read)ShowResults(rows,false,deep);
                        });
                    }
                    var rows=await Task.Run(()=>Discover(query,deep,sources,inbox,token,Publish),token);
                    if(!dead&&reading==read)ShowResults(rows,true,deep);
                }catch(OperationCanceledException){}
                catch{if(reading==read){hint.Text="搜索暂不可用";status.Text="请刷新重试";}}
                finally{if(reading==read)reading=null;read.Dispose();}
            }
            async void Load(){
                ++folderGeneration;Cancel();
                var dir=side.Path;
                if(loaded!=dir){loaded=dir;reverse=dir is Pictures or Videos or Inbox;sort=reverse?1:0;}
                string[] names=dir switch{
                    Computer=>["驱动器","可用空间","格式","总容量"],
                    Sources or InboxRoots=>["文件夹路径","状态","来源",""],
                    Pictures or Videos or Global=>["名称","修改日期","所在目录","大小"],
                    Inbox=>["名称","修改日期","来源","大小"],
                    _=>["名称","修改日期","类型","大小"]
                };
                for(int i=0;i<headings.Count;i++){
                    headings[i].Text=names[i];
                    var button=(Button)head.Children[i];
                    AutomationProperties.SetName(button,names[i]);
                    if(button.ToolTip is ToolTip {Content:TextBlock tip})tip.Text=names[i];
                    button.Visibility=names[i]==""?Visibility.Hidden:Visibility.Visible;
                }
                changing=true;
                location.Text=dir;caption.Text=(right?"右   /   ":"左   /   ")+(Virtual(dir)?dir:new DirectoryInfo(dir).Name);
                if(search.Tag is TextBlock placeholder)placeholder.Text=dir==Global?"拼音或文件名 · Enter 全盘":"筛选当前列表 · Ctrl+K 全局搜索";
                search.Text=dir==Global?side.Tab.Query:"";changing=false;
                if(!right)DrawTabs();
                data=[];list.ItemsSource=null;status.Text="正在读取…";hint.Text="";
                if(dir==Global){Find(false);return;}
                var read=reading=new CancellationTokenSource();
                var token=read.Token;var sources=MediaSources;var inbox=InboxSources;
                try{
                    var items=await Task.Run(()=>dir switch{
                        Computer=>Drives(),
                        Inbox or InboxRoots=>Incoming(ReceiveFolders(inbox),dir==InboxRoots,token),
                        Pictures or Videos or Sources=>Library(dir,AutoFolders(),sources,token),
                        _=>Items(dir,token)
                    },token);
                    if(dead||reading!=read||page!=0)return;
                    data=items;Paint();
                    if(dir==Inbox)status.Text=$"{items.Count} 项   ·   按文件修改时间排序   ·   F5 刷新   ·   可按来源筛选";
                }catch(OperationCanceledException){}
                catch{if(reading==read){hint.Text="当前目录不可用，请返回上一级。";status.Text="未能读取";}}
                finally{if(reading==read)reading=null;read.Dispose();}
            }
            side.Refresh=Load;
            void Go(string dest){
                if(!Virtual(dest)&&(string.IsNullOrWhiteSpace(dest)||!Path.IsPathFullyQualified(dest)||!Directory.Exists(dest))){Note("请输入有效的文件夹路径");return;}
                if(!Virtual(dest))dest=Path.TrimEndingDirectorySeparator(Path.GetFullPath(dest));
                var tab=side.Tab;
                if(tab.Path!=dest){tab.Back.Push(tab.Path);tab.Next.Clear();tab.Path=dest;}
                Load();
                if(dest==Global){search.Focus();search.SelectAll();}
            }
            side.Go=Go;
            void Move(bool back){
                var tab=side.Tab;var from=back?tab.Back:tab.Next;
                if(from.TryPop(out var p)){(back?tab.Next:tab.Back).Push(tab.Path);tab.Path=p;Load();}
            }
            void Up()=>Go(Virtual(side.Path)?Computer:Directory.GetParent(side.Path)?.FullName??Computer);
            Put(address,Tool("\uE72B","后退",()=>Move(true)));Put(address,Tool("\uE72A","前进",()=>Move(false)),1);
            Put(address,Tool("\uE74A","向上",Up),2);Put(address,Tool("\uE72C","刷新",Load),3);
            location.KeyDown+=(_,e)=>{if(e.Key==Key.Enter)Go(location.Text.Trim().Trim('"'));};
            search.TextChanged+=(_,_)=>{if(!changing){if(side.Path==Global)Find(false);else Paint();}};
            search.PreviewKeyDown+=(_,e)=>{
                if(e.Key==Key.Enter && side.Path==Global){e.Handled=true;Find(true);}
                if(e.Key==Key.Down && list.Items.Count>0){e.Handled=true;list.SelectedIndex=0;list.Focus();}
            };
            void Launch(Item? item){if(item==null)return;if(item.Folder)Go(item.Path);else Open(item.Path);}
            void Preview()=>ShowFilePreview(shell,root,list);
            list.MouseDoubleClick+=(_,e)=>{if(ItemsControl.ContainerFromElement(list,e.OriginalSource as DependencyObject) is ListBoxItem {Content:Item d})Launch(d);};
            list.PreviewKeyDown+=(_,e)=>{
                if(e.Key==Key.Enter)Launch(list.SelectedItem as Item);
                else if(e.Key==Key.Back)Move(true);
                else if(e.Key==Key.Space&&Keyboard.Modifiers==ModifierKeys.None){if(!e.IsRepeat)Preview();}
                else return;
                e.Handled=true;
            };
            void Command(string icon,string text,Action action,double width)=>Put(toolbar,Btn(Label(icon,text),text,action,width,34));
            Command("\uE8E5","打开",()=>Launch(list.SelectedItem as Item),84);
            Command("\uE890","预览",Preview,82);
            string? Target()=> (list.SelectedItem as Item)?.Path??(Virtual(side.Path)?null:side.Path);
            Command("\uE8C8","复制路径",()=>{if(Target() is not {} path){Note("请先选中项目");return;}Clipboard.SetText(path);Note("路径已复制");},112);
            Command("\uE838","所在文件夹",()=>{
                if(list.SelectedItem is Item {Folder:false} file && Path.GetDirectoryName(file.Path) is {} parent)Go(parent);
                else Note("请先选择文件");
            },130);
            Command("\uE8A1","Windows 原版",()=>{
                if(list.SelectedItem is Item {Folder:false} file){
                    try{Process.Start(new ProcessStartInfo("explorer.exe","/select,\""+file.Path+"\""){UseShellExecute=false});}
                    catch{Note("未能定位文件");}
                }else Open(Target()??"shell:MyComputerFolder");
            },145);
            Put(toolbar,Pad(new Border{Width=1,Height=19,Background=Line},4,0,8,0));
            void Source(bool inbox,bool remove){
                var path=Target();
                if(path!=null && File.Exists(path))path=Path.GetDirectoryName(path);
                var sources=inbox?InboxSources:MediaSources;
                if(path==null||!ValidSource(path)||(!remove&&!Directory.Exists(path))){Note("请选择本地文件夹，不要选整个盘");return;}
                if(remove!=sources.Contains(path,PathOrder)){Note(remove?"只能移除手动添加的来源":"该来源已添加");return;}
                string[] next=remove?sources.Where(x=>!PathOrder.Equals(x,path)).ToArray():[..sources,path];
                if(inbox){InboxSources=next;InboxChanged?.Invoke(next);}
                else{MediaSources=next;SourcesChanged?.Invoke(next);}
                Note(remove?"已移除手动来源，原件未改动":"已添加来源，不移动原件");
                foreach(var pane in new[]{leftSide,rightSide})
                    if((split||pane==leftSide)&&pane.Path is Inbox or InboxRoots or Sources or Videos or Pictures)pane.Refresh();
            }
            void SourceButtons(bool inbox,string caption){
                Put(toolbar,Pad(Txt(caption,13,Soft,true),15,0,4,0));
                Put(toolbar,Tool("\uE710","添加"+caption,()=>Source(inbox,false)));
                Put(toolbar,Tool("\uE738","移除"+caption+"（保留文件）",()=>Source(inbox,true)));
            }
            SourceButtons(false,Sources);SourceButtons(true,InboxRoots);
        }
    }
    void MakeRows(ListBox list){
        var rowTemplate=new DataTemplate(typeof(Item));
        var factory=new FrameworkElementFactory(typeof(Grid));
        factory.SetValue(HeightProperty,36d);
        factory.AddHandler(FrameworkElement.LoadedEvent,new RoutedEventHandler((s,e)=>{
            var cell=(Grid)s;
            void Render(){
                cell.Children.Clear();
                if(cell.DataContext is not Item data)return;
                if(data.Folder && Path.GetPathRoot(data.Path)==data.Path)cell.ToolTip=data.Path;
                else{
                    var text=Txt(data.Path,12.5,Brushes.White);text.MaxWidth=500;text.TextWrapping=TextWrapping.Wrap;
                    cell.ToolTip=new ToolTip{Content=text,HasDropShadow=false};
                }
                var line=Put(cell,Box("* 182 125 90"));
                void Size(){
                    bool narrow=cell.ActualWidth<600;
                    line.ColumnDefinitions[1].Width=new(narrow?0:182);
                    line.ColumnDefinitions[2].Width=new(narrow?100:125);
                    line.ColumnDefinitions[3].Width=new(narrow?0:90);
                }
                Size();line.SizeChanged+=(_,_)=>Size();
                var title=Put(line,Box("34 *"));
                Put(title,Glyph(data.Folder?"\uE8B7":"\uE8A5",17,data.Folder?folderInk:Accent));
                Put(title,Pad(Txt(data.Name,13.5),0,0,10,0),1);
                Put(line,Txt(data.Stamp,13,Soft),1);Put(line,Txt(data.Type,13,Soft),2);Put(line,Txt(data.Size,13,Soft),3);
            }
            if(cell.Tag==null){cell.Tag=true;cell.DataContextChanged+=(_,_)=>Render();}Render();
        }));
        rowTemplate.VisualTree=factory;list.ItemTemplate=rowTemplate;
        var itemStyle=new Style(typeof(ListBoxItem));
        var border=new FrameworkElementFactory(typeof(Border));border.SetValue(Border.CornerRadiusProperty,new CornerRadius(5));
        border.SetValue(Border.BackgroundProperty,new TemplateBindingExtension(BackgroundProperty));border.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        itemStyle.Setters.Add(new Setter(TemplateProperty,new ControlTemplate(typeof(ListBoxItem)){VisualTree=border}));
        itemStyle.Setters.Add(new Setter(BackgroundProperty,Clear));
        foreach(var pair in new[]{(IsMouseOverProperty,Hover),(ListBoxItem.IsSelectedProperty,Line)}){
            var tr=new Trigger{Property=pair.Item1,Value=true};tr.Setters.Add(new Setter(BackgroundProperty,pair.Item2));itemStyle.Triggers.Add(tr);
        }
        list.ItemContainerStyle=itemStyle;
    }
}
