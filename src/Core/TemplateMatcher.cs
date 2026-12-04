using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using DukeApp.Services;
using OpenCvSharp;

namespace DukeApp.Core;

/// <summary>
/// 小图模板匹配：把图标按多种比例缩放到格子里滑动比对，取最佳相关度。
/// 不做 bbox 归一化——游戏里藏品图是按格子等比缩放贴上去的，直接滑窗更贴近真实。
/// </summary>
public static class TemplateMatcher
{
    private const double MinScore = 0.60;
    private const double MinGap = 0.15;

    // 图标在格子里大概占多大：覆盖常见情况
    private static readonly double[] Scales = { 0.65, 0.82, 1.00 };

    private sealed record IconData(Mat Bgr, Mat Mask, string Hash);

    private static readonly Dictionary<int, IconData?> Cache = new();

    public static (Item Item, double Score)? Recognize(Mat bgr, Rect cell, IReadOnlyList<Item> candidates)
    {
        if (candidates.Count == 0) return null;
        if (candidates.Count == 1) return (candidates[0], 1.0);

        var scores = Explain(bgr, cell, candidates);
        if (scores.Count == 0) return null;

        var best = scores[0];
        if (best.Score < MinScore) return null;

        // 图标一模一样的候选（高阶武备 Lv.40 / Lv.50 这种）本来就分不出来，
        // 别把它们当成「两个候选互相竞争」，否则永远拒判。
        var bestHash = LoadIcon(best.Item)?.Hash ?? "";
        foreach (var other in scores.Skip(1))
        {
            var otherHash = LoadIcon(other.Item)?.Hash ?? "";
            if (!string.IsNullOrEmpty(bestHash) && bestHash == otherHash) continue;
            if (best.Score - other.Score < MinGap) return null;
            break;
        }
        return best;
    }

    /// <summary>
    /// 一次算完：认得出就返回藏品，认不准就把最可能的两个写成提示串。
    /// </summary>
    public static (Item? Item, double Score, string? Hint) Match(
        Mat bgr, Rect cell, IReadOnlyList<Item> candidates)
    {
        if (candidates.Count == 0) return (null, 0, null);
        if (candidates.Count == 1) return (candidates[0], 1.0, null);

        var scores = Explain(bgr, cell, candidates);
        if (scores.Count == 0) return (null, 0, null);

        var best = scores[0];
        var bestHash = LoadIcon(best.Item)?.Hash ?? "";
        foreach (var other in scores.Skip(1))
        {
            var otherHash = LoadIcon(other.Item)?.Hash ?? "";
            if (!string.IsNullOrEmpty(bestHash) && bestHash == otherHash) continue;
            if (best.Score - other.Score < MinGap)
                return (null, best.Score, $"{best.Item.Name} / {other.Item.Name}?");
            return (best.Item, best.Score, null);
        }

        return best.Score >= MinScore
            ? (best.Item, best.Score, null)
            : (null, best.Score, $"{best.Item.Name} / ?");
    }

    public static List<(Item Item, double Score)> Explain(Mat bgr, Rect cell, IReadOnlyList<Item> candidates)
    {
        var output = new List<(Item, double)>();
        var pad = Math.Max(1, Math.Min(cell.Width, cell.Height) / 24);
        var x = Math.Max(0, cell.X + pad);
        var y = Math.Max(0, cell.Y + pad);
        var w = Math.Min(bgr.Cols - x, cell.Width - pad * 2);
        var h = Math.Min(bgr.Rows - y, cell.Height - pad * 2);
        if (w < 16 || h < 16) return output;

        // 匹配前先缩到 110 以内：34 块 × 多候选 × 多尺度，原尺寸太慢
        using var raw = new Mat(bgr, new Rect(x, y, w, h)).Clone();
        var maxSide = Math.Max(w, h);
        Mat square;
        var scaledDown = maxSide > 80;
        if (scaledDown)
        {
            var ratio = 80.0 / maxSide;
            w = Math.Max(16, (int)Math.Round(w * ratio));
            h = Math.Max(16, (int)Math.Round(h * ratio));
            square = new Mat();
            Cv2.Resize(raw, square, new Size(w, h), 0, 0, InterpolationFlags.Area);
        }
        else
        {
            square = raw.Clone();
        }

        using var _square = square;

        foreach (var item in candidates)
        {
            var icon = LoadIcon(item);
            if (icon is null) continue;

            double best = 0;
            foreach (var scale in Scales)
            {
                var tw = (int)Math.Round(w * scale);
                var th = (int)Math.Round(h * scale);
                if (tw < 12 || th < 12 || tw > w || th > h) continue;

                using var tplBgr = new Mat();
                using var tplMask = new Mat();
                Cv2.Resize(icon.Bgr, tplBgr, new Size(tw, th), 0, 0, InterpolationFlags.Area);
                Cv2.Resize(icon.Mask, tplMask, new Size(tw, th), 0, 0, InterpolationFlags.Nearest);

                using var result = new Mat();
                try
                {
                    Cv2.MatchTemplate(square, tplBgr, result, TemplateMatchModes.CCoeffNormed);
                }
                catch (OpenCVException)
                {
                    continue;
                }

                if (result.Empty()) continue;
                Cv2.MinMaxLoc(result, out double _, out double max);
                if (max > best) best = max;
            }

            output.Add((item, best));
        }

        output.Sort((a, b) => b.Item2.CompareTo(a.Item2));

        // 第二段：前 3 名用带蒙版的方式重算，蒙版忽略图标透明区，分数更准。
        // 只算 3 个，代价可以忽略；能明显改善多格块（图案在格里占得小）的区分度。
        for (var i = 0; i < Math.Min(3, output.Count); i++)
        {
            var (item, coarse) = output[i];
            var icon = LoadIcon(item);
            if (icon is null) continue;

            double refined = coarse;
            foreach (var scale in Scales)
            {
                var tw = (int)Math.Round(w * scale);
                var th = (int)Math.Round(h * scale);
                if (tw < 12 || th < 12 || tw > w || th > h) continue;

                using var tplBgr = new Mat();
                using var tplMask = new Mat();
                Cv2.Resize(icon.Bgr, tplBgr, new Size(tw, th), 0, 0, InterpolationFlags.Area);
                Cv2.Resize(icon.Mask, tplMask, new Size(tw, th), 0, 0, InterpolationFlags.Nearest);

                using var result = new Mat();
                try
                {
                    Cv2.MatchTemplate(square, tplBgr, result, TemplateMatchModes.CCoeffNormed, tplMask);
                }
                catch (OpenCVException)
                {
                    continue;
                }

                if (result.Empty()) continue;
                Cv2.MinMaxLoc(result, out double _, out double max);
                if (max > refined) refined = max;
            }

            output[i] = (item, refined);
        }

        output.Sort((a, b) => b.Item2.CompareTo(a.Item2));
        return output;
    }

    private static IconData? LoadIcon(Item item)
    {
        if (Cache.TryGetValue(item.AuctionId, out var cached)) return cached;

        IconData? result = null;
        try
        {
            var file = Path.Combine(AppPaths.ImageDir, item.ImageFile);
            if (!string.IsNullOrWhiteSpace(item.ImageFile) && File.Exists(file))
            {
                var bytes = File.ReadAllBytes(file);
                var hash = Convert.ToHexString(SHA256.HashData(bytes));
                using var src = Cv2.ImDecode(bytes, ImreadModes.Unchanged);
                if (!src.Empty())
                {
                    if (src.Channels() == 4)
                    {
                        var bgr = new Mat();
                        Cv2.CvtColor(src, bgr, ColorConversionCodes.BGRA2BGR);
                        var mask = new Mat();
                        Cv2.ExtractChannel(src, mask, 3);
                        Cv2.Threshold(mask, mask, 40, 255, ThresholdTypes.Binary);
                        result = new IconData(bgr, mask, hash);
                    }
                    else
                    {
                        var bgr = src.Clone();
                        var mask = new Mat(bgr.Rows, bgr.Cols, MatType.CV_8UC1, Scalar.White);
                        result = new IconData(bgr, mask, hash);
                    }
                }
            }
        }
        catch
        {
            result = null;
        }

        Cache[item.AuctionId] = result;
        return result;
    }
}
