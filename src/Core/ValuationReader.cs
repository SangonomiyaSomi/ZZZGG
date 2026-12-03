using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using OpenCvSharp;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Security.Cryptography;

namespace DukeApp.Core;

/// <summary>读游戏顶部的「参考估值 2,637,300 ~ 11,489,100」。用 Windows 自带 OCR。</summary>
public static class ValuationReader
{
    // 参考估值面板在局内截图里的位置（按画面比例，12×10 板面左侧那套布局通用）
    private const double X0 = 0.20, X1 = 0.50, Y0 = 0.10, Y1 = 0.22;

    // 结算界面「盲盒价值」下面那个数字的位置
    private const double SX0 = 0.22, SX1 = 0.33, SY0 = 0.43, SY1 = 0.49;

    // 结算界面「获拍者花费」下面那个数字的位置（右边一格）
    private const double CX0 = 0.325, CX1 = 0.525, CY0 = 0.455, CY1 = 0.515;

    private static readonly OcrEngine? Engine = CreateEngine();

    private static OcrEngine? CreateEngine()
    {
        try
        {
            return OcrEngine.TryCreateFromUserProfileLanguages();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>OCR 不可用时返回 null，调用方显示占位符即可。</summary>
    public static (long Low, long High)? Read(Mat bgr)
    {
        var numbers = OcrNumbers(bgr, X0, Y0, X1, Y1);
        if (numbers.Count == 0) return null;
        return (numbers.Min(), numbers.Max());
    }

    /// <summary>结算界面的「盲盒价值」。</summary>
    public static long? ReadSettlementValue(Mat bgr)
    {
        var numbers = OcrNumbers(bgr, SX0, SY0, SX1, SY1);
        return numbers.Count == 0 ? null : numbers.Max();
    }

    /// <summary>结算界面的「获拍者花费」。</summary>
    public static long? ReadWinnerCost(Mat bgr)
    {
        var numbers = OcrNumbers(bgr, CX0, CY0, CX1, CY1);
        return numbers.Count == 0 ? null : numbers.Max();
    }

    private static List<long> OcrNumbers(Mat bgr, double x0, double y0, double x1, double y1)
    {
        if (Engine is null || bgr.Empty()) return new List<long>();

        try
        {
            var rect = new Rect(
                (int)(bgr.Cols * x0), (int)(bgr.Rows * y0),
                (int)(bgr.Cols * (x1 - x0)), (int)(bgr.Rows * (y1 - y0)));
            if (rect.Width < 20 || rect.Height < 10) return new List<long>();
            rect = rect.Intersect(new Rect(0, 0, bgr.Cols, bgr.Rows));

            using var crop = new Mat(bgr, rect);
            using var big = new Mat();
            Cv2.Resize(crop, big, new OpenCvSharp.Size(crop.Cols * 2, crop.Rows * 2),
                0, 0, InterpolationFlags.Cubic);

            using var bgra = new Mat();
            Cv2.CvtColor(big, bgra, ColorConversionCodes.BGR2BGRA);
            var length = (int)(bgra.Total() * bgra.ElemSize());
            var bytes = new byte[length];
            Marshal.Copy(bgra.Data, bytes, 0, length);

            using var software = SoftwareBitmap.CreateCopyFromBuffer(
                CryptographicBuffer.CreateFromByteArray(bytes),
                BitmapPixelFormat.Bgra8, bgra.Cols, bgra.Rows);

            var result = Engine.RecognizeAsync(software).AsTask().GetAwaiter().GetResult();
            var text = string.Concat(result.Lines.Select(l => l.Text)).Replace(" ", "");
            var numbers = Regex.Matches(text, @"\d{1,3}(?:[,，]\d{3})+")
                .Select(m => m.Value.Replace("，", ",").Replace(",", ""))
                .Select(v => long.TryParse(v, out var n) ? n : 0)
                .Where(n => n > 0)
                .ToList();

            return numbers;
        }
        catch
        {
            return new List<long>();
        }
    }
}
