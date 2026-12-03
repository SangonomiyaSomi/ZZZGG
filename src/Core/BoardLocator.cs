using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using OpenCvSharp;

namespace DukeApp.Core;

/// <summary>
/// 从截图里定位 12×10 板面网格。
/// 不依赖固定像素：先用饱和度找彩色块，再把它们的左/上边界聚类，
/// 用「坐标都贴同一晶格」反解格距与原点。截图分辨率、窗口位置变了都能用。
/// </summary>
public static class BoardLocator
{
    /// <summary>搜索区域（相对整幅截图的中心点比例）。</summary>
    public readonly record struct Roi(double XMin, double XMax, double YMin, double YMax);

    /// <summary>局内拍卖板面在左侧。</summary>
    public static readonly Roi AuctionRoi = new(0.12, 0.44, 0.12, 0.95);

    /// <summary>结算界面右侧的完整藏品阵列。</summary>
    public static readonly Roi SettlementRoi = new(0.38, 0.90, 0.18, 0.92);

    private const double MinCellPx = 40;
    private const double MaxCellPx = 520;

    private readonly record struct Rect(double X, double Y, double W, double H);

    public static Grid? FindGrid(Mat bgr, int cols = 12, int rows = 10, Roi? roi = null)
    {
        var region = roi ?? AuctionRoi;
        int h = bgr.Rows, w = bgr.Cols;
        var (sat, val) = HsvSatVal(bgr);

        using var mask = new Mat(h, w, MatType.CV_8UC1);
        for (int i = 0; i < sat.Length; i++)
        {
            var on = sat[i] > 0.30 ? 255 : 0;
            if (val[i] <= 0.18) on = 0;
            Marshal.WriteByte(mask.Data, i, (byte)on);
        }
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3));
        Cv2.MorphologyEx(mask, mask, MorphTypes.Open, kernel);

        var rects = new List<Rect>();
        using var stats = new Mat();
        using var centroids = new Mat();
        using var labels = new Mat();
        var n = Cv2.ConnectedComponentsWithStats(mask, labels, stats, centroids,
            PixelConnectivity.Connectivity8);
        for (int i = 1; i < n; i++)
        {
            int x = stats.At<int>(i, 0), y = stats.At<int>(i, 1);
            int cw = stats.At<int>(i, 2), ch = stats.At<int>(i, 3), area = stats.At<int>(i, 4);
            if (area < 1500) continue;
            if (!(MinCellPx <= cw && cw <= MaxCellPx && MinCellPx <= ch && ch <= MaxCellPx)) continue;
            var cx = (x + cw / 2.0) / w;
            var cy = (y + ch / 2.0) / h;
            if (!(region.XMin <= cx && cx <= region.XMax && region.YMin <= cy && cy <= region.YMax)) continue;
            rects.Add(new Rect(x, y, cw, ch));
        }

        if (rects.Count < 3) return null;

        // 剔除尺寸不是「1 格整数倍」的干扰块（玩家头像、UI 高亮等）。
        // unit 不能直接取最小宽度：结算界面里混着 DEBUFF 标签之类的小图标（50px），
        // 会把真实格宽（72px）判成 1.44 倍而全部丢掉。改成「出现次数够多的最窄宽度」。
        var unit = EstimateUnit(rects);
        if (unit <= 0) return null;

        bool IsCell(Rect r)
        {
            var rc = Math.Round(r.W / unit);
            var rr = Math.Round(r.H / unit);
            return Math.Abs(r.W / unit - rc) < 0.12
                && Math.Abs(r.H / unit - rr) < 0.12
                && rc >= 1 && rc <= 6 && rr >= 1 && rr <= 6;
        }

        rects = rects.Where(IsCell).ToList();
        if (rects.Count < 3) return null;

        var lefts = rects.Select(r => r.X).ToArray();
        var tops = rects.Select(r => r.Y).ToArray();

        var pmin = Math.Max(unit * 0.995, 20.0);
        var pmax = unit * 1.14;

        var cl = Cluster1D(lefts);
        var ct = Cluster1D(tops);
        var pCol = FitPitch(cl, pmin, pmax);
        var pRow = FitPitch(ct, pmin, pmax);
        if (pCol <= 0 || pRow <= 0) return null;

        var maxRight = rects.Max(r => r.X + r.W);
        var maxBottom = rects.Max(r => r.Y + r.H);
        var x0 = ChooseOrigin(cl, maxRight, pCol, cols);
        var y0 = ChooseOrigin(ct, maxBottom, pRow, rows);

        return new Grid { X0 = x0, Y0 = y0, PitchX = pCol, PitchY = pRow, Cols = cols, Rows = rows };
    }

    /// <summary>猜单格像素宽：把宽度按 1.5px 聚类，取「出现至少 2 次且不少于总数 10%」的最窄一簇。</summary>
    private static double EstimateUnit(List<Rect> rects)
    {
        if (rects.Count == 0) return 0;
        var widths = rects.Select(r => (double)r.W).OrderBy(v => v).ToArray();

        var groups = new List<(double Sum, int Count)>();
        double start = widths[0];
        double sum = widths[0];
        int count = 1;
        for (int i = 1; i < widths.Length; i++)
        {
            if (widths[i] - start <= 1.5)
            {
                sum += widths[i];
                count++;
            }
            else
            {
                groups.Add((sum, count));
                start = widths[i];
                sum = widths[i];
                count = 1;
            }
        }
        groups.Add((sum, count));

        var threshold = Math.Max(2, rects.Count * 0.10);
        var reliable = groups.Where(g => g.Count >= threshold)
            .Select(g => g.Sum / g.Count)
            .OrderBy(v => v)
            .ToList();
        return reliable.Count > 0 ? reliable[0] : widths[0];
    }

    private static double[] Cluster1D(double[] values, double tol = 2.5)
    {
        if (values.Length == 0) return Array.Empty<double>();
        var sorted = values.OrderBy(v => v).ToArray();
        var groups = new List<List<double>> { new() { sorted[0] } };
        for (int i = 1; i < sorted.Length; i++)
        {
            if (sorted[i] - groups[^1][^1] <= tol) groups[^1].Add(sorted[i]);
            else groups.Add(new List<double> { sorted[i] });
        }
        return groups.Select(g => g.Average()).ToArray();
    }

    /// <summary>相位一致性判据：坐标贴同一晶格时 exp(i·2π·x/p) 的模长接近 1。</summary>
    private static double FitPitch(double[] centers, double pmin, double pmax)
    {
        double bestP = 0, bestScore = double.MaxValue;
        for (var p = pmin; p < pmax; p += 0.01)
        {
            double re = 0, im = 0;
            foreach (var x in centers)
            {
                var ang = 2 * Math.PI * x / p;
                re += Math.Cos(ang);
                im += Math.Sin(ang);
            }
            var z = Math.Sqrt(re * re + im * im) / centers.Length;
            var score = 1.0 - z;
            if (score < bestScore) { bestScore = score; bestP = p; }
        }
        return bestP;
    }

    /// <summary>晶格相位（圆均值），范围 [0, pitch)。</summary>
    private static double FitOffset(double[] centers, double pitch)
    {
        double re = 0, im = 0;
        foreach (var x in centers)
        {
            var ang = 2 * Math.PI * x / pitch;
            re += Math.Cos(ang);
            im += Math.Sin(ang);
        }
        var phase = Math.Atan2(im, re);          // [-π, π]
        if (phase < 0) phase += 2 * Math.PI;
        return phase / (2 * Math.PI) * pitch;
    }

    /// <summary>板面恰好容纳 count 格且包住所有观测；取最贴近观测最小值的晶格点。</summary>
    private static double ChooseOrigin(double[] centers, double maxEdge, double pitch, int count)
    {
        var off = FitOffset(centers, pitch);
        var lo = centers.Min();
        var k = (int)Math.Round((lo - off) / pitch);
        var baseV = off + k * pitch;
        if (baseV > lo + 1.0) baseV -= pitch;

        var candidates = new List<double>();
        for (int j = 0; j < count; j++) candidates.Add(baseV - j * pitch);
        var valid = candidates.Where(c => c <= lo + 1.0 && c + count * pitch >= maxEdge - 2.0).ToList();
        return valid.Count > 0 ? valid.Max() : baseV;
    }

    /// <summary>调试用：报告候选块在各过滤阶段的通过数量。</summary>
    public static string Diagnose(Mat bgr, Roi? roi = null)
    {
        var region = roi ?? AuctionRoi;
        int h = bgr.Rows, w = bgr.Cols;
        var (sat, val) = HsvSatVal(bgr);

        using var mask = new Mat(h, w, MatType.CV_8UC1);
        for (int i = 0; i < sat.Length; i++)
        {
            var on = sat[i] > 0.30 ? 255 : 0;
            if (val[i] <= 0.18) on = 0;
            Marshal.WriteByte(mask.Data, i, (byte)on);
        }
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3));
        Cv2.MorphologyEx(mask, mask, MorphTypes.Open, kernel);

        var raw = new List<Rect>();
        using var stats = new Mat();
        using var centroids = new Mat();
        using var labels = new Mat();
        var n = Cv2.ConnectedComponentsWithStats(mask, labels, stats, centroids,
            PixelConnectivity.Connectivity8);
        for (int i = 1; i < n; i++)
        {
            int x = stats.At<int>(i, 0), y = stats.At<int>(i, 1);
            int cw = stats.At<int>(i, 2), ch = stats.At<int>(i, 3), area = stats.At<int>(i, 4);
            if (area < 1500) continue;
            raw.Add(new Rect(x, y, cw, ch));
        }

        var inRoi = raw.Where(r =>
        {
            var cx = (r.X + r.W / 2.0) / w;
            var cy = (r.Y + r.H / 2.0) / h;
            return region.XMin <= cx && cx <= region.XMax && region.YMin <= cy && cy <= region.YMax;
        }).ToList();

        var sized = inRoi.Where(r => MinCellPx <= r.W && r.W <= MaxCellPx
                                  && MinCellPx <= r.H && r.H <= MaxCellPx).ToList();

        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"块(面积>=1500)={raw.Count}  落在ROI={inRoi.Count}  尺寸合格={sized.Count}");
        if (sized.Count > 0)
        {
            var minW = sized.Min(r => r.W);
            sb.AppendLine($"最小块宽={minW}");
            foreach (var r in sized.OrderBy(r => r.Y).ThenBy(r => r.X).Take(30))
                sb.AppendLine($"  x={r.X} y={r.Y} w={r.W} h={r.H}");
        }
        return sb.ToString();
    }

    /// <summary>一次算出 H(0~360)、S、V 三个 0~1 通道（行优先，长度 = w*h）。</summary>
    internal static (float[] Hue, float[] Sat, float[] Val) HsvChannels(Mat bgr)
    {
        using var hsv = new Mat();
        Cv2.CvtColor(bgr, hsv, ColorConversionCodes.BGR2HSV);
        Mat src = hsv;
        Mat? clone = null;
        if (!hsv.IsContinuous())
        {
            clone = hsv.Clone();
            src = clone;
        }
        var total = (int)(src.Total() * src.ElemSize());
        var buf = new byte[total];
        Marshal.Copy(src.Data, buf, 0, total);
        clone?.Dispose();

        var count = total / 3;
        var hue = new float[count];
        var sat = new float[count];
        var val = new float[count];
        for (int i = 0; i < count; i++)
        {
            hue[i] = buf[i * 3] * 2f;           // OpenCV H: 0~180 → 0~360
            sat[i] = buf[i * 3 + 1] / 255f;
            val[i] = buf[i * 3 + 2] / 255f;
        }
        return (hue, sat, val);
    }

    internal static (float[] Sat, float[] Val) HsvSatVal(Mat bgr)
    {
        var (_, s, v) = HsvChannels(bgr);
        return (s, v);
    }
}

