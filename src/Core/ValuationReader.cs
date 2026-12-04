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

    // 结算界面「盲盒价值」下面那个数字（左边一列）
    private const double SX0 = 0.21, SX1 = 0.32, SY0 = 0.43, SY1 = 0.50;

    // 结算界面「获拍者花费」下面那个数字（右边一列）
    private const double CX0 = 0.33, CX1 = 0.43, CY0 = 0.43, CY1 = 0.50;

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

    /// <summary>
    /// 结算界面左下角并排的两个数字：左边是「盲盒价值」，右边是「获拍者花费」。
    /// 不依赖单列边界——先找出这一行的所有数字，再按横坐标从左到右排。
    /// </summary>
    public static (long? BoxValue, long? WinnerCost) ReadSettlementNumbers(Mat bgr)
    {
        var boxes = OcrNumberBoxes(bgr, 0.18, 0.42, 0.50, 0.52, minValue: 1000);
        if (boxes.Count == 0) return (null, null);

        // 同一行的数字聚成一组，取数字最多的那一组当数值行
        var row = boxes
            .GroupBy(b => (int)Math.Round(b.Cy / 0.015))
            .OrderByDescending(g => g.Count())
            .First()
            .OrderBy(b => b.Cx)
            .ToList();

        var box = row[0].Value;
        long? cost = row.Count >= 2 ? row[1].Value : null;
        return (box, cost);
    }

    private static List<(long Value, double Cx, double Cy)> OcrNumberBoxes(
        Mat bgr, double x0, double y0, double x1, double y1, long minValue)
    {
        var list = new List<(long, double, double)>();
        if (Engine is null || bgr.Empty()) return list;

        try
        {
            var rect = new Rect(
                (int)(bgr.Cols * x0), (int)(bgr.Rows * y0),
                (int)(bgr.Cols * (x1 - x0)), (int)(bgr.Rows * (y1 - y0)));
            if (rect.Width < 20 || rect.Height < 10) return list;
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
            foreach (var line in result.Lines)
            {
                // OCR 会把 "4,944,100" 拆成 "4" "，" "944" "，" "100" 几个 word，
                // 所以必须整行拼起来再找数字，位置用整行的包围盒。
                var text = string.Concat(line.Words.Select(w => w.Text)).Replace(" ", "");
                var matches = Regex.Matches(text, @"\d{1,3}(?:[,，]\d{3})+");
                if (matches.Count == 0) continue;

                var left = line.Words.Min(w => w.BoundingRect.X);
                var right = line.Words.Max(w => w.BoundingRect.X + w.BoundingRect.Width);
                var top = line.Words.Min(w => w.BoundingRect.Y);
                var bottom = line.Words.Max(w => w.BoundingRect.Y + w.BoundingRect.Height);

                // 一行里有多个数字时按顺序平铺（少见，保险起见）
                var count = Math.Max(1, matches.Count);
                for (var i = 0; i < matches.Count; i++)
                {
                    if (!long.TryParse(matches[i].Value.Replace("，", ",").Replace(",", ""), out var value)) continue;
                    if (value < minValue) continue;

                    var fraction = (i + 0.5) / count;
                    var cx = (rect.X + (left + (right - left) * fraction) / 2.0) / bgr.Cols;
                    var cy = (rect.Y + (top + bottom) / 4.0) / bgr.Rows;
                    list.Add((value, cx, cy));
                }
            }
        }
        catch
        {
            // 忽略：调用方按 null 处理
        }

        return list;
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
