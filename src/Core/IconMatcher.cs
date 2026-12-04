using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using DukeApp.Services;
using OpenCvSharp;

namespace DukeApp.Core;

/// <summary>
/// 局内格子里的「图案」和候选藏品的图标比形状。
/// 线索（品质/尺寸/类型）最多只能把候选压到 2~6 件，剩下的差别全在图案上；
/// 格子被完整揭示时显示的是彩色原图，和 assets\images 里的图标同源，可以直接比。
/// 没揭示的格子是白色剪影，这里不认（避免把「长得像」当成「就是它」）。
/// </summary>
public static class IconMatcher
{
    /// <summary>低于这个 IoU 宁可不认。</summary>
    public const double MinIou = 0.55;

    /// <summary>第一名要比第二名高出这么多才认，避免两个形状相近的藏品互抢。</summary>
    public const double Margin = 0.15;

    /// <summary>图案里彩色像素的占比，低于这个说明是白色剪影。</summary>
    public const double MinColoredRatio = 0.45;

    private static readonly Dictionary<string, (byte[] Mask, int Width, int Height)?> Cache
        = new(StringComparer.OrdinalIgnoreCase);

    private static readonly object Gate = new();

    /// <summary>在一组候选里认出这格是哪一个；认不出来返回 null。</summary>
    public static Item? Recognize(Mat bgr, Rect cell, IReadOnlyList<Item> candidates)
    {
        if (candidates.Count == 0) return null;
        if (candidates.Count == 1) return candidates[0];

        var roi = SafeCrop(bgr, cell);
        if (roi is null) return null;

        using (roi)
        {
            var cellMask = PatternMask(roi, out var coloredRatio);
            if (cellMask is null) return null;
            if (coloredRatio < MinColoredRatio) return null;

            var size = new Size(roi.Cols, roi.Rows);
            var scored = new List<(Item Item, double Iou)>();
            foreach (var item in candidates)
            {
                var icon = GetIcon(item.ImageFile, size);
                if (icon is null) continue;
                scored.Add((item, Iou(icon, cellMask)));
            }

            if (scored.Count == 0) return null;
            scored.Sort((a, b) => b.Iou.CompareTo(a.Iou));

            var top = scored[0];
            if (top.Iou < MinIou) return null;
            if (scored.Count > 1 && top.Iou - scored[1].Iou < Margin) return null;
            return top.Item;
        }
    }

    /// <summary>调试用：说明这格为什么认/不认。</summary>
    public static string Explain(Mat bgr, Rect cell, IReadOnlyList<Item> candidates)
    {
        var roi = SafeCrop(bgr, cell);
        if (roi is null) return "裁不出格子";

        using (roi)
        {
            var cellMask = PatternMask(roi, out var colored);
            if (cellMask is null) return "没有图案";

            var size = new Size(roi.Cols, roi.Rows);
            var text = new System.Text.StringBuilder();
            text.AppendLine($"彩色占比 {colored:F3}，图案占比 {cellMask.Count(b => b != 0) / (double)cellMask.Length:F3}");
            foreach (var item in candidates)
            {
                var icon = GetIcon(item.ImageFile, size);
                text.AppendLine(icon is null ? $"  {item.Name}: 没图标" : $"  {item.Name}: IoU {Iou(icon, cellMask):F4}");
            }
            return text.ToString();
        }
    }

    private static Mat? SafeCrop(Mat bgr, Rect cell)
    {
        // 内缩几个像素，避开格子描边
        var pad = Math.Max(3, cell.Width / 14);
        var rect = new Rect(cell.X + pad, cell.Y + pad,
                            cell.Width - pad * 2, cell.Height - pad * 2);
        rect = rect.Intersect(new Rect(0, 0, bgr.Cols, bgr.Rows));
        if (rect.Width < 24 || rect.Height < 24) return null;
        return new Mat(bgr, rect).Clone();
    }

    /// <summary>
    /// 图案 = 色相远离底色、或接近灰白的像素。顺带统计这些像素里「彩色」占多少。
    /// </summary>
    private static byte[]? PatternMask(Mat bgr, out double coloredRatio)
    {
        coloredRatio = 0;
        var hsv = new Mat();
        Cv2.CvtColor(bgr, hsv, ColorConversionCodes.BGR2HSV);
        using (hsv)
        {
            var total = hsv.Rows * hsv.Cols;
            if (total == 0) return null;

            var buffer = new byte[total * 3];
            Marshal.Copy(hsv.Data, buffer, 0, buffer.Length);

            // 底色 = 色相直方图的峰值（桶宽 10°）
            var histogram = new int[36];
            for (var i = 0; i < total; i++)
                histogram[buffer[i * 3] / 5]++;

            var baseBucket = 0;
            for (var i = 1; i < histogram.Length; i++)
                if (histogram[i] > histogram[baseBucket]) baseBucket = i;
            var baseHue = baseBucket * 10 + 5;

            var mask = new byte[total];
            var colored = 0;
            var pattern = 0;

            for (var i = 0; i < total; i++)
            {
                var hue = buffer[i * 3] * 2;
                var sat = buffer[i * 3 + 1] / 255.0;
                var val = buffer[i * 3 + 2] / 255.0;

                var delta = Math.Abs(hue - baseHue);
                if (delta > 180) delta = 360 - delta;

                var isPattern = (delta > 40 || sat < 0.25) && val > 0.20;
                if (!isPattern) continue;

                mask[i] = 255;
                pattern++;
                if (sat > 0.30) colored++;
            }

            if (pattern == 0) return null;
            coloredRatio = (double)colored / pattern;
            return mask;
        }
    }

    private static byte[]? GetIcon(string imageFile, Size size)
    {
        if (string.IsNullOrWhiteSpace(imageFile)) return null;

        (byte[] Mask, int Width, int Height)? cached;
        lock (Gate)
        {
            if (!Cache.TryGetValue(imageFile, out cached))
            {
                cached = LoadIcon(imageFile);
                Cache[imageFile] = cached;
            }
        }

        if (cached is not { } icon) return null;
        return Fit(icon.Mask, icon.Width, icon.Height, size);
    }

    private static (byte[] Mask, int Width, int Height)? LoadIcon(string imageFile)
    {
        var path = Path.Combine(AppPaths.ImageDir, imageFile);
        if (!File.Exists(path)) return null;

        using var src = Cv2.ImRead(path, ImreadModes.Unchanged);
        if (src.Empty()) return null;

        var mask = new byte[src.Rows * src.Cols];

        if (src.Channels() == 4)
        {
            var buffer = new byte[src.Rows * src.Cols * 4];
            Marshal.Copy(src.Data, buffer, 0, buffer.Length);
            for (var i = 0; i < mask.Length; i++)
                mask[i] = buffer[i * 4 + 3] > 40 ? (byte)255 : (byte)0;
        }
        else
        {
            using var gray = new Mat();
            Cv2.CvtColor(src, gray, ColorConversionCodes.BGR2GRAY);
            var buffer = new byte[gray.Rows * gray.Cols];
            Marshal.Copy(gray.Data, buffer, 0, buffer.Length);
            for (var i = 0; i < mask.Length; i++)
                mask[i] = buffer[i] > 40 ? (byte)255 : (byte)0;
        }

        return (mask, src.Cols, src.Rows);
    }

    /// <summary>等比缩放到目标框里居中。</summary>
    private static byte[] Fit(byte[] mask, int width, int height, Size target)
    {
        using var src = Mat.FromPixelData(height, width, MatType.CV_8UC1, mask);
        using var resized = new Mat();
        var scale = Math.Min((double)target.Width / width, (double)target.Height / height) * 0.92;
        var w = Math.Max(1, (int)(width * scale));
        var h = Math.Max(1, (int)(height * scale));
        Cv2.Resize(src, resized, new Size(w, h), interpolation: InterpolationFlags.Nearest);

        var canvas = new byte[target.Width * target.Height];
        var offsetX = (target.Width - w) / 2;
        var offsetY = (target.Height - h) / 2;
        var buffer = new byte[w * h];
        Marshal.Copy(resized.Data, buffer, 0, buffer.Length);

        for (var y = 0; y < h; y++)
        {
            var dstRow = (y + offsetY) * target.Width + offsetX;
            var srcRow = y * w;
            for (var x = 0; x < w; x++)
            {
                if (buffer[srcRow + x] == 0) continue;
                canvas[dstRow + x] = 255;
            }
        }

        return canvas;
    }

    private static double Iou(byte[] a, byte[] b)
    {
        if (a.Length != b.Length) return 0;
        var intersection = 0;
        var union = 0;
        for (var i = 0; i < a.Length; i++)
        {
            var pa = a[i] != 0;
            var pb = b[i] != 0;
            if (pa && pb) intersection++;
            if (pa || pb) union++;
        }

        return union == 0 ? 0 : (double)intersection / union;
    }
}
