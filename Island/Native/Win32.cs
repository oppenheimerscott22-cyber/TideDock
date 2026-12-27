using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace AI_Island.Native;

public static class Win32
{
	[StructLayout(LayoutKind.Sequential)]
	public struct RECT
	{
		public int Left;

		public int Top;

		public int Right;

		public int Bottom;
	}

	public delegate bool EnumWindowsProc(nint hwnd, nint lParam);

	public delegate void WinEventProc(nint hWinEventHook, uint eventType, nint hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);

	public struct WINDOWCOMPOSITIONATTRIBDATA
	{
		public int Attrib;

		public nint pvData;

		public int cbData;
	}

	public enum ACCENT_STATE
	{
		ACCENT_DISABLED = 0,
		ACCENT_ENABLE_BLURBEHIND = 3,
		ACCENT_ENABLE_TRANSPARENTGRADIENT = 4,
		ACCENT_ENABLE_ACRYLICBLURBEHIND = 5
	}

	public struct ACCENT_POLICY
	{
		public ACCENT_STATE AccentState;

		public int AccentFlags;

		public uint GradientColor;

		public int AnimationId;
	}

	public static int GWL_EXSTYLE = -20;

	public static int GWL_STYLE = -16;

	public const long WS_EX_TOOLWINDOW = 128L;

	public const long WS_EX_NOACTIVATE = 134217728L;

	public const long WS_EX_APPWINDOW = 262144L;

	public const long WS_CAPTION = 12582912L;

	public const long WS_THICKFRAME = 262144L;

	public const long WS_MINIMIZEBOX = 131072L;

	public const long WS_MAXIMIZEBOX = 65536L;

	public const long WS_SYSMENU = 524288L;

	public const uint SWP_NOACTIVATE = 16u;

	public const uint SWP_NOZORDER = 4u;

	public const uint SWP_NOSIZE = 1u;

	public const uint SWP_FRAMECHANGED = 32u;

	public const uint SW_RESTORE = 9u;

	public const uint SW_SHOWNOACTIVATE = 4u;

	public const uint SW_HIDE = 0u;

	public const uint SW_SHOWNA = 8u;

	public const uint PW_RENDERFULLCONTENT = 2u;

	public const long WS_EX_LAYERED = 524288L;

	public const uint LWA_ALPHA = 2u;

	public const int SM_XVIRTUALSCREEN = 76;

	public const int SM_YVIRTUALSCREEN = 77;

	public const int SM_CXVIRTUALSCREEN = 78;

	public const int SM_CYVIRTUALSCREEN = 79;

	public const int EVENT_SYSTEM_FOREGROUND = 3;

	public const uint WINEVENT_OUTOFCONTEXT = 0u;

	public const uint WINEVENT_SKIPOWNPROCESS = 2u;

	public const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;

	public const int DWMWCP_ROUND = 2;

	public const int DWMWA_BORDER_COLOR = 34;

	public const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

	public const int WCA_ACCENT_POLICY = 19;

	[DllImport("user32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	public static extern bool SetLayeredWindowAttributes(nint hwnd, uint crKey, byte bAlpha, uint dwFlags);

	public static void MakeLayeredColorKey(nint hwnd)
	{
		try
		{
			long num = GetWindowLongPtrW(hwnd, GWL_EXSTYLE);
			num |= 0x80000;
			SetWindowLongPtrW(hwnd, GWL_EXSTYLE, (nint)num);
			SetLayeredWindowAttributes(hwnd, 0u, byte.MaxValue, 1u);
		}
		catch
		{
		}
	}

	[DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
	public static extern nint FindWindowW(string? lpClassName, string? lpWindowName);

	[DllImport("user32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, nint lParam);

	[DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
	public static extern int GetWindowTextW(nint hWnd, char[] lpString, int nMaxCount);

	[DllImport("user32.dll", SetLastError = true)]
	public static extern int GetWindowTextLengthW(nint hWnd);

	[DllImport("user32.dll")]
	[return: MarshalAs(UnmanagedType.Bool)]
	public static extern bool IsWindowVisible(nint hWnd);

	[DllImport("user32.dll")]
	[return: MarshalAs(UnmanagedType.Bool)]
	public static extern bool IsIconic(nint hWnd);

	[DllImport("user32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	public static extern bool GetWindowRect(nint hWnd, out RECT lpRect);

	[DllImport("user32.dll", SetLastError = true)]
	public static extern nint GetForegroundWindow();

	[DllImport("user32.dll")]
	public static extern uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);

	[DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
	public static extern int GetClassNameW(nint hWnd, StringBuilder lpClassName, int nMaxCount);

	[DllImport("user32.dll")]
	public static extern int GetSystemMetrics(int nIndex);

	[DllImport("user32.dll")]
	public static extern uint GetDpiForSystem();

	[DllImport("user32.dll")]
	public static extern uint GetDpiForWindow(nint hWnd);

	[DllImport("user32.dll")]
	public static extern nint MonitorFromPoint(POINT pt, uint dwFlags);

	[StructLayout(LayoutKind.Sequential)]
	private struct MONITORINFO
	{
		public int cbSize;
		public RECT rcMonitor;
		public RECT rcWork;
		public uint dwFlags;
	}

	[DllImport("user32.dll")]
	private static extern nint MonitorFromWindow(nint hwnd, uint dwFlags);

	[DllImport("user32.dll", CharSet = CharSet.Unicode)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool GetMonitorInfoW(nint monitor, ref MONITORINFO info);

	// PerMonitorV2：每次从当前主屏读物理像素和缩放。切换主屏后，
	// WPF 的 SystemParameters.WorkArea 可能还按进程启动时的 DPI 换算。
	internal static (RECT Work, uint Dpi) PrimaryWorkArea()
	{
		nint monitor = MonitorFromPoint(default, 1u);
		var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
		RECT work = monitor != 0 && GetMonitorInfoW(monitor, ref info)
			&& info.rcWork.Right > info.rcWork.Left && info.rcWork.Bottom > info.rcWork.Top
			? info.rcWork
			: new RECT { Right = GetSystemMetrics(0), Bottom = GetSystemMetrics(1) };
		if (monitor != 0 && GetDpiForMonitor(monitor, 0, out uint dpi, out _) == 0 && dpi > 0)
			return (work, dpi);

		uint fallback = GetDpiForSystem();
		return (work, fallback > 0 ? fallback : 96u);
	}

	internal static bool IsCornerNotification(nint hwnd, RECT rect, double dpi)
	{
		var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
		var monitor = MonitorFromWindow(hwnd, 0);
		return monitor != 0 && GetMonitorInfoW(monitor, ref info) &&
			Math.Abs(rect.Right - info.rcWork.Right) < 70 * dpi &&
			Math.Abs(rect.Bottom - info.rcWork.Bottom) < 320 * dpi;
	}

	[DllImport("dwmapi.dll")]
	private static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out RECT value, int size);

	[DllImport("shcore.dll")]
	public static extern int GetDpiForMonitor(nint hMonitor, int dpiType, out uint dpiX, out uint dpiY);

	[DllImport("user32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	public static extern bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

	[DllImport("user32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	public static extern bool ShowWindow(nint hWnd, uint nCmdShow);

	[StructLayout(LayoutKind.Sequential)]
	public struct POINT
	{
		public int X;

		public int Y;
	}

	[StructLayout(LayoutKind.Sequential)]
	public struct WINDOWPLACEMENT
	{
		public int length;

		public int flags;

		public int showCmd;

		public POINT ptMinPosition;

		public POINT ptMaxPosition;

		public RECT rcNormalPosition;
	}

	[DllImport("user32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	public static extern bool GetWindowPlacement(nint hWnd, ref WINDOWPLACEMENT lpwndpl);

	[DllImport("user32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	public static extern bool SetWindowPlacement(nint hWnd, ref WINDOWPLACEMENT lpwndpl);

	/// <summary>
	/// 把窗口"悄悄"安置到屏幕外 (-20000,-20000)：全程不激活、也不在桌面上露脸。返回是否成功。
	///
	/// ★ 顺序是关键：先把"还原位置"(rcNormalPosition) 改到屏幕外，再让它显示出来 ——
	///   这样"从最小化恢复"这个动作本身就发生在屏幕外，肉眼看不到。
	///   反过来写（先 ShowWindow(SW_RESTORE) 在原位置恢复、再挪走）会在桌面上闪一下，
	///   就是用户反馈的"微信最小化时会反弹一下、闪出又打开"。
	/// </summary>
	public static bool ParkOffScreen(nint hwnd, int w = 1000, int h = 700)
	{
		if (hwnd == 0)
		{
			return false;
		}
		try
		{
			int x = -20000;
			int y = -20000;
			const uint SWP_NOACTIVATE = 16u;
			if (!IsIconic(hwnd))
			{
				// 已经显示着：直接挪走，不涉及最小化/还原状态切换，不会闪。
				// （被隐藏但没最小化的窗口，移动完再"不激活地显示"，出现也在屏幕外。）
				SetWindowPos(hwnd, 0, x, y, w, h, SWP_NOACTIVATE);
				if (!IsWindowVisible(hwnd))
				{
					ShowWindow(hwnd, 4u);
				}
				return true;
			}
			// 最小化中：改 WINDOWPLACEMENT 的还原矩形，再用 SW_SHOWNOACTIVATE 一次到位
			WINDOWPLACEMENT wp = default;
			wp.length = Marshal.SizeOf<WINDOWPLACEMENT>();
			if (!GetWindowPlacement(hwnd, ref wp))
			{
				// 拿不到放置信息就退而求其次：先移动（对最小化窗口同样改还原位置），再不激活显示
				SetWindowPos(hwnd, 0, x, y, w, h, SWP_NOACTIVATE);
				ShowWindow(hwnd, 4u);
				return true;
			}
			wp.rcNormalPosition = new RECT
			{
				Left = x,
				Top = y,
				Right = x + w,
				Bottom = y + h
			};
			wp.showCmd = 4;
			SetWindowPlacement(hwnd, ref wp);
			// 双保险：万一系统因为"定位在工作区外"而没挪，这里再补一次
			SetWindowPos(hwnd, 0, x, y, w, h, SWP_NOACTIVATE);
			return true;
		}
		catch
		{
			return false;
		}
	}

	[DllImport("user32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	public static extern bool SetForegroundWindow(nint hWnd);

	[DllImport("user32.dll")]
	[return: MarshalAs(UnmanagedType.Bool)]
	public static extern bool ReleaseCapture();

	[DllImport("user32.dll", SetLastError = true)]
	public static extern nint SendMessageW(nint hWnd, uint Msg, nint wParam, nint lParam);

	[DllImport("user32.dll", SetLastError = true)]
	public static extern nint GetWindowLongPtrW(nint hWnd, int nIndex);

	[DllImport("user32.dll", SetLastError = true)]
	public static extern nint SetWindowLongPtrW(nint hWnd, int nIndex, nint dwNewLong);

	[DllImport("user32.dll")]
	[return: MarshalAs(UnmanagedType.Bool)]
	public static extern bool SetWindowCompositionAttribute(nint hWnd, ref WINDOWCOMPOSITIONATTRIBDATA data);

	public static void SetTransparent(nint hwnd)
	{
		ACCENT_POLICY structure = new ACCENT_POLICY
		{
			AccentState = ACCENT_STATE.ACCENT_ENABLE_TRANSPARENTGRADIENT,
			AccentFlags = 2,
			GradientColor = 0u,
			AnimationId = 0
		};
		int num = Marshal.SizeOf<ACCENT_POLICY>();
		nint num2 = Marshal.AllocHGlobal(num);
		Marshal.StructureToPtr(structure, num2, fDeleteOld: false);
		WINDOWCOMPOSITIONATTRIBDATA data = new WINDOWCOMPOSITIONATTRIBDATA
		{
			Attrib = 19,
			pvData = num2,
			cbData = num
		};
		try
		{
			SetWindowCompositionAttribute(hwnd, ref data);
		}
		finally
		{
			Marshal.FreeHGlobal(num2);
		}
	}

	[DllImport("dwmapi.dll")]
	public static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int attrValue, int attrSize);

	/// <summary>把自己窗口排除出屏幕捕获(WDA_EXCLUDEFROMCAPTURE = 0x11)。
	/// 这样"采样窗口背后底色"时截到的只是真正的背景，不会把窗口自己的卡片也算进去。
	/// 只影响 BitBlt/PrintScreen 等捕获 API，不影响正常显示。</summary>
	[DllImport("user32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	public static extern bool SetWindowDisplayAffinity(nint hWnd, uint dwAffinity);

	public static void ExcludeFromCapture(nint hwnd)
	{
		try
		{
			SetWindowDisplayAffinity(hwnd, 17u);
		}
		catch
		{
		}
	}

	[DllImport("gdi32.dll")]
	public static extern nint CreateRoundRectRgn(int x1, int y1, int x2, int y2, int w, int h);

	[DllImport("user32.dll", SetLastError = true)]
	public static extern int SetWindowRgn(nint hWnd, nint hRgn, [MarshalAs(UnmanagedType.Bool)] bool bRedraw);

	public static void SetRoundRegion(nint hwnd, int widthPx, int heightPx, int radiusPx)
	{
		try
		{
			if (widthPx >= 4 && heightPx >= 4 && radiusPx >= 4)
			{
				nint num = CreateRoundRectRgn(0, 0, widthPx + 1, heightPx + 1, radiusPx * 2, radiusPx * 2);
				if (num != 0)
				{
					SetWindowRgn(hwnd, num, bRedraw: true);
				}
			}
		}
		catch
		{
		}
	}

	public static void SetRoundCorners(nint hwnd, int radius)
	{
		try
		{
			DwmSetWindowAttribute(hwnd, 33, ref radius, 4);
		}
		catch
		{
		}
	}

	public static void SetDarkTitlebar(nint hwnd, bool dark)
	{
		int attrValue = (dark ? 1 : 0);
		try
		{
			DwmSetWindowAttribute(hwnd, 20, ref attrValue, 4);
		}
		catch
		{
		}
	}

	public static void SetBorderColor(nint hwnd, uint colorABGR)
	{
		int attrValue = (int)colorABGR;
		try
		{
			DwmSetWindowAttribute(hwnd, 34, ref attrValue, 4);
		}
		catch
		{
		}
	}

	[DllImport("gdi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
	public static extern int AddFontResourceExW(string filename, uint fl, nint reserved);

	[DllImport("gdi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
	public static extern bool RemoveFontResourceExW(string filename, uint fl, nint reserved);

	public static void RegisterAppFonts(string dir)
	{
		try
		{
			string[] array = new string[3] { "MiSans-Regular.ttf", "MiSans-Medium.ttf", "MiSans-Semibold.ttf" };
			foreach (string path in array)
			{
				string text = Path.Combine(dir, "Assets", "Fonts", path);
				if (File.Exists(text))
				{
					AddFontResourceExW(text, 16u, IntPtr.Zero);
				}
			}
		}
		catch
		{
		}
	}

	public static void MakeSystemUiWindow(nint hwnd, bool noTaskbar = true)
	{
		long num = GetWindowLongPtrW(hwnd, GWL_EXSTYLE);
		if (noTaskbar)
		{
			num |= 0x80;
		}
		SetWindowLongPtrW(hwnd, GWL_EXSTYLE, (nint)num);
		long num2 = GetWindowLongPtrW(hwnd, GWL_STYLE);
		num2 &= -13565953;
		SetWindowLongPtrW(hwnd, GWL_STYLE, (nint)num2);
		SetWindowPos(hwnd, 0, 0, 0, 0, 0, 52u);
	}

	public static void HideFromTaskbar(nint hwnd, bool hide = true)
	{
		long num = GetWindowLongPtrW(hwnd, GWL_EXSTYLE);
		num = (hide ? (num | 0x80) : (num & -129));
		SetWindowLongPtrW(hwnd, GWL_EXSTYLE, (nint)num);
	}

	public static bool OnVirtualScreen(int left, int top, int right, int bottom)
	{
		int systemMetrics = GetSystemMetrics(76);
		int systemMetrics2 = GetSystemMetrics(77);
		int num = systemMetrics + GetSystemMetrics(78);
		int num2 = systemMetrics2 + GetSystemMetrics(79);
		return right >= systemMetrics && left <= num && bottom >= systemMetrics2 && top <= num2;
	}

	public static bool ForegroundIsFullscreen()
	{
		try
		{
			nint foregroundWindow = GetForegroundWindow();
			if (foregroundWindow == 0)
			{
				return false;
			}
			// A maximized desktop window can extend beyond the screen by its frame.
			// Treat it as fullscreen only when its visible frame covers its monitor.
			WINDOWPLACEMENT placement = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
			if (GetWindowPlacement(foregroundWindow, ref placement) && placement.showCmd == 3 &&
				((long)GetWindowLongPtrW(foregroundWindow, GWL_STYLE) & WS_CAPTION) == WS_CAPTION)
			{
				return false;
			}
			nint monitor = MonitorFromWindow(foregroundWindow, 0);
			MONITORINFO monitorInfo = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
			if (monitor == 0 || !GetMonitorInfoW(monitor, ref monitorInfo))
			{
				return false;
			}
			RECT lpRect;
			if (DwmGetWindowAttribute(foregroundWindow, 9, out lpRect, Marshal.SizeOf<RECT>()) < 0 &&
				!GetWindowRect(foregroundWindow, out lpRect))
			{
				return false;
			}
			StringBuilder stringBuilder = new StringBuilder(64);
			GetClassNameW(foregroundWindow, stringBuilder, stringBuilder.Capacity);
			bool flag;
			switch (stringBuilder.ToString())
			{
			case "Progman":
			case "WorkerW":
			case "Shell_TrayWnd":
			case "Shell_SecondaryTrayWnd":
			case "XamlExplorerHostIslandWindow":
			case "SysListView32":
			case "SHELLDLL_DefView":
			case "MsoDock":
				flag = true;
				break;
			default:
				flag = false;
				break;
			}
			if (flag)
			{
				return false;
			}
			RECT bounds = monitorInfo.rcMonitor;
			const int tolerance = 2;
			return Math.Abs(lpRect.Left - bounds.Left) <= tolerance &&
				Math.Abs(lpRect.Top - bounds.Top) <= tolerance &&
				Math.Abs(lpRect.Right - bounds.Right) <= tolerance &&
				Math.Abs(lpRect.Bottom - bounds.Bottom) <= tolerance;
		}
		catch
		{
			return false;
		}
	}

	public static string ForegroundClassName()
	{
		try
		{
			StringBuilder stringBuilder = new StringBuilder(64);
			GetClassNameW(GetForegroundWindow(), stringBuilder, stringBuilder.Capacity);
			return stringBuilder.ToString();
		}
		catch
		{
			return "";
		}
	}

	[DllImport("user32.dll", SetLastError = true)]
	public static extern nint SetWinEventHook(uint eventMin, uint eventMax, nint hmodWinEventProc, WinEventProc lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);

	[DllImport("user32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	public static extern bool UnhookWinEvent(nint hWinEventHook);
}
