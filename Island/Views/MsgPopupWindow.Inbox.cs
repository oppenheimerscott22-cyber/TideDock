using AI_Island.Services;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Row=(long Id,string App,string Title,string Body,string Clock,bool Unread,bool Important,bool Masked);

namespace AI_Island.Views;

public partial class MsgPopupWindow {
    // Per-process only. The embedded host gets a projection, never an action, a
    // command string, or a serialized copy of any notification.
    sealed class Entry(Bubble value) {
        internal Bubble Value=value;
        internal bool Unread=true;
        internal bool Presented;
    }
    static readonly List<Entry> inbox=[];
    static long serial;
    static Action<Row[]>? onInbox;
    static Action? openInbox;
    static bool masked,quietSession;
    internal static bool PrivateCards=>masked;
    static int missed;
    static readonly HashSet<string> missedApps=new(StringComparer.OrdinalIgnoreCase);
    static string Source(Bubble b)=>b.Origin!=""?b.Origin:b.Kind switch{
        "im" or "agent"=>b.Title.Split(" · ",2)[0],
        "reset"=>QuotaLabel(b.Title),
        "balance" when b.Alert=>"余额与预算提醒",
        "toast" or "flash" or "progress"=>b.Title,
        _=>"潮汐"
    };
    static string QuotaLabel(string title){
        // Provider and event type are public. Account nicknames in between are not.
        var parts=title.Split(" · ");
        return parts.Length>=2?parts[0]+" · "+parts[^1]:"额度提醒";
    }
    static bool Sensitive(Bubble b)=>masked && b.Kind is "im" or "agent" or "toast" or "balance" or "reset";
    internal static bool HasEntry(string key)=>inbox.Any(e=>e.Value.Key==key && e.Presented);
    static Func<string,bool>? bringForward;
    internal static Action<long,string> ConnectNotices(Action<Row[]> send,Action open,Func<string,bool> activate){
        onInbox=send;openInbox=open;bringForward=activate;PublishInbox();
        return FromInbox;
    }
    static void PublishInbox(){
        int count=inbox.Count(x=>x.Unread);
        if(island!=null){
            island.InboxChip.Visibility=count>0 && !locked && !SuiteLink.Parked && island.TxtRight.Visibility!=Visibility.Visible
                ? Visibility.Visible:Visibility.Collapsed;
            island.InboxCount.Text=count>99?"99+":count.ToString();
            island.FitInbox();
        }
        if(onInbox==null)return;
        var rows=locked || SuiteLink.Parked ? Array.Empty<Row>() : inbox
            .OrderByDescending(x=>x.Unread && x.Value.Important)
            .ThenByDescending(x=>x.Value.Row)
            .Select(e=>(e.Value.Row,Source(e.Value),e.Value.Title,e.Value.Body,e.Value.Clock,e.Unread,e.Value.Important,Sensitive(e.Value))).ToArray();
        onInbox(rows);
    }
    internal static void SetPrivacy(bool hide){
        if(masked==hide)return;
        masked=hide;current?.PresentText();lower?.PresentText();PublishInbox();
    }
    static void ShowInbox(){
        if(Quiet)return;
        if(openInbox!=null)openInbox();
        else SuiteLink.NotificationCenter();
    }
    static void RemoveHistory(string kind){
        if(inbox.RemoveAll(x=>x.Value.Kind==kind)>0)PublishInbox();
    }
    static void RecallOrdinary(string? source=null,bool includePins=false){
        bool Match(Bubble card)=>card.Row!=0 && !card.Important && (source==null || Source(card)==source);
        queue.Remove(Match);
        foreach(var window in new[]{lower,current})
            if(window!=null && (includePins || !window.pinned) && Match(window.item))window.Retract();
        ScheduleStack();
    }
    static void FromInbox(long id,string operation){
        if(locked || SuiteLink.Parked || App.ShuttingDown)return;
        if(operation=="clear"){
            inbox.RemoveAll(x=>!x.Unread || !x.Value.Important);
            RecallOrdinary(includePins:true);
            PublishInbox();return;
        }
        if(operation=="read"){
            foreach(var e in inbox)if(!e.Value.Important)e.Unread=false;
            RecallOrdinary();
            PublishInbox();return;
        }
        var entry=inbox.Find(x=>x.Value.Row==id);
        if(entry==null || operation is not ("open" or "confirm" or "source"))return;
        var b=entry.Value;
        if(operation=="source"){
            foreach(var row in inbox)if(!row.Value.Important && Source(row.Value)==Source(b))row.Unread=false;
            RecallOrdinary(Source(b));
            PublishInbox();return;
        }
        Confirm(b);
        bool Match(Bubble card)=>card.Row==id || (b.Sender!="" && b.Key==card.Key);
        queue.Remove(m=>Match(m));
        if(lower!=null && Match(lower.item))lower.Dismiss();
        if(current!=null && Match(current.item))current.Dismiss();
        ScheduleStack();
        if(operation=="open")OpenSource(b);
    }
    static void OpenSource(Bubble b){
        try{
            if(b.Kind=="toast" && b.Open==SuiteLink.NotificationCenter && bringForward?.Invoke(Source(b))==true)return;
            b.Open?.Invoke();
        }catch(Exception ex){App.Log("bubble open "+ex.GetType().Name);}
    }
    static void Confirm(Bubble b){
        if(b.Row==0)return;
        bool changed=false;
        foreach(var e in inbox){
            if(!e.Unread || (e.Value.Row!=b.Row && (b.Sender=="" || b.Key!=e.Value.Key)))continue;
            e.Unread=false;changed=true;
        }
        if(b.Kind=="reset")ResetAlerts.Shown(b.Key);
        if(changed)PublishInbox();
    }
    static Bubble Remember(Bubble b){
        if(b.Kind is not ("im" or "toast" or "agent" or "flash" or "balance" or "update" or "reset" or "progress")
            || b.Kind=="progress" && b.Progress<1)return b;
        if(b.Sender!=""){
            var prior=inbox.LastOrDefault(x=>x.Unread && x.Value.Sender==b.Sender && x.Value.Origin==b.Origin &&
                b.Created-x.Value.Created is >=0 and <8000);
            b=b with {Key=prior?.Value.Key ?? "chat:"+(serial+1)};
        }
        if(b.Key!="" && b.Sender=="" && b.Kind!="progress"){
            var old=inbox.FirstOrDefault(x=>x.Value.Key==b.Key);
            if(old!=null){
                old.Value=b with{Row=old.Value.Row};old.Unread=true;PublishInbox();return old.Value;
            }
        }
        if(b.Kind=="balance" && b.Alert){
            var prior=inbox.Find(x=>x.Value.Title==b.Title && x.Value.Kind==b.Kind && x.Unread && x.Value.Alert);
            if(prior!=null)inbox.Remove(prior);
        }
        b=b with{Row=++serial};
        inbox.Add(new(b));
        if(inbox.Count>80){
            int at=inbox.FindIndex(x=>!x.Unread);
            if(at<0)at=inbox.FindIndex(x=>!x.Value.Important);
            if(at>=0)inbox.RemoveAt(at);
        }
        PublishInbox();
        return b;
    }
    internal static void EnterQuiet(){
        if(SuiteLink.Parked || locked)return;
        quietSession=true;
        foreach(var w in new[]{current,lower})
            if(w!=null && !w.closing && w.item.Row!=0 && (!w.landed || Environment.TickCount64-w.landedAt<2000))
                CountQuiet(w.item);
    }
    static void CountQuiet(Bubble b){
        if(b.Row==0)return;
        missed++;missedApps.Add(Source(b));
    }
    internal static void LeaveQuiet(){
        if(locked || SuiteLink.Parked || !quietSession)return;
        quietSession=false;
        if(missed==0)return;
        string body=$"{missedApps.Count} 个来源 · 点击查看消息记录";
        int count=missed;missed=0;missedApps.Clear();
        if(island!=null)island.Dispatcher.InvokeAsync(()=>{
            if(!Quiet)Post(new("digest","全屏期间 · "+count+" 条通知",body,"\uE715",ShowInbox,"digest",6800));
        },DispatcherPriority.ApplicationIdle);
    }
    static void AttachInbox(IslandWindow host){
        host.InboxChip.PreviewMouseLeftButtonDown+=(_,e)=>{e.Handled=true;};
        host.InboxChip.PreviewMouseLeftButtonUp+=(_,e)=>{e.Handled=true;ShowInbox();};
        PublishInbox();
    }

    bool pinned;
    int cursor;
    long pressedAt;
    double lastParentX=double.NaN;
    Bubble[] Group()=>item.Sender==""?[]:inbox.Where(e=>e.Value.Key==item.Key).Select(e=>e.Value).Reverse().ToArray();
    void PresentText(){
        CloseTips();
        var group=Group();
        cursor=Math.Clamp(cursor,0,Math.Max(0,group.Length-1));
        var b=group.Length==0?item:group[cursor];
        bool hide=Sensitive(b) && !Card.IsMouseOver;
        string mark=group.Length>1?$"  {group.Length-cursor}/{group.Length}":"";
        TxtTitle.Text=(hide?Source(b):b.Title)+mark;
        TxtBody.Text=hide?"悬停查看内容":b.Body;
        TextTip(TxtTitle,false);TextTip(TxtBody,true);
        System.Windows.Automation.AutomationProperties.SetName(Card,TxtTitle.Text);
    }
    void TogglePin(){
        if(!landed || closing)return;
        pinned=!pinned;
        shownAt=Environment.TickCount64;ScheduleStack();
    }
    void SetupInbox(){
        TxtTime.Cursor=Cursors.Hand;
        TxtTime.ToolTip=GlassTip("点击查看消息记录 · 中键固定 · 右键收起");
        Card.PreviewMouseDown+=(_,e)=>{
            if(e.ChangedButton==MouseButton.Middle){e.Handled=true;TogglePin();}
        };
        Card.MouseWheel+=(_,e)=>{
            int count=Group().Length;
            if(count<2)return;
            cursor=(cursor+(e.Delta>0?1:count-1))%count;
            PresentText();e.Handled=true;
        };
        Card.MouseEnter+=(_,_)=>{if(masked)PresentText();};
        Card.MouseLeave+=(_,_)=>{if(masked)PresentText();};
    }
    static bool Swipe(Vector delta,long elapsed)=>elapsed is >0 and <=480 && Math.Abs(delta.X)>105 &&
        Math.Abs(delta.X)>1.65*Math.Abs(delta.Y) && Math.Abs(delta.X)*1000/elapsed>480;
    void Fling(double distance){
        if(closing)return;
        Confirm(item);
        if(!animate || !IsVisible){Dismiss();return;}
        closing=true;timer.Stop();Rest();CloseTips();Card.IsHitTestVisible=false;
        var ease=new QuadraticEase{EasingMode=EasingMode.EaseIn};
        var time=TimeSpan.FromMilliseconds(215);
        Slide.BeginAnimation(TranslateTransform.XProperty,new DoubleAnimation(Slide.X+Math.Sign(distance)*155,time){EasingFunction=ease});
        Slide.BeginAnimation(TranslateTransform.YProperty,new DoubleAnimation(Slide.Y+direction*78,time){EasingFunction=ease});
        if(Content is System.Windows.Controls.Grid grid){
            var split=TimeSpan.FromMilliseconds(185);
            foreach(int side in new[]{-1,1}){
                var shift=new TranslateTransform();
                var half=new LyricFilament{Gold=true,HalfSpan=Wire.HalfSpan,IsHitTestVisible=false,
                    Clip=new RectangleGeometry(new Rect(side<0?0:hinge.X,0,side<0?hinge.X:Width-hinge.X,Height)),
                    RenderTransform=shift};
                half.Frame(2,mount,hinge,direction);
                grid.Children.Add(half);
                shift.BeginAnimation(TranslateTransform.XProperty,new DoubleAnimation(side*48,split));
                shift.BeginAnimation(TranslateTransform.YProperty,new DoubleAnimation(direction*46,split){EasingFunction=ease});
                half.BeginAnimation(OpacityProperty,new DoubleAnimation(0,split));
            }
            Wire.Visibility=Visibility.Hidden;
        }
        var fade=new DoubleAnimation(0,time){EasingFunction=ease};
        fade.Completed+=(_,_)=>{if(IsVisible)Close();};
        Card.BeginAnimation(OpacityProperty,fade);
    }
}
