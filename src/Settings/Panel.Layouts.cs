using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace TidePanel;

sealed partial class Panel {
    void LayoutControls(){
        var statusLine=Text("",13);
        statusLine.Margin=new Thickness(36,2,0,0);
        var save=ActionButton("保存当前","saveLayout");
        var restore=ActionButton("还原布局","restoreLayout");
        var controls=new StackPanel{Orientation=Orientation.Horizontal,Spacing=8};
        controls.Children.Add(save);controls.Children.Add(restore);
        Card("\uE73F","当前屏幕组合","在坞内横拖图标或右键移动。手动保存的快照不会被自动记录覆盖；没有快照时还原自动记录。",
            controls,statusLine);
        layoutView=()=>{
            statusLine.Text=layoutStatus;
            save.IsEnabled=restore.IsEnabled=layoutReady;
        };
    }
}
