using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace TideDock.Native;

// Visual motion is independent of Windows' 15.625 ms tick. Never request
// timeBeginPeriod or keep a high-rate timer alive when the dock is idle.
internal static class DockMotionClock {
    internal static double Milliseconds=>Stopwatch.GetElapsedTime(0).TotalMilliseconds;
    internal static double Step(double elapsedMs){
        // First frame after the render subscription wakes: a long idle gap
        // must not advance the entire spring before the first paint.
        double delta=elapsedMs>80 || elapsedMs<0?8:elapsedMs;
        return 1-Math.Exp(-.024*delta);
    }
    // Native shell surfaces are moved by the UI dispatcher. Resume on the
    // next compositor tick, with a watchdog if the desktop stops presenting.
    internal static Task NextFrame(){
        if(Application.Current?.Dispatcher.CheckAccess()!=true)return Task.Delay(12);
        var ready=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(65)};
        void Finish(object? sender,EventArgs e){
            CompositionTarget.Rendering-=Finish;
            timer.Stop();timer.Tick-=Finish;
            ready.TrySetResult();
        }
        CompositionTarget.Rendering+=Finish;
        timer.Tick+=Finish;timer.Start();
        return ready.Task;
    }
}
