using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Documents;

namespace AI_Island.Views;

// Drag only passive surfaces. Capturing the subtree keeps the ordinary click target intact.
internal static class GlassDrag
{
    internal static void ShowChoices(FrameworkElement anchor,ContextMenu menu,string caption,double width=250)
    {
        var list=new StackPanel{Margin=new Thickness(13,10,13,12)};
        var win=new Window{
            Title=caption,WindowStyle=WindowStyle.None,AllowsTransparency=true,Background=Brushes.Transparent,
            ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false,Topmost=true,SizeToContent=SizeToContent.Height,
            Width=width,Foreground=Brushes.Black,Content=new Border{
                CornerRadius=new CornerRadius(18),Background=new SolidColorBrush(Color.FromArgb(228,249,251,255)),
                BorderThickness=new Thickness(1),BorderBrush=Brushes.White,Child=list}
        };
        var host=Window.GetWindow(anchor);
        if(host?.IsVisible==true)win.Owner=host;
        var title=new DockPanel{Cursor=Cursors.SizeAll,Background=Brushes.Transparent,Margin=new Thickness(3,0,0,6)};
        var style=(Style)anchor.FindResource("MacButtonStyle");
        var exit=new Button{Content="×",Style=style,Padding=new Thickness(9,2,9,2),FontSize=16};
        DockPanel.SetDock(exit,Dock.Right);exit.Click+=(_,_)=>win.Close();title.Children.Add(exit);
        title.Children.Add(new TextBlock{Text=caption,FontWeight=FontWeights.Bold,FontSize=14,VerticalAlignment=VerticalAlignment.Center});
        list.Children.Add(title);
        var options=new StackPanel();
        list.Children.Add(new ScrollViewer{Content=options,MaxHeight=Math.Min(440,SystemParameters.WorkArea.Height*.65),VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        foreach(MenuItem option in menu.Items){
            var label=new TextBlock{Text=(option.IsChecked?"✓  ":"")+option.Header,FontSize=13,TextWrapping=TextWrapping.Wrap,
                Foreground=option.IsChecked?Brushes.DarkBlue:Brushes.Black,Margin=new Thickness(3,4,3,4)};
            if(!option.IsEnabled){options.Children.Add(label);continue;}
            var pick=new Button{Content=label,Style=style,Margin=new Thickness(0,2,0,1),Padding=new Thickness(5,3,5,3)};
            pick.Click+=(_,_)=>{win.Close();option.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));};
            options.Children.Add(pick);
        }
        Attach(win);
        win.PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape)win.Close();};
        var point=anchor.PointToScreen(new Point(0,anchor.ActualHeight));
        var location=PresentationSource.FromVisual(anchor)!.CompositionTarget.TransformFromDevice.Transform(point);
        var area=SystemParameters.WorkArea;
        win.Left=Math.Clamp(location.X,area.Left,Math.Max(area.Left,area.Right-width));
        win.Top=location.Y+5;
        win.Loaded+=(_,_)=>win.Top=Math.Clamp(win.Top,area.Top,Math.Max(area.Top,area.Bottom-win.ActualHeight-4));
        bool closing=false;
        win.Closing+=(_,_)=>closing=true;
        win.Deactivated+=(_,_)=>{if(!closing)win.Close();};
        win.Show();
    }

    internal static void Attach(Window window, Action? moved=null)
    {
        TextOptions.SetTextFormattingMode(window, TextFormattingMode.Display);
        window.SnapsToDevicePixels=true;
        bool armed=false,dragging=false;
        Point start=default,origin=default;
        var scale=new DpiScale(1,1);
        void Reset(){
            armed=dragging=false;
            if(Mouse.Captured==window) Mouse.Capture(null);
        }
        window.PreviewMouseLeftButtonDown+=(_,e)=>{
            if(window is IslandWindow island && !island.AdjustingPosition)return;
            if(e.ClickCount!=1||Mouse.Captured!=null||e.OriginalSource is not DependencyObject source)return;
            for(DependencyObject? p=source;p!=null&&p!=window;p=p is Visual?VisualTreeHelper.GetParent(p):LogicalTreeHelper.GetParent(p)){
                if(p is ButtonBase or TextBoxBase or Selector or Thumb or ScrollBar or Slider or Hyperlink or PasswordBox or MenuItem or ResizeGrip)return;
                if(window is IslandWindow && p is ContentControl)return;
                if(p is FrameworkElement fe && fe.Cursor==Cursors.Hand && window is not MsgPopupWindow && window is not IslandWindow)return;
            }
            if(!double.IsFinite(window.Left)||!double.IsFinite(window.Top))return;
            start=window.PointToScreen(e.GetPosition(window));
            scale=VisualTreeHelper.GetDpi(window);
            origin=new(window.Left,window.Top);
            armed=Mouse.Capture(window,CaptureMode.SubTree);
        };
        window.LostMouseCapture+=(_,e)=>{if(e.OriginalSource==window)armed=dragging=false;};
        window.PreviewMouseMove+=(_,e)=>{
            if(!armed)return;
            if(e.LeftButton!=MouseButtonState.Pressed){Reset();return;}
            Vector delta=window.PointToScreen(e.GetPosition(window))-start;
            double dx=delta.X/scale.DpiScaleX,dy=delta.Y/scale.DpiScaleY;
            if(!dragging && Math.Abs(dx)<5 && Math.Abs(dy)<5)return;
            dragging=true;
            double x=origin.X+dx,y=origin.Y+dy;
            var r=SystemParameters.WorkArea;
            if(window is not IslandWindow)
                r=new Rect(SystemParameters.VirtualScreenLeft,SystemParameters.VirtualScreenTop,SystemParameters.VirtualScreenWidth,SystemParameters.VirtualScreenHeight);
            window.Left=Math.Clamp(x,r.Left,Math.Max(r.Left,r.Right-window.ActualWidth));
            window.Top=Math.Clamp(y,r.Top,Math.Max(r.Top,r.Bottom-window.ActualHeight));
            moved?.Invoke();
            e.Handled=true;
        };
        window.PreviewMouseLeftButtonUp+=(_,e)=>{
            if(!armed)return;
            if(dragging)e.Handled=true;
            Reset();
        };
    }
}
