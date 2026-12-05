using System;
using System.Collections.Generic;
using System.Linq;
using DukeApp.Services;

namespace DukeApp.Core;

/// <summary>玩家从游戏「表格」界面抄下来的一档统计（某品质或某类型）。</summary>
public sealed class TableHint
{
    public required string Key { get; init; }
    public int? Items { get; set; }
    public long? Value { get; set; }
    public long? Cells { get; set; }
}

/// <summary>
/// 把「表格」里的件数/占格当成约束，推断未揭示的格子里有多少高级藏品。
///
/// 思路：整箱 120 格，已揭示的格子知道品质；表格给出每种品质的总占格，
/// 减去已揭示的部分，剩下的就是要落在未揭示格子里的量。
/// 表格没给的品质，按当前场次的先验权重分配剩下的格数。
/// </summary>
public static class TableEstimator
{
    public sealed class Result
    {
        public double Expected { get; init; }
        public double Conservative { get; init; }
        /// <summary>只算已揭示格子的估值（用来把「手填价」的差额补进来）。</summary>
        public double RevealedValue { get; init; }
        /// <summary>靠表格推断出来的总格数（未揭示部分），0 表示表格没填。</summary>
        public int InferredCells { get; init; }
        /// <summary>被已知藏品围住、按邻居投票猜出品质的空格数。</summary>
        public int EnclosedCells { get; init; }
        /// <summary>被围住的未知块（含推断的轮廓与品质）。</summary>
        public List<EnclosedRegion> EnclosedRegions { get; init; } = new();
        /// <summary>各品质推断出的格数，调试和显示用。</summary>
        public Dictionary<string, int> ByQuality { get; init; } = new();
    }

    public static Result Evaluate(
        BoardResult board,
        List<Item> pool,
        IReadOnlyList<TableHint> hints,
        string modeId)
    {
        var revealedCells = board.Items.Sum(i => i.AreaCells);

        // 一局不一定装满 120 格。表格填全了就以表格的合计为准，
        // 没填全就退到「至少是已经看见的那些」，绝不能凭空把空格算成藏品。
        var hintedTotal = (int)hints.Sum(h => h.Cells ?? 0);
        var totalCells = Math.Max(revealedCells, hintedTotal);
        if (totalCells <= 0) totalCells = board.Grid.Cols * board.Grid.Rows;
        var unrevealedCells = Math.Max(0, totalCells - revealedCells);

        // 已揭示 + 品质已知的格子
        var known = board.Items.Where(i => i.Quality is not null).ToList();
        var revealedCellsByQuality = known
            .GroupBy(i => i.Quality!)
            .ToDictionary(g => g.Key, g => g.Sum(i => i.AreaCells));

        var revealedValue = known.Sum(i => Valuation.EstimateFor(pool, Scanner.ToObservation(i)).Expected);

        // 全库的每格价值（按品质）——用负相关加权后的期望，不是算术平均
        var perCell = pool
            .GroupBy(i => i.Quality)
            .ToDictionary(
                g => g.Key,
                g =>
                {
                    var items = g.ToList();
                    var weights = Valuation.ValueWeights(items);
                    var area = items.Sum(i => (double)i.Area);
                    // 权重已归一化（Σw=1），乘回件数才是总价值
                    var expected = weights.Select((w, idx) => w * items[idx].Value).Sum();
                    return expected * items.Count / Math.Max(1.0, area);
                });

        // 表格给出的各品质总占格 → 减掉已揭示的，得到「还藏在未揭示格子里」的量
        var remain = new Dictionary<string, int>();
        foreach (var hint in hints)
        {
            if (hint.Cells is not { } cells || cells <= 0) continue;
            var seen = revealedCellsByQuality.TryGetValue(hint.Key, out var value) ? value : 0;
            var left = Math.Max(0, (int)cells - seen);
            if (left > 0) remain[hint.Key] = left;
        }

        var knownRemain = remain.Values.Sum();
        var unknownCells = Math.Max(0, unrevealedCells - knownRemain);

        // 表格没覆盖到的格数按场次先验分配
        var prior = NormalizedPrior(modeId, remain.Keys);

        var expected = revealedValue;
        var conservative = known
            .Sum(i => Valuation.EstimateFor(pool, Scanner.ToObservation(i)).ValueAt(0.30));

        var byQuality = new Dictionary<string, int>();
        foreach (var (quality, cells) in remain)
        {
            byQuality[quality] = cells;
            var avg = perCell.TryGetValue(quality, out var v) ? v : 0;
            expected += cells * avg;
            conservative += cells * avg * 0.55;
        }

        // 被已知藏品夹住的空格：按邻居品质投票推断，按该品质的每格价值计入
        var enclosed = 0;
        var regions = EnclosedRegions(board);
        foreach (var region in regions)
        {
            // 游戏里的藏品最大 4×3（12 格）。一整条 7×1 的空行只可能是没放东西的
            // 空白区，不是被围住的未知块，不能按藏品算。
            if (region.Cells > 12 || region.Width > 4 || region.Height > 4) continue;
            if (!perCell.TryGetValue(region.Quality, out var valuePerCell)) continue;
            var cells = region.Cells;
            expected += valuePerCell * cells;
            conservative += valuePerCell * cells * 0.55;
            enclosed += cells;
        }

        unknownCells = Math.Max(0, unknownCells - enclosed);

        foreach (var (quality, weight) in prior)
        {
            var cells = unknownCells * weight;
            if (cells < 0.5) continue;
            byQuality[quality] = byQuality.TryGetValue(quality, out var old) ? old + (int)cells : (int)cells;
            var avg = perCell.TryGetValue(quality, out var v) ? v : 0;
            expected += cells * avg;
            conservative += cells * avg * 0.55;
        }

        return new Result
        {
            Expected = expected,
            Conservative = conservative,
            RevealedValue = revealedValue,
            InferredCells = unrevealedCells,
            EnclosedCells = enclosed,
            EnclosedRegions = regions,
            ByQuality = byQuality,
        };
    }

    /// <summary>
    /// 找出被已知品质藏品围住、且成片连在一起的空格，猜它的品质和轮廓。
    /// 游戏里未揭示的格子会被识别成空格，所以这些成片的空格基本就是未知块，
    /// 它们的外接矩形就是最可能的轮廓，周围藏品的品质投票就是最可能的品质。
    /// </summary>
    public static List<EnclosedRegion> EnclosedRegions(BoardResult board)
    {
        var known = board.Items.Where(i => i.Quality is not null).ToList();
        var result = new List<EnclosedRegion>();
        if (known.Count == 0) return result;

        var rows = board.Grid.Rows;
        var cols = board.Grid.Cols;
        var seen = new bool[rows, cols];

        for (var row = 0; row < rows; row++)
        for (var col = 0; col < cols; col++)
        {
            if (board.Cells[row, col] != 0 || seen[row, col]) continue;

            // 这一片连着的空格
            var block = new List<(int Row, int Col)>();
            var queue = new Queue<(int Row, int Col)>();
            queue.Enqueue((row, col));
            seen[row, col] = true;
            while (queue.Count > 0)
            {
                var (r, c) = queue.Dequeue();
                block.Add((r, c));
                foreach (var (dr, dc) in new[] { (-1, 0), (1, 0), (0, -1), (0, 1) })
                {
                    var nr = r + dr;
                    var nc = c + dc;
                    if (nr < 0 || nr >= rows || nc < 0 || nc >= cols) continue;
                    if (seen[nr, nc] || board.Cells[nr, nc] != 0) continue;
                    seen[nr, nc] = true;
                    queue.Enqueue((nr, nc));
                }
            }

            // 周围已知藏品的品质投票
            var votes = new Dictionary<string, int>();
            foreach (var (r, c) in block)
            foreach (var item in known)
            {
                if (!Adjacent(item, c, r)) continue;
                votes[item.Quality!] = votes.TryGetValue(item.Quality!, out var n) ? n + 1 : 1;
            }

            if (votes.Count == 0 || votes.Values.Sum() < 2) continue;

            var minRow = block.Min(b => b.Row);
            var minCol = block.Min(b => b.Col);
            var maxRow = block.Max(b => b.Row);
            var maxCol = block.Max(b => b.Col);
            result.Add(new EnclosedRegion
            {
                Col = minCol,
                Row = minRow,
                Width = maxCol - minCol + 1,
                Height = maxRow - minRow + 1,
                Cells = block.Count,
                Quality = votes.OrderByDescending(p => p.Value).First().Key,
            });
        }

        return result;
    }

    public sealed class EnclosedRegion
    {
        public int Col { get; init; }
        public int Row { get; init; }
        public int Width { get; init; }
        public int Height { get; init; }
        public int Cells { get; init; }
        public string Quality { get; init; } = "C";
    }

    /// <summary>藏品是否与某个格子上下左右相邻。</summary>
    private static bool Adjacent(PlacedItem item, int col, int row)
    {
        var right = item.Col + item.SpanCols - 1;
        var bottom = item.Row + item.SpanRows - 1;
        var sameRowBand = row >= item.Row && row <= bottom;
        var sameColBand = col >= item.Col && col <= right;
        return (sameRowBand && (col == item.Col - 1 || col == right + 1))
               || (sameColBand && (row == item.Row - 1 || row == bottom + 1));
    }

    /// <summary>某场次下各品质的相对权重（表格没覆盖的品质才有份额）。</summary>
    private static Dictionary<string, double> NormalizedPrior(string modeId, IEnumerable<string> covered)
    {
        var skip = new HashSet<string>(covered);
        ModeStat? mode = null;
        try
        {
            mode = ProbabilityStore.GetMode(modeId);
        }
        catch
        {
            // 概率文件坏了也不该让估值崩掉，退回按全库平均
        }

        var raw = new Dictionary<string, double>();
        foreach (var quality in ProbabilityStore.Qualities)
        {
            if (skip.Contains(quality)) continue;
            var count = 0.0;
            if (mode is not null && mode.Qualities.TryGetValue(quality, out var q))
                count = q.Count;
            raw[quality] = Math.Max(0, count);
        }

        var total = raw.Values.Sum();
        if (total <= 0) return new Dictionary<string, double>();
        return raw.ToDictionary(p => p.Key, p => p.Value / total);
    }
}
