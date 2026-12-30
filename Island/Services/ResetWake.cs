using System.Net.NetworkInformation;
using System.Windows.Threading;
using Microsoft.Win32;

namespace AI_Island.Services;

// All readers own their normal clocks. This one-shot clock coalesces
// address changes, standby and failed refreshes on their UI dispatcher.
internal static class ResetWake
{
    static DispatcherTimer? wake;
    static DateTimeOffset due;
    internal static void Start()
    {
        if (wake != null) return;
        wake = new DispatcherTimer(DispatcherPriority.Background);
        wake.Tick += Tick;
        NetworkChange.NetworkAddressChanged += Address;
        NetworkChange.NetworkAvailabilityChanged += Availability;
        SystemEvents.PowerModeChanged += Power;
        ResetCalendarService.Changed += Check;
        AntigravityResetService.Changed += Check;
        Check();
    }
    internal static void Stop()
    {
        if (wake == null) return;
        NetworkChange.NetworkAddressChanged -= Address;
        NetworkChange.NetworkAvailabilityChanged -= Availability;
        SystemEvents.PowerModeChanged -= Power;
        ResetCalendarService.Changed -= Check;
        AntigravityResetService.Changed -= Check;
        wake.Stop();
        wake.Tick -= Tick;
        wake = null;
    }
    static void Check()
    {
        if (ResetCalendarService.HasSyncError || AntigravityResetService.HasSyncError) Schedule(75);
    }
    static void Schedule(int seconds)
    {
        if (wake is not {} timer) return;
        var target = DateTimeOffset.UtcNow.AddSeconds(seconds);
        if (timer.IsEnabled && due <= target) return;
        timer.Stop();
        due = target;
        timer.Interval = TimeSpan.FromSeconds(seconds);
        timer.Start();
    }
    static void Signal() => wake?.Dispatcher.InvokeAsync(() => Schedule(3));
    static void Address(object? sender, EventArgs e) => Signal();
    static void Availability(object? sender, NetworkAvailabilityEventArgs e)
    {
        if (e.IsAvailable) Signal();
    }
    static void Power(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume) Signal();
    }
    static async void Tick(object? sender, EventArgs e)
    {
        if (wake == null || sender != wake) return;
        wake.Stop();
        if (!NetworkInterface.GetIsNetworkAvailable()) return;
        try
        {
            await Task.WhenAll(ResetCalendarService.RefreshAsync(manual:true),
                AntigravityResetService.RefreshAsync(),
                AccountResetService.Codex.RefreshAsync(), AccountResetService.Antigravity.RefreshAsync());
            Check();
        }
        catch (Exception ex) { App.Log("calendar reconnect: " + ex.GetType().Name); Schedule(75); }
    }
}
