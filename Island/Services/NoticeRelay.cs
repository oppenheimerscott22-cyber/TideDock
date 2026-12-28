using AI_Island.Views;
using Microsoft.Win32;
using TideNotices;
using System.Windows;

namespace AI_Island.Services;

// A connected listener alone is not sufficient: the island must actually be
// able to paint. Its UI acknowledges each successful read. If either side stalls,
// this independent watchdog hands banners back without waiting for the UI.
internal static class NoticeRelay {
    static readonly object gate=new();
    static readonly BannerLease leases=new(Registry.CurrentUser);
    static readonly System.Threading.Timer watchdog=new(_=>Reconcile(),null,-1,-1);
    static volatile bool wanted,visible,stopped;
    static long lastRead,nextScan,backoff;
    static int count=-1;
    static bool leased;
    internal static bool Ready(bool opted,bool surface,long read,long now)=>
        opted && surface && read>0 && now>=read && now-read<12000;
    internal static void Configure(bool enable){
        enable &= SuiteLink.Managed && SuiteLink.Toasts;
        if(wanted==enable || stopped)return;
        wanted=enable;
        visible=MsgPopupWindow.CanTakeBanners;
        Interlocked.Exchange(ref lastRead,0);
        watchdog.Change(0,enable?2000:-1);
    }
    internal static void Surface(){
        bool next=MsgPopupWindow.CanTakeBanners;
        if(next==visible)return;
        visible=next;
        if(wanted && !stopped)watchdog.Change(0,2000);
    }
    internal static void Read(bool ok,long at){
        if(!wanted || stopped)return;
        Surface();
        long prior=Interlocked.Exchange(ref lastRead,ok?at:0);
        if(!ok || prior==0 || at-prior>=12000)watchdog.Change(0,2000);
    }
    internal static void PresentationFailed(){
        if(!wanted || stopped)return;
        Interlocked.Exchange(ref backoff,Environment.TickCount64+30000);
        watchdog.Change(0,2000);
    }
    static void Reconcile(){
        lock(gate){
            if(stopped)return;
            int state=-1;
            try{
                long now=Environment.TickCount64;
                if(Ready(wanted,visible,Interlocked.Read(ref lastRead),now) && now>=Interlocked.Read(ref backoff)){
                    if(leased && now<nextScan)return;
                    leased=true;
                    state=leases.Refresh();
                    nextScan=now+30000;
                }else if(leased){
                    leased=!BannerLease.Recover(Environment.ProcessId);
                    nextScan=0;
                    if(leased)state=-2;
                }
            }catch(Exception){
                leased=!BannerLease.Recover(Environment.ProcessId);
                state=-2;nextScan=0;
            }
            if(count==state)return;
            count=state;
            var ui=Application.Current?.Dispatcher;
            if(ui!=null && !ui.HasShutdownStarted)
                ui.InvokeAsync(()=>SuiteLink.BannerStatus(state));
        }
    }
    internal static void Shutdown(){
        stopped=true;
        watchdog.Change(-1,-1);
        lock(gate)if(leased)BannerLease.Recover(Environment.ProcessId);
    }
}
