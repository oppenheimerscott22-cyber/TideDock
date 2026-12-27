using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace AI_Island.Native;

public static class WindowCapture
{
	public struct BITMAPINFOHEADER
	{
		public uint biSize;

		public int biWidth;

		public int biHeight;

		public ushort biPlanes;

		public ushort biBitCount;

		public uint biCompression;

		public uint biSizeImage;

		public int biXPelsPerMeter;

		public int biYPelsPerMeter;

		public uint biClrUsed;

		public uint biClrImportant;
	}

	[DllImport("user32.dll")]
	private static extern nint GetWindowDC(nint hWnd);

	[DllImport("user32.dll")]
	private static extern int ReleaseDC(nint hWnd, nint hDC);

	[DllImport("user32.dll")]
	private static extern bool PrintWindow(nint hWnd, nint hdcBlt, uint nFlags);

	[DllImport("gdi32.dll")]
	private static extern nint CreateCompatibleDC(nint hDC);

	[DllImport("gdi32.dll")]
	private static extern nint CreateCompatibleBitmap(nint hDC, int w, int h);

	[DllImport("gdi32.dll")]
	private static extern nint SelectObject(nint hDC, nint hObject);

	[DllImport("gdi32.dll")]
	private static extern bool DeleteObject(nint hObject);

	[DllImport("gdi32.dll")]
	private static extern bool DeleteDC(nint hDC);

	[DllImport("gdi32.dll")]
	private static extern int GetDIBits(nint hdc, nint hbmp, uint start, int cLines, byte[] lpvBits, ref BITMAPINFOHEADER lpbmi, int usage);

	public static (byte[] data, int w, int h)? Capture(nint hwnd)=>CaptureCore(hwnd,null,false);

	internal static (byte[] data, int w, int h)? LyricFrame(nint hwnd,byte[]? scratch)=>CaptureCore(hwnd,scratch,true);

	// Bottom-up BGRX, just the player's footer. Never return the playlist,
	// account area or desktop to the transport recognizer.
	internal static (byte[] data, int w, int h)? TransportStrip(nint hwnd,int rows)=>
		rows is >0 and <=320?CaptureCore(hwnd,null,false,rows):null;

	static (byte[] data, int w, int h)? CaptureCore(nint hwnd,byte[]? scratch,bool lyric,int footer=0)
	{
		try
		{
			if (!Win32.GetWindowRect(hwnd, out var lpRect))
			{
				return null;
			}
			int num = lpRect.Right - lpRect.Left;
			int num2 = lpRect.Bottom - lpRect.Top;
			if (num < 60 || num2 < (lyric?35:60) || (lyric && (num>7680 || num2>560)))
			{
				return null;
			}
			if(footer>0 && (num>8192 || num2>8192 || num2<2*footer || (long)num*num2>36000000))return null;
			nint windowDC = GetWindowDC(hwnd);
			if (windowDC == 0)
			{
				return null;
			}
			nint num3 = CreateCompatibleDC(windowDC);
			nint num4 = CreateCompatibleBitmap(windowDC, num, num2);
			nint hObject = SelectObject(num3, num4);
			try
			{
				bool flag = PrintWindow(hwnd, num3, 2u);
				BITMAPINFOHEADER lpbmi = new BITMAPINFOHEADER
				{
					biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
					biWidth = num,
					biHeight = footer>0?num2:-num2,
					biPlanes = 1,
					biBitCount = 32,
					biCompression = 0u
				};
				int rows=footer>0?footer:num2;
				int bytes=checked(num * rows * 4);
				byte[] array = scratch?.Length==bytes?scratch:new byte[bytes];
				int dIBits = GetDIBits(num3, num4, 0u, rows, array, ref lpbmi, 0);
				if (!flag || dIBits == 0 || ((lyric || footer>0) && dIBits!=rows))
				{
					return null;
				}
				return (array, num, rows);
			}
			finally
			{
				SelectObject(num3, hObject);
				DeleteObject(num4);
				DeleteDC(num3);
				ReleaseDC(hwnd, windowDC);
			}
		}
		catch
		{
			return null;
		}
	}

	/// <summary>裁剪左侧并放大(提高 OCR 质量):xStart 为起始横向比例。</summary>
	public static (byte[] data, int w, int h) CropScale(byte[] bgra, int w, int h,
		double xStart, double scale, int? right = null, int? bottom = null)
	{
		var handle = System.Runtime.InteropServices.GCHandle.Alloc(
			bgra, System.Runtime.InteropServices.GCHandleType.Pinned);
		try
		{
			using var src = new Bitmap(w, h, w * 4,
				PixelFormat.Format32bppRgb, handle.AddrOfPinnedObject());
			int cx = Math.Min(w - 20, (int)(w * xStart));
			int cw = Math.Min(w, right ?? w) - cx;
			int ch = Math.Min(h, bottom ?? h);
			if (cw < 40 || ch < 40) return (bgra, w, h);
			using var crop = src.Clone(new Rectangle(cx, 0, cw, ch),
				PixelFormat.Format32bppRgb);
			int nw = Math.Max(40, (int)(cw * scale));
			int nh = Math.Max(40, (int)(ch * scale));
			using var scaled = new Bitmap(crop, nw, nh);
			var lk = scaled.LockBits(new Rectangle(0, 0, nw, nh),
				ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
			try
			{
				var bytes = new byte[lk.Stride * nh];
				System.Runtime.InteropServices.Marshal.Copy(lk.Scan0, bytes, 0, bytes.Length);
				return (bytes, nw, nh);
			}
			finally { scaled.UnlockBits(lk); }
		}
		catch { return (bgra, w, h); }
		finally { handle.Free(); }
	}

	public static string Md5(byte[] data)
	{
		using MD5 mD = MD5.Create();
		return Convert.ToHexString(mD.ComputeHash(data));
	}

	public static async Task<string?> ToJpegBase64Async(byte[] bgra, int w, int h, int maxSide = 1152, int quality = 70)
	{
		return await Task.Run(delegate
		{
			try
			{
				GCHandle gCHandle = GCHandle.Alloc(bgra, GCHandleType.Pinned);
				try
				{
					using Bitmap bitmap = new Bitmap(w, h, w * 4, PixelFormat.Format32bppArgb, gCHandle.AddrOfPinnedObject());
					double num = Math.Min(1.0, (double)maxSide / (double)Math.Max(w, h));
					using Bitmap bitmap2 = ((num < 1.0) ? new Bitmap(bitmap, (int)((double)w * num), (int)((double)h * num)) : bitmap);
					using MemoryStream memoryStream = new MemoryStream();
					ImageCodecInfo encoder = ImageCodecInfo.GetImageEncoders().First((ImageCodecInfo c) => c.FormatID == ImageFormat.Jpeg.Guid);
					using EncoderParameters encoderParameters = new EncoderParameters(1);
					encoderParameters.Param[0] = new EncoderParameter(Encoder.Quality, Math.Max(30, Math.Min(95, quality)));
					bitmap2.Save(memoryStream, encoder, encoderParameters);
					return Convert.ToBase64String(memoryStream.ToArray());
				}
				finally
				{
					gCHandle.Free();
				}
			}
			catch
			{
				return (string)null;
			}
		});
	}
}
