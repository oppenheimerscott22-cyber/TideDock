using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TideDock.Views;
using Forms=System.Windows.Forms;
namespace TideDock.Space;

internal sealed partial class SpaceHost {
    internal SpaceWindow? Under(SpaceGroup except,int x,int y){
        return Cards.Where(p=>p.Key!=except&&p.Value.CanReceive(x,y))
            .OrderByDescending(p=>p.Value.IsActive).Select(p=>p.Value).FirstOrDefault();
    }
    internal bool Transfer(SpaceGroup from,int index,SpaceGroup to){
        if(from==to||from.Locked||to.Locked||!Model.Groups.Contains(from)||!Model.Groups.Contains(to)||
            index<0||index>=from.Tabs.Count||to.Tabs.Count>=48){Tell("目标已锁定或标签已满");return false;}
        if(from.Tabs.Count==1)return Merge(from,to);
        var chosen=from.Tabs[index];var current=from.Active;
        from.Tabs.RemoveAt(index);
        from.Index=chosen==current?Math.Min(index,from.Tabs.Count-1):from.Tabs.IndexOf(current);
        to.Tabs.Add(chosen);to.Index=to.Tabs.Count-1;
        to.Scenes=to.Scenes.Union(from.Scenes).ToList();Model.Selected=to.Id;
        Sync();Update(from);Update(to);
        if(Cards.TryGetValue(to,out var w))w.Shimmer();
        Tell("已将「"+chosen.Title+"」并入目标卡片，目录与文件未移动");
        return true;
    }
}
internal sealed partial class SpaceWindow {
    internal bool CanReceive(int x,int y)=>Alive&&IsVisible&&WindowState!=WindowState.Minimized&&
        x>=actual.X&&x<actual.X+actual.W&&y>=actual.Y&&y<actual.Y+actual.H;
    void CombineMenu(SpaceGroup g,int tab){
        var menu=new Forms.ContextMenuStrip{ShowImageMargin=false};
        if(g.Tabs.Count>1)menu.Items.Add("拆出「"+g.Tabs[tab].Title+"」为独立卡片",null,(_,_)=>{g.Index=tab;host.Split(g);});
        foreach(var other in Model.Groups.Where(x=>x!=g&&!x.Locked).OrderByDescending(x=>host.Cards.ContainsKey(x))){
            string label=other.Active.Title+(other.Tabs.Count>1?" · "+other.Tabs.Count+" 个分类":"");
            menu.Items.Add("移入 → "+label,null,(_,_)=>host.Transfer(g,tab,other));
        }
        if(menu.Items.Count>0)GlassMenu.Show(menu);else Notify("没有可合并的其他卡片");
    }
    void AttachTab(Button b,SpaceGroup g,int n,FrameworkElement header,Panel tabs){
        System.Drawing.Point? start=null;
        bool dragging=false;
        var item=g.Tabs[n];
        void Finish(){
            start=null;moving=false;dragging=false;ClearTarget();
            if(b.IsMouseCaptured)b.ReleaseMouseCapture();
            b.Opacity=1;b.Cursor=Cursors.Hand;
            message.Visibility=Visibility.Collapsed;
            if(!IsMouseOver&&expanded)closeDelay.Start();
        }
        b.PreviewMouseRightButtonUp+=(_,e)=>{e.Handled=true;CombineMenu(g,n);};
        b.PreviewMouseLeftButtonDown+=(_,e)=>{
            if(!Alive||blocked||moving||g.Locked)return;
            e.Handled=true;hoverDelay.Stop();hoverAction=null;
            // Multi-tab cards have almost no empty title space. Alt explicitly
            // drags the complete card rather than detaching the selected tab.
            if(Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)){
                var point=DragPointer();
                if(Mouse.Capture(this,CaptureMode.Element))StartGrip(point,false);
                return;
            }
            if(b.CaptureMouse()){start=DragPointer();moving=true;dragging=false;}
        };
        b.LostMouseCapture+=(_,_)=>{if(start!=null)Finish();};
        b.Unloaded+=(_,_)=>{if(start!=null)Finish();};
        b.PreviewMouseMove+=(_,e)=>{
            if(start is not {} a||!b.IsMouseCaptured)return;
            if(e.LeftButton!=MouseButtonState.Pressed){Finish();return;}
            var p=DragPointer();
            if(!dragging&&Math.Abs(p.X-a.X)+Math.Abs(p.Y-a.Y)<Display.Px(6))return;
            dragging=true;b.Opacity=.55;b.Cursor=Cursors.SizeAll;
            ProbeTarget(p.X,p.Y);
            Notify(candidate!=null?"松开并入「"+candidate.Group!.Active.Title+"」":
                new Rect(header.RenderSize).Contains(e.GetPosition(header))?"拖动调整顺序":"松开拆出「"+item.Title+"」");
            e.Handled=true;
        };
        b.PreviewMouseLeftButtonUp+=(_,e)=>{
            if(start is not {} a)return;
            e.Handled=true;
            var p=DragPointer();
            bool drop=dragging||Math.Abs(p.X-a.X)+Math.Abs(p.Y-a.Y)>=Display.Px(6);
            bool inside=new Rect(header.RenderSize).Contains(e.GetPosition(header));
            var peer=inside?null:host.Under(g,p.X,p.Y);
            int index=g.Tabs.IndexOf(item);
            Finish();
            if(index<0||!Alive||g.Locked)return;
            if(!drop){host.Switch(g,index);return;}
            if(peer?.Group is {} target){host.Transfer(g,index,target);return;}
            if(!inside){host.DropTab(g,index,p.X,p.Y);return;}
            for(int i=0;i<tabs.Children.Count;i++){
                if(i==index||tabs.Children[i] is not Button dst||!new Rect(dst.RenderSize).Contains(e.GetPosition(dst)))continue;
                g.Tabs.RemoveAt(index);g.Tabs.Insert(i,item);g.Index=i;host.Update(g);break;
            }
        };
    }
}
