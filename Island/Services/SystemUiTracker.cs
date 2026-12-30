using System;
using AI_Island.Native;

namespace AI_Island.Services;

public static class SystemUiTracker
{
	private static Win32.WinEventProc? _delegate;

	private static nint _hook;

	private static bool _fullscreen;

	private static bool _started;

	public static bool IsFullscreen => _fullscreen;

	public static event Action<bool>? FullscreenChanged;

	public static void Start()
	{
		if (!_started)
		{
			_started = true;
			_delegate = (_,_,h,_,_,_,_)=>
			{
				RefreshNow();
                BuddySettings.Activated(h);
			};
			_hook = Win32.SetWinEventHook(3u, 3u, 0, _delegate, 0u, 0u, 2u);
			_fullscreen = Win32.ForegroundIsFullscreen();
            BuddySettings.Activated(Win32.GetForegroundWindow());
		}
	}

	public static void RefreshNow()
	{
		bool flag = Win32.ForegroundIsFullscreen();
		if (flag != _fullscreen)
		{
			_fullscreen = flag;
			FullscreenChanged?.Invoke(flag);
		}
	}
}
