using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenCvSharp;
using DukeApp.Services;

namespace DukeApp.Core;

/// <summary>一次图案匹配的结果。</summary>
public sealed record IconHit(Item Item, double Score, double Iou, double ColorDistance);

/// <summary>图标缓存：掩码 + 原始尺寸 + 平均色。</summary>
internal sealed record IconTemplate(byte[] Mask, int Width, int Height, double[] Mean);

/// <summary>
/// 结算界面里每件藏品都是彩色完整图，和图鉴用的是同一套素材。
/// 把格子里的图案抠出来，和候选藏品的图标比形状（IoU）和颜色（平均色距离），
/// 就能认出具体是哪一件——这是唯一能拿到「单件级」数据的入口。
/// </summary>
public static class IconMatcher
{
    /// <summary>综合分下限：IoU − 色距×0.8。</summary>
    private const double MinScore = 0.55;

    /// <summary>领先第二名多少才算数，太接近说明形状和颜色都分不开。</summary>
    private const double MinGap = 0.08;

    /// <summary>彩色占比太低说明这格不是彩色完整图（白剪影 / 灰色未知块）。</summary>
    private const double MinColoredRatio = 0.15;

    private static readonly Dictionary<string, IconTemplate> Cache = new();

    public static (Item Item, double Score)? Recognize(Mat bgr, Rect cell, IReadOnlyList<Item> candidates)
    {
        var hits = Explain(bgr, cell, candidates);
        if (hits.Count == 0) return null;

        var best = hits[0];
        if (best.Score < MinScore) return null;
        if (hits.Count > 1 && best.Score - hits[1].Score < MinGap) return null;
        return (best.Item, best.Score);
    }

    public static List<IconHit> Explain(Mat bgr, Rect cell, IReadOnlyList<Item> candidates)
    {
        var result = new List<IconHit>();
        if (candidates.Count == 0) return result;

        var box = SafeCrop(bgr, cell);
        if (box.Width < 8 || box.Height < 8) return result;

        // Mat(bgr, box) 是 ROI 视图，内存不连续，直接 Marshal.Copy 会读串行；先 Clone 成紧凑图
        using var crop = new Mat(bgr, box).Clone();
        var parsed = PatternMask(crop);
        if (parsed is null || parsed.ColoredRatio < MinColoredRatio) return result;

        var pattern = parsed.Mask;
        var mean = parsed.Mean;
        var w = crop.Cols;
        var h = crop.Rows;

        foreach (var item in candidates)
        {
            var icon = GetIcon(item);
            if (icon is null) continue;

            var fitted = Fit(icon, w, h);
            var inter = 0;
            var union = 0;
            for (var i = 0; i < pattern.Length; i++)
            {
                var a = pattern[i] > 0;
                var b = fitted[i] > 0;
                if (a && b) inter++;
                if (a || b) union++;
            }

            var iou = union == 0 ? 0 : inter / (double)union;
            var colorDistance = ColorDistance(mean, icon.Mean);
            result.Add(new IconHit(item, iou - colorDistance * 0.8, iou, colorDistance));
        }

        result.Sort((a, b) => b.Score.CompareTo(a.Score));
        return result;
    }

    private static Rect SafeCrop(Mat bgr, Rect cell)
    {
        var inset = Math.Max(3, Math.Min(cell.Width, cell.Height) / 14);
        var x = Math.Clamp(cell.X + inset, 0, bgr.Cols - 1);
        var y = Math.Clamp(cell.Y + inset, 0, bgr.Rows - 1);
        var w = Math.Clamp(cell.Width - inset * 2, 1, bgr.Cols - x);
        var h = Math.Clamp(cell.Height - inset * 2, 1, bgr.Rows - y);
        return new Rect(x, y, w, h);
    }

    private sealed record PatternData(byte[] Mask, double[] Mean, double ColoredRatio);

    /// <summary>抠出彩色图案：与底色色相差异大，或低饱和但够亮（灰白石头也算图案）。</summary>
    private static PatternData? PatternMask(Mat bgr)
    {
        var total = bgr.Rows * bgr.Cols;
        using var hsv = new Mat();
        Cv2.CvtColor(bgr, hsv, ColorConversionCodes.BGR2HSV);

        var hsvData = new byte[total * 3];
        System.Runtime.InteropServices.Marshal.Copy(hsv.Data, hsvData, 0, hsvData.Length);
        var bgrData = new byte[total * 3];
        System.Runtime.InteropServices.Marshal.Copy(bgr.Data, bgrData, 0, bgrData.Length);

        var hue = new int[total];
        var sat = new double[total];
        var val = new double[total];
        var histogram = new int[36];
        var coloredCount = 0;

        for (var i = 0; i < total; i++)
        {
            hue[i] = hsvData[i * 3] * 2;
            sat[i] = hsvData[i * 3 + 1] / 255.0;
            val[i] = hsvData[i * 3 + 2] / 255.0;
            if (sat[i] > 0.30) coloredCount++;
            if (sat[i] > 0.35) histogram[Math.Min(35, hue[i] / 10)]++;
        }

        // 底色 = 高饱和像素的色相众数（灰白图案本身饱和度低，不能参与投票）
        var baseBucket = 0;
        for (var i = 1; i < histogram.Length; i++)
        {
            if (histogram[i] > histogram[baseBucket]) baseBucket = i;
        }
        var baseHue = baseBucket * 10 + 5;

        var mask = new byte[total];
        var sumR = 0.0;
        var sumG = 0.0;
        var sumB = 0.0;
        var patternCount = 0;

        for (var i = 0; i < total; i++)
        {
            var diff = Math.Abs(hue[i] - baseHue);
            diff = Math.Min(diff, 360 - diff);
            if ((diff > 40 || sat[i] < 0.25) && val[i] > 0.20)
            {
                mask[i] = 255;
                patternCount++;
                sumB += bgrData[i * 3];
                sumG += bgrData[i * 3 + 1];
                sumR += bgrData[i * 3 + 2];
            }
        }

        if (patternCount == 0) return null;
        var mean = new[] { sumR / patternCount, sumG / patternCount, sumB / patternCount };
        return new PatternData(mask, mean, coloredCount / (double)total);
    }

    private static IconTemplate? GetIcon(Item item)
    {
        if (string.IsNullOrWhiteSpace(item.ImageFile)) return null;
        var path = Path.Combine(AppPaths.ImageDir, item.ImageFile);
        if (Cache.TryGetValue(path, out var cached)) return cached;
        if (!File.Exists(path)) return null;

        using var src = Cv2.ImRead(path, ImreadModes.Unchanged);
        if (src.Empty()) return null;

        var w = src.Cols;
        var h = src.Rows;
        var channels = src.ElemSize();
        var data = new byte[w * h * channels];
        System.Runtime.InteropServices.Marshal.Copy(src.Data, data, 0, data.Length);

        var alpha = new byte[w * h];
        var rgbSum = new double[3];
        var count = 0;
        for (var i = 0; i < w * h; i++)
        {
            var a = channels >= 4 ? data[i * channels + 3] : (byte)255;
            alpha[i] = a;
            if (a <= 40) continue;
            rgbSum[0] += data[i * channels + 2];
            rgbSum[1] += data[i * channels + 1];
            rgbSum[2] += data[i * channels];
            count++;
        }
        if (count == 0) return null;

        // 用最大外轮廓填充，去掉描边/阴影这类细碎部分
        using var alphaMat = Mat.FromPixelData(h, w, MatType.CV_8UC1, alpha);
        Cv2.FindContours(alphaMat, out var contours, out _, RetrievalModes.External,
            ContourApproximationModes.ApproxSimple);
        if (contours.Length == 0) return null;

        using var fillMat = new Mat(h, w, MatType.CV_8UC1, Scalar.All(0));
        var biggest = contours.OrderByDescending(c => Cv2.ContourArea(c)).First();
        Cv2.DrawContours(fillMat, new[] { biggest }, -1, Scalar.All(255), -1);

        var filled = new byte[w * h];
        System.Runtime.InteropServices.Marshal.Copy(fillMat.Data, filled, 0, filled.Length);

        var template = new IconTemplate(filled, w, h,
            new[] { rgbSum[0] / count, rgbSum[1] / count, rgbSum[2] / count });
        Cache[path] = template;
        return template;
    }

    /// <summary>图标掩码等比缩放居中到 w×h。</summary>
    private static byte[] Fit(IconTemplate icon, int width, int height)
    {
        var (minX, minY, maxX, maxY) = Bounds(icon);
        var mw = maxX - minX + 1;
        var mh = maxY - minY + 1;
        if (mw <= 0 || mh <= 0) return new byte[width * height];

        var scale = Math.Min(width / (double)mw, height / (double)mh) * 0.92;
        var tw = Math.Max(1, (int)(mw * scale));
        var th = Math.Max(1, (int)(mh * scale));
        var offsetX = (width - tw) / 2;
        var offsetY = (height - th) / 2;

        var result = new byte[width * height];
        for (var y = 0; y < th; y++)
        {
            var sy = minY + y * mh / th;
            for (var x = 0; x < tw; x++)
            {
                var sx = minX + x * mw / tw;
                if (icon.Mask[sy * icon.Width + sx] == 0) continue;
                result[(offsetY + y) * width + offsetX + x] = 255;
            }
        }
        return result;
    }

    private static (int MinX, int MinY, int MaxX, int MaxY) Bounds(IconTemplate icon)
    {
        int minX = icon.Width, minY = icon.Height, maxX = -1, maxY = -1;
        for (var y = 0; y < icon.Height; y++)
        {
            for (var x = 0; x < icon.Width; x++)
            {
                if (icon.Mask[y * icon.Width + x] == 0) continue;
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }
        }
        return maxX < 0 ? (0, 0, -1, -1) : (minX, minY, maxX, maxY);
    }

    private static double ColorDistance(double[] a, double[] b)
    {
        var dr = a[0] - b[0];
        var dg = a[1] - b[1];
        var db = a[2] - b[2];
        return Math.Sqrt(dr * dr + dg * dg + db * db) / 255.0;
    }
}
