using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using OpenCvSharp;

namespace DukeApp.Core;

/// <summary>
/// 逐格识别：彩色块 = 已知品质；实心灰块 = 品质未知；
/// 块外框是虚线 = 轮廓未知。对应 Python 版 app/vision/tiles.py。
/// </summary>
public static class TileAnalyzer
{
    public const double HueTolerance = 25.0;
    public const int MinBlockArea = 1500;

    public static BoardResult Analyze(
        Mat bgr,
        Grid grid,
        IReadOnlyDictionary<string, double> qualityHues,
        bool loose = false)
    {
        var result = new BoardResult { Grid = grid };
        var (hue, sat, val) = BoardLocator.HsvChannels(bgr);
        int w = bgr.Cols, h = bgr.Rows;

        DetectColored(grid, qualityHues, result, hue, sat, val, w, h, loose);
        DetectGray(grid, result, sat, val, w, h);
        foreach (var item in result.Items)
        {
            item.OutlineKnown = !IsDashedBorder(val, w, h, grid, item);

            // 类型图标：形状匹配，认不出就留空
            var box = new Rect(item.Bbox.X, item.Bbox.Y, item.Bbox.W, item.Bbox.H);
            if (TypeRecognizer.Recognize(bgr, box) is { } type)
            {
                item.Type = type.Type;
                item.TypeScore = type.Score;
            }
        }
        return result;
    }

    public static double HueDistance(double a, double b)
    {
        var d = Math.Abs(a - b) % 360.0;
        return d > 180 ? 360 - d : d;
    }

    /// <summary>
    /// 格子底色的色相。只在高饱和像素里取众数——灰白的石头、白色的类型图标
    /// 会把「中位色相」整体带偏，用底色才能判对品质。
    /// </summary>
    private static double DominantHue(
        float[] hue, float[] sat, int w, int h, int x, int y, int cw, int ch)
    {
        var y2 = Math.Min(h, y + ch);
        var x2 = Math.Min(w, x + cw);

        var bins = new int[36];
        // 只在「边框那一圈」取底色：图案总画在中间，橙色卷轴、红药瓶这类
        // 大面积暖色图案会把整块的中位色相拉走，品质就判错了。
        // 边带 12%：实测收到 5% 反而让识别率从 33/34 掉到 28/34（边带太窄容易吃到抗锯齿）
        var mx = Math.Max(2, (int)(cw * 0.12));
        var my = Math.Max(2, (int)(ch * 0.12));
        for (var yy = Math.Max(0, y); yy < y2; yy++)
        {
            var onTopOrBottom = yy < y + my || yy >= y2 - my;
            for (var xx = Math.Max(0, x); xx < x2; xx++)
            {
                if (!onTopOrBottom && xx >= x + mx && xx < x2 - mx) continue;
                var i = yy * w + xx;
                if (sat[i] <= 0.35f) continue;
                var hv = hue[i];
                if (hv <= 0f || hv >= 360f) continue;
                bins[Math.Min(35, (int)(hv / 10f))]++;
            }
        }

        var best = -1;
        for (var i = 0; i < bins.Length; i++)
        {
            if (bins[i] > 0 && (best < 0 || bins[i] > bins[best])) best = i;
        }
        return best < 0 ? -1 : best * 10 + 5;
    }

    /// <summary>
    /// 四角底色：每角取 6x6（小格按 1/3 缩），同一种 10° 色相占 60% 以上才采纳，
    /// 否则返回 -1 交给边带逻辑。低饱和/灰白品质（角落没有饱和像素）同样返回 -1。
    /// </summary>
    private static double CornerHue(
        float[] hue, float[] sat, int w, int x, int y, int x2, int y2)
    {
        var box = Math.Max(3, Math.Min(6, (x2 - x) / 3));
        if (y2 - y < box || x2 - x < box) return -1;

        var bins = new int[36];
        var total = 0;

        void Sample(int sx, int sy)
        {
            for (var yy = sy; yy < sy + box; yy++)
            {
                if (yy < 0) continue;
                for (var xx = sx; xx < sx + box; xx++)
                {
                    if (xx < 0) continue;
                    var i = yy * w + xx;
                    if (sat[i] <= 0.35f) continue;
                    var hv = hue[i];
                    if (hv <= 0f || hv >= 360f) continue;
                    bins[Math.Min(35, (int)(hv / 10f))]++;
                    total++;
                }
            }
        }

        Sample(x, y);
        Sample(x2 - box, y);
        Sample(x, y2 - box);
        Sample(x2 - box, y2 - box);

        if (total < 12) return -1;
        var best = -1;
        for (var i = 0; i < bins.Length; i++)
        {
            if (bins[i] > 0 && (best < 0 || bins[i] > bins[best])) best = i;
        }
        if (best < 0 || bins[best] < total * 0.6) return -1;
        return best * 10 + 5;
    }

    public static string? MatchQuality(double hue, IReadOnlyDictionary<string, double> hues)
    {
        if (hue < 0 || hues.Count == 0) return null;
        string? best = null;
        var bestDist = double.MaxValue;
        foreach (var (code, h) in hues)
        {
            var d = HueDistance(hue, h);
            if (d < bestDist) { bestDist = d; best = code; }
        }
        return bestDist <= HueTolerance ? best : null;
    }

    /// <summary>容差内没有品质时取最近的色相。只给「补漏格」兜底用：
    /// 结算截图会被整体压暗，C 的绿底可能偏到 80°，但离任何一个品质都比别人近。</summary>
    public static string? NearestQuality(double hue, IReadOnlyDictionary<string, double> hues)
    {
        if (hue < 0 || hues.Count == 0) return null;
        string? best = null;
        var bestDist = double.MaxValue;
        foreach (var (code, h) in hues)
        {
            var d = HueDistance(hue, h);
            if (d < bestDist) { bestDist = d; best = code; }
        }
        return best;
    }

    private static void DetectColored(Grid grid, IReadOnlyDictionary<string, double> hues, BoardResult result,
        float[] hue, float[] sat, float[] val, int w, int h, bool loose)
    {
        using var mask = new Mat(h, w, MatType.CV_8UC1);
        for (int i = 0; i < sat.Length; i++)
            Marshal.WriteByte(mask.Data, i,
                (byte)(sat[i] > (loose ? 0.14 : 0.30) && val[i] > 0.18 ? 255 : 0));
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3));
        Cv2.MorphologyEx(mask, mask, MorphTypes.Open, kernel);

        using var labels = new Mat();
        using var stats = new Mat();
        using var centroids = new Mat();
        var n = Cv2.ConnectedComponentsWithStats(mask, labels, stats, centroids,
            PixelConnectivity.Connectivity8);

        // 同一个格子里常常有好几个连通域：图案和底色被黑色描边隔开，会各自成块。
        // 按面积从大到小处理，让「覆盖整个格子」的那个先占位——否则像蒲草这种图案很大、
        // 底色被切成碎片的 3×3，会先被一小块底色占成 2×2，真正的 3×3 反而因为「已被占用」被丢掉。
        var comps = new List<(int X, int Y, int W, int H, int Area)>();
        for (int i = 1; i < n; i++)
        {
            var area = stats.At<int>(i, 4);
            if (area < MinBlockArea) continue;
            comps.Add((stats.At<int>(i, 0), stats.At<int>(i, 1), stats.At<int>(i, 2), stats.At<int>(i, 3), area));
        }
        comps.Sort((a, b) => b.Area.CompareTo(a.Area));

        foreach (var (x, y, cw, ch, _) in comps)
        {
            double cx = x + cw / 2.0, cy = y + ch / 2.0;
            // 局内板面在画面左侧（中心最多到 0.66）；结算界面的藏品区在右半边，
            // 这里必须放开，否则右半边的格子全被当干扰丢掉。
            var xMax = loose ? 0.95 : 0.66;
            if (!(0.10 <= cx / w && cx / w <= xMax && 0.10 <= cy / h && cy / h <= 0.96)) continue;

            var (col, row, sc, sr) = Locate(grid, x, y, cw, ch);
            if (col < 0 || row < 0 || col + sc > grid.Cols || row + sr > grid.Rows) continue;
            if (BlockOccupied(result, col, row, sc, sr)) continue;

            // 边界吸附到格线：模板匹配要的是精确的格子范围，不是连通域的外接框
            var aligned = AlignedBox(grid, col, row, sc, sr);
            // 品质看的是格子边框那一圈的底色，不是图案本身——连通域可能整个是图案；
            // 灰白色的石头、白剪影也会把中位色相带偏，所以只在「高饱和像素」里取色相众数。
            var mh = DominantHue(hue, sat, w, h, aligned.X, aligned.Y, aligned.W, aligned.H);
            var quality = MatchQuality(mh, hues);
            // 备选品质：四角底色。边带被大图案占满时（1x1 小格最典型，如丹砂衔翎）会判错，
            // 只在主品质候选池为空时用它重试。不能反过来当主判据——历史上四角会吃到左下角
            // 的类型小图标，整批老截图识别率会崩。
            var cornerHue = CornerHue(hue, sat, w, aligned.X, aligned.Y,
                Math.Min(w, aligned.X + aligned.W), Math.Min(h, aligned.Y + aligned.H));
            var altQuality = cornerHue >= 0 ? MatchQuality(cornerHue, hues) : null;
            var item = new PlacedItem
            {
                Col = col, Row = row, SpanCols = sc, SpanRows = sr,
                Quality = quality, AltQuality = altQuality == quality ? null : altQuality,
                Hue = mh, Bbox = aligned,
            };
            MarkCells(result, col, row, sc, sr, 1);
            result.Items.Add(item);
        }
    }

    private static void DetectGray(Grid grid, BoardResult result, float[] sat, float[] val, int w, int h)
    {
        using var mask = new Mat(h, w, MatType.CV_8UC1, Scalar.Black);
        for (int i = 0; i < sat.Length; i++)
            Marshal.WriteByte(mask.Data, i,
                (byte)(sat[i] < 0.10 && val[i] > 0.30 && val[i] < 0.70 ? 255 : 0));

        // 彩色块本身可能带低饱和的高光，先把它们占的格子抹掉，免得灰块重复
        foreach (var item in result.Items)
        {
            var (x1, y1, x2, y2) = grid.CellBox(item.Col, item.Row);
            x1 = Math.Clamp(x1, 0, w); y1 = Math.Clamp(y1, 0, h);
            x2 = Math.Clamp(x2, 0, w); y2 = Math.Clamp(y2, 0, h);
            if (x2 > x1 && y2 > y1) mask[new Rect(x1, y1, x2 - x1, y2 - y1)].SetTo(Scalar.Black);
        }

        using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3));
        Cv2.MorphologyEx(mask, mask, MorphTypes.Close, kernel);
        Cv2.MorphologyEx(mask, mask, MorphTypes.Open, kernel);

        using var labels = new Mat();
        using var stats = new Mat();
        using var centroids = new Mat();
        var n = Cv2.ConnectedComponentsWithStats(mask, labels, stats, centroids,
            PixelConnectivity.Connectivity8);

        var minArea = 0.45 * grid.PitchX * grid.PitchY;
        for (int i = 1; i < n; i++)
        {
            int x = stats.At<int>(i, 0), y = stats.At<int>(i, 1);
            int cw = stats.At<int>(i, 2), ch = stats.At<int>(i, 3), area = stats.At<int>(i, 4);
            if (area < minArea) continue;

            double cx = x + cw / 2.0, cy = y + ch / 2.0;
            if (!(0.10 <= cx / w && cx / w <= 0.66 && 0.10 <= cy / h && cy / h <= 0.96)) continue;

            var (col, row, sc, sr) = Locate(grid, x, y, cw, ch);
            if (col < 0 || row < 0 || col + sc > grid.Cols || row + sr > grid.Rows) continue;
            if (BlockOccupied(result, col, row, sc, sr)) continue;

            var item = new PlacedItem
            {
                Col = col, Row = row, SpanCols = sc, SpanRows = sr,
                Quality = null, Hue = -1, Bbox = (x, y, cw, ch),
            };
            MarkCells(result, col, row, sc, sr, 2);
            result.Items.Add(item);
        }
    }

    private static (int Col, int Row, int SpanCols, int SpanRows) Locate(
        Grid grid, int x, int y, int cw, int ch)
    {
        // 四条边各自吸附到最近的格线：连通域受抗锯齿影响会外扩 1~3px，
        // 直接除 pitch 取整偶尔会多算一格，按边算再取差就稳了。
        var c0 = (int)Math.Round((x - grid.X0) / grid.PitchX);
        var c1 = (int)Math.Round((x + cw - grid.X0) / grid.PitchX);
        var r0 = (int)Math.Round((y - grid.Y0) / grid.PitchY);
        var r1 = (int)Math.Round((y + ch - grid.Y0) / grid.PitchY);

        var sc = Math.Max(1, c1 - c0);
        var sr = Math.Max(1, r1 - r0);
        return (c0, r0, sc, sr);
    }

    private static (int X, int Y, int W, int H) AlignedBox(Grid grid, int col, int row, int sc, int sr)
    {
        var (x1, y1, _, _) = grid.CellBox(col, row);
        var (_, _, x2, y2) = grid.CellBox(col + sc - 1, row + sr - 1);
        if (x2 <= x1 || y2 <= y1) return (x1, y1, Math.Max(1, x2 - x1), Math.Max(1, y2 - y1));
        return (x1, y1, x2 - x1, y2 - y1);
    }

    private static bool BlockOccupied(BoardResult result, int col, int row, int sc, int sr)
    {
        for (int r = row; r < row + sr && r < result.Grid!.Rows; r++)
            for (int c = col; c < col + sc && c < result.Grid.Cols; c++)
                if (result.Cells[r, c] != 0) return true;
        return false;
    }

    private static void MarkCells(BoardResult result, int col, int row, int sc, int sr, int value)
    {
        for (int r = row; r < row + sr; r++)
            for (int c = col; c < col + sc; c++)
                result.Cells[r, c] = value;
    }

    /// <summary>块中心区域的中位色相（环绕统计）与中位 S/V。</summary>
    private static (double Hue, double Sat, double Val) MedianHsv(
        float[] H, float[] S, float[] V, int w, int h, int x, int y, int cw, int ch)
    {
        var mx = (int)Math.Round(cw * 0.225);
        var my = (int)Math.Round(ch * 0.225);
        var x1 = Math.Clamp(x + mx, 0, w);
        var y1 = Math.Clamp(y + my, 0, h);
        var x2 = Math.Clamp(Math.Max(x1 + 1, x + cw - mx), 0, w);
        var y2 = Math.Clamp(Math.Max(y1 + 1, y + ch - my), 0, h);

        var hs = new List<double>();
        var ss = new List<double>();
        var vs = new List<double>();
        for (int yy = y1; yy < y2; yy++)
        {
            for (int xx = x1; xx < x2; xx++)
            {
                var i = yy * w + xx;
                if (S[i] > 0.20 && V[i] > 0.15)
                {
                    hs.Add(H[i]);
                    ss.Add(S[i]);
                    vs.Add(V[i]);
                }
            }
        }
        if (hs.Count == 0) return (-1, 0, 0);

        double re = 0, im = 0;
        foreach (var deg in hs)
        {
            var rad = deg / 180.0 * Math.PI;
            re += Math.Cos(rad);
            im += Math.Sin(rad);
        }
        var hue = Math.Atan2(im, re) * 180.0 / Math.PI;
        if (hue < 0) hue += 360;
        return (hue, Median(ss), Median(vs));
    }

    private static double Median(List<double> values)
    {
        var sorted = values.OrderBy(v => v).ToArray();
        var mid = sorted.Length / 2;
        return sorted.Length % 2 == 1
            ? sorted[mid]
            : (sorted[mid - 1] + sorted[mid]) / 2.0;
    }

    /// <summary>块外框是不是虚线：四条边取 3~5px 内缩处的亮度线，统计「低于均值 80% 的暗段」。</summary>
    private static bool IsDashedBorder(float[] V, int w, int h, Grid grid, PlacedItem item)
    {
        var (x1, y1, _, _) = grid.CellBox(item.Col, item.Row);
        var (_, _, x2, y2) = grid.CellBox(
            item.Col + item.SpanCols - 1, item.Row + item.SpanRows - 1);
        var bw = x2 - x1;
        var bh = y2 - y1;
        if (bw <= 0 || bh <= 0) return false;

        var mx = Math.Max(4, (int)(0.10 * bw));
        var my = Math.Max(4, (int)(0.10 * bh));

        var hits = 0;
        var bestRatio = 0.0;

        foreach (var offsets in new[] { (3, 4, 5) })
        {
            var top = EdgeRuns(V, w, h, x1 + mx, x2 - mx, y1 + offsets.Item1, horizontal: true);
            var bottom = EdgeRuns(V, w, h, x1 + mx, x2 - mx, y2 - offsets.Item1, horizontal: true);
            var left = EdgeRuns(V, w, h, y1 + my, y2 - my, x1 + offsets.Item1, horizontal: false);
            var right = EdgeRuns(V, w, h, y1 + my, y2 - my, x2 - offsets.Item1, horizontal: false);
            foreach (var (runs, ratio) in new[] { top, bottom, left, right })
            {
                if (runs >= 3 && ratio >= 0.18) hits++;
                if (ratio > bestRatio) bestRatio = ratio;
            }
        }

        return hits >= 2 || bestRatio >= 0.40;
    }

    private static (int Runs, double Ratio) EdgeRuns(
        float[] V, int w, int h, int from, int to, int fixedCoord, bool horizontal)
    {
        var line = new List<double>();
        if (horizontal)
        {
            if (fixedCoord < 0 || fixedCoord >= h) return (0, 0);
            for (int x = Math.Max(0, from); x < Math.Min(w, to); x++) line.Add(V[fixedCoord * w + x]);
        }
        else
        {
            if (fixedCoord < 0 || fixedCoord >= w) return (0, 0);
            for (int y = Math.Max(0, from); y < Math.Min(h, to); y++) line.Add(V[y * w + fixedCoord]);
        }
        if (line.Count == 0) return (0, 0);

        var mean = line.Average();
        if (mean < 0.05) return (0, 0);

        var threshold = 0.8 * mean;
        var runs = 0;
        var dark = 0;
        var previousDark = false;
        foreach (var v in line)
        {
            var isDark = v < threshold;
            if (isDark && !previousDark) runs++;
            if (isDark) dark++;
            previousDark = isDark;
        }
        return (runs, (double)dark / line.Count);
    }
}
