using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using DukeApp.Services;
using OpenCvSharp;

namespace DukeApp.Core;

/// <summary>
/// 小图模板匹配：把格子里的图案和图标都抠出各自的外接框、归一化到 64×64 再比。
/// 这样「图案在格子里占多大」就不影响结果——游戏把图案画小或画大都能对上。
/// </summary>
public static class TemplateMatcher
{
    private const double MinScore = 0.45;
    private const double MinGap = 0.07;

    /// <summary>候选只剩两个时的分数底线（选项少，第一名基本就是答案）。</summary>
    private const double TinyPoolScore = 0.25;

    /// <summary>绝对分不高但甩开第二名多少，就可以直接认（图案小的藏品分数天生偏低）。</summary>
    private const double DominantGap = 0.08;

    /// <summary>走「领先幅度」判定时的最低分，再低就当噪声。</summary>
    private const double DominantScore = 0.08;

    private const int PatchSize = 64;

    private sealed record IconData(Mat Patch, string Hash);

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

        // 分数够高就直接信第一名：玩家导出数据里，问号有相当一部分第一名本来就是对的，
        // 只是没领先第二名足够多。
        if (best.Score >= MinScore) return (best.Item, best.Score, null);

        // 候选只剩一两个的时候，第一名几乎不可能是错的（可选项本来就少）
        if (scores.Count <= 2 && best.Score >= TinyPoolScore) return (best.Item, best.Score, null);

        // 找第一名后面第一个「图标不同」的对手（同图标本来就不可能靠图案区分）
        var bestHash = LoadIcon(best.Item)?.Hash ?? "";
        var second = 0.0;
        foreach (var other in scores.Skip(1))
        {
            var otherHash = LoadIcon(other.Item)?.Hash ?? "";
            if (!string.IsNullOrEmpty(bestHash) && bestHash == otherHash) continue;
            second = other.Score;
            break;
        }

        // 绝对分低但甩开第二名很多：图案小/半透明的藏品分数天然偏低，排序却是稳的。
        // 玩家实测「基础异体刃·格挡」「运营异常汇总」这类从来没错过，靠的就是领先幅度。
        if (best.Score >= DominantScore && best.Score - second >= DominantGap)
            return (best.Item, best.Score, null);

        // 图案在格子里错位 1~2px 时分数会被整体压低，平移几像素再比一遍
        var relaxed = ShiftedScores(bgr, cell, candidates, 3);
        if (relaxed.Count >= 2
            && relaxed[0].Score >= MinScore
            && relaxed[0].Score - relaxed[1].Score >= MinGap)
        {
            return (relaxed[0].Item, relaxed[0].Score, null);
        }

        // 实在分不开：只给第一名加问号，不把第二名摆出来误导
        return (null, best.Score, $"{best.Item.Name}?");
    }

    /// <summary>
    /// 把格子平移 ±1px 再比一遍，只比前几名候选。
    /// 图案在格子里错位 1~2px 时相关系数会掉得很厉害，挪一下常常就分开了。
    /// </summary>
    private static List<(Item Item, double Score)> ShiftedScores(
        Mat bgr, Rect cell, IReadOnlyList<Item> candidates, int top)
    {
        var pool = candidates.Take(top).ToList();
        var best = pool.Select(item => (Item: item, Score: 0.0)).ToList();

        for (var dx = -1; dx <= 1; dx++)
        {
            for (var dy = -1; dy <= 1; dy++)
            {
                if (dx == 0 && dy == 0) continue;
                var mx = Math.Max(0, Math.Min(bgr.Cols - cell.Width, cell.X + dx));
                var my = Math.Max(0, Math.Min(bgr.Rows - cell.Height, cell.Y + dy));
                var moved = new Rect(mx, my, cell.Width, cell.Height);
                foreach (var (item, score) in Explain(bgr, moved, pool))
                {
                    for (var i = 0; i < best.Count; i++)
                    {
                        if (best[i].Item.AuctionId != item.AuctionId) continue;
                        if (score > best[i].Score) best[i] = (item, score);
                        break;
                    }
                }
            }
        }

        return best.OrderByDescending(b => b.Score).ToList();
    }

    public static List<(Item Item, double Score)> Explain(Mat bgr, Rect cell, IReadOnlyList<Item> candidates)
    {
        var output = new List<(Item, double)>();
        if (!TryCellPatch(bgr, cell, out var patch, loose: false))
        {
            // 内缩太多导致抠不到图案时，放开一点再来一次
            TryCellPatch(bgr, cell, out patch, loose: true);
        }

        if (patch is null) return output;

        using var _patch = patch;
        foreach (var item in candidates)
        {
            var icon = LoadIcon(item);
            if (icon is null) continue;

            using var result = new Mat();
            try
            {
                Cv2.MatchTemplate(patch, icon.Patch, result, TemplateMatchModes.CCoeffNormed);
            }
            catch (OpenCVException)
            {
                continue;
            }

            if (result.Empty()) continue;
            Cv2.MinMaxLoc(result, out double _, out double max);
            output.Add((item, max));
        }

        output.Sort((a, b) => b.Item2.CompareTo(a.Item2));
        return output;
    }

    /// <summary>
    /// 把格子里的图案抠出来：先找出底色（高饱和像素的众数色相），
    /// 再把「色相差很大」或「饱和度很低」的像素当图案，取外接框缩放到 64×64。
    /// </summary>
    private static bool TryCellPatch(Mat bgr, Rect cell, out Mat patch, bool loose = false)
    {
        patch = null!;

        var pad = loose ? 2 : Math.Max(2, Math.Min(cell.Width, cell.Height) / 14);
        var x = cell.X + pad;
        var y = cell.Y + pad;
        var w = cell.Width - pad * 2;
        var h = cell.Height - pad * 2;
        if (w < 24 || h < 24 || x < 0 || y < 0 || x + w > bgr.Cols || y + h > bgr.Rows) return false;

        using var crop = new Mat(bgr, new Rect(x, y, w, h)).Clone();
        using var hsv = new Mat();
        Cv2.CvtColor(crop, hsv, ColorConversionCodes.BGR2HSV);

        var bytes = new byte[w * h * 3];
        Marshal.Copy(hsv.Data, bytes, 0, bytes.Length);

        // 底色：只在高饱和像素里找众数色相
        var hist = new int[36];
        for (var i = 0; i < w * h; i++)
        {
            if (bytes[i * 3 + 1] < 90) continue;
            hist[(int)(bytes[i * 3] * 2.0 / 10) % 36]++;
        }

        var peak = 0;
        for (var i = 1; i < 36; i++)
        {
            if (hist[i] > hist[peak]) peak = i;
        }

        if (hist[peak] == 0) return false;
        var baseHue = peak * 10 + 5.0;

        var minX = w;
        var minY = h;
        var maxX = -1;
        var maxY = -1;
        for (var yy = 0; yy < h; yy++)
        {
            for (var xx = 0; xx < w; xx++)
            {
                var idx = (yy * w + xx) * 3;
                if (bytes[idx + 2] < 40) continue; // 太暗的（边框阴影）跳过
                var sat = (double)bytes[idx + 1];
                var hue = bytes[idx] * 2.0;
                var diff = Math.Abs(hue - baseHue);
                if (diff > 180) diff = 360 - diff;
                if (diff <= 40 && sat >= 64) continue;

                if (xx < minX) minX = xx;
                if (yy < minY) minY = yy;
                if (xx > maxX) maxX = xx;
                if (yy > maxY) maxY = yy;
            }
        }

        if (maxX - minX < 16 || maxY - minY < 16) return false;

        using var sub = new Mat(crop, new Rect(minX, minY, maxX - minX + 1, maxY - minY + 1)).Clone();
        patch = new Mat();
        Cv2.Resize(sub, patch, new Size(PatchSize, PatchSize), 0, 0, InterpolationFlags.Area);
        return true;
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
                    Mat bgr;
                    Mat mask;
                    if (src.Channels() == 4)
                    {
                        bgr = new Mat();
                        Cv2.CvtColor(src, bgr, ColorConversionCodes.BGRA2BGR);
                        mask = new Mat();
                        Cv2.ExtractChannel(src, mask, 3);
                        Cv2.Threshold(mask, mask, 40, 255, ThresholdTypes.Binary);
                    }
                    else
                    {
                        bgr = src.Clone();
                        mask = new Mat(bgr.Rows, bgr.Cols, MatType.CV_8UC1, Scalar.White);
                    }

                    // 图标也按「图案外接框」归一化，和格子侧对齐
                    var bbox = Cv2.BoundingRect(mask);
                    if (bbox.Width >= 8 && bbox.Height >= 8
                        && bbox.X >= 0 && bbox.Y >= 0
                        && bbox.X + bbox.Width <= bgr.Cols && bbox.Y + bbox.Height <= bgr.Rows)
                    {
                        using var sub = new Mat(bgr, bbox).Clone();
                        var patch = new Mat();
                        Cv2.Resize(sub, patch, new Size(PatchSize, PatchSize), 0, 0, InterpolationFlags.Area);
                        result = new IconData(patch, hash);
                    }

                    bgr.Dispose();
                    mask.Dispose();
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
