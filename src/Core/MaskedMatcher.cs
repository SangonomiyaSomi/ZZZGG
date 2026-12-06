using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using DukeApp.Services;
using OpenCvSharp;

namespace DukeApp.Core;

/// <summary>
/// 用图标原图的 alpha 掩码在格子里做多尺度模板匹配，完全不依赖「底色色相抠图」。
/// 图标是游戏资源，和格子里画的图案是同一张图缩放后贴上去的，所以带掩码的像素差很准；
/// 对「金色底 + 金色图案」这类老算法抠不出图案的格子尤其有效。
/// </summary>
public static class MaskedMatcher
{
    /// <summary>单个候选的匹配结果。Blend 是最终排序/判定用的融合分。</summary>
    public readonly record struct MatchScore(double Sim, double Ccorr, double Ncc, double Hist, double Scale, Point Loc)
    {
        public double Blend => 0.40 * Sim + 0.30 * Math.Max(Ncc, 0) + 0.30 * Hist;
    }

    private sealed record Icon(Mat Bgr, Mat Mask, Rect Bbox);

    // 并行匹配时多个格子可能同时取同一个图标，用 ConcurrentDictionary 保证只加载一次。
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, Icon?> Cache = new();

    private static readonly double[] Scales =
        { 0.35, 0.40, 0.45, 0.50, 0.55, 0.60, 0.65, 0.70, 0.75, 0.80, 0.85, 0.90, 0.95, 1.00 };

    private static readonly double[] AnchorScales =
        { 0.62, 0.66, 0.70, 0.74, 0.78, 0.82, 0.86, 0.90, 0.95, 1.00, 1.05 };

    /// <summary>按融合分降序返回全部候选的匹配结果。</summary>
    public static List<(Item Item, MatchScore Score)> Rank(Mat bgr, Rect cell, IReadOnlyList<Item> candidates)
    {
        var output = new List<(Item, MatchScore)>();
        var rect = ClampRect(cell, bgr);
        if (rect.Width < 16 || rect.Height < 16) return output;
        using var cellMat = new Mat(bgr, rect).Clone();
        var longSide = Math.Max(rect.Width, rect.Height);

        // 一局结算要认二三十个格子，每个候选又要跑十几个尺度；候选之间完全独立，并行能省一大截等待时间。
        var scored = new (Item Item, MatchScore Score)[candidates.Count];
        Parallel.For(0, candidates.Count, i =>
        {
            var icon = LoadIcon(candidates[i]);
            scored[i] = icon is null
                ? (candidates[i], new MatchScore(double.NegativeInfinity, 0, 0, 0, 0, new Point()))
                : (candidates[i], ComputeBest(icon, cellMat, longSide));
        });
        foreach (var (item, m) in scored)
            if (!double.IsNegativeInfinity(m.Sim)) output.Add((item, m));

        output.Sort((a, b) => b.Item2.Blend.CompareTo(a.Item2.Blend));
        return output;
    }

    /// <summary>
    /// 识别一个格子。Blend 分数足够高时直接给名字；中等分数给「名字?」提示；太低返回空。
    /// 候选池很小时（<=10）误判概率低，阈值放宽，避免「明明认对了却打问号」。
    /// </summary>
    public static (Item? Item, double Score, string? Hint) Match(Mat bgr, Rect cell, IReadOnlyList<Item> candidates)
    {
        var ranked = Rank(bgr, cell, candidates);
        if (ranked.Count == 0) return (null, 0, null);

        var top = ranked[0];
        var blend = top.Score.Blend;
        var smallPool = candidates.Count <= 10;
        var strong = smallPool ? 0.58 : 0.74;
        var weak = smallPool ? 0.45 : 0.60;

        if (blend >= strong) return (top.Item, blend, null);
        if (blend >= weak) return (null, blend, top.Item.Name + "?");
        return (null, blend, null);
    }

    internal static MatchScore TraceOne(Mat bgr, Rect cell, Item item)
    {
        var rect = ClampRect(cell, bgr);
        using var cellMat = new Mat(bgr, rect).Clone();
        var icon = LoadIcon(item);
        if (icon is null) return new MatchScore(double.NegativeInfinity, 0, 0, 0, 0, new Point());
        return ComputeBest(icon, cellMat, Math.Max(rect.Width, rect.Height));
    }

    private static MatchScore ComputeBest(Icon icon, Mat cellMat, int longSide)
    {
        using var subBgr = new Mat(icon.Bgr, icon.Bbox).Clone();
        using var subAlpha = new Mat(icon.Mask, icon.Bbox).Clone();

        // 只用「实心」像素，剔除半透明抗锯齿边缘：边缘像素在游戏里是混过底色的，颜色必然对不上。
        using var core = new Mat();
        Cv2.Threshold(subAlpha, core, 200, 255, ThresholdTypes.Binary);

        // 图案的辨识信息集中在描边/细节上；大片与底色同色的区域（黄色卷轴贴在黄色底上）会把假匹配抬到 0.8。
        using var gray = new Mat();
        Cv2.CvtColor(subBgr, gray, ColorConversionCodes.BGR2GRAY);
        using var gx = new Mat();
        using var gy = new Mat();
        Cv2.Sobel(gray, gx, MatType.CV_32F, 1, 0, 3);
        Cv2.Sobel(gray, gy, MatType.CV_32F, 0, 1, 3);
        using var mag = new Mat();
        Cv2.Magnitude(gx, gy, mag);
        using var edgeF = new Mat();
        Cv2.Threshold(mag, edgeF, 45, 255, ThresholdTypes.Binary);
        using var edge = new Mat();
        edgeF.ConvertTo(edge, MatType.CV_8U);
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3));
        Cv2.Dilate(edge, edge, kernel);
        // 透明边界附近 RGB 是脏的（未预乘），先腐蚀掉外圈。
        using var coreEroded = new Mat();
        Cv2.Erode(core, coreEroded, kernel);
        using var matchMask = new Mat();
        Cv2.BitwiseAnd(coreEroded, edge, matchMask);
        if (Cv2.CountNonZero(matchMask) < 0.10 * Cv2.CountNonZero(core))
            Cv2.BitwiseOr(matchMask, core, matchMask);

        var bestSim = double.NegativeInfinity;
        var bestCcorr = double.NegativeInfinity;
        var bestNcc = double.NegativeInfinity;
        var bestHist = 0.0;
        var bestScale = 0.0;
        var bestLoc = new Point();

        var area = cellMat.Cols * cellMat.Rows;

        void Try(int tw, int th, double tag)
        {
            if (tw < 10 || th < 10 || tw > cellMat.Cols || th > cellMat.Rows) return;

            using var templ = new Mat();
            using var mask = new Mat();
            Cv2.Resize(subBgr, templ, new Size(tw, th), 0, 0, InterpolationFlags.Area);
            Cv2.Resize(matchMask, mask, new Size(tw, th), 0, 0, InterpolationFlags.Nearest);
            if (Cv2.CountNonZero(mask) < 80) return;

            using var sq = new Mat();
            try { Cv2.MatchTemplate(cellMat, templ, sq, TemplateMatchModes.SqDiff, mask); }
            catch (OpenCVException) { return; }
            if (sq.Empty()) return;
            Cv2.MinMaxLoc(sq, out var minSq, out _, out var minLoc, out _);

            var maskPixels = Cv2.CountNonZero(mask);
            var rmse = Math.Sqrt(minSq / (maskPixels * 3.0)) / 255.0;
            var sim = 1.0 - rmse;
            if (sim <= bestSim) return;

            bestSim = sim;
            bestScale = tag;
            bestLoc = minLoc;

            using var patch = new Mat(cellMat, new Rect(minLoc.X, minLoc.Y, tw, th));
            bestNcc = MaskedNcc(patch, templ, mask);
            bestHist = HueHistSim(patch, templ, mask);

            using var cc = new Mat();
            try
            {
                Cv2.MatchTemplate(cellMat, templ, cc, TemplateMatchModes.CCorrNormed, mask);
                Cv2.MinMaxLoc(cc, out _, out var ccv, out _, out _);
                bestCcorr = ccv;
            }
            catch (OpenCVException) { bestCcorr = 0; }
        }

        foreach (var k in Scales)
        {
            // 常规路径：图标保持原比例（等比），只改变整体大小。
            var ratio = (double)icon.Bbox.Width / icon.Bbox.Height;
            int tw, th;
            if (icon.Bbox.Width >= icon.Bbox.Height)
            {
                tw = (int)Math.Round(longSide * k);
                th = (int)Math.Round(tw / ratio);
            }
            else
            {
                th = (int)Math.Round(longSide * k);
                tw = (int)Math.Round(th * ratio);
            }
            tw = Math.Min(tw, cellMat.Cols);
            th = Math.Min(th, cellMat.Rows);
            // 小模板在平坦底色上永远能拿高分，把面积明显偏小的尺度直接排除。
            if (tw * th < 0.15 * area) continue;
            Try(tw, th, k);
        }

        // 窄格子（1x2）里游戏会把方形图标纵向拉伸，等比缩放对不上；
        // 用「前景包围盒」当锚点，允许各向异性缩放。
        if (ForegroundBox(cellMat) is { } anchor)
            foreach (var f in AnchorScales)
            {
                var aw = (int)Math.Round(anchor.Width * f);
                var ah = (int)Math.Round(anchor.Height * f);
                if (aw * ah < 0.25 * area) continue;
                Try(aw, ah, 100 + f);
            }

        return new MatchScore(bestSim, bestCcorr, bestNcc, bestHist, bestScale, bestLoc);
    }

    /// <summary>格子四角底色之外、与底色差异明显的像素包围盒（中心区域，排除格线与边框）。</summary>
    internal static Rect? ForegroundBox(Mat cell)
    {
        int w = cell.Cols, h = cell.Rows;
        if (w < 20 || h < 20) return null;
        var sw = Math.Max(2, w / 8);
        var sh = Math.Max(2, h / 8);
        var bs = new List<int>();
        var gs = new List<int>();
        var rs = new List<int>();
        foreach (var (ox, oy) in new[] { (0, 0), (w - sw, 0), (0, h - sh), (w - sw, h - sh) })
            for (var y = oy; y < oy + sh; y++)
                for (var x = ox; x < ox + sw; x++)
                {
                    var p = cell.At<Vec3b>(y, x);
                    bs.Add(p.Item0);
                    gs.Add(p.Item1);
                    rs.Add(p.Item2);
                }
        if (bs.Count == 0) return null;
        bs.Sort();
        gs.Sort();
        rs.Sort();
        var mb = bs[bs.Count / 2];
        var mg = gs[gs.Count / 2];
        var mr = rs[rs.Count / 2];

        int x0 = w, y0 = h, x1 = -1, y1 = -1;
        for (var y = h / 8; y < h - h / 8; y++)
            for (var x = w / 8; x < w - w / 8; x++)
            {
                var p = cell.At<Vec3b>(y, x);
                var d = Math.Abs(p.Item0 - mb) + Math.Abs(p.Item1 - mg) + Math.Abs(p.Item2 - mr);
                if (d <= 60) continue;
                if (x < x0) x0 = x;
                if (x > x1) x1 = x;
                if (y < y0) y0 = y;
                if (y > y1) y1 = y;
            }
        if (x1 < 0) return null;
        var bw = x1 - x0 + 1;
        var bh = y1 - y0 + 1;
        var ratio = (double)(bw * bh) / (w * h);
        if (ratio < 0.08 || ratio > 0.85) return null;
        return new Rect(x0, y0, bw, bh);
    }

    private static double HueHistSim(Mat a, Mat b, Mat m)
    {
        if (a.Size() != b.Size() || m.Size() != a.Size()) return 0;
        using var ha = new Mat();
        using var hb = new Mat();
        using var hsvA = new Mat();
        using var hsvB = new Mat();
        try
        {
            Cv2.CvtColor(a, hsvA, ColorConversionCodes.BGR2HSV);
            Cv2.CvtColor(b, hsvB, ColorConversionCodes.BGR2HSV);
            var channels = new[] { 0 };
            var histSize = new[] { 30 };
            var ranges = new[] { new Rangef(0, 180) };
            Cv2.CalcHist(new[] { hsvA }, channels, m, ha, 1, histSize, ranges);
            Cv2.CalcHist(new[] { hsvB }, channels, m, hb, 1, histSize, ranges);
            Cv2.Normalize(ha, ha);
            Cv2.Normalize(hb, hb);
            return 1.0 - Cv2.CompareHist(ha, hb, HistCompMethods.Bhattacharyya);
        }
        catch (OpenCVException) { return 0; }
    }

    private static double MaskedNcc(Mat a, Mat b, Mat m)
    {
        if (a.Size() != b.Size()) return -1;
        double sa = 0, sb = 0, saa = 0, sbb = 0, sab = 0;
        long n = 0;
        for (var y = 0; y < a.Rows; y++)
            for (var x = 0; x < a.Cols; x++)
            {
                if (m.At<byte>(y, x) <= 127) continue;
                var pa = a.At<Vec3b>(y, x);
                var pb = b.At<Vec3b>(y, x);
                for (var c = 0; c < 3; c++)
                {
                    double va = pa[c], vb = pb[c];
                    sa += va; sb += vb; saa += va * va; sbb += vb * vb; sab += va * vb; n++;
                }
            }
        if (n < 16) return -1;
        var cov = sab - sa * sb / n;
        var va2 = saa - sa * sa / n;
        var vb2 = sbb - sb * sb / n;
        if (va2 <= 1e-9 || vb2 <= 1e-9) return -1;
        return cov / Math.Sqrt(va2 * vb2);
    }

    private static Rect ClampRect(Rect r, Mat img)
    {
        var x = Math.Clamp(r.X, 0, img.Cols - 1);
        var y = Math.Clamp(r.Y, 0, img.Rows - 1);
        var w = Math.Clamp(r.Width, 1, img.Cols - x);
        var h = Math.Clamp(r.Height, 1, img.Rows - y);
        return new Rect(x, y, w, h);
    }

    private static Icon? LoadIcon(Item item) => Cache.GetOrAdd(item.AuctionId, _ => DecodeIcon(item));

    private static Icon? DecodeIcon(Item item)
    {
        Icon? result = null;
        try
        {
            var file = Path.Combine(AppPaths.ImageDir, item.ImageFile);
            if (!string.IsNullOrWhiteSpace(item.ImageFile) && File.Exists(file))
            {
                using var src = Cv2.ImDecode(File.ReadAllBytes(file), ImreadModes.Unchanged);
                if (!src.Empty() && src.Channels() == 4)
                {
                    var bgr = new Mat();
                    Cv2.CvtColor(src, bgr, ColorConversionCodes.BGRA2BGR);
                    var mask = new Mat();
                    Cv2.ExtractChannel(src, mask, 3);
                    Cv2.Threshold(mask, mask, 40, 255, ThresholdTypes.Binary);
                    var bbox = Cv2.BoundingRect(mask);
                    if (bbox.Width >= 8 && bbox.Height >= 8) result = new Icon(bgr, mask, bbox);
                    else { bgr.Dispose(); mask.Dispose(); }
                }
            }
        }
        catch { result = null; }
        return result;
    }
}
