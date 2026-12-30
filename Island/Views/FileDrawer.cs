using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using AI_Island.Native;
using AI_Island.Services;

namespace AI_Island.Views;

internal sealed partial class FileDrawer:Window {
    readonly FileShelf shelf;
    readonly Action changed;
    readonly Action<FrameworkElement,string[]> send;
    readonly StackPanel list=new();
    readonly TextBlock lead=Text("文件暂存",16,true);
    readonly DispatcherTimer outside=new(){Interval=TimeSpan.FromMilliseconds(60)};
    FrameworkElement? anchor;
    bool down,exporting;
    [DllImport("user32.dll")]static extern short GetAsyncKeyState(int button);

    internal FileDrawer(IslandWindow host,FileShelf shelf,Action changed,Action<FrameworkElement,string[]> send){
        InitializeComponent();
        this.shelf=shelf;this.changed=changed;this.send=send;
        Owner=host;
        IslandScreen.OwnSurface(this);
        GlassDrag.SnapText(this);
        // This sheet is attached to the island, not a movable page. Reuse
        // its current frame and ink instead of running a second sampler.
        IslandGlass.Link(host,this,Backdrop,Sheen,ReadVeil,Rim);
        Glass.SizeChanged+=(_,e)=>GlassClip.Rect=new Rect(e.NewSize);
        Resources["TipMaterial"]=new VisualBrush(Glass){AutoLayoutContent=false,Stretch=Stretch.Fill};
        var scrollInk=new SolidColorBrush();
        BindingOperations.SetBinding(scrollInk,SolidColorBrush.ColorProperty,
            new Binding("Foreground.Color"){Source=this,Mode=BindingMode.OneWay});
        Resources[InkTheme.KeyText]=scrollInk;
        var header=new DockPanel{Height=34,Margin=new Thickness(4,0,0,7)};
        Right(header,Command("收起",Close));
        header.Children.Add(lead);
        DockPanel.SetDock(header,Dock.Top);Layout.Children.Add(header);
        var hint=Text("单击打开，右键固定。拖出成功后移除未固定项。",13);
        hint.Margin=new Thickness(4,9,0,0);
        DockPanel.SetDock(hint,Dock.Bottom);Layout.Children.Add(hint);
        Layout.Children.Add(GlassDrag.GlassScroll(list,false));
        Closed+=(_,_)=>outside.Stop();
        outside.Tick+=(_,_)=>{
            bool before=down;down=PopupPageWindow.PointerDown();
            if(exporting || IsMouseCaptureWithin)return;
            // The drawer is owned by the island, including during a fast transition between the two.
            if(GetAsyncKeyState(27)<0 || (!before && down && !IsMouseOver && !host.IsMouseOver &&
                PopupPageWindow.OutsideBranch(new WindowInteropHelper(host).Handle)))Close();
        };
    }
    static TextBlock Text(string text,double size,bool strong=false)=>new(){
        Text=text,FontSize=size,FontWeight=strong?FontWeights.Bold:FontWeights.Medium,
        VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis
    };
    Button Command(string caption,Action action){
        var b=new Button{Content=Text(caption,12,true),Padding=new Thickness(10,4,10,4),
            Height=28,Margin=new Thickness(4,0,0,0),VerticalAlignment=VerticalAlignment.Center};
        b.SetResourceReference(StyleProperty,"RelayTouch");
        b.Click+=(_,_)=>action();return b;
    }
    static void Right(DockPanel group,UIElement child){
        DockPanel.SetDock(child,Dock.Right);group.Children.Add(child);
    }
    internal static bool Moved(Point start,Point now)=>
        Math.Abs(start.X-now.X)>=SystemParameters.MinimumHorizontalDragDistance ||
        Math.Abs(start.Y-now.Y)>=SystemParameters.MinimumVerticalDragDistance;
    // A queued MouseMove can be older than the physical button-up. Starting
    // OLE then would wait for another mouse event before it can even cancel.
    internal static bool StillDragging(MouseEventArgs e)=>e.StylusDevice!=null ||
        GetAsyncKeyState(1)<0 || GetAsyncKeyState(2)<0;
    static readonly HashSet<string> Direct=new(StringComparer.OrdinalIgnoreCase){
        ".txt",".md",".log",".pdf",".rtf",".doc",".docx",".xls",".xlsx",".ppt",".pptx",
        ".csv",".odt",".ods",".odp",".epub",".json",".xml",".png",".jpg",".jpeg",".bmp",
        ".gif",".webp",".heic",".avif",".tif",".tiff",".mp3",".wav",".ogg",".aac",".m4a",
        ".flac",".mp4",".mkv",".mov",".avi",".webm",".srt",".zip",".rar",".7z",".tar",".gz"
    };
    static ProcessStartInfo Locate(string path){
        var info=new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"));
        info.ArgumentList.Add("/select,");info.ArgumentList.Add(path);return info;
    }
    internal static ProcessStartInfo OpenRequest(string path){
        if(!Path.IsPathFullyQualified(path) || (!File.Exists(path) && !Directory.Exists(path)))
            throw new FileNotFoundException();
        if(DownloadRelay.Temporary(path) || File.Exists(path+".crdownload") || File.Exists(path+".part") ||
            File.Exists(path+".aria2") || File.Exists(path+".td.cfg"))throw new IOException();
        // A click on a newly downloaded installer, script or shortcut should
        // select it in Explorer, not start a program from the floating UI.
        var attr=File.GetAttributes(path);
        if((attr&FileAttributes.ReparsePoint)!=0 || ((attr&FileAttributes.Directory)==0 &&
            !Direct.Contains(Path.GetExtension(path))))return Locate(path);
        return new ProcessStartInfo(path){UseShellExecute=true,Verb="open"};
    }
    bool opening;
    async void OpenItem(string path){
        if(opening || exporting || !IsVisible)return;
        opening=true;
        try{
            await Task.Run(()=>{
                var request=OpenRequest(path);
                try{using var opened=Process.Start(request);}
                catch(System.ComponentModel.Win32Exception ex) when(request.UseShellExecute && ex.NativeErrorCode==1155){
                    using var selected=Process.Start(Locate(path));
                }
            });
            if(IsVisible)Close();
        }catch(FileNotFoundException){lead.Text="文件已移动或删除";}
        catch(IOException){lead.Text="文件尚未就绪，请稍后重试";}
        catch(Exception ex){lead.Text="打开失败，请检查文件权限";App.Log("shelf open "+ex.GetType().Name);}
        finally{opening=false;}
    }
    void Draggable(ContentControl grip,string[] paths,bool openOnClick=false){
        Point? start=null;
        grip.Focusable=false;
        grip.SetResourceReference(StyleProperty,"RelayTouch");
        grip.PreviewMouseLeftButtonDown+=(_,e)=>{
            if(grip.ToolTip is ToolTip tip)tip.IsOpen=false;
            if(grip.CaptureMouse())start=e.GetPosition(grip);
            e.Handled=true;
        };
        grip.LostMouseCapture+=(_,_)=>start=null;
        grip.PreviewMouseLeftButtonUp+=(_,e)=>{
            if(!grip.IsMouseCaptured)return;
            var point=e.GetPosition(grip);
            bool click=openOnClick && start is Point p && !Moved(p,point) &&
                new Rect(grip.RenderSize).Contains(point);
            start=null;grip.ReleaseMouseCapture();e.Handled=true;
            if(click)OpenItem(paths[0]);
        };
        grip.PreviewMouseMove+=(_,e)=>{
            if(exporting || !grip.IsMouseCaptured || start is not Point p || e.LeftButton!=MouseButtonState.Pressed || !Moved(p,e.GetPosition(grip)))return;
            start=null;e.Handled=true;grip.ReleaseMouseCapture();
            if(!StillDragging(e))return;
            exporting=true;
            try{send(this,paths);}finally{exporting=false;}
        };
    }
    void Section(bool recent,int count){
        var header=new DockPanel{Height=36,Margin=new Thickness(3,0,2,0)};
        Right(header,Command("清空",()=>{
            if(recent)shelf.Recent.Clear();else shelf.ClearStaged();
            changed();
        }));
        if(!recent){
            var all=new ContentControl{Height=28,Padding=new Thickness(11,4,11,4),
                VerticalAlignment=VerticalAlignment.Center,Content=Text(count==1?"拖出文件  ↗":"全部拖出  ↗",12,true)};
            Draggable(all,shelf.Staged.ToArray());Right(header,all);
        }
        var title=Text((recent?"最近下载":"已暂存")+$" · {count} 项",13,true);
        header.Children.Add(title);list.Children.Add(header);
    }
    void Row(string path,bool recent){
        var row=new DockPanel{Height=43,Margin=new Thickness(0,1,1,1)};
        Right(row,Command("移除",()=>{shelf.Remove(path);changed();}));
        void Pin(){
            if(shelf.TogglePin(path))changed();
            else lead.Text="暂存已满 · 上限 64 项";
        }
        if(shelf.Pinned(path))Right(row,Command("已固定",Pin));
        row.PreviewMouseRightButtonDown+=(_,e)=>{e.Handled=true;Pin();};
        if(recent)Right(row,Command("暂存",()=>{
            if(shelf.Add([path]))changed();
            else lead.Text="暂存已满 · 上限 64 项";
        }));
        string name=Path.GetFileName(path);
        string ext=Path.GetExtension(name).TrimStart('.').ToUpperInvariant();
        var line=new DockPanel();
        var token=Text(ext.Length is >0 and <=5?ext:"↗",11,true);
        token.HorizontalAlignment=HorizontalAlignment.Center;
        var tile=new Grid{Width=46,Height=28,Margin=new Thickness(0,0,8,0)};
        var tint=new Border{CornerRadius=new CornerRadius(10),Opacity=.10};
        tint.SetBinding(Border.BackgroundProperty,new Binding(nameof(Foreground)){Source=this});
        tile.Children.Add(tint);tile.Children.Add(token);line.Children.Add(tile);
        line.Children.Add(Text(name==""?path:name,13,true));
        // The path tip lives in a separate HWND. Keep its type live even if
        // the island switches from light to dark while the tip is open.
        var detail=new TextBlock{Text=path,TextWrapping=TextWrapping.Wrap,MaxWidth=350,FontSize=13};
        detail.SetBinding(TextBlock.ForegroundProperty,new Binding(nameof(Foreground)){Source=this});
        detail.SetBinding(TextBlock.FontFamilyProperty,new Binding(nameof(FontFamily)){Source=this});
        var grip=new ContentControl{Content=line,ToolTip=new ToolTip{Content=detail},
            HorizontalContentAlignment=HorizontalAlignment.Stretch,Padding=new Thickness(4,0,8,0)};
        Draggable(grip,[path],true);row.Children.Add(grip);list.Children.Add(row);
    }
    internal void Refresh(){
        list.Children.Clear();
        lead.Text=shelf.Recent.Count==0?"文件暂存":shelf.Staged.Count==0?"最近下载":"暂存与下载";
        if(shelf.Recent.Count>0){
            Section(true,shelf.Recent.Count);
            foreach(var r in shelf.Recent)Row(r.Path,true);
        }
        if(shelf.Staged.Count>0){
            Section(false,shelf.Staged.Count);
            foreach(string path in shelf.Staged)Row(path,false);
        }
        Reanchor();
    }
    internal void Reanchor(){
        var screen=IslandScreen.Primary();
        Width=Math.Min(410,screen.Width-12);
        Height=Math.Min(Math.Min(464,screen.Height-28),102+list.Children.Count*45);
        if(!Win32.GetWindowRect(new WindowInteropHelper(Owner).Handle,out var rect))return;
        int x=(rect.Left+rect.Right)/2;
        if(anchor is {IsVisible:true,IsLoaded:true} && PresentationSource.FromVisual(anchor)!=null)
            x=(int)anchor.PointToScreen(new Point(anchor.ActualWidth/2,0)).X;
        screen.Position(this,screen.Below(x,rect.Top,rect.Bottom,Width,Height));
    }
    internal void Open(FrameworkElement cell){
        anchor=cell;
        if(IsVisible){Reanchor();return;}
        Refresh();Show();Reanchor();
        down=PopupPageWindow.PointerDown();outside.Start();
        if(SystemParameters.ClientAreaAnimation)BeginAnimation(OpacityProperty,
            new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(145)){FillBehavior=FillBehavior.Stop});
    }
}
