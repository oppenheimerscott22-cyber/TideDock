using AI_Island.Services;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace AI_Island.Views;

public partial class MsgPopupWindow
{
    // One active pair, not a second independent notification queue. The upper
    // window owns the clock for admission, never the lifetime of the lower HWND.
    long landedAt;
    bool acknowledged,checkingRoom;
    static bool StackHeld=>current?.HeldByUser==true || lower?.HeldByUser==true;
    bool HeldByUser=>!closing && (Card.IsMouseOver || Card.IsMouseCaptureWithin);

    static void ScheduleStack(bool refresh=false){
        if(refresh){
            long now=Environment.TickCount64;
            if(current!=null)current.shownAt=now;
            if(lower!=null)lower.shownAt=now;
        }
        current?.Schedule();
        lower?.Schedule();
    }

    void OutsideStack(){
        // Treat both HWNDs as one surface. Pressing or dragging a sibling
        // must never dismiss the other card, or swallow a card on its way in.
        if(this!=current || closing || !landed || !IsHitTestVisible || StackHeld)return;
        if(lower is {} child){
            var handle=new WindowInteropHelper(child).Handle;
            if(handle!=0 && !PopupPageWindow.OutsideBranch(handle))return;
            if(!child.landed && !child.pinned)child.PreserveUnread();
            if(!child.pinned)child.Retract();
        }
        if(!pinned)Retract();
    }
    void Dismiss(){
        if(closing)return;
        Acknowledge(true);
        Confirm(item);
        Retract();
    }
    void Acknowledge(bool explicitDismiss=false){
        if(acknowledged || !landed || closing || !IsVisible || item.Kind!="reset")return;
        if(!explicitDismiss && (Quiet || Environment.TickCount64-landedAt<2000))return;
        acknowledged=true;
        // Visible is not read. Only opening or explicitly dismissing marks a
        // persistent quota reminder as acknowledged.
        var row=inbox.Find(x=>x.Value.Row==item.Row);
        if(row!=null)row.Presented=true;
        ResetAlerts.Presented(item.Key);
    }
    void PreserveUnread(){
        // ResetAlerts has a persistent pending set and retries by key. Don't
        // manufacture another delivery for it, media controls, or flash hints.
        if(closing || Quiet || item.Resumed || (landed && Environment.TickCount64-landedAt>=2000)
            || item.Kind is not ("im" or "toast" or "agent" or "balance" or "update" or "progress")
            || (item.Kind=="progress" && item.Progress<1))return;
        if(queue.Count==0)queuedAt=Environment.TickCount64;
        queue.Add(item with {Resumed=true});
    }
    void SlotClosed(){
        if(lower==this)lower=null;
        else if(current==this){
            current=null;
            if(lower is {closing:false} survivor){
                current=survivor;lower=null;
                survivor.ArrangeAtIsland();
                if(survivor.landed){
                    // Allow time to follow the card as it takes the upper slot.
                    long dwell=BubbleQueue.ReadingTime(survivor.item,queue.Count);
                    survivor.shownAt=Math.Max(survivor.shownAt,Environment.TickCount64+1000-dwell);
                }
            }
        }else return;
        if(current==null && lower==null)monitor?.Stop();
        ScheduleStack();
        if(!Dispatcher.HasShutdownStarted)Dispatcher.InvokeAsync(Pump,DispatcherPriority.Background);
    }

    static void AdmitPriority(){
        if(!queue.PriorityWaiting || StackHeld || current is not {closing:false} top)return;
        var yield=lower??(top.landed && !top.SpaceBelow()?top:null);
        if(yield==null || yield.closing || yield.pinned || yield.item.Alert || yield.item.Song!=null)return;
        yield.PreserveUnread();
        yield.Retract();
    }

    bool SpaceBelow(){
        if(!IsVisible || !Card.IsLoaded || Card.ActualWidth<=0)return false;
        var screen=IslandScreen.Primary();
        double edge=Card.PointToScreen(new(Card.ActualWidth/2,direction>0?Card.ActualHeight:0)).Y;
        double available=direction>0?screen.Bottom-edge:edge-screen.Top;
        return available>=screen.Pixels(96+LyricMotion.Length+15);
    }
    void CheckRoom(MsgPopupWindow parent){
        if(checkingRoom || closing || !IsVisible || parent.closing)return;
        checkingRoom=true;
        Dispatcher.InvokeAsync(()=>{
            checkingRoom=false;
            if(this!=lower || parent!=current || closing || parent.closing || Quiet || parent.SpaceBelow())return;
            // The island moved after admission. Fold only the lower slot,
            // preserving its original event rather than counting a new arrival.
            if(!landed || Environment.TickCount64-landedAt<2000){
                if(queue.Count==0)queuedAt=Environment.TickCount64;
                queue.Add(item,true);
            }
            Close();
        },DispatcherPriority.Loaded);
    }
    void HangFrom(MsgPopupWindow parent){
        if(!parent.IsVisible || !parent.Card.IsLoaded || parent.Card.ActualWidth<=0)return;
        var plate=parent.Card;
        double cx=plate.ActualWidth/2,y=parent.direction>0?plate.ActualHeight:0;
        double dx=LyricFilament.ClaspOffset(plate.ActualWidth);
        var left=plate.PointToScreen(new(cx-dx,y));
        var right=plate.PointToScreen(new(cx+dx,y));
        var span=(right-left)*.5;
        var edge=left+span;
        if(animate && landed && parent.motion.Held && !motion.Held && double.IsFinite(lastParentX)){
            motion.Nudge((lastParentX-edge.X)/VisualTreeHelper.GetDpi(this).DpiScaleX);
            if(motion.Moving)Wake();
        }
        lastParentX=edge.X;
        if(!parent.landed && !parent.closing){
            var anchor=parent.PointToScreen(parent.mount);
            var original=parent.PointToScreen(parent.mount+parent.Wire.HalfSpan)-anchor;
            double slide=LyricMotion.Ease((parent.motion.Age-.12)/.66);
            double follow=LyricMotion.Ease((parent.motion.Age-.78)/.35);
            double scale=VisualTreeHelper.GetDpi(parent).DpiScaleY;
            var predicted=anchor+new Vector(0,parent.direction*(96+LyricMotion.Length)*slide*scale);
            edge=predicted+(edge-predicted)*follow;
            span=original+(span-original)*follow;
        }
        if(parent.closing){
            // During recall, transfer both clasps to the old upper mount.
            // Keep the surviving glass and its timer instead of showing it twice.
            double blend=LyricMotion.Ease((1.05-parent.motion.Age)/.65);
            var anchor=parent.PointToScreen(parent.mount);
            var original=parent.PointToScreen(parent.mount+parent.Wire.HalfSpan)-anchor;
            edge+=(anchor-edge)*blend;
            span+=(original-span)*blend;
        }
        var screen=IslandScreen.Primary();
        // Keep hysteresis between the admission and fold thresholds, so a
        // small swing won't repeatedly create and destroy the lower window.
        if((parent.direction>0?screen.Bottom-edge.Y:edge.Y-screen.Top)<screen.Pixels(120))
            CheckRoom(parent);
        PositionPendant(screen,(int)Math.Round(edge.X),(int)Math.Round(edge.Y),
            parent.direction,true,span/screen.Scale);
    }
}
