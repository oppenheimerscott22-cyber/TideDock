using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Documents;
using System.Windows.Interop;
using AI_Island.Native;

namespace AI_Island.Views;

// Drag only passive surfaces. Capturing the subtree keeps the ordinary click target intact.
internal static class GlassDrag
{
    internal static void FitPage(Window page,double width,double height,Window? anchor=null){
        var screen=IslandScreen.Primary();
        int cx=(screen.Left+screen.Right)/2;
        int y=(screen.Top+screen.Bottom-screen.Pixels(height))/2;
        if(anchor!=null && Win32.GetWindowRect(new WindowInteropHelper(anchor).Handle,out var rect)){
            cx=(rect.Left+rect.Right)/2;
            y=rect.Top;
        }
        page.Width=Math.Min(width,Math.Max(1,screen.Width-12));
        page.Height=Math.Min(height,Math.Max(1,screen.Height-12));
        screen.Position(page,screen.Fit(cx,y,page.Width,page.Height,screen.Pixels(6)));
    }
    internal static void RefitPages(){
        if(Application.Current==null)return;
        foreach(Window win in Application.Current.Windows){
            if(!win.IsVisible || win.WindowState!=WindowState.Normal)continue;
            if(win is CourseWindow)FitPage(win,1000,640,win);
            if(win is ScheduleWindow)FitPage(win,420,520,win);
            if(win is ResetCalendarWindow)FitPage(win,504,724,win);
            if(win is PlanWindow)FitPage(win,474,620,win);
        }
    }
    internal static ScrollViewer GlassScroll(UIElement content,bool insetCorners)
    {
        var scroll=new ScrollViewer{Content=content,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        scroll.SetResourceReference(Control.TemplateProperty,"IslandGlassScroll");
        if(insetCorners){
            // Full-height sheets already pad their content. Keep the rail clear of the rounded rim.
            scroll.Resources["IslandScrollInset"]=new Thickness(0,21,1,21);
        }else{
            scroll.Margin=new Thickness(0,0,-10,0);
            scroll.Padding=new Thickness(0,0,16,0);
        }
        return scroll;
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool IsWindowEnabled(nint h);
    internal static void TitleTripleClick(UIElement title,Action fold){
        // Count only a real triple-click on the drag strip, never three unrelated inputs.
        title.PreviewMouseLeftButtonDown+=(_,e)=>{
            if(e.ClickCount!=3)return;
            e.Handled=true;
            fold();
        };
    }
    internal static void FoldOnDeactivate(Window win,Action fold){
        // Activation changes before the picker or native dialog has finished opening.
        win.Deactivated+=(_,_)=>win.Dispatcher.InvokeAsync(()=>{
            if(!win.IsVisible || win.IsActive || win.IsMouseCaptureWithin ||
               win.WindowState==WindowState.Minimized || win.OwnedWindows.Cast<Window>().Any(w=>w.IsActive))return;
            var h=new WindowInteropHelper(win).Handle;
            if(h!=0 && IsWindowEnabled(h) && PopupPageWindow.TargetOutsideBranch(h,Win32.GetForegroundWindow()))fold();
        },System.Windows.Threading.DispatcherPriority.Background);
    }
    internal static void ClickAway(Window win,Action fold){
        var poll=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(20)};
        bool down=false;
        poll.Tick+=(_,_)=>{
            bool was=down;down=PopupPageWindow.PointerDown();
            if(was || !down || !win.IsVisible || win.IsMouseCaptureWithin || win.WindowState==WindowState.Minimized)return;
            var h=new WindowInteropHelper(win).Handle;
            if(h!=0 && IsWindowEnabled(h) && PopupPageWindow.OutsideBranch(h))fold();
        };
        win.IsVisibleChanged+=(_,_)=>{
            if(!win.IsVisible){poll.Stop();return;}
            down=PopupPageWindow.PointerDown();poll.Start();
        };
        win.Closed+=(_,_)=>poll.Stop();
    }
    internal static void ShowChoices(FrameworkElement anchor,ContextMenu menu,string caption,double width=250)
    {
        var list=new StackPanel{Margin=new Thickness(13,10,13,12)};
        var win=new Window{
            Title=caption,WindowStyle=WindowStyle.None,AllowsTransparency=true,Background=Brushes.Transparent,
            ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false,Topmost=true,SizeToContent=SizeToContent.Height,
            Width=width,Content=new Border{
                CornerRadius=new CornerRadius(18),BorderThickness=new Thickness(1),Child=list}
        };
        var host=Window.GetWindow(anchor);
        if(host?.IsVisible==true)win.Owner=host;
        var title=new DockPanel{Cursor=Cursors.SizeAll,Background=Brushes.Transparent,Margin=new Thickness(3,0,0,6)};
        var style=(Style)anchor.FindResource("MacButtonStyle");
        ClickAway(win,win.Close);
        title.Children.Add(new TextBlock{Text=caption,FontWeight=FontWeights.Bold,FontSize=14,VerticalAlignment=VerticalAlignment.Center});
        list.Children.Add(title);
        var options=new StackPanel();
        var scroll=host is ResetCalendarWindow or TokenWindow or PlanWindow ? GlassScroll(options,false) :
            new ScrollViewer{Content=options,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        scroll.MaxHeight=Math.Min(440,SystemParameters.WorkArea.Height*.65);
        list.Children.Add(scroll);
        foreach(MenuItem option in menu.Items){
            var label=new TextBlock{Text=(option.IsChecked?"✓  ":"")+option.Header,FontSize=13,TextWrapping=TextWrapping.Wrap,
                Margin=new Thickness(3,4,3,4)};
            label.SetResourceReference(TextBlock.ForegroundProperty,option.IsChecked?"InkAccent":"InkText");
            if(!option.IsEnabled){options.Children.Add(label);continue;}
            var pick=new Button{Content=label,Style=style,Margin=new Thickness(0,2,0,1),Padding=new Thickness(5,3,5,3)};
            pick.Click+=(_,_)=>{win.Close();option.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));};
            options.Children.Add(pick);
        }
        Attach(win);
        win.PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape)win.Close();};
        if(host is IslandWindow){
            // A split capsule is a child of a wider, transparent host HWND.
            // Centre agent details on the clicked cell, not its left edge.
            void Locate(){
                if(!anchor.IsLoaded)return;
                var area=IslandScreen.Primary();
                var top=anchor.PointToScreen(new Point(anchor.ActualWidth/2,0));
                var bottom=anchor.PointToScreen(new Point(anchor.ActualWidth/2,anchor.ActualHeight));
                var box=area.Below((int)Math.Round(bottom.X),(int)top.Y,(int)bottom.Y,width,Math.Max(1,win.ActualHeight));
                area.Position(win,box);
            }
            Locate();
            win.Loaded+=(_,_)=>Locate();
            win.DpiChanged+=(_,_)=>win.Dispatcher.InvokeAsync(()=>{if(win.IsVisible)Locate();});
        }else{
            var point=anchor.PointToScreen(new Point(0,anchor.ActualHeight));
            var location=PresentationSource.FromVisual(anchor)!.CompositionTarget.TransformFromDevice.Transform(point);
            var area=SystemParameters.WorkArea;
            win.Left=Math.Clamp(location.X,area.Left,Math.Max(area.Left,area.Right-width));
            win.Top=location.Y+5;
            win.Loaded+=(_,_)=>win.Top=Math.Clamp(win.Top,area.Top,Math.Max(area.Top,area.Bottom-win.ActualHeight-4));
        }
        bool closing=false;
        win.Closing+=(_,_)=>closing=true;
        FoldOnDeactivate(win,()=>{if(!closing)win.Close();});
        win.Show();
    }

    // Set on the surface, not just TextBlock: this also covers editable text,
    // inline runs, button templates and rows added after the window opens.
    internal static void SnapText(FrameworkElement root)
    {
        root.UseLayoutRounding=true;
        root.SnapsToDevicePixels=true;
        TextOptions.SetTextFormattingMode(root, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(root, TextRenderingMode.Grayscale);
        TextOptions.SetTextHintingMode(root, TextHintingMode.Fixed);
    }

    internal static void Attach(Window window, Action? moved=null)
    {
        IslandScreen.OwnSurface(window);
        if(window is not (IslandWindow or MsgPopupWindow) &&
           (window.Content as Border ?? window.FindName("Card") as Border) is {} shell)
            PopupGlass.Attach(window,shell);
        SnapText(window);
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
            var r=IslandScreen.Primary().DipArea;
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
