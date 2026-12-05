using System;
using System.Collections.Generic;
using System.Linq;

namespace DukeApp.Core;

/// <summary>一个候选轮廓及其权重。</summary>
public sealed record OutlineOption(int Cols, int Rows, double Weight)
{
    public int Area => Cols * Rows;
    public string Label => $"{Cols}×{Rows}";
}

/// <summary>隐藏区域的一种拆分方案。</summary>
public sealed class HiddenPlan
{
    public List<(int Row, int Col, int Cols, int Rows)> Blocks { get; } = new();
    public double Weight { get; set; } = 1.0;
    public int Area => Blocks.Sum(b => b.Cols * b.Rows);
}

/// <summary>
/// 把「必然存在但没揭示」的区域拆成若干块，并给每个候选轮廓算权重。
///
/// 三条硬规则：
///   1. 未揭示块只显示左上角一格，真实块只能向右/下/右下扩展（锚点固定）；
///   2. 块不能压到已经识别出来的藏品上；
///   3. 块必须完整落在盲盒范围内（不能伸进尾部真空区）。
/// 权重来自「同品质、同类型下各轮廓的件数」，没有品质/类型信息时退回全库轮廓分布。
/// </summary>
public static class LayoutSolver
{
    /// <summary>游戏里出现过的 9 种轮廓，最大 3×4。</summary>
    public static readonly (int Cols, int Rows)[] OutlineSizes =
    {
        (1, 1), (2, 1), (1, 2), (2, 2), (3, 2), (2, 3), (3, 3), (3, 4), (4, 3),
    };

    private const int MaxPlans = 400;

    /// <summary>一个「不知道真实轮廓」的锚点：可能来自虚线框，也可能来自整片黑格。</summary>
    public sealed record HiddenAnchor(
        int Row,
        int Col,
        PlacedItem? Item,
        string? Quality,
        string? Type,
        int FreeCells,
        List<OutlineOption> Options);

    /// <summary>
    /// 收集所有需要猜轮廓的锚点。虚线框自己那格算「可扩展」，所以排在纯黑区之前处理。
    /// </summary>
    public static List<HiddenAnchor> Anchors(BoardLayout layout, IReadOnlyList<Item> pool)
    {
        var result = new List<HiddenAnchor>();
        var claimed = new bool[BoardLayout.Rows, BoardLayout.Cols];

        // ① 虚线框：item 自己占了左上角一格
        foreach (var item in layout.Items.Where(i => !i.OutlineKnown))
        {
            for (var r = item.Row; r < item.Row + item.SpanRows; r++)
                for (var c = item.Col; c < item.Col + item.SpanCols; c++)
                    if (r >= 0 && r < BoardLayout.Rows && c >= 0 && c < BoardLayout.Cols)
                        claimed[r, c] = true;

            var options = OptionsFor(layout, item.Row, item.Col, item.Quality, item.Type, pool, item);
            result.Add(new HiddenAnchor(
                item.Row, item.Col, item, item.Quality, item.Type,
                options.Sum(o => o.Area), options));
        }

        // ② 纯黑区：按行优先，每个还没归属的黑格都是一个锚点
        for (var i = 0; i < BoardLayout.CellCount; i++)
        {
            var r = i / BoardLayout.Cols;
            var c = i % BoardLayout.Cols;
            if (layout.Kind(r, c) != CellKind.Hidden || claimed[r, c]) continue;

            var options = OptionsFor(layout, r, c, null, null, pool, null);
            // 只有能放下比 1×1 更大的东西时，才单列成锚点；否则归入零散小格
            result.Add(new HiddenAnchor(r, c, null, null, null, options.Sum(o => o.Area), options));

            var biggest = options.OrderByDescending(o => o.Area).First();
            for (var rr = r; rr < r + biggest.Rows; rr++)
                for (var cc = c; cc < c + biggest.Cols; cc++)
                    if (rr < BoardLayout.Rows && cc < BoardLayout.Cols) claimed[rr, cc] = true;
        }

        return result;
    }

    /// <summary>某个锚点处所有放得下的轮廓（虚线框自己占的格允许被重新覆盖）。</summary>
    public static List<OutlineOption> OptionsFor(
        BoardLayout layout, int row, int col, string? quality, string? type,
        IReadOnlyList<Item> pool, PlacedItem? self)
    {
        var result = new List<OutlineOption>();
        foreach (var (w, h) in OutlineSizes)
        {
            if (row + h > BoardLayout.Rows || col + w > BoardLayout.Cols) continue;

            var ok = true;
            for (var r = row; r < row + h && ok; r++)
                for (var c = col; c < col + w; c++)
                {
                    var kind = layout.Kind(r, c);
                    if (kind == CellKind.Known && !ReferenceEquals(layout.Owner(r, c), self)) { ok = false; break; }
                }
            if (!ok) continue;

            var weight = Prior(pool, quality, type, w, h);
            if (weight <= 0) continue;
            result.Add(new OutlineOption(w, h, weight));
        }

        if (result.Count == 0) result.Add(new OutlineOption(1, 1, 1.0));
        return result;
    }

    /// <summary>某个锚点处所有「放得下」的轮廓，带先验权重。</summary>
    public static List<OutlineOption> Options(
        BoardLayout layout, int row, int col, string? quality, string? type, IReadOnlyList<Item> pool)
    {
        var result = new List<OutlineOption>();
        foreach (var (w, h) in OutlineSizes)
        {
            if (!Fits(layout, row, col, w, h)) continue;

            var weight = Prior(pool, quality, type, w, h);
            // 权重为 0 说明这种轮廓在这个品质/类型下根本不存在，直接丢掉
            if (weight <= 0) continue;
            result.Add(new OutlineOption(w, h, weight));
        }

        // 兜底：一个都放不下（理论上不会）就给 1×1
        if (result.Count == 0) result.Add(new OutlineOption(1, 1, 1.0));
        return result;
    }

    /// <summary>
    /// 随机生成一种拆分方案（蒙特卡洛用）。比枚举全部方案更适合「黑区很大」的情形：
    /// 每次按轮廓先验抽一块、标记占用、继续下一块，抽出来的方案天然按权重分布。
    /// </summary>
    public static List<(int Row, int Col, int Cols, int Rows)> SamplePlan(
        BoardLayout layout,
        IReadOnlyList<Item> pool,
        Random rng,
        bool[,]? preClaimed = null,
        string? quality = null,
        string? type = null)
    {
        var used = new bool[BoardLayout.Rows, BoardLayout.Cols];
        if (preClaimed is not null)
            for (var r = 0; r < BoardLayout.Rows; r++)
                for (var c = 0; c < BoardLayout.Cols; c++)
                    if (preClaimed[r, c]) used[r, c] = true;

        var blocks = new List<(int Row, int Col, int Cols, int Rows)>();
        while (NextHiddenCell(layout, used) is { } next)
        {
            var (r, c) = next;
            var options = Options(layout, r, c, quality, type, pool)
                .Where(o => RegionFree(layout, used, r, c, o.Cols, o.Rows))
                .ToList();
            if (options.Count == 0) options.Add(new OutlineOption(1, 1, 1.0));

            var pick = PickWeighted(options, rng);
            for (var rr = r; rr < r + pick.Rows; rr++)
                for (var cc = c; cc < c + pick.Cols; cc++)
                    used[rr, cc] = true;
            blocks.Add((r, c, pick.Cols, pick.Rows));
        }
        return blocks;
    }

    private static OutlineOption PickWeighted(List<OutlineOption> options, Random rng)
    {
        var total = options.Sum(o => o.Weight);
        if (total <= 0) return options[0];
        var roll = rng.NextDouble() * total;
        var acc = 0.0;
        foreach (var o in options)
        {
            acc += o.Weight;
            if (roll <= acc) return o;
        }
        return options[^1];
    }

    /// <summary>
    /// 把整块隐藏区域拆成若干块。返回按权重从高到低的若干方案。
    /// </summary>
    public static List<HiddenPlan> Solve(
        BoardLayout layout,
        IReadOnlyList<Item> pool,
        bool[,]? preClaimed = null,
        string? quality = null,
        string? type = null)
    {
        var anchors = layout.HiddenAnchors();
        if (anchors.Count == 0) return new List<HiddenPlan>();

        var used = new bool[BoardLayout.Rows, BoardLayout.Cols];
        if (preClaimed is not null)
            for (var r = 0; r < BoardLayout.Rows; r++)
                for (var c = 0; c < BoardLayout.Cols; c++)
                    if (preClaimed[r, c]) used[r, c] = true;
        var plans = new List<HiddenPlan>();

        // Recurse 自己按行优先找下一个待填的隐藏格，所以只调用一次
        Recurse(layout, pool, quality, type, used, plans, new List<(int, int, int, int)>(), 1.0);

        if (plans.Count == 0)
        {
            // 拆不出来：退化成「每个隐藏格各算一件 1×1」
            var fallback = new HiddenPlan();
            foreach (var (r, c, _) in anchors) fallback.Blocks.Add((r, c, 1, 1));
            fallback.Weight = 1.0;
            plans.Add(fallback);
        }

        var total = plans.Sum(p => p.Weight);
        if (total > 0)
            foreach (var p in plans) p.Weight /= total;

        plans.Sort((a, b) => b.Weight.CompareTo(a.Weight));
        return plans.Take(MaxPlans).ToList();
    }

    private static void Recurse(
        BoardLayout layout,
        IReadOnlyList<Item> pool,
        string? quality,
        string? type,
        bool[,] used,
        List<HiddenPlan> plans,
        List<(int Row, int Col, int Cols, int Rows)> current,
        double weight)
    {
        if (plans.Count >= MaxPlans) return;

        var next = NextHiddenCell(layout, used);
        if (next is null)
        {
            var plan = new HiddenPlan { Weight = weight };
            plan.Blocks.AddRange(current);
            plans.Add(plan);
            return;
        }

        var (r, c) = next.Value;
        var options = Options(layout, r, c, quality, type, pool);
        foreach (var opt in options)
        {
            if (!Fits(layout, r, c, opt.Cols, opt.Rows)) continue;
            if (!RegionFree(layout, used, r, c, opt.Cols, opt.Rows)) continue;

            for (var rr = r; rr < r + opt.Rows; rr++)
                for (var cc = c; cc < c + opt.Cols; cc++)
                    used[rr, cc] = true;
            current.Add((r, c, opt.Cols, opt.Rows));

            Recurse(layout, pool, quality, type, used, plans, current, weight * opt.Weight);

            current.RemoveAt(current.Count - 1);
            for (var rr = r; rr < r + opt.Rows; rr++)
                for (var cc = c; cc < c + opt.Cols; cc++)
                    used[rr, cc] = false;
        }
    }

    /// <summary>行优先找第一个还没用掉的隐藏格。</summary>
    private static (int, int)? NextHiddenCell(BoardLayout layout, bool[,] used)
    {
        for (var i = 0; i < BoardLayout.CellCount; i++)
        {
            var r = i / BoardLayout.Cols;
            var c = i % BoardLayout.Cols;
            if (used[r, c]) continue;
            if (layout.Kind(r, c) == CellKind.Hidden) return (r, c);
        }
        return null;
    }

    /// <summary>这个矩形是否完全落在盲盒范围内且不压到已识别藏品。</summary>
    private static bool Fits(BoardLayout layout, int row, int col, int w, int h)
    {
        if (row + h > BoardLayout.Rows || col + w > BoardLayout.Cols) return false;
        for (var r = row; r < row + h; r++)
            for (var c = col; c < col + w; c++)
                if (layout.Kind(r, c) == CellKind.Known) return false;
        return true;
    }

    private static bool RegionFree(BoardLayout layout, bool[,] used, int row, int col, int w, int h)
    {
        for (var r = row; r < row + h; r++)
            for (var c = col; c < col + w; c++)
            {
                if (used[r, c]) return false;
                // 只能占隐藏格，不能伸进真空区
                if (layout.Kind(r, c) != CellKind.Hidden) return false;
            }
        return true;
    }

    /// <summary>
    /// 先验：同品质同类型下，该轮廓的件数占该组的比例。
    /// 品质/类型缺省时逐级放宽。
    /// </summary>
    public static double Prior(
        IReadOnlyList<Item> pool, string? quality, string? type, int w, int h)
    {
        var candidates = pool.Where(i => i.Width == w && i.Height == h);

        double Count(Func<Item, bool> filter)
        {
            var list = pool.Where(filter).ToList();
            if (list.Count == 0) return -1;
            return list.Count(i => i.Width == w && i.Height == h) / (double)list.Count;
        }

        if (quality is not null && type is not null)
        {
            var v = Count(i => i.Quality == quality && i.Category == type);
            if (v > 0) return v;
        }
        if (quality is not null)
        {
            var v = Count(i => i.Quality == quality);
            if (v > 0) return v;
        }
        if (type is not null)
        {
            var v = Count(i => i.Category == type);
            if (v > 0) return v;
        }

        var all = pool.Count(i => i.Width == w && i.Height == h) / (double)System.Math.Max(1, pool.Count);
        return all > 0 ? all : 0.0;
    }
}
