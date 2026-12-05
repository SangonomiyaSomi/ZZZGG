using System;
using System.Collections.Generic;
using System.Linq;
using DukeApp.Services;

namespace DukeApp.Core;

/// <summary>某个品质 / 轮廓在采样里出现的频率。</summary>
public sealed class BlindBoxEstimate
{
    public int Samples { get; init; }
    public double ValueP10 { get; set; }
    public double ValueP50 { get; set; }
    public double ValueP90 { get; set; }
    public double ValueMean { get; set; }
    public int CellsP10 { get; set; }
    public int CellsP50 { get; set; }
    public int CellsP90 { get; set; }
    public int HiddenP10 { get; set; }
    public int HiddenP50 { get; set; }
    public int HiddenP90 { get; set; }

    /// <summary>各品质「件数」的中位数。</summary>
    public Dictionary<string, int> QualityCounts { get; } = new();

    /// <summary>各品质在隐藏部分里出现的概率（至少 1 件）。</summary>
    public Dictionary<string, double> QualityShare { get; } = new();

    /// <summary>各轮廓出现概率（隐藏部分）。</summary>
    public Dictionary<string, double> OutlineShare { get; } = new();

    /// <summary>隐藏部分的价值中位数。</summary>
    public double HiddenValueP50 { get; set; }
}

/// <summary>
/// 盲盒估值：一次蒙特卡洛把所有不确定性一起采出来。
///
/// 采样对象（三样）：
///   ① 每个虚线框的真实轮廓（品质/类型已知，只是轮廓不知道）
///   ② 每片纯黑区的拆分方式（品质/类型/轮廓全不知道，按该场次全库先验）
///   ③ 每块里到底是哪件藏品（按 品质+轮廓+类型 的候选池）
///
/// 输出：整箱价值的 P10/P50/P90、隐藏件数、品质/轮廓构成。
/// </summary>
public static class BlindBoxEstimator
{
    private static readonly string[] Qualities = { "C", "B", "A", "S", "Z" };

    public static BlindBoxEstimate Estimate(
        BoardLayout layout,
        IReadOnlyList<Item> pool,
        double knownValue,
        string modeId,
        int samples = 2000,
        int seed = 20251205)
    {
        var rng = new Random(seed);
        var qualityPrior = QualityPrior(modeId);

        var dashed = LayoutSolver.Anchors(layout, pool).Where(a => a.Item is not null).ToList();

        // 虚线框自己那格已经算在「已知」里，黑区拆分要跳过它们
        var claimed = new bool[BoardLayout.Rows, BoardLayout.Cols];
        foreach (var anchor in dashed)
            foreach (var item in layout.Items.Where(i => !i.OutlineKnown && i.Row == anchor.Row && i.Col == anchor.Col))
                for (var r = item.Row; r < item.Row + item.SpanRows; r++)
                    for (var c = item.Col; c < item.Col + item.SpanCols; c++)
                        if (r < BoardLayout.Rows && c < BoardLayout.Cols) claimed[r, c] = true;



        var values = new List<double>(samples);
        var hiddenValues = new List<double>(samples);
        var cells = new List<int>(samples);
        var hidden = new List<int>(samples);
        var qualityCounts = Qualities.ToDictionary(q => q, _ => new List<int>());
        var qualityHits = Qualities.ToDictionary(q => q, _ => 0);
        var outlineHits = LayoutSolver.OutlineSizes.ToDictionary(o => $"{o.Cols}×{o.Rows}", _ => 0);


        for (var k = 0; k < samples; k++)
        {
            var perSample = new Dictionary<string, int>();
            foreach (var q in Qualities) perSample[q] = 0;

            double hiddenValue = 0;
            var hiddenItems = 0;
            var totalCells = 0;

            // ① 虚线框：轮廓已知的部分
            foreach (var anchor in dashed)
            {
                var pick = PickWeighted(anchor.Options, rng);
                hiddenItems++;
                totalCells += pick.Area - 1;   // 虚线框已经占掉 1 格
                outlineHits[pick.Label]++;

                var quality = anchor.Quality ?? PickQuality(qualityPrior, rng);
                perSample[quality]++;
                var value = BlockValue(pool, quality, anchor.Type, pick.Cols, pick.Rows);
                hiddenValue += value;
            }

            // ② 纯黑区：每轮现采一种拆法
            var plan = LayoutSolver.SamplePlan(layout, pool, rng, claimed);
            foreach (var b in plan)
            {
                hiddenItems++;
                totalCells += b.Cols * b.Rows;
                outlineHits[$"{b.Cols}×{b.Rows}"]++;
                var quality = PickQuality(qualityPrior, rng);
                perSample[quality]++;
                hiddenValue += BlockValue(pool, quality, null, b.Cols, b.Rows);
            }

            foreach (var q in Qualities) qualityCounts[q].Add(perSample[q]);
            foreach (var q in Qualities) if (perSample[q] > 0) qualityHits[q]++;

            hiddenValues.Add(hiddenValue);
            values.Add(knownValue + hiddenValue);
            cells.Add(layout.KnownCells + totalCells);
            hidden.Add(hiddenItems);
        }

        var result = new BlindBoxEstimate { Samples = samples };
        values.Sort();
        hiddenValues.Sort();
        cells.Sort();
        hidden.Sort();
        result.ValueP10 = Q(values, 0.10);
        result.ValueP50 = Q(values, 0.50);
        result.ValueP90 = Q(values, 0.90);
        result.ValueMean = values.Count > 0 ? values.Average() : 0;
        result.HiddenValueP50 = Q(hiddenValues, 0.50);
        result.CellsP10 = (int)Q(cells, 0.10);
        result.CellsP50 = (int)Q(cells, 0.50);
        result.CellsP90 = (int)Q(cells, 0.90);
        result.HiddenP10 = (int)Q(hidden, 0.10);
        result.HiddenP50 = (int)Q(hidden, 0.50);
        result.HiddenP90 = (int)Q(hidden, 0.90);

        foreach (var q in Qualities)
        {
            var list = qualityCounts[q].OrderBy(x => x).ToList();
            result.QualityCounts[q] = (int)Q(list, 0.50);
            result.QualityShare[q] = qualityHits[q] / (double)samples;
        }
        var outlineTotal = (double)outlineHits.Values.Sum();
        foreach (var kv in outlineHits)
            result.OutlineShare[kv.Key] = outlineTotal > 0 ? kv.Value / outlineTotal : 0;

        return result;
    }

    /// <summary>一块（品质、类型、轮廓已知但不知道具体是哪件）的期望价值。</summary>
    private static double BlockValue(
        IReadOnlyList<Item> pool, string quality, string? type, int w, int h)
    {
        var cands = pool.Where(i => i.Quality == quality && i.Width == w && i.Height == h);
        if (type is not null)
        {
            var typed = cands.Where(i => i.Category == type).ToList();
            if (typed.Count > 0) cands = typed;
        }
        var list = cands.ToList();
        if (list.Count == 0) return 0;
        // 与单格估值同口径：价值越低概率越高
        var weights = Valuation.ValueWeights(list);
        return weights.Select((x, idx) => x * list[idx].Value).Sum();
    }

    private static Dictionary<string, double> QualityPrior(string modeId)
    {
        var stats = ProbabilityStore.GetMode(modeId);
        var result = new Dictionary<string, double>();
        var total = 0.0;
        foreach (var q in Qualities)
        {
            var c = stats?.Qualities.GetValueOrDefault(q)?.Count ?? 0;
            result[q] = c;
            total += c;
        }
        if (total <= 0)
        {
            foreach (var q in Qualities) result[q] = 1.0 / Qualities.Length;
            return result;
        }
        foreach (var q in Qualities) result[q] /= total;
        return result;
    }

    private static string PickQuality(Dictionary<string, double> prior, Random rng)
    {
        var roll = rng.NextDouble();
        var acc = 0.0;
        foreach (var q in Qualities)
        {
            acc += prior.GetValueOrDefault(q);
            if (roll <= acc) return q;
        }
        return "C";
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

    private static HiddenPlan PickWeightedPlan(List<HiddenPlan> plans, Random rng)
    {
        var total = plans.Sum(p => p.Weight);
        if (total <= 0) return plans[0];
        var roll = rng.NextDouble() * total;
        var acc = 0.0;
        foreach (var p in plans)
        {
            acc += p.Weight;
            if (roll <= acc) return p;
        }
        return plans[^1];
    }

    private static double Q(List<double> sorted, double q)
    {
        if (sorted.Count == 0) return 0;
        var idx = (int)System.Math.Round((sorted.Count - 1) * q);
        return sorted[System.Math.Clamp(idx, 0, sorted.Count - 1)];
    }

    private static double Q(List<int> sorted, double q)
    {
        if (sorted.Count == 0) return 0;
        var idx = (int)System.Math.Round((sorted.Count - 1) * q);
        return sorted[System.Math.Clamp(idx, 0, sorted.Count - 1)];
    }
}
