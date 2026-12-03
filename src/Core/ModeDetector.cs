using System;
using System.Runtime.InteropServices;
using DukeApp.Services;
using OpenCvSharp;

namespace DukeApp.Core;

/// <summary>
/// 场次选择界面的自动识别。
/// 游戏里当前选中的场次卡片外圈有一圈黄绿色流动描边（约 H 50~100、S&gt;0.45、V&gt;0.6），
/// 另外两张没有，所以按三块区域分别统计黄绿像素数，谁多就是谁。
/// 另外要求该区域本身有相当面积的浅灰（卡片底色），避免把过场动画里的黄绿色光效误认成场次界面。
/// </summary>
public static class ModeDetector
{
    // 三张卡片在画面上的横向范围（比例）。用 m02206~m02208 三张截图量出来的。
    private static readonly (string Id, double X0, double X1)[] Cards =
    {
        (ProbabilityStore.Common, 0.140, 0.370),
        (ProbabilityStore.NewRich, 0.386, 0.616),
        (ProbabilityStore.Rich, 0.632, 0.862),
    };

    private const double Y0 = 0.255;
    private const double Y1 = 0.660;

    /// <summary>选中卡片实测 1.8 万像素左右，没选中的 &lt; 30，1000 足够区分。</summary>
    private const int MinScore = 1000;

    /// <summary>卡片本身是浅灰色，占区域面积约三成；过场动画不会有这么大一块浅灰。</summary>
    private const double MinCardRatio = 0.06;

    /// <summary>返回检测到的场次 id（common / newrich / rich），不是场次选择界面时返回 null。</summary>
    public static string? Detect(Mat bgr)
    {
        if (bgr.Empty()) return null;

        using var hsv = new Mat();
        Cv2.CvtColor(bgr, hsv, ColorConversionCodes.BGR2HSV);

        var width = hsv.Cols;
        var height = hsv.Rows;
        var stride = width * 3;
        var bytes = new byte[stride * height];
        Marshal.Copy(hsv.Data, bytes, 0, bytes.Length);

        var y0 = (int)(Y0 * height);
        var y1 = (int)(Y1 * height);

        string? best = null;
        var bestScore = MinScore;

        foreach (var (id, x0Ratio, x1Ratio) in Cards)
        {
            var x0 = (int)(x0Ratio * width);
            var x1 = (int)(x1Ratio * width);
            var cells = Math.Max(1, (x1 - x0) * (y1 - y0));
            var yellow = 0;
            var light = 0;

            for (var y = y0; y < y1 && y < height; y++)
            {
                var row = y * stride;
                for (var x = x0; x < x1 && x < width; x++)
                {
                    var i = row + x * 3;
                    var hue = bytes[i] * 2;            // OpenCV 的 H 是 0~180
                    var sat = bytes[i + 1] / 255.0;
                    var val = bytes[i + 2] / 255.0;

                    if (hue is >= 50 and <= 100 && sat > 0.45 && val > 0.60) yellow++;
                    else if (sat < 0.15 && val > 0.55) light++;
                }
            }

            if ((double)light / cells < MinCardRatio) continue;
            if (yellow <= bestScore) continue;

            bestScore = yellow;
            best = id;
        }

        return best;
    }
}
