using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using TideDock.Panels;
using TideDock.Views;

namespace TideDock.Space;

internal sealed partial class SpaceWindow {
    SpaceMaterial SettingsSkin=>host.HubMaterial;
    SpaceMaterial? individual;
    SpaceMaterial BackgroundMaterial=>Hub?SettingsSkin:individual??host.Material;
    SpaceLook StyleChoice=>Group?.Individual??Model.Look;
    static readonly ResourceDictionary Controls=new(){
        Source=new Uri("/TideDock;component/Space/SpaceControls.xaml",UriKind.Relative)
    };
    ComboBox Pick(string label,string[] options,string value,Action<string> choose,int width=186){
        var box=new ComboBox{
            ItemsSource=options,SelectedItem=value,Style=(Style)Controls["TidePick"],
            Width=width,Height=34,FontFamily=CardSkin.Face,FontSize=13.5,FontWeight=FontWeights.Medium,
            Foreground=ink,Background=Hub?Brushes.Transparent:tile,VerticalAlignment=VerticalAlignment.Center,Margin=new(5,3,5,3)
        };
        if(Hub&&Configuring){
            box.Width=220;
            box.Margin=new(0,0,label=="设置分类"?16:0,0);
        }
        AutomationProperties.SetName(box,label);
        GlassPane? backing=null;
        void Clear(){backing?.Dispose();backing=null;}
        box.DropDownOpened+=(_,_)=>Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{
            if(!box.IsDropDownOpen||!Alive||SystemParameters.HighContrast||
                box.Template.FindName("Drop",box) is not Border body||
                PresentationSource.FromVisual(body) is not HwndSource source)return;
            Clear();
            using var dpi=new SpaceHost.PhysicalPixels();
            var scale=VisualTreeHelper.GetDpi(body).DpiScaleX;
            var p=body.PointToScreen(new Point());
            backing=SettingsSkin.Pane(scale,ink.Color.R<=128);
            if(backing.Place(source.Handle,(int)p.X,(int)p.Y,(int)Math.Round(body.ActualWidth*scale),
                (int)Math.Round(body.ActualHeight*scale),scale,17*scale)){
                body.BorderBrush=CapsuleGlass.Rim;
            }
        }));
        box.DropDownClosed+=(_,_)=>Clear();
        box.Unloaded+=(_,_)=>Clear();
        box.SelectionChanged+=(_,_)=>{
            if(!Alive||!box.IsLoaded||box.SelectedItem is not string selectedValue)return;
            if(box.IsDropDownOpen)box.IsDropDownOpen=false;
            choose(selectedValue);
        };
        box.PreviewMouseWheel+=(_,e)=>{
            if(box.IsDropDownOpen)return;
            e.Handled=true;
            if(box.Parent is UIElement parent)parent.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(e.MouseDevice,e.Timestamp,e.Delta){
                RoutedEvent=System.Windows.Input.Mouse.MouseWheelEvent,Source=parent
            });
        };
        return box;
    }
    // Reserve the same 16 DIP rail on short and scrollable pages. The header,
    // form and footer share a single column, including at fractional DPI.
    ScrollViewer SettingsScroll(StackPanel list){
        var view=Scroll(list);
        void Align(){
            double gap=view.ComputedVerticalScrollBarVisibility==Visibility.Visible?0:16;
            if(list.Margin.Right!=gap)list.Margin=new(0,0,gap,0);
        }
        view.Loaded+=(_,_)=>Align();
        view.ScrollChanged+=(_,_)=>Align();
        return view;
    }
    static WrapPanel SettingsActions()=>new(){HorizontalAlignment=HorizontalAlignment.Left,Margin=new(6,4,16,4)};
    TextBlock SettingLabel(string title){
        var text=Text(title,14,ink);
        text.Margin=new(8,0,8,0);return text;
    }
    bool settingsRing;
    FrameworkElement SettingsPage(){
        settingsRing=Model.PreferRing;
        var root=Sheet("54 44 * 32");root.Margin=new(16,10,16,9);
        HubHeader(root);
        var head=In(root,Sheet("*","* a a"),1);
        head.MaxWidth=860;
        var grip=In(head,new Border{Background=Brushes.Transparent,Padding=new(8,0,0,0),Child=Text(page=="individual"?"单卡 · "+Model.Focus.Active.Title:Model.PreferRing?"圆环收纳":"卡片收纳",15,ink,true)});
        DragHandle(grip);
        string[] names=["常规","收纳","外观","交互","高级"];
        string[] pages=["prefs","organize","look","motion","clipboard"];
        string[] sub=page switch{
            "organize" or "journal" or "intake"=>["organize","intake","journal"],
            "clipboard" or "repairs" or "linked"=>["clipboard","repairs","linked"],
            _=>[]
        };
        string category=page=="individual"?"look":sub.Length>0?sub[0]:page;
        if(sub.Length>0){
            string[] labels=category=="organize"?["自动整理","便捷收纳","整理历史"]:["剪贴板与接力","快捷方式修复","DeskBox 适配"];
            In(head,Pick("功能选项",labels,labels[Array.IndexOf(sub,page)],n=>Page(sub[Array.IndexOf(labels,n)])),0,1);
        }
        In(head,Pick("设置分类",names,names[Array.IndexOf(pages,category)],n=>{
            var next=pages[Array.IndexOf(names,n)];
            if(page is not ("look" or "motion")||next is not ("look" or "motion"))pendingLook=null;
            Page(next);
        }),0,2);
        var area=In(root,Sheet("a * a"),2);
        area.MaxWidth=860;
        changingContent=area;
        if(page is "look" or "individual" or "motion")Looks(area);else Extras(area);
        var bottom=In(root,Sheet("*"),3);bottom.MaxWidth=860;
        status=In(bottom,Text(host.Status,12.5,secondary));status.Margin=new(8,0,8,0);
        return root;
    }
}
