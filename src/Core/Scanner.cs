using System;
using System.Collections.Generic;
using System.Linq;
using OpenCvSharp;

namespace DukeApp.Core;

public sealed class ScanResult
{
    public required BoardResult Board { get; init; }
    public required List<Estimate> Estimates { get; init; }
    public double Expected { get; init; }
    public double Conservative { get; init; }
    public double BidCap { get; init; }

    /// <summary>用的还是均匀分布（爆率没录）时为 true。</summary>
    public bool Uniform { get; init; }

    /// <summary>候选已经收敛到只剩一件的格子数（游戏里点筛选只剩一项那种）。</summary>
    public int KnownCount { get; init; }

    /// <summary>这块板是局内拍卖界面还是结算界面。</summary>
    public BoardKind Kind { get; init; } = BoardKind.Auction;

    /// <summary>识别结果的指纹，用于判断画面是否变化。</summary>
    public string Signature { get; init; } = "";
}

public enum BoardKind
{
    /// <summary>局内拍卖：板面在左侧，右侧是线索面板。</summary>
    Auction,

    /// <summary>结算界面：右侧整块藏品阵列。</summary>
    Settlement,
}

/// <summary>截图 → 板面识别 → 估值。对应 Python 版 app/live.py 的 read_board。</summary>
public static class Scanner
{
    public static ScanResult? ReadBoard(
        Mat bgr,
        IReadOnlyList<Item> pool,
        Dictionary<string, double> qualityHues,
        int minItems = 8,
        IReadOnlyDictionary<string, double>? valueScale = null)
    {
        var auction = TryRead(bgr, pool, qualityHues, BoardLocator.AuctionRoi, minItems, BoardKind.Auction, valueScale);
        if (auction is not null) return auction;

        return TryRead(bgr, pool, qualityHues, BoardLocator.SettlementRoi, 12, BoardKind.Settlement, valueScale);
    }

    private static ScanResult? TryRead(
        Mat bgr,
        IReadOnlyList<Item> pool,
        Dictionary<string, double> qualityHues,
        BoardLocator.Roi roi,
        int minItems,
        BoardKind kind,
        IReadOnlyDictionary<string, double>? valueScale)
    {
        var grid = BoardLocator.FindGrid(bgr, 12, 10, roi);
        if (grid is null) return null;

        // 局内板面宽度大约占画面 30%~75%；结算界面不受这条约束
        if (kind == BoardKind.Auction)
        {
            var boardRatio = grid.PitchX * grid.Cols / bgr.Cols;
            if (boardRatio < 0.30 || boardRatio > 0.75) return null;
        }

        if (kind == BoardKind.Settlement)
        {
            // 结算阵列是居中的（左边界 ~0.46W），局内板面贴左（~0.14W）。
            // 这两条一起把「局内某帧定位失败、结果抓到右半块板面」挡在外面。
            if (grid.X0 < bgr.Cols * 0.43) return null;

            var rightEdge = grid.X0 + grid.PitchX * grid.Cols;
            if (rightEdge < bgr.Cols * 0.70) return null;

            // 板宽也是死数：结算约 0.32W，局内约 0.42W
            var boardWidth = grid.PitchX * grid.Cols;
            if (boardWidth < bgr.Cols * 0.25 || boardWidth > bgr.Cols * 0.40) return null;
        }

        // 板面必须完整落在画面内：四周被裁掉一半的截图识别出来的格子是错的，宁可不用
        if (!IsComplete(grid, bgr.Cols, bgr.Rows)) return null;

        // 回合过场会盖一条横跨全屏的金色横幅，把棋盘遮掉一半，这时板面根本不是完整的
        if (HasFullWidthBanner(bgr)) return null;

        var board = TileAnalyzer.Analyze(bgr, grid, qualityHues, kind == BoardKind.Settlement);
        if (board.Items.Count < minItems) return null;

        // 结算界面每件都是彩色完整图，趁这个机会把「具体是哪一件」认出来，
        // 这是拿到单件级数据的唯一入口（局内只有白剪影，认不出）。
        if (kind == BoardKind.Settlement)
        {
            RecognizeItems(bgr, board, pool);
            PatchUncoveredCells(bgr, board, qualityHues);
        }

        // 画面必须真的是「一整个盲盒」：
        // ① 游戏里最大藏品是 3×4，出现 5 格以上的块，说明把横幅/光效当成藏品了；
        if (board.Items.Any(i => i.SpanCols > 4 || i.SpanRows > 4)) return null;
        // ② 一局 19~25 件；同色块边界淡时会被切碎（实测有一局切成 41 块），
        //    所以放到 60——再高就是误检了（曾经出现过上千块）。
        if (board.Items.Count > 60) return null;
        // ③ 已识别块占板面的比例：满铺的一局能到 0.95 左右，被横幅遮住才会掉到 0.2 以下。
        var covered = board.Items.Sum(i => i.AreaCells) / (double)(grid.Cols * grid.Rows);
        if (covered < 0.20 || covered > 0.98) return null;

        var estimates = board.Items
            .Select(item => Valuation.EstimateFor(pool.ToList(), ToObservation(item), valueScale))
            .ToList();

        var (expected, conservative, bidCap) = Valuation.Advice(estimates);

        return new ScanResult
        {
            Board = board,
            Estimates = estimates,
            Expected = expected,
            Conservative = conservative,
            BidCap = bidCap,
            Uniform = Valuation.CountUniform(estimates) == estimates.Count,
            KnownCount = estimates.Count(e => e.Only is not null),
            Kind = kind,
            Signature = MakeSignature(board),
        };
    }

    /// <summary>12×10 网格是否完整可见（留 3px 容差）。</summary>
    private static bool IsComplete(Grid grid, int width, int height)
    {
        const double tolerance = 3.0;
        var right = grid.X0 + grid.PitchX * grid.Cols;
        var bottom = grid.Y0 + grid.PitchY * grid.Rows;

        // 网格是方的：横纵 pitch 差太多说明拟合到了别的图案
        if (grid.PitchY <= 0 || Math.Abs(grid.PitchX / grid.PitchY - 1.0) > 0.25) return false;

        return grid.X0 >= -tolerance
               && grid.Y0 >= -tolerance
               && right <= width + tolerance
               && bottom <= height + tolerance;
    }

    /// <summary>画面上半部是否有横跨 60% 以上宽度的高饱和条带（回合过场的金色横幅）。</summary>
    public static bool HasFullWidthBanner(Mat bgr)
    {
        var y0 = (int)(bgr.Rows * 0.28);
        var y1 = (int)(bgr.Rows * 0.48);
        var step = 4;
        var need = bgr.Cols * 0.6 / step;

        for (var y = y0; y < y1; y += 6)
        {
            var run = 0;
            for (var x = 0; x < bgr.Cols; x += step)
            {
                var px = bgr.At<Vec3b>(y, x);
                float b = px.Item0 / 255f, g = px.Item1 / 255f, r = px.Item2 / 255f;
                var max = Math.Max(b, Math.Max(g, r));
                var min = Math.Min(b, Math.Min(g, r));
                var sat = max <= 0.001f ? 0f : (max - min) / max;
                if (sat > 0.30f && max > 0.45f)
                {
                    if (++run >= need) return true;
                }
                else
                {
                    run = 0;
                }
            }
        }

        return false;
    }

    /// <summary>结算界面：统计各品质件数与总占格，用于修正概率。</summary>
    public static (Dictionary<string, int> Counts, int Cells, int Items) Summarize(BoardResult board)
    {
        var counts = new Dictionary<string, int>();
        foreach (var q in ProbabilityQualityOrder) counts[q] = 0;

        var cells = 0;
        var items = 0;
        foreach (var item in board.Items)
        {
            cells += item.AreaCells;
            items += 1;
            if (item.Quality is not null && counts.ContainsKey(item.Quality))
                counts[item.Quality] += 1;
        }
        return (counts, cells, items);
    }

    private static readonly string[] ProbabilityQualityOrder = { "C", "B", "A", "S", "Z" };

    public static Observation ToObservation(PlacedItem item) => new()
    {
        Quality = item.Quality,
        Category = item.Type,
        Width = item.OutlineKnown ? item.SpanCols : null,
        Height = item.OutlineKnown ? item.SpanRows : null,
        Note = item.Quality is null
            ? (item.OutlineKnown ? "品质?" : "品质/轮廓?")
            : (item.OutlineKnown ? "" : "轮廓?"),
    };

    /// <summary>
    /// 结算界面逐块做图案匹配。候选池先用「品质 + 轮廓」筛（结算时这两项一定已知），
    /// 通常只剩 2~5 件，比对的代价很小。
    /// </summary>
    /// <summary>
    /// 结算界面所有藏品都是完整显示的，不该有「没被任何块覆盖」的格子。
    /// 出现这种格子说明连通域把它并进了别的块、或尺寸没过 unit 校验，
    /// 用这一格自己的中心色补一个 1×1，避免它被当成「未揭示」。
    /// </summary>
    private static void PatchUncoveredCells(
        Mat bgr, BoardResult board, Dictionary<string, double> qualityHues)
    {
        var covered = new bool[BoardLayout.Rows, BoardLayout.Cols];
        foreach (var item in board.Items)
        {
            for (var r = item.Row; r < item.Row + item.SpanRows; r++)
                for (var c = item.Col; c < item.Col + item.SpanCols; c++)
                    if (r >= 0 && r < BoardLayout.Rows && c >= 0 && c < BoardLayout.Cols)
                        covered[r, c] = true;
        }

        using var hsv = new Mat();
        Cv2.CvtColor(bgr, hsv, ColorConversionCodes.BGR2HSV);
        var grid = board.Grid;

        for (var r = 0; r < BoardLayout.Rows; r++)
            for (var c = 0; c < BoardLayout.Cols; c++)
            {
                if (covered[r, c]) continue;
                var cx = (int)(grid.X0 + (c + 0.5) * grid.PitchX);
                var cy = (int)(grid.Y0 + (r + 0.5) * grid.PitchY);
                if (cx < 1 || cy < 1 || cx >= bgr.Cols - 1 || cy >= bgr.Rows - 1) continue;

                var px = hsv.At<Vec3b>(cy, cx);
                var sat = px.Item1 / 255.0;
                var val = px.Item2 / 255.0;
                if (sat <= 0.35 || val <= 0.25) continue;   // 黑格 / 灰块不补

                var hue = px.Item0 * 2.0;
                var quality = TileAnalyzer.MatchQuality(hue, qualityHues);
                if (quality is null) continue;

                var x = (int)(grid.X0 + c * grid.PitchX);
                var y = (int)(grid.Y0 + r * grid.PitchY);
                board.Items.Add(new PlacedItem
                {
                    Col = c,
                    Row = r,
                    SpanCols = 1,
                    SpanRows = 1,
                    Quality = quality,
                    Hue = hue,
                    OutlineKnown = true,
                    Bbox = (x, y, (int)grid.PitchX, (int)grid.PitchY),
                });
                covered[r, c] = true;
            }
    }
    public static void RecognizeItems(Mat bgr, BoardResult board, IReadOnlyList<Item> pool)
    {
        foreach (var item in board.Items)
        {
            if (item.Quality is null || !item.OutlineKnown) continue;

            var observation = ToObservation(item);
            var candidates = Valuation.ByQualityAndSize(pool.ToList(), observation);
            if (candidates.Count == 0)
            {
                // 品质或尺寸判错时严格过滤会得到空池，逐级放宽一次，避免整块识别不出来。
                candidates = Valuation.FilterCandidates(pool.ToList(), observation);
                if (candidates.Count > 60) candidates = candidates.Take(60).ToList();
            }
            if (candidates.Count == 0) continue;

            var bbox = item.Bbox;
            var match = MaskedMatcher.Match(bgr, new Rect(bbox.X, bbox.Y, bbox.W, bbox.H), candidates);
            item.ItemScore = match.Score;
            if (match.Item is { } found)
            {
                item.ItemId = found.AuctionId;
                item.ItemName = found.Name;
            }
            else if (match.Hint is { } hint)
            {
                item.ItemName = hint;
            }
        }
    }

    private static string MakeSignature(BoardResult board)
    {
        var parts = board.Items
            .OrderBy(i => i.Row).ThenBy(i => i.Col)
            .Select(i => $"{i.Col},{i.Row},{i.SpanCols},{i.SpanRows},{i.Quality ?? "?"},{(i.OutlineKnown ? 1 : 0)}");
        return string.Join("|", parts);
    }
}
