using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using TideDock.Views;
using static TideDock.Space.OrbitPlan;
using Shape=System.Windows.Shapes.Path;
using Forms=System.Windows.Forms;

namespace TideDock.Space;

internal sealed partial class FolderOrbit {
    readonly List<SpaceEntry> rows=[];
    readonly Stack<string> trail=[];
    readonly Canvas contents=new(){Width=C*2,Height=C*2};
    readonly Shape shell=new(){Stroke=Edge,StrokeThickness=1,StrokeLineJoin=PenLineJoin.Round};
    string current="",empty="";
    int pageIndex;
    internal int PerPage=>host.Model.Look.ItemsPerFan;
    CancellationTokenSource? load,icons;
    FileSystemWatcher? watcher;
    long invalidated;
    readonly DispatcherTimer fadeOut=new(DispatcherPriority.Render);
    int highlighted=-1;
    bool withdrawing;
    float hingeX,hingeY;
    [DllImport("TideGlass.dll")]static extern int GlassOrbitFan(nint pane,float x,float y,int duration,int power,float shrink,
        [MarshalAs(UnmanagedType.I1)]bool exit);
    void Highlight(int index,bool immediate=false){
        if(index==highlighted&&!immediate)return;
        bool animate=Motion&&!immediate&&!Moving&&!dead;
        for(int i=0;i<shapes.Count;i++){
            if(i!=index&&i!=highlighted&&!immediate)continue;
            var slice=shapes[i];
            double end=i==index?1:0,zoom=end>0&&animate&&host.Model.Look.Transition!="淡入"?1.075:1;
            var alpha=slice.Highlight.Opacity;var scale=slice.Zoom.ScaleX;
            slice.Highlight.Color=hot.Color;
            slice.Highlight.Opacity=end;
            slice.Zoom.ScaleX=slice.Zoom.ScaleY=zoom;
            slice.Highlight.BeginAnimation(Brush.OpacityProperty,animate?Spring(alpha,end,130):null);
            slice.Zoom.BeginAnimation(ScaleTransform.ScaleXProperty,animate?Spring(scale,zoom,150):null);
            slice.Zoom.BeginAnimation(ScaleTransform.ScaleYProperty,animate?Spring(scale,zoom,150):null);
        }
        highlighted=index;
    }
    void EdgeEntrance(){
        // Animate only the contents. The grab target never scales or moves
        // relative to the centre when the edge layout changes under the mouse.
        stack.BeginAnimation(OpacityProperty,Spring(.3,1,155));
        if(host.Model.Look.Transition!="淡入"){
            var shift=new TranslateTransform();stack.RenderTransform=shift;
            var radians=Axis(dock)*Math.PI/180;
            shift.BeginAnimation(TranslateTransform.XProperty,Spring(-7*Math.Cos(radians),0,175));
            shift.BeginAnimation(TranslateTransform.YProperty,Spring(-7*Math.Sin(radians),0,175));
        }
        foreach(var slice in shapes)slice.Wedge.BeginAnimation(OpacityProperty,Spring(.15,1,185));
    }
    void FanTransition(bool exit,bool animate){
        var style=host.Model.Look;
        var duration=animate?(int)Math.Round(style.Duration*(exit?.52:.86)):0;
        var small=style.Transition=="淡入"?1f:exit?.957f:.921f;
        var pivot=PointAt(radius,Heading);
        var zoom=new ScaleTransform(1,1,pivot.X,pivot.Y);
        fan.RenderTransform=zoom;
        DoubleAnimation? Ease(double from,double to){
            if(duration==0)return null;
            var curve=style.Tween(from,to,duration);
            curve.Duration=TimeSpan.FromMilliseconds(duration);
            Timeline.SetDesiredFrameRate(curve,180);
            return curve;
        }
        zoom.ScaleX=zoom.ScaleY=exit?small:1;
        zoom.BeginAnimation(ScaleTransform.ScaleXProperty,Ease(exit?1:small,zoom.ScaleX));
        zoom.BeginAnimation(ScaleTransform.ScaleYProperty,Ease(exit?1:small,zoom.ScaleY));
        fan.Opacity=exit?0:1;
        fan.BeginAnimation(OpacityProperty,Ease(exit?1:.16,exit?0:1));
        if(ready&&blade.Surface!=0){
            try{GlassOrbitFan(blade.Surface,hingeX,hingeY,duration,(int)style.Power,small,exit);}
            catch(EntryPointNotFoundException){/* Compatible with an older glass runtime. */}
        }
        if(exit){fadeOut.Interval=TimeSpan.FromMilliseconds(duration+4);fadeOut.Start();}
    }
    void Withdraw(){
        if(withdrawing)return;
        if(active==null){Highlight(-1);return;}
        if(!Motion){Fold();return;}
        withdrawing=true;Highlight(-1);
        FanTransition(true,true);
    }
    void ReviveFan(){
        if(!withdrawing||active==null)return;
        withdrawing=false;fadeOut.Stop();FanTransition(false,false);
    }
    internal void Unfold(int index){
        if(dead||drag||landing||inTransfer||animating||index<0||index>=bank.Length)return;
        ReviveFan();Highlight(index);
        if(active==bank[index])return;
        delay.Stop();leave.Stop();
        active=bank[index];current=active.Folder;trail.Clear();
        Heading=LayoutFan(index);
        Position();
        if(fan.Children.Count==0){
            fan.Children.Add(bridge);fan.Children.Add(shell);fan.Children.Add(contents);
            fan.AllowDrop=true;
            fan.DragOver+=(_,e)=>Over(e);
            fan.Drop+=(_,e)=>{if(active!=null)AddRefs(e,active);};
        }
        fan.Visibility=Visibility.Visible;
        Blade(Motion);
        ReadFolder(true);
    }
    void Blade(bool intro){
        if(!IsVisible||active==null||dead)return;
        double start=Heading;
        var outline=Band(radius-.5,radius+198,start,Span,FanRound);
        var shape=Outline(outline);
        shell.Data=shape;
        var bounds=shape.Bounds;
        int x=(int)Math.Floor((bounds.Left-C)*size)-2,y=(int)Math.Floor((bounds.Top-C)*size)-2;
        int w=(int)Math.Ceiling(bounds.Width*size)+5,h=(int)Math.Ceiling(bounds.Height*size)+5;
        float[] Pixels(Point[] path){
            float[] points=new float[path.Length*2];
            for(int i=0;i<path.Length;i++){
                points[2*i]=(float)((path[i].X-C)*size-x);
                points[2*i+1]=(float)((path[i].Y-C)*size-y);
            }
            return points;
        }
        ready=blade.Prepare(centerX+x,centerY+y,w,h,size,1)&&
            blade.ClipFan(Pixels(outline),false,host.RingMaterial.Liquid?Pixels(Band(radius+2.5,radius+195,start,Span,FanRound-3,3)):null)&&
            blade.Place(handle,centerX+x,centerY+y,w,h,size,1);
        if(!ready){
            blade.Hide();shell.Fill=ink.Color.R<100?Brushes.WhiteSmoke:CardSkin.Flat;
        }else shell.Fill=face.Fill;
        var pivot=PointAt(radius,Heading);
        hingeX=(float)((pivot.X-C)*size-x);hingeY=(float)((pivot.Y-C)*size-y);
        if(!withdrawing)FanTransition(false,intro);
        lastUse=Environment.TickCount64;
    }
    DoubleAnimation Spring(double a,double b,int ms){
        var animation=host.Model.Look.Tween(a,b,ms);
        Timeline.SetDesiredFrameRate(animation,180);
        return animation;
    }
    internal void Fold(){
        withdrawing=false;fadeOut.Stop();
        delay.Stop();leave.Stop();next=-1;
        load?.Cancel();load?.Dispose();load=null;icons?.Cancel();icons?.Dispose();icons=null;
        watcher?.Dispose();watcher=null;Interlocked.Exchange(ref invalidated,0);
        bool hadPanel=active!=null;
        active=null;trail.Clear();pageIndex=0;rows.Clear();contents.Children.Clear();
        if(hadPanel)Position();
        fan.Visibility=Visibility.Hidden;blade.Hide();lastUse=Environment.TickCount64;
        Highlight(-1,true);
        Label();
    }
    async void ReadFolder(bool reset,int direction=0){
        if(active is not {} item)return;
        load?.Cancel();load?.Dispose();load=new();
        var life=load.Token;
        watcher?.Dispose();watcher=null;
        Interlocked.Exchange(ref invalidated,0);
        if(reset){
            pageIndex=0;
            if(direction==0){rows.Clear();empty="正在读取…";PaintFiles();}
            else contents.IsHitTestVisible=false;
        }
        var order=trail.Count==0?item.Order.ToArray():Array.Empty<string>();
        var links=trail.Count==0?item.Links.ToArray():Array.Empty<string>();
        var folder=current;
        var rules=new Dictionary<string,string>(item.Rules);
        try{
            var entries=await Task.Run(()=>SpaceLibrary.Scan(folder,order,links,rules,life),life);
            if(life.IsCancellationRequested||active!=item)return;
            rows.Clear();
            rows.AddRange(entries.OrderBy(x=>item.Alphabetical?0:x.Rank).ThenBy(x=>x.Name,StringComparer.CurrentCultureIgnoreCase));
            empty="空文件夹";
            try{
                watcher=new FileSystemWatcher(folder){NotifyFilter=NotifyFilters.FileName|NotifyFilters.DirectoryName};
                void Invalidate(object sender,FileSystemEventArgs args)=>Interlocked.Exchange(ref invalidated,Environment.TickCount64);
                watcher.Created+=Invalidate;watcher.Deleted+=Invalidate;watcher.Renamed+=Invalidate;
                watcher.EnableRaisingEvents=true;
            }catch{watcher?.Dispose();watcher=null;}
        }catch(OperationCanceledException){return;}
        catch{
            if(life.IsCancellationRequested)return;
            rows.Clear();empty="目录暂不可用";
        }
        if(!life.IsCancellationRequested){
            contents.IsHitTestVisible=true;PaintFiles();
            if(direction!=0&&Motion){
                var slide=new TranslateTransform();contents.RenderTransform=slide;
                slide.BeginAnimation(TranslateTransform.XProperty,host.Model.Look.Tween(12*direction,0,180));
                contents.BeginAnimation(OpacityProperty,host.Model.Look.Tween(.45,1,170));
            }
        }
    }
    void Turn(int delta){
        if(active==null||rows.Count<=PerPage||inTransfer)return;
        int pages=(rows.Count+PerPage-1)/PerPage;
        pageIndex=(pageIndex+delta%pages+pages)%pages;
        PaintFiles();
    }
    void PaintFiles(){
        if(dead||active==null)return;
        icons?.Cancel();icons?.Dispose();icons=new();
        contents.Children.Clear();Label();
        int pages=Math.Max(1,(rows.Count+PerPage-1)/PerPage);
        pageIndex=Math.Min(pageIndex,pages-1);
        if(trail.Count>0)name.Text=Path.GetFileName(current);
        if(rows.Count==0){
            var info=Chip(empty,125,32,()=>{},false);
            Center(info,PointAt(radius+88,Heading));
        }
        int visible=Math.Min(PerPage,rows.Count-pageIndex*PerPage);
        var grid=new FanGrid(host.Model.Look,visible,pages>1);
        for(int i=0;i<visible;i++){
            var entry=rows[i+pageIndex*PerPage];
            FileTile(entry,grid.FileAt(i,radius,Heading),grid,icons.Token,i);
        }
        var link=Chip(trail.Count>0?"\uE72B":"\uE8E5",32,26,()=>{
            if(trail.TryPop(out var path)){current=path;ReadFolder(true,-1);}
            else{var dest=current;Fold();host.Files(dest);}
        });
        if(link.Child is TextBlock glyph){
            glyph.FontFamily=new("Segoe Fluent Icons, Segoe MDL2 Assets");glyph.FontSize=16;
        }
        string action=trail.Count>0?"返回上层":"打开目录";
        link.ToolTip=action;System.Windows.Automation.AutomationProperties.SetName(link,action);
        Center(link,grid.NavAt(0,radius,Heading));
        if(pages>1){
            var counter=Chip(pages>99?$"{pageIndex+1}":$"{pageIndex+1}/{pages}",42,24,()=>Turn(1),false);
            counter.ToolTip=$"第 {pageIndex+1} 页，共 {pages} 页";
            Center(Chip("‹",32,28,()=>Turn(-1)),grid.NavAt(1,radius,Heading));
            Center(counter,grid.NavAt(2,radius,Heading));
            Center(Chip("›",32,28,()=>Turn(1)),grid.NavAt(3,radius,Heading));
        }
    }
    Border Chip(string label,double width,double height,Action click,bool fill=true){
        var txt=CardSkin.Text(label,label.Length==1?20:11.5,ink);txt.HorizontalAlignment=HorizontalAlignment.Center;
        if(label.Length>1)host.Model.Look.Ink(txt,11.5);
        var chip=new Border{Width=width,Height=height,Child=txt,Background=fill?Sheen:Brushes.Transparent,CornerRadius=new(12),Cursor=Cursors.Hand};
        contents.Children.Add(chip);
        chip.MouseLeftButtonUp+=(_,e)=>{e.Handled=true;click();};
        chip.MouseEnter+=(_,_)=>chip.Background=hot;chip.MouseLeave+=(_,_)=>chip.Background=fill?Sheen:Brushes.Transparent;
        return chip;
    }
    async void FileTile(SpaceEntry item,Point where,FanGrid grid,CancellationToken token,int ordinal){
        var body=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
        int side=grid.Look.IconSize;
        var holder=new Grid{Height=side};
        var icon=CardSkin.Text(item.Folder?"\uE8B7":"\uE8A5",side*.8,soft);
        icon.FontFamily=new("Segoe Fluent Icons, Segoe MDL2 Assets");icon.HorizontalAlignment=HorizontalAlignment.Center;
        holder.Children.Add(icon);body.Children.Add(holder);
        string caption=item.Name.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase)?Path.GetFileNameWithoutExtension(item.Name):item.Name;
        var title=CardSkin.Text((item.Link?"↗ ":"")+caption,11.5,ink);
        host.Model.Look.Ink(title,11.5);
        title.TextAlignment=TextAlignment.Center;title.Margin=new(1,2,1,0);body.Children.Add(title);
        var tile=new Border{Width=grid.Width,Height=grid.Height,CornerRadius=new(11),Background=Brushes.Transparent,Child=body,Cursor=Cursors.Hand,
            ToolTip=item.Name};
        Center(tile,where);contents.Children.Add(tile);
        var scale=new ScaleTransform();
        tile.RenderTransform=scale;tile.RenderTransformOrigin=new(.5,.5);
        void Zoom(double end){
            if(!Motion)return;
            double value=scale.ScaleX;scale.ScaleX=scale.ScaleY=end;
            scale.BeginAnimation(ScaleTransform.ScaleXProperty,Spring(value,end,124));
            scale.BeginAnimation(ScaleTransform.ScaleYProperty,Spring(value,end,124));
        }
        tile.MouseEnter+=(_,_)=>{tile.Background=hot;Zoom(1.07);};
        tile.MouseLeave+=(_,_)=>{tile.Background=Brushes.Transparent;Zoom(1);};
        if(Motion){
            var reveal=Spring(0,1,150+6*ordinal);
            tile.BeginAnimation(OpacityProperty,reveal);
        }
        Point? down=null;
        tile.MouseLeftButtonDown+=(_,e)=>{down=e.GetPosition(tile);tile.CaptureMouse();e.Handled=true;};
        tile.LostMouseCapture+=(_,_)=>down=null;
        tile.MouseLeftButtonUp+=(_,e)=>{
            if(down==null)return;
            e.Handled=true;down=null;
            bool inside=new Rect(tile.RenderSize).Contains(e.GetPosition(tile));
            tile.ReleaseMouseCapture();if(!inside)return;
            try{
                if(item.Folder){
                    if(!SpaceLayout.ValidFolder(item.Path))return;
                    trail.Push(current);current=item.Path;ReadFolder(true,1);
                }else if(SpaceLayout.Plain(item.Path)){
                    Fold();Process.Start(new ProcessStartInfo(item.Path){UseShellExecute=true});
                }
            }catch{host.Tell("文件暂不可用");}
        };
        tile.MouseMove+=(_,e)=>{
            if(down is not {} p||e.LeftButton!=MouseButtonState.Pressed||(e.GetPosition(tile)-p).Length<6)return;
            e.Handled=true;down=null;tile.ReleaseMouseCapture();
            if(!SpaceLayout.Plain(item.Path))return;
            try{
                inTransfer=true;host.Drag(true);
                DragDrop.DoDragDrop(tile,new DataObject(DataFormats.FileDrop,new[]{item.Path},false),DragDropEffects.Copy);
            }catch{host.Tell("拖动未完成");}finally{inTransfer=false;host.Drag(false);Fold();}
        };
        try{
            if(await SpaceLibrary.Icon(item.Path,token) is {} image&&!token.IsCancellationRequested){
                holder.Children.Clear();holder.Children.Add(new Image{Source=image,Width=side,Height=side,Stretch=Stretch.Uniform});
            }
        }catch{/* Keep a glyph for missing shell thumbnails. */}
    }
    static void Over(DragEventArgs e){
        e.Effects=e.Data.GetDataPresent(DataFormats.FileDrop)?e.AllowedEffects.HasFlag(DragDropEffects.Link)?DragDropEffects.Link:
            e.AllowedEffects&DragDropEffects.Copy:DragDropEffects.None;
        e.Handled=true;
    }
    void AddRefs(DragEventArgs e,SpaceItem target){
        Over(e);
        if(e.Effects==DragDropEffects.None||e.Data.GetData(DataFormats.FileDrop) is not string[] files)return;
        if(target.Managed)e.Effects=e.AllowedEffects&DragDropEffects.Copy;
        if(e.Effects!=DragDropEffects.None)Dispatcher.InvokeAsync(()=>host.Collect(target,files));
    }
}
