using System;
using System.Threading;
using System.Windows.Threading;

namespace AI_Island;

public static class MainWindowDelegation
{
	private const string EventName = "AI-Island-Toggle";

	private const string PerfEventName = "AI-Island-OpenPerf";

	public static void SetToggle(Action toggle, Action openPerf)
	{
		var dispatcher = Dispatcher.CurrentDispatcher;
		Thread thread = new Thread((ThreadStart)delegate
		{
			try
			{
				using var toggleEvent = new EventWaitHandle(false, EventResetMode.AutoReset, EventName);
				using var perfEvent = new EventWaitHandle(false, EventResetMode.AutoReset, PerfEventName);
				using var usage = new EventWaitHandle(false, EventResetMode.AutoReset, "AI-Island-Usage");
				WaitHandle[] signals = { toggleEvent, perfEvent, usage };
				while (!App.ShuttingDown)
				{
					int index = WaitHandle.WaitAny(signals, 1000);
					if (index != WaitHandle.WaitTimeout && !dispatcher.HasShutdownStarted)
						dispatcher.BeginInvoke(index == 2 ? (Action)Views.TokenWindow.Open : index == 1 ? openPerf : toggle);
				}
			}
			catch (Exception ex)
			{
				App.Log($"island signal: {ex.GetType().Name}");
			}
		})
		{
			IsBackground = true,
			Name = "IslandToggleSignal"
		};
		thread.Start();
	}

	public static void SignalExisting(bool openPerf = false, bool usage = false)
	{
		try
		{
			using EventWaitHandle eventWaitHandle = EventWaitHandle.OpenExisting(usage ? "AI-Island-Usage" : openPerf ? PerfEventName : EventName);
			eventWaitHandle.Set();
		}
		catch
		{
		}
	}
}
