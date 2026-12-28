using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Data;
namespace TideDock.Panels;

public sealed partial class DesktopPanel {
    record Item(string Name,string Path,bool Folder,string Type,string Stamp,string Size,DateTime Modified,long Bytes);
    sealed class FolderTab(string path){
        public string Path=path;
        public readonly Stack<string> Back=new(),Next=new();
    }
    static string Folder(Environment.SpecialFolder key)=>Environment.GetFolderPath(key);
    readonly List<FolderTab> tabs=[new(Folder(Environment.SpecialFolder.UserProfile))];
    int current,folderGeneration;
    Action? reload;
    static string SizeText(long bytes){
        double val=bytes;int i=0;while(val>=1024&&i<4){i++;val/=1024;}
        return val.ToString(i==0?"0":"0.#")+" "+new[]{"B","KB","MB","GB","TB"}[i];
    }
    static List<Item> Items(string path){
        var rows=new List<Item>();
        var opts=new EnumerationOptions{IgnoreInaccessible=true,AttributesToSkip=FileAttributes.System|FileAttributes.Hidden};
        foreach(var file in new DirectoryInfo(path).EnumerateFileSystemInfos("*",opts)){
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
                DragDrop.DoDragDrop(list,data,DragDropEffects.Copy);
            }catch(COMException){Note("未能开始拖放，原文件未改动");}
        };
    }
    FrameworkElement FilesPage(){
        var root=Box("*","46 54 48 * 36");
        var firstRow=Put(root,Box("a *"));
        var strip=Put(firstRow,Row());
        DragGrip(firstRow,1);
        var address=Put(root,Pad(Box("38 38 38 38 * 12 240"),12,0,14,0),0,1);
        var location=Field(address,"文件夹路径",4);
        var search=Field(address,"在当前文件夹中搜索",6);
        var toolbar=Put(root,Pad(Row(),14,0,14,0),0,2);
        var frame=Put(root,Box("202 1 *"),0,3);
        var shortcuts=new StackPanel();
        Put(frame,Pad(Scroll(shortcuts),10,8,10,6));
        Put(frame,new Border{Background=Line},1);
        var fileView=Put(frame,Box("*","36 *"),2);
        var head=Put(fileView,Box("* 182 125 90"));
        var list=Put(fileView,new ListBox{Background=hit,BorderThickness=new(0),HorizontalContentAlignment=HorizontalAlignment.Stretch,Foreground=Ink},0,1);
        AutomationProperties.SetName(list,"当前文件夹内容");
        EnableFileDrag(list);
        ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetVirtualizationMode(list,VirtualizationMode.Recycling);
        var status=Put(root,Pad(Txt("",12,Soft),18,0,0,0),0,4);
        var hint=Put(fileView,Txt("",14,Soft),0,1);hint.HorizontalAlignment=HorizontalAlignment.Center;
        var rowTemplate=new DataTemplate(typeof(Item));
        var factory=new FrameworkElementFactory(typeof(Grid));
        factory.SetValue(HeightProperty,36d);
        factory.AddHandler(FrameworkElement.LoadedEvent,new RoutedEventHandler((s,e)=>{
            var cell=(Grid)s;
            void Render(){
                cell.Children.Clear();
                if(cell.DataContext is not Item data)return;
                var line=Put(cell,Box("* 182 125 90"));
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
        List<Item> data=[];int sort=0;bool reverse=false;
        void Paint(){
            var rows=data.Where(x=>x.Name.Contains(search.Text.Trim(),StringComparison.CurrentCultureIgnoreCase));
            Func<Item,object> key=sort switch{1=>x=>x.Modified,2=>x=>x.Type,3=>x=>x.Bytes,_=>x=>x.Name};
            var group=rows.OrderByDescending(x=>x.Folder);
            var array=(reverse?group.ThenByDescending(key):group.ThenBy(key)).ToArray();
            list.ItemsSource=array;status.Text=$"{array.Length:N0} 个项目";hint.Text=array.Length==0?"没有符合条件的项目":"";
        }
        void AddTab(){
            if(tabs.Count==7){Note("最多同时打开 7 个标签页");return;}
            tabs.Add(new(tabs[current].Path));current=tabs.Count-1;Load();
        }
        void RemoveTab(int k){
            if(tabs.Count==1){Note("至少保留一个标签页");return;}
            tabs.RemoveAt(k);if(k<current||current==tabs.Count)current--;Load();
        }
        fileKey=key=>{
            switch(key){
                case Key.T:AddTab();break;
                case Key.W:RemoveTab(current);break;
                case Key.Tab:current=(current+1)%tabs.Count;Load();break;
                case Key.L:location.Focus();location.SelectAll();break;
                case Key.F:search.Focus();search.SelectAll();break;
            }
        };
        void DrawTabs(){
            strip.Children.Clear();strip.Margin=new(10,2,0,0);
            for(int j=0;j<tabs.Count;j++){
                int k=j;string dir=tabs[k].Path,title=new DirectoryInfo(dir).Name;
                var tab=Box("* 32");
                Put(tab,Btn(Label("\uE8B7",title),dir,()=>{current=k;Load();},0,34));
                Put(tab,Tool("\uE711","关闭标签页",()=>RemoveTab(k),30),1);
                var wrap=Put(strip,Pad(Tile(tab,k==current?selectedTab:Clear,8),0,0,4,0));wrap.Width=Math.Min(206,852d/tabs.Count-4);
            }
            Put(strip,Tool("\uE710","新标签页",AddTab));
        }
        async void Load(){
            var id=++folderGeneration;var dir=tabs[current].Path;
            location.Text=dir;data=[];search.Clear();DrawTabs();list.ItemsSource=null;status.Text="正在读取…";hint.Text="";
            try{
                var items=await Task.Run(()=>Items(dir));
                if(dead||id!=folderGeneration||page!=0)return;
                data=items;Paint();
            }catch{if(id==folderGeneration){hint.Text="当前目录不可用，请返回上一级。";status.Text="未能读取";}}
        }
        reload=Load;
        void Go(string dest){
            if(string.IsNullOrWhiteSpace(dest)||!Path.IsPathFullyQualified(dest)||!Directory.Exists(dest)){Note("请输入有效的文件夹路径");return;}
            var tab=tabs[current];if(tab.Path!=dest){tab.Back.Push(tab.Path);tab.Next.Clear();tab.Path=dest;}Load();
        }
        void Move(bool back){
            var tab=tabs[current];var from=back?tab.Back:tab.Next;
            if(from.TryPop(out var p)){(back?tab.Next:tab.Back).Push(tab.Path);tab.Path=p;Load();}
        }
        Put(address,Tool("\uE72B","后退",()=>Move(true)));Put(address,Tool("\uE72A","前进",()=>Move(false)),1);
        Put(address,Tool("\uE74A","向上",()=>Go(Directory.GetParent(tabs[current].Path)?.FullName??tabs[current].Path)),2);
        Put(address,Tool("\uE72C","刷新",Load),3);
        location.KeyDown+=(_,e)=>{if(e.Key==Key.Enter)Go(location.Text.Trim().Trim('"'));};
        search.TextChanged+=(_,_)=>Paint();
        void Launch(Item? item){if(item==null)return;if(item.Folder)Go(item.Path);else Open(item.Path);}
        list.MouseDoubleClick+=(_,e)=>{if(ItemsControl.ContainerFromElement(list,e.OriginalSource as DependencyObject) is ListBoxItem {Content:Item d})Launch(d);};
        list.PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Enter)Launch(list.SelectedItem as Item);if(e.Key==Key.Back)Move(true);};
        void Command(string icon,string text,Action action,double width)=>Put(toolbar,Btn(Label(icon,text),text,action,width,34));
        Command("\uE8E5","打开",()=>Launch(list.SelectedItem as Item),88);
        Command("\uE8C8","复制路径",()=>{Clipboard.SetText((list.SelectedItem as Item)?.Path??tabs[current].Path);Note("路径已复制");},116);
        Command("\uE8A1","在资源管理器中打开",()=>Open(tabs[current].Path),194);
        var rules=book.Get("Explorer","Grid#CommandBarControlRootGrid");
        Put(root,new Border{Background=B(rules["BorderBrush"]),Height=1,VerticalAlignment=VerticalAlignment.Bottom},0,2);
        void Place(string icon,string name,string p){
            if(!string.IsNullOrEmpty(p))Put(shortcuts,Btn(Label(icon,name),name,()=>Go(p),0,39));
        }
        Place("\uE80F","主页",Folder(Environment.SpecialFolder.UserProfile));Place("\uE7F4","桌面",Folder(Environment.SpecialFolder.DesktopDirectory));
        Place("\uE896","下载",Path.Combine(Folder(Environment.SpecialFolder.UserProfile),"Downloads"));Place("\uE8A5","文档",Folder(Environment.SpecialFolder.MyDocuments));
        Place("\uEB9F","图片",Folder(Environment.SpecialFolder.MyPictures));Place("\uE8D6","音乐",Folder(Environment.SpecialFolder.MyMusic));Place("\uE714","视频",Folder(Environment.SpecialFolder.MyVideos));
        Put(shortcuts,Pad(new Border{Height=1,Background=Line},8,12,8,12));
        foreach(var drive in DriveInfo.GetDrives().Where(d=>d.DriveType==DriveType.Fixed))Place("\uEDA2","本地磁盘 ("+drive.Name[..2]+")",drive.Name);
        string[] columns=["名称","修改日期","类型","大小"];
        for(int i=0;i<4;i++){int col=i;Put(head,Btn(Pad(Txt(columns[i],13,Ink,true),8,0,0,0),columns[i],()=>{reverse=sort==col&&!reverse;sort=col;Paint();},0,32),i);}
        Load();return Pane(root,book.ExplorerGlass());
    }
}
