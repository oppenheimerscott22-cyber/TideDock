namespace TideDock.Native;

// Windows is the sole animator of the real window. TideDock only moves the
// existing icon in the bar, never a second window-sized DWM thumbnail.
internal sealed class WindowCue {
    internal enum Kind { Launch, Minimize, Restore }
    internal readonly record struct Pose(double Scale,double Y);
    static readonly Pose Rest=new(1,0);
    readonly record struct Pulse(string Id,nint Target,Kind Action,long Start,Pose From);
    readonly List<Pulse> pulses=[];
    internal static int Openings,Closings;
    long until;
    // The desktop tick can advance in ~16 ms steps. Only these short impulses
    // need a high-resolution clock; no extra timer or permanent render loop.
    internal static long Now=>System.Diagnostics.Stopwatch.GetElapsedTime(0).Ticks/TimeSpan.TicksPerMillisecond;
    internal bool Active=>until!=0 && Moving(Now);

    static int Duration(Kind action)=>action switch {
        Kind.Restore=>280,Kind.Minimize=>240,_=>340
    };
    static double Ease(double t)=>t*t*(3-2*t);
    static Pose Sample(Pulse p,long now){
        double t=(now-p.Start)/(double)Duration(p.Action);
        if(t>=1)return Rest;
        if(t<=0)return p.From;
        // A single impulse, with zero velocity at the apex and the endpoint.
        Pose peak=p.Action switch {
            Kind.Restore=>new(1.045,-3.4),
            Kind.Minimize=>new(.925,2.2),
            _=>new(1.05,-4.5)
        };
        const double apex=.375;
        Pose edge=t<apex?p.From:Rest;
        double k=Ease(t<apex?t/apex:(1-t)/(1-apex));
        return new(edge.Scale+(peak.Scale-edge.Scale)*k,edge.Y+(peak.Y-edge.Y)*k);
    }
    internal bool Begin(string id,nint target,Kind action,long now,bool pressed=false){
        int i=0;
        while(i<pulses.Count && pulses[i].Id!=id)i++;
        Pose from=pressed?new(.91,0):Rest;
        if(i<pulses.Count){
            var last=pulses[i];
            long age=now-last.Start;
            // A click and its WinEvent describe one transition. An intervening
            // reversal is real; pick up the current pose rather than queuing it.
            if(age<0 || (action==Kind.Launch && age<1300) ||
               (target==last.Target && action==last.Action && age<600))return false;
            if(age<Duration(last.Action))from=Sample(last,now);
        }
        var pulse=new Pulse(id,target,action,now,from);
        if(i==pulses.Count)pulses.Add(pulse);else pulses[i]=pulse;
        until=0;
        foreach(var current in pulses)until=Math.Max(until,current.Start+Duration(current.Action));
        if(action==Kind.Restore)Openings++;
        if(action==Kind.Minimize)Closings++;
        return true;
    }
    internal Pose At(string id,long now){
        if(now<until)foreach(var p in pulses)if(p.Id==id)return Sample(p,now);
        return Rest;
    }
    internal bool Moving(long now)=>now<until;
    // Keep the deduplication keys briefly without keeping the render loop alive.
    internal void Expire(long now){
        if(now>=until)until=0;
        for(int i=pulses.Count-1;i>=0;i--)
            if(now-pulses[i].Start>=1300)pulses.RemoveAt(i);
    }
    internal void Clear(){pulses.Clear();until=0;}
}
