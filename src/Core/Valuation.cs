using System;
using System.Collections.Generic;
using System.Linq;

namespace DukeApp.Core;

/// <summary>
/// 单块藏品（或整箱）的估值。给定已知线索，候选 = 满足所有已知维度的藏品，
/// 概率 = 候选爆率归一化（爆率全空则均匀），期望 = Σ 概率 × 价值。
/// 对应 Python 版 app/valuation.py。
/// </summary>
public sealed class Estimate
{
    public required Observation Observation { get; init; }
    public required List<Item> Candidates { get; init; }
    public required double[] Probabilities { get; init; }

    /// <summary>候选爆率是否全为 0（此时按均匀分布估值）。</summary>
    public bool Uniform { get; init; }

    /// <summary>
    /// 候选只剩一件时，这格其实已经确定了——直接拿它的真实价格，不用算期望。
    /// 对应游戏里「筛选结果只有这一个藏品」的情形。
    /// </summary>
    /// <summary>图案匹配认出来的那一件（局内完整揭示时）。</summary>
    public Item? Known { get; set; }

    public Item? Only => Known ?? (Candidates.Count == 1 ? Candidates[0] : null);

    /// <summary>
    /// 该品质的「有效单价 / 池子均价」。游戏爆率偏向便宜货时它会小于 1，
    /// 由 ValueModel 从实战数据反解出来；样本不够时恒为 1，不影响估值。
    /// </summary>
    public double ValueScale { get; set; } = 1.0;

    /// <summary>
    /// 期望价值。已认出具体藏品时就是它的数据库基准价（不再乘任何场次/品质系数）；
    /// 只有候选未知时才用概率加权，并允许 ValueScale 修正。
    /// </summary>
    public double Expected => Only?.Value ?? Candidates.Zip(Probabilities, (it, p) => p * it.Value).Sum() * ValueScale;

    /// <summary>候选少到可以直接列出名字给玩家看。</summary>
    public bool NearlyKnown => Candidates.Count is > 1 and <= 3;

    public double Low => ValueAt(0.10);
    public double High => ValueAt(0.90);

    public double ValueAt(double q)
    {
        if (Candidates.Count == 0) return 0;
        var pairs = Candidates.Zip(Probabilities, (it, p) => (it.Value, p))
            .OrderBy(p => p.Value)
            .ToArray();
        var cumulative = 0.0;
        foreach (var (value, p) in pairs)
        {
            cumulative += p;
            if (cumulative >= q) return value * ValueScale;
        }
        return pairs[^1].Value * ValueScale;
    }
}

public static class Valuation
{
    public static List<Item> FilterCandidates(List<Item> pool, Observation obs)
    {
        // 线索越全候选越少，但真出现空集就说明某条线索认错了（类型识别尤其容易错），
        // 这时候逐级放宽，别让估值直接变 0。
        var strict = Filter(pool, obs, strictSize: true, strictType: true);
        if (strict.Count > 0) return strict;

        var looseSize = Filter(pool, obs, strictSize: false, strictType: true);
        if (looseSize.Count > 0) return looseSize;

        var looseType = Filter(pool, obs, strictSize: true, strictType: false);
        if (looseType.Count > 0) return looseType;

        return Filter(pool, obs, strictSize: false, strictType: false);
    }

    private static List<Item> Filter(List<Item> pool, Observation obs, bool strictSize, bool strictType)
    {
        var result = new List<Item>();
        foreach (var item in pool)
        {
            if (obs.Quality is not null && item.Quality != obs.Quality) continue;
            if (strictType && obs.Category is not null && item.Category != obs.Category) continue;
            if (strictSize && obs.Width is not null && item.Width != obs.Width) continue;
            if (strictSize && obs.Height is not null && item.Height != obs.Height) continue;
            result.Add(item);
        }
        return result;
    }

    /// <summary>
    /// 只按品质和尺寸筛，不看类型。
    /// 局内彩色完整图案的格子，类型识别经常把图案误当成某个类型图标，
    /// 这时候拿被污染的类型去筛候选会把正确答案排除掉。
    /// </summary>
    public static List<Item> ByQualityAndSize(List<Item> pool, Observation obs)
        => Filter(pool, obs, strictSize: true, strictType: false);

    public static Estimate EstimateFor(
        List<Item> pool,
        Observation obs,
        IReadOnlyDictionary<string, double>? valueScale = null,
        string? mode = null)
    {
        var candidates = FilterCandidates(pool, obs);
        var uniform = !candidates.Any(c => c.DropRate > 0);
        double[] probs;
        var tableApplied = false;
        if (candidates.Count == 0)
        {
            probs = Array.Empty<double>();
        }
        else if (uniform)
        {
            // 价值与出现概率负相关：便宜的多、贵的少。
            // 等概率均分会让贵件拿到不该有的权重，实测把单格期望抬到真实价的 2.2 倍。
            probs = ValueWeights(candidates);
            // Probability1/2/3 学出来的条件概率只用来修正权重：表在均分状态时
            // 比例全为 1，结果与原逻辑一致；表被实战修正后才真正改变分布。
            var ratios = ConditionTable.Ratios(
                candidates, mode ?? ConditionTable.Mode, ConditionTable.IndexFor(obs));
            if (ratios is not null)
            {
                var blended = new double[probs.Length];
                var sum = 0.0;
                for (var i = 0; i < probs.Length; i++)
                {
                    blended[i] = probs[i] * ratios[i];
                    sum += blended[i];
                }
                if (sum > 0)
                {
                    for (var i = 0; i < blended.Length; i++) blended[i] /= sum;
                    probs = blended;
                    tableApplied = true;
                }
            }
        }
        else
        {
            var total = candidates.Sum(c => c.DropRate);
            probs = candidates.Select(c => c.DropRate / total).ToArray();
        }
        var estimate = new Estimate
        {
            Observation = obs,
            Candidates = candidates,
            Probabilities = probs,
            Uniform = uniform && !tableApplied,
        };

        if (valueScale is not null && obs.Quality is not null
            && valueScale.TryGetValue(obs.Quality, out var scale) && scale > 0)
        {
            estimate.ValueScale = scale;
        }

        return estimate;
    }

    /// <summary>
    /// 按「价值越低、概率越高」给候选分权重（负相关，用 1/(v+1) 近似）。
    /// 空池或全 0 价时退回等概率。
    /// </summary>
    public static double[] ValueWeights(IReadOnlyList<Item> candidates)
    {
        if (candidates.Count == 0) return Array.Empty<double>();
        // 指数 0.75：纯 1/v 压得太狠（实测中位从 2.2 倍高估翻成 0.69 倍低估）
        var raw = candidates.Select(c => 1.0 / Math.Pow(Math.Max(0, c.Value) + 1.0, 0.75)).ToArray();
        var total = raw.Sum();
        if (total <= 0) return Enumerable.Repeat(1.0 / candidates.Count, candidates.Count).ToArray();
        return raw.Select(w => w / total).ToArray();
    }

    /// <summary>整箱期望 / 保守值（各块 30% 分位之和）/ 建议上限。</summary>
    public static (double Expected, double Conservative, double BidCap) Advice(
        IReadOnlyList<Estimate> estimates, double capFactor = 1.25)
    {
        var expected = estimates.Sum(e => e.Expected);
        var conservative = estimates.Sum(e => e.Candidates.Count == 0 ? 0 : e.ValueAt(0.30));

        // 保守档不该超过期望；上限档是「运气好时能值多少」，所以是期望的倍数
        conservative = Math.Min(conservative, expected);
        var cap = expected * capFactor;

        // 学习出来的缩放系数万一带出负值，别让它漏到界面上
        return (Math.Max(0, expected), Math.Max(0, conservative), Math.Max(0, cap));
    }

    public static int CountUniform(IEnumerable<Estimate> estimates) => estimates.Count(e => e.Uniform);
}
