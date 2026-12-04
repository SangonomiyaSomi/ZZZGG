using System;
using System.Collections.Generic;
using System.Linq;

namespace DukeApp.Core;

/// <summary>
/// 蒙特卡洛：按「各品质件数 + 总格数」从池子里抽样，得到整箱总价值的分布。
///
/// 为什么要它：以前「保守 = 期望 × 0.55、上限 = 期望 × 0.8」是拍脑袋的系数，
/// 实际上总价值的分布形状取决于各品质的单价差距和尺寸分布，只能模拟出来。
/// 拿到 P10 / P50 / P90 之后，保守价就是「只有 10% 概率会低于它」的价格。
/// </summary>
public static class MonteCarlo
{
    public sealed class Result
    {
        public double P10 { get; init; }
        public double P50 { get; init; }
        public double P90 { get; init; }
        public double Mean { get; init; }
        public int Samples { get; init; }
        public int Attempts { get; init; }
    }

    /// <param name="pool">全部藏品</param>
    /// <param name="counts">品质 → 件数</param>
    /// <param name="cells">这一箱总共多少格</param>
    /// <param name="cellTolerance">格数允许的误差（识别会有小偏差）</param>
    /// <param name="samples">要凑够多少个合格样本</param>
    public static Result? Simulate(
        IReadOnlyList<Item> pool,
        IReadOnlyDictionary<string, int> counts,
        int cells,
        int cellTolerance = 3,
        int samples = 4000,
        int? seed = null,
        IReadOnlyDictionary<string, double>? valueScale = null)
    {
        var total = counts.Values.Sum();
        if (total <= 0 || cells <= 0 || samples <= 0) return null;

        // 每个品质预先展开成 (格数, 价值) 数组，避免循环里反复 LINQ
        var buckets = new Dictionary<string, (int[] Areas, double[] Values)>();
        foreach (var (quality, _) in counts)
        {
            var items = pool.Where(i => i.Quality == quality).ToList();
            if (items.Count == 0) return null;
            buckets[quality] = (
                items.Select(i => i.Area).ToArray(),
                items.Select(i => i.Value).ToArray());
        }

        var rng = seed is { } s ? new Random(s) : new Random();
        var results = new List<double>(samples);
        var attempt = 0;
        var maxAttempts = samples * 400;

        while (results.Count < samples && attempt < maxAttempts)
        {
            attempt++;
            var cellSum = 0;
            var valueSum = 0.0;
            foreach (var (quality, n) in counts)
            {
                var (areas, values) = buckets[quality];
                for (var i = 0; i < n; i++)
                {
                    var pick = rng.Next(areas.Length);
                    cellSum += areas[pick];
                    // 有学到的有效单价时，按品质把池子里的价值拉伸/压缩
                    var scale = valueScale is not null && valueScale.TryGetValue(quality, out var factor)
                        ? factor
                        : 1.0;
                    valueSum += values[pick] * scale;
                }
            }

            if (Math.Abs(cellSum - cells) <= cellTolerance) results.Add(valueSum);
        }

        if (results.Count == 0) return null;

        results.Sort();
        return new Result
        {
            P10 = results[(int)(results.Count * 0.10)],
            P50 = results[(int)(results.Count * 0.50)],
            P90 = results[(int)(results.Count * 0.90)],
            Mean = results.Average(),
            Samples = results.Count,
            Attempts = attempt,
        };
    }
}
