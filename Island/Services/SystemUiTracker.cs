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
            settle=new();
            settle.Tick+=(_,_)=>RefreshNow();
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

    static System.Windows.Threading.DispatcherTimer settle=null!;
    static long due;
    public static void RefreshNow(){
        if(!_started)return;
        bool next=Win32.ForegroundIsFullscreen();
        // Alt-Tab, shell overlays and display mode changes produce transient
        // foreground windows. Re-sample rather than replaying a queued state.
        if(next==_fullscreen){
            if(due!=0){settle.Stop();due=0;}
            return;
        }
        long now=Environment.TickCount64;
        if(due==0)due=now+(next?90:350);
        if(now<due){
            if(!settle.IsEnabled){
                settle.Interval=TimeSpan.FromMilliseconds(due-now);
                settle.Start();
            }
            return;
        }
        settle.Stop();due=0;
        _fullscreen=next;
        FullscreenChanged?.Invoke(next);
    }
}
