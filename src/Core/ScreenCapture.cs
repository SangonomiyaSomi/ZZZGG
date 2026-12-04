using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using OpenCvSharp;

namespace DukeApp.Core;

/// <summary>抓主屏画面。游戏用「无边框窗口」时可用；独占全屏抓不到。</summary>
public static class ScreenCapture
{
    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    public static (int Width, int Height) PrimarySize() =>
        (GetSystemMetrics(0), GetSystemMetrics(1));

    public static Mat Grab()
    {
        // 调试用：DUKE_IMAGE 指向一张截图时，直接回放它，方便在没有游戏时验证识别。
        var debugImage = Environment.GetEnvironmentVariable("DUKE_IMAGE");
        if (!string.IsNullOrWhiteSpace(debugImage))
        {
            var image = Cv2.ImRead(debugImage, ImreadModes.Color);
            if (!image.Empty()) return image;
        }

        // 优先按进程抓游戏窗口：只拿到游戏客户区，和显示器布局/窗口大小无关
        var game = GameCapture.Shared.TryGrab();
        if (game is not null && !game.Empty())
        {
            var bgr = new Mat();
            Cv2.CvtColor(game, bgr, ColorConversionCodes.BGRA2BGR);
            game.Dispose();
            return bgr;
        }

        var (w, h) = PrimarySize();
        using var bitmap = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.CopyFromScreen(0, 0, 0, 0, new System.Drawing.Size(w, h), CopyPixelOperation.SourceCopy);
        }

        var data = bitmap.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly,
            PixelFormat.Format32bppArgb);
        try
        {
            using var bgra = Mat.FromPixelData(h, w, MatType.CV_8UC4, data.Scan0, data.Stride);
            var bgr = new Mat();
            Cv2.CvtColor(bgra, bgr, ColorConversionCodes.BGRA2BGR);
            return bgr;
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }
}
