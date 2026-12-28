using System.Diagnostics;
using System.Windows;
using TideDock.Panels;
using TideDock.Services;
using static TideDock.Native.Win32;

namespace TideDock.Native;

internal sealed partial class ShellAdapter {
    const uint MoveOnly=SWP_NOACTIVATE|SWP_NOZORDER|0x0001|0x4000; // NOSIZE | ASYNCWINDOWPOS
    static int quickRequest;
    sealed record QuickCard(nint Host,nint Origin,Desk Screen,int X,int BarY,bool Motion,nint Previous,int Placement,Func<bool> Toggle){
        internal long OverGear,Departed,Checked;
        internal readonly PanelEntrance.Slide Slide=new();
    }
    static QuickCard? card;
    internal static bool QuickVisible=>QuickHost(GetForegroundWindow());

    // Only a hint for positioning, never a click handler: the native button
    // must itself have opened Windows Settings. The card can retain its old
    // DPI on the second screen, so measure its footer in host coordinates.
    internal static bool NearGear(RECT host,POINT pointer){
        int w=host.Right-host.Left,dx=host.Right-pointer.X,dy=host.Bottom-pointer.Y;
        return w>0 && dx>=w*.04 && dx<=w*.18 && dy>=w*.03 && dy<=w*.17;
    }
    internal static void ObserveQuickCard(nint foreground,POINT point,bool cursorOk,long now){
        if(card is not {} q || q.Slide.Closing)return;
        if(q.Placement!=placementId || GetAsyncKeyState(0x5b)<0 || GetAsyncKeyState(0x5c)<0){
            card=null;return;
        }
        if(q.Departed==0){
            if(cursorOk && GetWindowRect(q.Host,out var rect) && NearGear(rect,point))q.OverGear=now;
            if(foreground==q.Host && IsWindowVisible(q.Host)){
                if(q.OverGear==0 || now-q.OverGear>850 || now-q.Checked<160)return;
                q.Checked=now;
            }else{
                if(q.OverGear==0 || now-q.OverGear>280){card=null;return;}
                q.Departed=now;
            }
        }
        // On some builds the shell uncloaks Settings behind the calling
        // window. Only follow a new frame; never launch a second URI.
        if((q.Departed!=0 && now-q.Departed>900) ||
           (foreground!=0 && foreground!=q.Origin && foreground!=q.Host && !IsSettingsFrame(foreground))){
            card=null;return;
        }
        var h=IsSettingsFrame(foreground)?foreground:UniqueSettings();
        if(h==0 || h==q.Previous || IsIconic(h) || GetAsyncKeyState(1)<0)return;
        card=null;
        _=FinishHandoff(q,h,quickRequest);
    }
    static async Task FinishHandoff(QuickCard q,nint h,int request){
        try{
            // Let Windows dismiss its own flyout first. On builds where the
            // flyout retains focus even after Settings opens, close it once.
            if(GetForegroundWindow()==q.Host){
                await Task.Delay(120);
                if(request!=quickRequest || q.Placement!=placementId || !IsSettingsFrame(h))return;
                if(GetForegroundWindow()==q.Host && QuickHost(q.Host) && IsWindowVisible(q.Host)){
                    if(new[]{1,2,16,17,18,91,92}.Any(k=>GetAsyncKeyState(k)<0) || !q.Toggle())return;
                }
            }
            // A fixed delay races the shell's close animation. Wait for it
            // to return focus, giving up immediately if the user chose another app.
            long start=Environment.TickCount64;
            while(request==quickRequest && q.Placement==placementId && Environment.TickCount64-start<950){
                nint focus=GetForegroundWindow();
                if(focus!=0 && focus!=q.Host){
                    if(focus!=h && focus!=q.Origin)return;
                    if(IsSettingsFrame(h)){
                        AnchorSettings(q.Screen,q.X,q.BarY,q.Origin,q.Motion,h);
                        return;
                    }
                }
                await Task.Delay(25);
            }
        }catch(Exception ex){App.Log("quick settings gear "+ex.GetType().Name);}
    }

    static bool QuickHost(nint h)=>h!=0 && DockLayout.Class(h)=="ControlCenterWindow" &&
        (OwnShellProcess(h,"ShellHost") || OwnShellProcess(h,"ShellExperienceHost"));

    // The visible card sits at the bottom of a mostly transparent shell host.
    // It can be almost as tall as the monitor. Moving its top to the work area
    // would put the controls *under* the dock. Never resize or reparent it.
    internal static Int32Rect QuickBounds(Desk d,int anchor,int barY,int width,int height){
        int margin=Math.Min(d.Px(16),Math.Max(0,(d.Width-width)/2));
        int left=d.X+margin,right=Math.Max(left,d.Right-margin-width);
        return new Int32Rect(Math.Clamp(anchor-width/2,left,right),barY-d.Px(10)-height,width,height);
    }

    internal static async void ToggleQuickSettings(Desk d,int anchor,int barY,bool motion,Func<bool> toggle){
        int ticket=++quickRequest;
        try{
            nint origin=GetForegroundWindow();
            bool animate=PanelEntrance.Enabled(motion);
            if(QuickHost(origin)){
                // Reverse only a card opened from this dock. Never reposition a
                // standalone Win+A window, or toggle another app after focus loss.
                if(card is {} active && active.Host==origin && animate && active.Placement==placementId){
                    active.Slide.Play(!active.Slide.Closing,true);
                    active.OverGear=active.Departed=0;
                    await MoveQuick(active,ticket);
                }else{card=null;toggle();}
                return;
            }
            card=null;
            if(!toggle())return;
            long requested=Stopwatch.GetTimestamp(),opened=0;
            nint host=0;
            uint owner=0;
            // Only observe this invocation. A manual Win+A, unrelated foreground
            // window, new dock click or interaction with a control ends the move.
            while(ticket==quickRequest && (opened!=0 || Stopwatch.GetElapsedTime(requested).TotalMilliseconds<1200)){
                if(GetAsyncKeyState(2)<0)return;
                nint focus=GetForegroundWindow();
                if(host==0){
                    if(focus==0 || focus==origin){await Task.Delay(12);continue;}
                    if(!QuickHost(focus) || !Desk.List().Contains(d))return;
                    host=focus;
                    if(GetWindowThreadProcessId(host,out owner)==0)return;
                }
                if(focus!=host || GetWindowThreadProcessId(host,out var pid)==0 || pid!=owner)return;
                if(!IsWindowVisible(host) || DwmGetWindowAttribute(host,14,out int cloak,4)!=0 || cloak!=0 ||
                   !GetWindowRect(host,out var r) || r.Right<=r.Left || r.Bottom<=r.Top){
                    if(opened!=0)return;
                    await Task.Delay(12);continue;
                }
                if(opened==0){
                    card=new(host,origin,d,anchor,barY,motion,UniqueSettings(),placementId,toggle);
                    card.Slide.Play(false);
                    opened=Stopwatch.GetTimestamp();
                }
                double elapsed=Stopwatch.GetElapsedTime(opened).TotalMilliseconds;
                if(card is not {} q || q.Host!=host)return;
                q.Slide.Advance();
                var goal=QuickBounds(d,anchor,barY,r.Right-r.Left,r.Bottom-r.Top);
                int y=goal.Y+(animate?q.Slide.Pixels(d.Scale):0);
                if((r.Left!=goal.X || r.Top!=y) && !SetWindowPos(host,0,goal.X,y,0,0,MoveOnly))return;
                // The shell may redo its layout once on a mixed-DPI monitor.
                if(elapsed>=400)return;
                if(animate && elapsed<PanelEntrance.DurationMs)await DockMotionClock.NextFrame();
                else await Task.Delay(55);
            }
        }catch(Exception ex){App.Log("quick settings position "+ex.GetType().Name);}
    }

    static async Task MoveQuick(QuickCard q,int ticket){
        while(ticket==quickRequest && ReferenceEquals(card,q)){
            if(GetForegroundWindow()!=q.Host || !IsWindowVisible(q.Host) || !GetWindowRect(q.Host,out var r) ||
               GetAsyncKeyState(2)<0 || !QuickHost(q.Host)){card=null;return;}
            q.Slide.Advance();
            var goal=QuickBounds(q.Screen,q.X,q.BarY,r.Right-r.Left,r.Bottom-r.Top);
            int y=goal.Y+q.Slide.Pixels(q.Screen.Scale);
            if(r.Top!=y && !SetWindowPos(q.Host,0,r.Left,y,0,0,MoveOnly))break;
            if(q.Slide.Finished)break;
            await DockMotionClock.NextFrame();
        }
        if(ticket!=quickRequest || !ReferenceEquals(card,q) || !q.Slide.Closing)return;
        card=null;
        if(GetForegroundWindow()==q.Host && IsWindowVisible(q.Host) && QuickHost(q.Host))q.Toggle();
    }

    static async Task SlideSettings(nint h,int x,int y,double scale,int ticket,nint origin){
        long start=Stopwatch.GetTimestamp();
        GetWindowThreadProcessId(h,out var owner);
        int previous=PanelEntrance.Offset(scale,0);
        while(previous>0){
            await DockMotionClock.NextFrame();
            if(ticket!=placementId || !MayRaise(origin,GetForegroundWindow(),h,(long)Stopwatch.GetElapsedTime(start).TotalMilliseconds) ||
               !IsWindowVisible(h) || IsIconic(h) ||
               GetWindowThreadProcessId(h,out var pid)==0 || pid!=owner ||
               GetAsyncKeyState(1)<0 || GetAsyncKeyState(2)<0)return;
            int next=PanelEntrance.Offset(scale,Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            if(next==previous)continue;
            if(!SetWindowPos(h,0,x,y+next,0,0,MoveOnly))return;
            previous=next;
        }
    }
}
