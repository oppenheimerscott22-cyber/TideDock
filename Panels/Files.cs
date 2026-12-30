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
    public Action<bool>? FileDragChanged {get;set;}
    public Action? ShowTideSpace {get;set;}
    public Action<string[]>? CollectInSpace {get;set;}
    Action<string>? spaceEntry;
    public void SpaceFolder(string? path)=>spaceEntry?.Invoke(path??Inbox);
    static string SizeText(long bytes){
        double val=bytes;int i=0;while(val>=1024&&i<4){i++;val/=1024;}
        return val.ToString(i==0?"0":"0.#")+" "+new[]{"B","KB","MB","GB","TB"}[i];
    }
    static List<Item> Items(string path,CancellationToken cancel){
        var rows=new List<Item>();
        var opts=new EnumerationOptions{IgnoreInaccessible=true,AttributesToSkip=FileAttributes.System|FileAttributes.Hidden};
        foreach(var file in new DirectoryInfo(path).EnumerateFileSystemInfos("*",opts)){
            cancel.ThrowIfCancellationRequested();
            if(!OrdinaryName(file.Name))continue;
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
                FileDragChanged?.Invoke(true);
                DragDrop.DoDragDrop(list,data,DragDropEffects.Copy);
            }catch(COMException){Note("未能开始拖放，原文件未改动");}
            finally{dragOrigin=null;FileDragChanged?.Invoke(false);}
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
        const double tabInset=12;
        var first=Put(root,Box("a * 222"));
        var strip=Put(first,Pad(Row(),tabInset,0,0,0));
        // Keep the layout selector and drag target reachable even with seven tabs.
        strip.ClipToBounds=true;
        void FitTabs(){
            int count=strip.Children.Count-1;
            if(count<1)return;
            double available=Math.Max(0,first.ActualWidth-first.ColumnDefinitions[2].Width.Value-32-tabInset);
            strip.MaxWidth=available;
            double width=Math.Clamp((available-38)/count-4,0,206);
            for(int i=0;i<count;i++)((FrameworkElement)strip.Children[i]).Width=width;
        }
        first.SizeChanged+=(_,e)=>{if(e.WidthChanged)FitTabs();};
        DragGrip(first,1);
        var frame=Put(root,Box("186 1 *"),0,3);
        var panes=Put(frame,Box("* 0 0","* 0 0"),2);
        var shortcuts=new StackPanel();
        Put(frame,Pad(Scroll(shortcuts),8,6,8,6));
        Put(frame,new Border{Background=Line},1);
        var rules=book.Get("Explorer","Grid#CommandBarControlRootGrid");
        Put(root,new Border{Background=B(rules["BorderBrush"]),Height=1,VerticalAlignment=VerticalAlignment.Bottom},0,2);
        var other=new FolderTab(DownloadsFolder());
        if(!Directory.Exists(other.Path))other.Path=Folder(Environment.SpecialFolder.UserProfile);
        var leftSide=new FileSide(()=>tabs[current]);
        var rightSide=new FileSide(()=>other);
        var third=new FolderTab(leftSide.Path);
        var fourth=new FolderTab(other.Path);
        FileSide[] sides=[leftSide,rightSide,new(()=>third),new(()=>fourth)];
        var active=leftSide;
        var follow=FollowSources(root,sides);
        var channelRail=new StackPanel{Visibility=Visibility.Collapsed};
        var edit=Put(root,Pad(Box("148 8 * 8 80 72"),12,0,12,0),0,2);
        edit.Visibility=Visibility.Collapsed;
        var appName=Field(edit,"软件名称",0);
        var folderName=Field(edit,"接收文件夹路径（可粘贴）",2);
        TextBlock CenterCaption(string name,double size,Brush color,bool bold=false){
            var text=Txt(name,size,color,bold);
            text.TextAlignment=TextAlignment.Center;
            text.HorizontalAlignment=HorizontalAlignment.Center;
            return text;
        }
        void Channels(){
            channelRail.Children.Clear();
            Put(channelRail,Btn(Label("\uE710","新增来源"),"添加软件或接收目录",EditSource));
            Put(channelRail,Btn(Label("\uE8B7","管理目录"),InboxRoots,()=>active.Go(InboxRoots)));
            foreach(var name in InboxNames())
                Put(channelRail,Btn(Pad(Txt(name,13.5,Ink),36,0,4,0),name,()=>active.Go(ChannelPrefix+name),0,32));
        }
        void ShowChannels()=>channelRail.Visibility=active.Path is Inbox or InboxRoots||IsChannel(active.Path)?Visibility.Visible:Visibility.Collapsed;
        void EditSource(){
            appName.Text=IsChannel(active.Path)?active.Path[ChannelPrefix.Length..]:"";
            var path=(active.List.SelectedItem as Item)?.Path??active.Path;
            folderName.Text=Virtual(path)?"":File.Exists(path)?Path.GetDirectoryName(path)??"":ValidSource(path)?path:"";
            active.Tools.Visibility=Visibility.Collapsed;
            edit.Visibility=Visibility.Visible;FileReveal(edit);
            (appName.Text.Length==0?appName:folderName).Focus();
        }
        void EndEdit(){
            edit.Visibility=Visibility.Collapsed;active.Tools.Visibility=Visibility.Visible;
        }
        void RefreshInbox(){
            foreach(var pane in sides)
                if(pane.Body.Visibility==Visibility.Visible&&FollowView(pane.Path))pane.Refresh();
        }
        void BindSource(){
            var name=appName.Text.Trim();
            if(name.Length is 0 or >24||name.Contains('|')||name.Any(char.IsControl)){Note("请输入 1–24 字的软件名，不含 |");return;}
            name=InboxNames().FirstOrDefault(n=>PathOrder.Equals(n,name))??name;
            var path=folderName.Text.Trim().Trim('"');
            try{
                if(!ValidSource(path))throw new ArgumentException();
                path=Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
                if(!ValidSource(path)||new DriveInfo(path).DriveType==DriveType.Network||!Directory.Exists(path))throw new ArgumentException();
            }catch(Exception ex) when(ex is ArgumentException or IOException or NotSupportedException){Note("请输入现有的本地文件夹，不要选整个盘");return;}
            var prior=InboxSources.FirstOrDefault(x=>PathOrder.Equals(ReadInboxSource(x).Path,path));
            if(prior!=null){Note("该目录已绑定至 "+ReadInboxSource(prior).Name+"，请先从收件来源移除");return;}
            InboxSources=[..InboxSources,name+"|"+path];InboxChanged?.Invoke(InboxSources);
            EndEdit();RefreshInbox();active.Search.Clear();active.Go(ChannelPrefix+name);Note("已绑定至 "+name+"，不移动原件");
        }
        Put(edit,Btn(CenterCaption("保存",14,Ink,true),"保存来源",BindSource),4);
        Put(edit,Btn(CenterCaption("取消",14,Soft),"取消",EndEdit),5);
        edit.PreviewKeyDown+=(_,e)=>{
            if(e.Key==Key.Enter){e.Handled=true;BindSource();}
            else if(e.Key==Key.Escape){e.Handled=true;EndEdit();}
        };
        int mode=1;
        double fractionX=.5,fractionY=.5;
        bool split=false;
        string? movingTab=null;
        GridSplitter vertical=null!,horizontal=null!;
        var modes=Put(first,Row(),2);
        modes.VerticalAlignment=VerticalAlignment.Center;
        var choices=new List<Border>();
        void Activate(FileSide side){
            active=side;
            ShowChannels();
            foreach(var s in sides){
                s.Nav.Visibility=s.Tools.Visibility=s.Status.Visibility=s==side?Visibility.Visible:Visibility.Collapsed;
                s.Header.Background=s==side?selectedTab:Clear;
            }
            if(edit.Visibility==Visibility.Visible)active.Tools.Visibility=Visibility.Collapsed;
        }
        GridSplitter Splitter(bool across){
            var bar=Put(panes,new GridSplitter{Background=Line,HorizontalAlignment=HorizontalAlignment.Stretch,VerticalAlignment=VerticalAlignment.Stretch,
                ResizeDirection=across?GridResizeDirection.Columns:GridResizeDirection.Rows,ResizeBehavior=GridResizeBehavior.PreviousAndNext,
                ToolTip="拖动调整比例，双击平分"},across?1:0,across?0:1);
            if(across)Grid.SetRowSpan(bar,3);else Grid.SetColumnSpan(bar,3);
            bar.MouseDoubleClick+=(_,e)=>{if(across)fractionX=.5;else fractionY=.5;Resize();e.Handled=true;};
            bar.DragCompleted+=(_,_)=>{
                if(across)fractionX=Math.Clamp(panes.ColumnDefinitions[0].ActualWidth/Math.Max(1,panes.ActualWidth-6),.26,.74);
                else fractionY=Math.Clamp(panes.RowDefinitions[0].ActualHeight/Math.Max(1,panes.ActualHeight-6),.32,.68);
            };
            return bar;
        }
        vertical=Splitter(true);horizontal=Splitter(false);
        void Resize(){
            bool x=mode is 2 or 4,y=mode is 3 or 4;
            vertical.Visibility=x?Visibility.Visible:Visibility.Collapsed;
            horizontal.Visibility=y?Visibility.Visible:Visibility.Collapsed;
            var c=panes.ColumnDefinitions;var r=panes.RowDefinitions;
            c[0].MinWidth=c[2].MinWidth=x?220:0;r[0].MinHeight=r[2].MinHeight=y?145:0;
            c[0].Width=new(x?fractionX:1,GridUnitType.Star);c[1].Width=new(x?6:0);c[2].Width=new(x?1-fractionX:0,GridUnitType.Star);
            r[0].Height=new(y?fractionY:1,GridUnitType.Star);r[1].Height=new(y?6:0);r[2].Height=new(y?1-fractionY:0,GridUnitType.Star);
        }
        void Layout(int next){
            mode=next;split=mode!=1;Resize();
            for(int i=0;i<choices.Count;i++)choices[i].Background=i+1==mode?selectedTab:Clear;
            for(int i=0;i<4;i++){
                var side=sides[i];bool visible=i==0 || i==1&&split || mode==4;
                Grid.SetColumn(side.Body,i%2==1&&mode!=3?2:0);Grid.SetRow(side.Body,i>=2||i==1&&mode==3?2:0);
                side.Header.Visibility=split?Visibility.Visible:Visibility.Collapsed;
                bool was=side.Body.Visibility==Visibility.Visible;
                side.Body.Visibility=visible?Visibility.Visible:Visibility.Collapsed;
                if(!visible){side.Cancel();side.List.ItemsSource=null;}
                else if(!was){side.Refresh();FileReveal(side.Body);}
            }
            Activate(leftSide);
            follow();
        }
        void ToggleSplit()=>Layout(split?1:2);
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
            strip.Children.Clear();
            for(int j=0;j<tabs.Count;j++){
                int k=j;string dir=tabs[k].Path,title=Virtual(dir)?dir:new DirectoryInfo(dir).Name;
                var tab=Box("* 32");
                Point? from=null;
                tab.PreviewMouseLeftButtonDown+=(_,e)=>from=e.GetPosition(tab);
                tab.PreviewMouseMove+=(_,e)=>{
                    if(e.LeftButton!=MouseButtonState.Pressed){from=null;return;}
                    if(from is not {} start||(e.GetPosition(tab)-start).Length<8)return;
                    from=null;e.Handled=true;Mouse.Capture(null);
                    if(!split)Layout(2);
                    movingTab=dir;
                    try{DragDrop.DoDragDrop(tab,new DataObject("TideDock.Tab",dir),DragDropEffects.Link);}
                    catch(COMException){Note("未能拖放标签");}
                    finally{movingTab=null;}
                };
                tab.PreviewMouseDown+=(_,e)=>{if(e.ChangedButton==MouseButton.Middle){e.Handled=true;RemoveTab(k);}};
                Put(tab,Btn(Label("\uE8B7",title),dir,()=>{current=k;Activate(leftSide);leftSide.Refresh();},0,36));
                Put(tab,Tool("\uE711","关闭标签页",()=>RemoveTab(k),30),1);
                Put(strip,Pad(Tile(tab,k==current?selectedTab:Clear,8),0,0,4,0));
            }
            Put(strip,Tool("\uE710","新标签页",AddTab));
            FitTabs();
        }
        for(int i=0;i<sides.Length;i++)SetupSide(sides[i],i);
        foreach(var (id,name) in new[]{(1,"单"),(2,"左右"),(3,"上下"),(4,"四格")}){
            var button=Btn(CenterCaption(id==1?"单栏":name,13,Ink,true),name+"布局",()=>Layout(id),52,36);
            AutomationProperties.SetAutomationId(button,"FileLayout"+id);
            var option=Tile(button,Clear,8);
            choices.Add(Put(modes,option));
        }
        Layout(1);
        reload=()=>leftSide.Refresh();
        setQuery=q=>{active.Search.Text=q;active.Search.Focus();active.Search.SelectAll();};
        spaceEntry=path=>active.Go(path);
        void SaveDesk(){
            if(workHome!=null&&fixedStart==null)SaveWorkspace(workHome,new(tabs.Select(t=>t.Path).ToArray(),current,
                sides.Skip(1).Select(side=>side.Path).ToArray(),mode,fractionX,fractionY,Array.IndexOf(sides,active)));
        }
        restoreWorkspace=state=>{
            tabs.Clear();tabs.AddRange(state.Paths.Select(p=>new FolderTab(p)));current=state.Selected;
            for(int i=1;i<4;i++)sides[i].Tab.Path=state.Extra[i-1];
            fractionX=state.X;fractionY=state.Y;Layout(state.Mode);leftSide.Refresh();
            if(sides[state.Active].Body.Visibility==Visibility.Visible)Activate(sides[state.Active]);
        };
        stopFiles=()=>{SaveDesk();foreach(var s in sides)s.Cancel();closePreview?.Invoke();};
        resumeFiles=()=>{
            if(fixedStart is {} path){
                if(path!=Computer&&!StartFolder(path))path=Computer;
                restoreWorkspace(new Workspace([path],0,[Computer,Computer,Computer],1,.5,.5,0));
                return;
            }
            foreach(var s in sides)if(s.Body.Visibility==Visibility.Visible)s.Refresh();
        };
        openOmni=()=>ShowOmni(shell,root,p=>active.Go(p),()=>ShowSpace(shell,root,active.Path,p=>active.Go(p)));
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
        Put(shortcuts,Btn(Label("\uE721","超级搜索"),"应用、设置、文件 · Ctrl+P",()=>openOmni(),0,36));
        Put(shortcuts,Btn(Label("\uE9D2","空间分析"),"分析选中目录或当前路径",()=>{
            string path=active.List.SelectedItem is Item {Folder:true} folder?folder.Path:active.Path;
            ShowSpace(shell,root,path,p=>active.Go(p));
        },0,36));
        Put(shortcuts,Btn(Label("\uE8B1","文件索引"),"管理本地索引",()=>ShowCatalog(shell,root),0,36));
        Put(shortcuts,Btn(Label("\uE713","打开偏好"),"自定义文件管理器启动位置",()=>ShowStartOptions(shell,root,active.Path),0,36));
        var globalLabel=Label("\uE721","全局搜索");
        globalLabel.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        Put(globalLabel,Pad(Txt("Ctrl+K",12.5,Soft),2,0,5,0),2);
        Put(shortcuts,Btn(globalLabel,"全局搜索   Ctrl+K",()=>active.Go(Global),0,36));
        var binEntry=Label("\uE74D","智能回收站");
        var binText=(TextBlock)binEntry.Children[1];
        Grid.SetColumn(binText,0);
        Grid.SetColumnSpan(binText,2);
        binText.HorizontalAlignment=HorizontalAlignment.Stretch;
        binText.TextAlignment=TextAlignment.Center;
        binText.VerticalAlignment=VerticalAlignment.Center;
        Put(shortcuts,Btn(binEntry,"智能回收站",()=>ShowSmartBin(shell,root),0,36));
        Place("\uE715",Inbox,Inbox);
        Put(shortcuts,channelRail);updateChannels=Channels;Channels();
        Place("\uE770",Computer,Computer);
        Place("\uE80F","主页",Folder(Environment.SpecialFolder.UserProfile));
        Place("\uE7F4","桌面",Folder(Environment.SpecialFolder.DesktopDirectory));
        Put(shortcuts,Btn(Label("\uECA5","潮汐栖境"),"潮汐栖境 · 桌面组件",()=>ShowTideSpace?.Invoke(),0,36));
        Put(shortcuts,Btn(Label("\uE8B7","桌面收纳"),"桌面收纳",()=>ShowOrganizers(shell,root,p=>active.Go(p)),0,36));
        Place("\uE896","下载",DownloadsFolder());Place("\uE8A5","文档",Folder(Environment.SpecialFolder.MyDocuments));
        Place("\uEB9F",Pictures,Pictures);Place("\uE8D6","音乐",Folder(Environment.SpecialFolder.MyMusic));Place("\uE714",Videos,Videos);
        Place("\uE8B7",Sources,Sources);Place("\uE8B7",InboxRoots,InboxRoots);
        Put(shortcuts,Pad(new Border{Height=1,Background=Line},8,8,8,8));
        foreach(var drive in DriveInfo.GetDrives().Where(d=>d.DriveType==DriveType.Fixed))Place("\uEDA2","本地磁盘 ("+drive.Name[..2]+")",drive.Name);
        leftSide.Refresh();
        return Pane(shell,book.ExplorerGlass());

        void SetupSide(FileSide side,int number){
            bool right=number!=0;
            var address=side.Nav=Put(root,Pad(Box("38 38 38 38 * 12 290"),12,0,14,0),0,1);
            var location=side.Location=Field(address,"文件夹路径",4);
            var search=side.Search=Field(address,"筛选当前列表 · Ctrl+K 全局搜索",6);
            var toolbar=side.Tools=Put(root,Pad(Row(),12,0,12,0),0,2);
            var status=side.Status=Put(root,Pad(Txt("",12,Soft),18,0,458,0),0,4);
            var body=side.Body=Put(panes,Box("*","a 36 *"));
            body.AllowDrop=true;
            body.PreviewDragOver+=(_,e)=>{
                if(movingTab==null)return;
                e.Effects=DragDropEffects.Link;e.Handled=true;
            };
            body.PreviewDrop+=(_,e)=>{
                if(movingTab is not {} path)return;
                e.Handled=true;e.Effects=DragDropEffects.Link;
                Activate(side);side.Go(path);
            };
            var badge=Box("38 38 *");
            var caption=Put(badge,Pad(Txt("",13,Ink,true),4,0,4,0),2);
            side.Header=Put(body,Pad(Tile(badge,Clear,8),6,0,6,0));
            body.PreviewMouseDown+=(_,_)=>{if(active!=side)Activate(side);};
            body.GotKeyboardFocus+=(_,_)=>{if(active!=side)Activate(side);};
            var head=Put(body,Box("* 182 125 90"),0,1);
            var list=side.List=Put(body,new ListBox{Background=hit,BorderThickness=new(0),HorizontalContentAlignment=HorizontalAlignment.Stretch,Foreground=Ink},0,2);
            AutomationProperties.SetName(list,number>1?$"第{number+1}栏内容":right?"右栏内容":"当前文件夹内容");
            side.DropCue=Put(body,new Border{BorderBrush=Accent,BorderThickness=new(1.5),CornerRadius=new(10),Margin=new(3),
                IsHitTestVisible=false,Visibility=Visibility.Collapsed},0,2);
            EnableFileDrag(list);EnableTransfer(side,()=>split);
            WireFileMenu(shell,root,side,()=>{
                foreach(var pane in sides)if(pane.Body.Visibility==Visibility.Visible)pane.Refresh();
            });
            list.PreviewMouseDown+=(_,e)=>{
                if(e.ChangedButton==MouseButton.Middle && e.OriginalSource is DependencyObject obj &&
                    ItemsControl.ContainerFromElement(list,obj) is ListBoxItem {Content:Item {Folder:true} dir}){
                    e.Handled=true;
                    if(tabs.Count>=7){Note("最多同时打开 7 个标签页");return;}
                    tabs.Add(new(dir.Path));current=tabs.Count-1;Activate(leftSide);leftSide.Refresh();
                }
            };
            ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);
            VirtualizingPanel.SetVirtualizationMode(list,VirtualizationMode.Recycling);
            var hint=Put(body,Txt("",14,Soft),0,2);
            hint.HorizontalAlignment=HorizontalAlignment.Center;hint.IsHitTestVisible=false;
            // Follow the actual list viewport, including the theme's padding and scrollbar.
            head.SizeChanged+=(_,_)=>FitFileColumns(head);
            list.AddHandler(ScrollViewer.ScrollChangedEvent,new ScrollChangedEventHandler((_,e)=>{
                if(e.ViewportWidthChange==0 || e.OriginalSource is not ScrollViewer viewer ||
                    viewer.Template?.FindName("PART_ScrollContentPresenter",viewer) is not ScrollContentPresenter view)return;
                double inset=view.TranslatePoint(new Point(0,0),list).X;
                head.Margin=new(Math.Max(0,inset),0,Math.Max(0,list.ActualWidth-inset-view.ActualWidth),0);
            }));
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
                Put(head,Btn(Pad(text,i==0?33:4,0,4,0),columns[i],()=>{reverse=sort==col&&!reverse;sort=col;Paint();},0,32),i);
            }
            void Cancel(){
                reading?.Cancel();reading=null;
                if(!side.Body.IsVisible){data=[];list.ItemsSource=null;}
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
                    (deep?"   ·   本地固定磁盘":"   ·   本地快照 / 系统索引 / 常用目录   ·   Enter 实时深搜");
            }
            async void Find(bool deep){
                Cancel();
                string query=side.Tab.Query=search.Text.Trim();
                data=[];list.ItemsSource=null;sort=-1;
                if(query.Length==0){
                    hint.Text="输入文件名、拼音或首字母";
                    status.Text="优先匹配本地快照    ·    Enter 实时深搜本地磁盘";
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
                    var home=workHome;
                    var rows=await Task.Run(()=>Discover(query,deep,sources,inbox,token,Publish,home),token);
                    if(!dead&&reading==read)ShowResults(rows,true,deep);
                }catch(OperationCanceledException){}
                catch{if(reading==read){hint.Text="搜索暂不可用";status.Text="请刷新重试";}}
                finally{if(reading==read)reading=null;read.Dispose();}
            }
            async void Load(){
                ++folderGeneration;Cancel();
                var dir=side.Path;
                follow();
                if(side==active)ShowChannels();
                if(loaded!=dir){loaded=dir;reverse=dir is Pictures or Videos or Inbox||IsChannel(dir);sort=reverse?1:0;}
                string[] names=dir switch{
                    Computer=>["驱动器","可用空间","格式","总容量"],
                    Sources or InboxRoots=>["文件夹路径","状态","来源",""],
                    Pictures or Videos or Global=>["名称","修改日期","所在目录","大小"],
                    Inbox=>["名称","修改日期","来源","大小"],
                    _ when IsChannel(dir)=>["名称","修改日期","来源","大小"],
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
                location.Text=dir;caption.Text=($"{number+1}   /   ")+(Virtual(dir)?dir:new DirectoryInfo(dir).Name);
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
                        Inbox or InboxRoots=>Incoming(PanelInbox(inbox,token),dir==InboxRoots,token),
                        _ when IsChannel(dir)=>ReadChannel(PanelInbox(inbox,token),false,token,dir[ChannelPrefix.Length..]),
                        Pictures or Videos or Sources=>MediaWithInbox(dir,AutoFolders(),sources,PanelInbox(inbox,token),token),
                        _=>Items(dir,token)
                    },token);
                    if(dead||reading!=read||page!=0)return;
                    data=items;Paint();
                    if(IsChannel(dir)&&items.Count==0)hint.Text="暂无收件 · 点「新增来源」绑定接收文件夹";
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
            void Command(string icon,string text,Action action,double width){
                var group=Box("a 8 a");
                group.HorizontalAlignment=HorizontalAlignment.Center;
                Put(group,Glyph(icon));
                Put(group,Txt(text,13.5),2);
                Put(toolbar,Btn(group,text,action,width,36));
            }
            Command("\uE8E5","打开",()=>Launch(list.SelectedItem as Item),84);
            Command("\uE890","预览",Preview,84);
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
                if(inbox&&!remove){EditSource();return;}
                var path=Target();
                if(path!=null && File.Exists(path))path=Path.GetDirectoryName(path);
                var sources=inbox?InboxSources:MediaSources;
                if(path==null||!ValidSource(path)||(!remove&&!Directory.Exists(path))){Note("请选择本地文件夹，不要选整个盘");return;}
                bool Same(string x)=>PathOrder.Equals(inbox?ReadInboxSource(x).Path:x,path);
                if(remove!=sources.Any(Same)){Note(remove?"只能移除手动添加的来源":"该来源已添加");return;}
                string[] next=remove?sources.Where(x=>!Same(x)).ToArray():[..sources,path];
                if(inbox){InboxSources=next;InboxChanged?.Invoke(next);RefreshInbox();Note("已解除绑定，原件未改动");return;}
                else{MediaSources=next;SourcesChanged?.Invoke(next);}
                Note(remove?"已移除手动来源，原件未改动":"已添加来源，不移动原件");
                foreach(var pane in sides)
                    if(pane.Body.Visibility==Visibility.Visible&&pane.Path is Inbox or InboxRoots or Sources or Videos or Pictures)pane.Refresh();
            }
            void SourceButtons(bool inbox,string caption){
                Put(toolbar,Pad(Txt(caption,13,Soft,true),15,0,4,0));
                Put(toolbar,Tool("\uE710","添加"+caption,()=>Source(inbox,false)));
                Put(toolbar,Tool("\uE738","移除"+caption+"（保留文件）",()=>Source(inbox,true)));
            }
            SourceButtons(false,Sources);SourceButtons(true,InboxRoots);
        }
    }
    static void FitFileColumns(Grid row){
        bool narrow=row.ActualWidth<600;
        row.ColumnDefinitions[1].Width=new(narrow?0:182);
        row.ColumnDefinitions[2].Width=new(narrow?100:125);
        row.ColumnDefinitions[3].Width=new(narrow?0:90);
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
                line.SizeChanged+=(_,_)=>FitFileColumns(line);
                var title=Put(line,Box("34 *"));
                Put(title,Glyph(data.Folder?"\uE8B7":"\uE8A5",17,data.Folder?folderInk:Accent));
                Put(title,Pad(Txt(data.Name,13.5),0,0,10,0),1);
                Put(line,Pad(Txt(data.Stamp,13,Soft),5,0,5,0),1);
                Put(line,Pad(Txt(data.Type,13,Soft),5,0,5,0),2);
                Put(line,Pad(Txt(data.Size,13,Soft),5,0,5,0),3);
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
            // Sealing the row style must not freeze the shared live theme.
            var tr=new Trigger{Property=pair.Item1,Value=true};
            tr.Setters.Add(new Setter(BackgroundProperty,new System.Windows.Data.Binding{Source=pair.Item2,Mode=System.Windows.Data.BindingMode.OneWay}));
            itemStyle.Triggers.Add(tr);
        }
        list.ItemContainerStyle=itemStyle;
    }
}
