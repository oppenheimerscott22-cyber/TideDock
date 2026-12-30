using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TideDock.Services;
using TideDock.Views;
using Forms=System.Windows.Forms;

namespace TideDock.Space;

internal sealed record SpaceEntry(string Path,string Name,bool Folder,bool Link,string Category,int Rank);
internal static class SpaceLibrary {
    // Explicit copy to inbox or a managed partition. Never replace an existing file. The hash
    // is compared locally before the same-volume rename publishes the item.
    internal static string Deliver(string source,string inbox){
        if(!SpaceLayout.Plain(source)||!File.Exists(source))throw new FileNotFoundException();
        var parent=Directory.GetParent(inbox)??throw new IOException();
        if(parent.Parent==null||!SpaceLayout.ValidFolder(parent.Parent.FullName))throw new IOException();
        parent.Create();
        if(!SpaceLayout.ValidFolder(parent.FullName))throw new IOException();
        Directory.CreateDirectory(inbox);
        if(!SpaceLayout.ValidFolder(inbox))throw new IOException();
        var info=new FileInfo(source);
        using var original=info.Open(FileMode.Open,FileAccess.Read,FileShare.Read);
        if(new DriveInfo(inbox).AvailableFreeSpace-original.Length<512L*1024*1024)throw new IOException("capacity");
        var pending=Path.Combine(inbox,"."+Guid.NewGuid().ToString("N")+".partial");
        try{
            File.Copy(source,pending,false);
            using(var copy=File.OpenRead(pending)){
                if(original.Length!=copy.Length||!SHA256.HashData(original).AsSpan().SequenceEqual(SHA256.HashData(copy)))
                    throw new IOException("verify");
            }
            for(int n=0;n<1000;n++){
                string name=n==0?info.Name:$"{Path.GetFileNameWithoutExtension(info.Name)} ({n}){info.Extension}";
                string dest=Path.Combine(inbox,name);
                try{File.Move(pending,dest,false);return dest;}
                catch(IOException)when(File.Exists(dest)||Directory.Exists(dest)){}
            }
            throw new IOException();
        }finally{
            if(File.Exists(pending)){File.SetAttributes(pending,FileAttributes.Normal);File.Delete(pending);}
        }
    }
    static readonly StringComparer Paths=StringComparer.OrdinalIgnoreCase;
    static readonly EnumerationOptions Options=new(){IgnoreInaccessible=true,
        AttributesToSkip=FileAttributes.Hidden|FileAttributes.System|FileAttributes.ReparsePoint};
    internal static List<SpaceEntry> Scan(string root,string[] order,string[] links,
        Dictionary<string,string> rules,CancellationToken token){
        if(!SpaceLayout.ValidFolder(root))throw new DirectoryNotFoundException();
        var index=new Dictionary<string,int>(Paths);
        for(int i=0;i<order.Length;i++)index.TryAdd(order[i],i);
        List<SpaceEntry> all=[];
        HashSet<string> seen=new(Paths);
        void Add(FileSystemInfo f,bool link){
            token.ThrowIfCancellationRequested();
            if((f.Attributes&Options.AttributesToSkip)!=0||!seen.Add(f.FullName))return;
            bool directory=(f.Attributes&FileAttributes.Directory)!=0;
            string ext=f.Extension.TrimStart('.').ToLowerInvariant();
            var category=!directory&&rules.TryGetValue(ext,out var custom)?custom:SpaceLayout.Category(f.Name,directory);
            all.Add(new(f.FullName,f.Name,directory,link,category,link?-1:index.GetValueOrDefault(f.Name,int.MaxValue)));
        }
        foreach(var f in new DirectoryInfo(root).EnumerateFileSystemInfos("*",Options)){
            if(all.Count>=10000)break;
            try{Add(f,false);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
        foreach(var path in links.Take(500)){
            if(!SpaceLayout.Plain(path))continue;
            try{Add(Directory.Exists(path)?new DirectoryInfo(path):new FileInfo(path),true);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
        return all;
    }
    static readonly SemaphoreSlim slots=new(3);
    static readonly ConcurrentDictionary<string,BitmapSource> icons=new(Paths);
    // Bounded cache of frozen shell icons. Never decode full images or scan subtrees.
    public static async Task<BitmapSource?> Icon(string path,CancellationToken stop){
        if(icons.TryGetValue(path,out var bitmap))return bitmap;
        await slots.WaitAsync(stop);
        try{
            if(icons.TryGetValue(path,out bitmap))return bitmap;
            var result=await Task.Run(()=>DockCatalog.ShellIcon(path),stop);
            if(result!=null){
                if(icons.Count>=168)foreach(string key in icons.Keys.Take(48))icons.TryRemove(key,out _);
                icons[path]=result;
            }
            return result;
        }finally{slots.Release();}
    }
}

internal sealed partial class SpaceWindow {
    FrameworkElement Library(SpaceItem item){
        var g=Group??Model.Focus;
        var root=Sheet("a * a");
        var tools=In(root,Sheet("*","a * a"));
        tools.Height=39;
        var top=In(tools,Row());var filter=In(tools,Input("","筛选文件名",100),0,1);
        var right=In(tools,Row(),0,2);
        var searchHint=In(tools,Text("筛选文件名",12,secondary),0,1);
        searchHint.Margin=new(13,0,0,0);searchHint.IsHitTestVisible=false;
        // A bright stripe at the field may be opposite to the rest of the pane.
        // Keep the placeholder, selection, caret and typed text on one brush.
        var localInk=new SolidColorBrush(ink.Color);
        filter.Foreground=filter.CaretBrush=filter.SelectionTextBrush=searchHint.Foreground=localInk;
        refreshSearchInk=()=>{
            if(!filter.IsVisible||!filter.IsLoaded||filter.ActualWidth<30||filter.ActualHeight<8)return;
            using var dpi=new SpaceHost.PhysicalPixels();
            var a=filter.PointToScreen(new Point());
            var b=filter.PointToScreen(new Point(filter.ActualWidth,filter.ActualHeight));
            if(!Exposed((int)((a.X+b.X)/2),(int)((a.Y+b.Y)/2)))return;
            if(TideDock.Views.QuickContrast.Sample((int)a.X,(int)a.Y,(int)(b.X-a.X),(int)(b.Y-a.Y)) is not {} bits)return;
            int lit=System.Numerics.BitOperations.PopCount(bits);
            if(lit<=7)localInk.Color=Colors.White;
            else if(lit>=14)localInk.Color=Color.FromRgb(8,11,16);
        };
        filter.GotKeyboardFocus+=(_,_)=>searchHint.Visibility=Visibility.Hidden;
        filter.LostKeyboardFocus+=(_,_)=>searchHint.Visibility=filter.Text==""?Visibility.Visible:Visibility.Hidden;
        var lines=new WrapPanel();
        var scroll=In(root,Scroll(lines),1);
        var foot=In(root,Sheet("*","* a"),2);
        foot.Height=34;
        var summary=In(foot,Text("读取中…",11.5,secondary));summary.Margin=new(7,0,0,0);
        var pager=In(foot,Row(),0,1);
        string home=item.Kind=="Desk"?Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory):item.Folder;
        string path=home,category="";
        Stack<string> parents=[];
        var life=lifetime.Token;
        var entries=new List<SpaceEntry>();
        HashSet<string> marked=new(StringComparer.OrdinalIgnoreCase);
        var tiles=new Dictionary<string,Border>(StringComparer.OrdinalIgnoreCase);
        bool busy=false,invalid=false;
        long lastChange=0;
        int offset=0,epoch=0,generation=0;
        int batch=Hub?40:100;
        bool searching=false;
        void Chrome(int count=0){
            tools.Visibility=Hub||searching||parents.Count>0||category!=""?Visibility.Visible:Visibility.Collapsed;
            foot.Visibility=Hub||count>batch?Visibility.Visible:Visibility.Collapsed;
            pager.Visibility=count>batch?Visibility.Visible:Visibility.Collapsed;
        }
        if(!Hub)showSearch=open=>{
            searching=open??!searching;
            tools.Visibility=searching||parents.Count>0||category!=""?Visibility.Visible:Visibility.Collapsed;
            if(searching){filter.Focus();filter.SelectAll();}
            else filter.Clear();
        };
        FileSystemWatcher? watcher=null;
        CancellationTokenSource? images=null;
        void StopWatcher(){watcher?.Dispose();watcher=null;}
        void Changed(object sender,FileSystemEventArgs e)=>Interlocked.Exchange(ref lastChange,Environment.TickCount64);
        void Watch(){
            StopWatcher();
            try{
                if(!SpaceLayout.ValidFolder(path))return;
                watcher=new(path){NotifyFilter=NotifyFilters.FileName|NotifyFilters.DirectoryName,IncludeSubdirectories=false};
                watcher.Created+=Changed;watcher.Deleted+=Changed;watcher.Renamed+=Changed;
                watcher.Error+=(_,_)=>Interlocked.Exchange(ref lastChange,Environment.TickCount64);
                watcher.EnableRaisingEvents=true;
            }catch{StopWatcher();}
        }
        cleanup=()=>{StopWatcher();images?.Cancel();images?.Dispose();};
        void Open(SpaceEntry row){
            if(row.Folder){
                if(!SpaceLayout.ValidFolder(row.Path))return;
                parents.Push(path);path=row.Path;category="";filter.Text="";Load();return;
            }
            try{
                if(!SpaceLayout.Plain(row.Path))throw new IOException();
                Process.Start(new ProcessStartInfo(row.Path){UseShellExecute=true});
            }catch{Notify("没有可用的打开方式，或文件已移动");}
        }
        void ShowSelection(){
            foreach(var pair in tiles)pair.Value.Background=marked.Contains(pair.Key)?selected:Brushes.Transparent;
        }
        void ChangedRefs(){
            host.Save();
            if(Hub){if(host.Cards.TryGetValue(g,out var w))w.Render();}
            else if(host.Hub!=null&&g==Model.Focus)host.Hub.RefreshHub();
            Load();
        }
        async void LoadIcon(SpaceEntry row,Image art,TextBlock fallback,CancellationToken token){
            try{
                if(await SpaceLibrary.Icon(row.Path,token) is {} picture&&!token.IsCancellationRequested){
                    art.Source=picture;fallback.Visibility=Visibility.Hidden;
                }
            }catch(OperationCanceledException){}catch{/* keep glyph */}
        }
        void FileButton(SpaceEntry entry,CancellationToken token){
            var look=StyleChoice;
            int side=look.IconSize,cellHeight=side+8-look.Density;
            var column=Sheet(Hub?$"{cellHeight} 29":$"{cellHeight} a");column.Width=look.ColumnWidth+(Hub?10:0);
            var glyph=In(column,Glyph(entry.Folder?"\uE8B7":"\uE8A5",side*.8,entry.Folder?accent:ink));glyph.HorizontalAlignment=HorizontalAlignment.Center;
            var art=In(column,new Image{Width=side,Height=side,Stretch=Stretch.Uniform});
            string label=entry.Name.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase)?Path.GetFileNameWithoutExtension(entry.Name):entry.Name;
            var name=In(column,Text((entry.Link?"↗ ":"")+label,12,ink),1);name.TextAlignment=TextAlignment.Center;
            if(!Hub){
                name.TextWrapping=TextWrapping.Wrap;name.TextTrimming=TextTrimming.CharacterEllipsis;
                name.LineHeight=Math.Ceiling(name.FontSize*1.4);name.LineStackingStrategy=LineStackingStrategy.BlockLineHeight;
                name.MaxHeight=name.LineHeight*2;name.VerticalAlignment=VerticalAlignment.Top;
            }
            var btn=In(lines,ActionTile(column,entry.Path,()=>{},false,cellHeight+(Hub?32:4+name.MaxHeight),3));
            LoadIcon(entry,art,glyph,token);
            var surface=(Border)btn.Content;tiles[entry.Path]=surface;
            btn.MouseLeave+=(_,_)=>surface.Background=marked.Contains(entry.Path)?selected:Brushes.Transparent;
            Point? down=null;
            btn.PreviewMouseLeftButtonDown+=(_,e)=>{
                if(e.ClickCount>=2){e.Handled=true;down=null;Open(entry);return;}
                down=e.GetPosition(btn);
                if(Keyboard.Modifiers.HasFlag(ModifierKeys.Control)){
                    if(!marked.Add(entry.Path))marked.Remove(entry.Path);
                }else if(!marked.Contains(entry.Path)){marked.Clear();marked.Add(entry.Path);}
                ShowSelection();
            };
            btn.PreviewMouseLeftButtonUp+=(_,e)=>{
                if(down!=null&&!Keyboard.Modifiers.HasFlag(ModifierKeys.Control)){
                    marked.Clear();marked.Add(entry.Path);ShowSelection();
                }
                down=null;
            };
            btn.KeyDown+=(_,e)=>{if(e.Key==Key.Enter){e.Handled=true;Open(entry);}};
            btn.PreviewMouseMove+=(_,e)=>{
                if(down is not {} start||e.LeftButton!=MouseButtonState.Pressed||!marked.Contains(entry.Path)||
                   (e.GetPosition(btn)-start).Length<6)return;
                down=null;e.Handled=true;btn.ReleaseMouseCapture();
                var paths=marked.Where(SpaceLayout.Plain).ToArray();
                if(paths.Length==0)return;
                try{
                    var payload=new DataObject(DataFormats.FileDrop,paths,false);
                    host.Drag(true);blocked=true;
                    DragDrop.DoDragDrop(btn,payload,DragDropEffects.Copy);
                }catch{Notify("未完成拖动，原件未变");}
                finally{blocked=false;host.Drag(false);}
            };
            btn.MouseRightButtonUp+=(_,e)=>{
                e.Handled=true;
                var menu=new Forms.ContextMenuStrip{ShowImageMargin=false};
                menu.Items.Add("打开",null,(_,_)=>Open(entry));
                menu.Items.Add("便捷收纳…",null,(_,_)=>host.Quick(marked.Contains(entry.Path)?marked.ToArray():[entry.Path]));
                menu.Items.Add("复制路径",null,(_,_)=>Clipboard.SetText(entry.Path));
                if(!entry.Folder)menu.Items.Add("复制到智能收件箱",null,(_,_)=>ReceiveFiles(
                    marked.Contains(entry.Path)?marked.ToArray():[entry.Path]));
                menu.Items.Add("在文件管理器中查看",null,(_,_)=>host.Files(Path.GetDirectoryName(entry.Path)));
                if(entry.Link)menu.Items.Add("取消引用（保留原件）",null,(_,_)=>{
                    Model.Release(entry.Path);
                    item.Links.RemoveAll(x=>x.Equals(entry.Path,StringComparison.OrdinalIgnoreCase));ChangedRefs();
                });
                else if(path==home)menu.Items.Add("排到首位",null,(_,_)=>{
                    item.Order.RemoveAll(x=>x.Equals(entry.Name,StringComparison.OrdinalIgnoreCase));item.Order.Insert(0,entry.Name);
                    item.Alphabetical=false;ChangedRefs();
                });
                GlassMenu.Show(menu);
            };
        }
        void Paint(){
            if(life.IsCancellationRequested)return;
            epoch++;images?.Cancel();images?.Dispose();images=CancellationTokenSource.CreateLinkedTokenSource(life);
            lines.Children.Clear();tiles.Clear();marked.Clear();
            Chrome();
            if(invalid){summary.Text="目录暂不可用";In(lines,Hint("路径已变化或没有读取权限。F5 重试，不自动替换目录。"));return;}
            string term=filter.Text.Trim();
            var rows=entries.Where(x=>x.Name.Contains(term,StringComparison.CurrentCultureIgnoreCase)).ToList();
            bool stack=(item.Categories||item.Kind=="Desk")&&path==home&&term.Length==0;
            if(stack&&category==""){
                foreach(var grouped in rows.GroupBy(e=>e.Category).OrderByDescending(a=>a.Count())){
                    var b=In(lines,Btn($"{grouped.Key}   {grouped.Count()}",()=>{category=grouped.Key;offset=0;Paint();},true,55));
                    b.MinWidth=113;
                }
                summary.Text=$"{rows.Count} 项 · 分类视图";return;
            }
            if(stack)rows.RemoveAll(x=>x.Category!=category);
            Chrome(rows.Count);
            if(offset>=rows.Count)offset=0;
            foreach(var row in rows.OrderBy(x=>item.Alphabetical?0:x.Rank).ThenBy(x=>x.Name,StringComparer.CurrentCultureIgnoreCase).Skip(offset).Take(batch))
                FileButton(row,images.Token);
            if(rows.Count==0)In(lines,Hint(term!=""?"未找到匹配项":"拖入文件建立引用，原件不动"));
            string header=stack?category:path!=home?Path.GetFileName(path):"";
            summary.Text=$"{header}  {rows.Count}{(entries.Count>=10000?"+":"")} 项"+(rows.Count>batch?$"   {offset/batch+1}/{(rows.Count+batch-1)/batch}":"");
            summary.ToolTip=path;
            scroll.ScrollToHome();
        }
        int shownDepth=0;
        async void Load(){
            if(life.IsCancellationRequested)return;
            int ticket=++generation;
            busy=true;StopWatcher();offset=0;
            Chrome();
            Interlocked.Exchange(ref lastChange,0);
            var dir=path;var order=dir==home?item.Order.ToArray():[];
            var links=dir==home?item.Links.ToArray():[];
            var rules=new Dictionary<string,string>(item.Rules);
            bool navigating=shownDepth!=parents.Count;
            if(navigating)lines.IsHitTestVisible=false;
            else if(generation==1)summary.Text="读取中…";
            try{
                var files=await Task.Run(()=>SpaceLibrary.Scan(dir,order,links,rules,life),life);
                if(life.IsCancellationRequested||ticket!=generation)return;
                entries=files;invalid=false;Watch();
            }catch(OperationCanceledException){return;}
            catch{if(ticket==generation){entries.Clear();invalid=true;}}
            finally{if(!life.IsCancellationRequested&&ticket==generation){
                busy=false;lines.IsHitTestVisible=true;Paint();
                if(navigating&&Motion){
                    var slide=new TranslateTransform();lines.RenderTransform=slide;
                    slide.BeginAnimation(TranslateTransform.XProperty,Slide(parents.Count>shownDepth?14:-14,0,190));
                    lines.BeginAnimation(OpacityProperty,Slide(.45,1,170));
                }
                shownDepth=parents.Count;
            }}
        }
        refresh=()=>{
            long stamp=Interlocked.Read(ref lastChange);
            if(!busy&&!blocked&&stamp!=0&&Environment.TickCount64-stamp>=420)Load();
        };
        In(top,Mini("\uE72B","返回上层",()=>{
            if(filter.Text.Length>0){filter.Clear();return;}
            if(category!=""){category="";offset=0;Paint();}
            else if(parents.TryPop(out var parent)){path=parent;Load();}
        }));
        In(right,Mini("\uE8FD","文件分类堆叠",()=>{
            if(item.Kind=="Desk"){category="";filter.Clear();Paint();return;}
            item.Categories=!item.Categories;host.Update(g);
        },item.Categories||item.Kind=="Desk"));
        In(right,Mini("\uE8CB","切换名称与自定义排序",()=>{item.Alphabetical=!item.Alphabetical;host.Update(g);},item.Alphabetical));
        In(right,Mini("\uE8DA","在潮汐文件中打开",()=>host.Files(path)));
        In(pager,Mini("\uE76B","上一页",()=>{if(offset>0){offset-=batch;Paint();}}));
        In(pager,Mini("\uE76C","下一页",()=>{if(offset+batch<entries.Count){offset+=batch;Paint();}}));
        filter.TextChanged+=async (_,_)=>{
            searchHint.Visibility=filter.Text.Length==0&&!filter.IsKeyboardFocusWithin?Visibility.Visible:Visibility.Hidden;
            int pending=++epoch;
            await Task.Delay(140);if(life.IsCancellationRequested||epoch!=pending||busy)return;
            offset=0;Paint();
        };
        root.AllowDrop=true;root.Background=Brushes.Transparent;
        DragDropEffects Effect(DragEventArgs e)=>path==home&&!blocked&&e.Data.GetDataPresent(DataFormats.FileDrop)?
            (!item.Managed&&e.AllowedEffects.HasFlag(DragDropEffects.Link)?DragDropEffects.Link:e.AllowedEffects&DragDropEffects.Copy):DragDropEffects.None;
        root.PreviewDragOver+=(_,e)=>{e.Handled=true;e.Effects=Effect(e);};
        root.PreviewDrop+=(_,e)=>{
            e.Handled=true;e.Effects=Effect(e);
            if(e.Effects!=DragDropEffects.None&&e.Data.GetData(DataFormats.FileDrop) is string[] incoming)
                Dispatcher.InvokeAsync(()=>host.Collect(item,incoming));
        };
        Load();return root;
    }
    bool copying;
    async void ReceiveFiles(string[] files){
        if(!Alive||copying||files.Length==0)return;
        if(files.Length>100){Notify("一次最多接收 100 个文件");return;}
        if(MessageBox.Show(this,$"复制 {files.Length} 项到「潮汐栖境」收件箱？\n{Panels.DesktopPanel.SpaceInbox}\n\n只复制普通文件，不搬动原件。重名保留两份。","文件接力",
            MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        copying=true;
        try{
            Notify("正在复制与校验…");
            int count=await Task.Run(()=>{
                int ok=0;
                foreach(var path in files){
                    try{SpaceLibrary.Deliver(path,Panels.DesktopPanel.SpaceInbox);ok++;}
                    catch(Exception e)when(e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException){}
                }
                return ok;
            });
            host.Tell($"已接收 {count} 项，跳过 {files.Length-count} 项 · 智能收件箱 / 潮汐栖境");
        }catch{Notify("接收失败，原件未变");}
        finally{copying=false;}
    }
}
