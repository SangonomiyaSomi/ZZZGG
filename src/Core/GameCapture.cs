using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using OpenCvSharp;

namespace DukeApp.Core;

/// <summary>
/// 只取游戏窗口客户区那部分画面。
/// 做法：找到进程主窗口 → 取客户区尺寸与屏幕坐标 → 从屏幕合成结果里裁这一块。
/// 好处是拿到的是「游戏渲染分辨率」大小的图，和显示器布局无关；
/// 代价是窗口被别的程序完全遮住时会截到遮挡物（正常游玩时游戏在前台，不受影响）。
/// </summary>
public static class GameCapture
{
    public const string DefaultProcess = "ZenlessZoneZero";

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hWnd, out Rect rect);

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(IntPtr hWnd, ref Point point);

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    public static string LastError { get; private set; } = "";
    public static (int Width, int Height) GameSize { get; private set; }
    public static bool IsReady => GameSize.Width > 0 && GameSize.Height > 0;

    public static string ProcessName =>
        Environment.GetEnvironmentVariable("DUKE_PROCESS") ?? DefaultProcess;

    /// <summary>抓一帧游戏画面；失败返回 null，调用方退回整屏。</summary>
    public static Mat? Grab()
    {
        var hwnd = FindWindow(ProcessName);
        if (hwnd == IntPtr.Zero) return Fail("找不到游戏窗口");
        if (IsIconic(hwnd)) return Fail("游戏窗口最小化了");

        if (!GetClientRect(hwnd, out var rect)) return Fail("读窗口尺寸失败");
        var w = rect.Right - rect.Left;
        var h = rect.Bottom - rect.Top;
        if (w < 320 || h < 200) return Fail($"窗口太小 {w}×{h}");

        var origin = new Point { X = 0, Y = 0 };
        if (!ClientToScreen(hwnd, ref origin)) return Fail("取窗口屏幕坐标失败");

        try
        {
            using var bitmap = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (var graphics = Graphics.FromImage(bitmap))
            {
                graphics.CopyFromScreen(
                    origin.X, origin.Y, 0, 0,
                    new System.Drawing.Size(w, h),
                    CopyPixelOperation.SourceCopy);
            }

            var data = bitmap.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly,
                PixelFormat.Format32bppArgb);
            Mat bgr;
            try
            {
                using var bgra = Mat.FromPixelData(h, w, MatType.CV_8UC4, data.Scan0, data.Stride);
                bgr = new Mat();
                Cv2.CvtColor(bgra, bgr, ColorConversionCodes.BGRA2BGR);
            }
            finally
            {
                bitmap.UnlockBits(data);
            }

            var mean = Cv2.Mean(bgr);
            if (mean.Val0 + mean.Val1 + mean.Val2 < 12)
            {
                bgr.Dispose();
                return Fail("截到黑屏（游戏可能是独占全屏）");
            }

            GameSize = (w, h);
            LastError = "";
            return bgr;
        }
        catch (Exception ex)
        {
            return Fail(ex.Message);
        }
    }

    private static Mat? Fail(string reason)
    {
        LastError = reason;
        return null;
    }

    /// <summary>找进程主窗口：同一 PID 下客户区面积最大的可见窗口。</summary>
    private static IntPtr FindWindow(string processName)
    {
        foreach (var process in Process.GetProcessesByName(processName))
        {
            try
            {
                var best = IntPtr.Zero;
                long bestArea = 0;
                var pid = (uint)process.Id;
                EnumWindows((hwnd, _) =>
                {
                    GetWindowThreadProcessId(hwnd, out var owner);
                    if (owner != pid || !IsWindowVisible(hwnd)) return true;
                    if (!GetClientRect(hwnd, out var r)) return true;
                    var area = (long)(r.Right - r.Left) * (r.Bottom - r.Top);
                    if (area <= bestArea) return true;
                    bestArea = area;
                    best = hwnd;
                    return true;
                }, IntPtr.Zero);

                if (best != IntPtr.Zero) return best;
            }
            catch
            {
                // 权限不足换下一个
            }
            finally
            {
                process.Dispose();
            }
        }
        return IntPtr.Zero;
    }
}
