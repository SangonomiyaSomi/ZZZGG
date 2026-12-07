using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DukeApp.Services;

namespace DukeApp.Core;

/// <summary>一局结算时的观测：各品质多少件、整箱实际值多少。</summary>
public sealed class RoundObservation
{
    public string Mode { get; set; } = "";
    public Dictionary<string, int> Counts { get; set; } = new();
    public double TotalValue { get; set; }
    public DateTime At { get; set; } = DateTime.Now;
}

/// <summary>
/// 从「每局的品质分布 + 实际总价值」反解各品质的**有效单价**。
///
/// 每一局给一个方程：
///     n_C·p_C + n_B·p_B + n_A·p_A + n_S·p_S + n_Z·p_Z = 这一局的实际价值
/// 多局之后用岭回归解 5 个未知数。样本少的时候靠先验（全库均价）兜住，
/// 样本多了自动向真实爆率靠拢——这就是「深度学习」在这个问题上的正确形态：
/// 参数只有 5 个，不需要神经网络，也不需要上万条样本。
/// </summary>
public static class ValueModel
{
    public static readonly string[] Qualities = { "C", "B", "A", "S", "Z" };

    public static Dictionary<string, double> Prior(IReadOnlyList<Item> pool)
    {
        var prior = new Dictionary<string, double>();
        foreach (var quality in Qualities)
        {
            var items = pool.Where(i => i.Quality == quality).ToList();
            prior[quality] = items.Count > 0 ? items.Average(i => i.Value) : 0;
        }

        return prior;
    }

    /// <param name="priorStrength">先验强度，越大越不信数据（样本少时收缩得更狠）</param>
    public static Dictionary<string, double> Solve(
        IReadOnlyList<Item> pool,
        IReadOnlyList<RoundObservation> rounds,
        string? modeId = null,
        double priorStrength = 20.0)
    {
        var prior = Prior(pool);

        // 三个场次的藏品池完全不同（低级场几乎没 S/Z），必须分开解
        var used = modeId is null
            ? rounds
            : rounds.Where(r => string.Equals(r.Mode, modeId, StringComparison.Ordinal)).ToList();
        if (used.Count == 0) return prior;

        var n = Qualities.Length;
        var matrix = new double[n, n];
        var vector = new double[n];

        // 岭回归的正规方程：(NᵀN + λI) p = NᵀV + λ·先验
        var lambda = Math.Max(0.1, priorStrength / Math.Max(1, used.Count));
        for (var i = 0; i < n; i++)
        {
            matrix[i, i] += lambda;
            vector[i] += lambda * prior[Qualities[i]];
        }

        foreach (var round in used)
        {
            if (round.TotalValue <= 0) continue;
            var counts = Qualities
                .Select(q => round.Counts.TryGetValue(q, out var c) ? c : 0)
                .ToArray();
            if (counts.Sum() <= 0) continue;

            for (var i = 0; i < n; i++)
            {
                if (counts[i] <= 0) continue;
                for (var j = 0; j < n; j++)
                {
                    if (counts[j] <= 0) continue;
                    matrix[i, j] += counts[i] * counts[j];
                }

                vector[i] += counts[i] * round.TotalValue;
            }
        }

        var solved = Gaussian(matrix, vector);
        if (solved is null) return prior;

        var result = new Dictionary<string, double>();
        for (var i = 0; i < n; i++)
        {
            // 负单价不可能出现，出现就是病态的解，退回先验
            var value = solved[i];
            result[Qualities[i]] = value > 0 ? value : prior[Qualities[i]];
        }

        return result;
    }

    /// <summary>
    /// 场次级校准系数：把估值拉回真实水平。
    /// 数据来源是 15 局真实结算（真实盲盒价值 ÷ 我们当时的估值）：
    /// 大众 中位 3.40 倍、新贵 2.02 倍、富豪 1.40 倍 —— 全都低估。
    /// 再乘 1/0.70，因为负相关加权让单格期望降到约 0.7。
    /// 样本仍少，只能算先验；每打一局应当用真实价值继续修正它。
    /// </summary>
    private static readonly Dictionary<string, double> Defaults = new()
    {
        // v1.3.0 用 68 局历史回放重新拟合（裸候选池期望 vs 结算箱值的中位比倒数）：
        // common 1.13 / newrich 0.70 / rich 0.82 → 0.88 / 1.43 / 1.22。
        // 旧值 1.04 / 2.97 / 2.09 会把信息很全的局抬到实际的 2 倍以上。
        ["common"] = 0.883,
        ["newrich"] = 1.427,
        ["rich"] = 1.222,
    };

    private static Dictionary<string, double>? _factors;

    private static Dictionary<string, double> Factors
    {
        get
        {
            if (_factors is not null) return _factors;
            try
            {
                var path = Path.Combine(AppPaths.DataDir, "calibration.json");
                if (File.Exists(path))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(path));
                    // version < 2 是旧的 1.04/2.97/2.09 校准，会把信息很全的局抬到 2 倍以上，直接忽略。
                    var currentVersion = doc.RootElement.TryGetProperty("version", out var ver)
                                         && ver.TryGetInt32(out var v) && v >= 2;
                    if (currentVersion
                        && doc.RootElement.TryGetProperty("factors", out var f)
                        && f.ValueKind == JsonValueKind.Object)
                    {
                        _factors = new Dictionary<string, double>(Defaults);
                        foreach (var p in f.EnumerateObject())
                            if (p.Value.ValueKind == JsonValueKind.Number) _factors[p.Name] = p.Value.GetDouble();
                        return _factors;
                    }
                }
            }
            catch
            {
            }
            return _factors = new Dictionary<string, double>(Defaults);
        }
    }

    public static double ModeFactor(string modeId) =>
        Factors.TryGetValue(modeId, out var value) ? value : 0.75;

    /// <summary>导入真实对局后写回场次系数（同时落盘，下次启动仍生效）。</summary>
    public static void ApplyFactors(IReadOnlyDictionary<string, double> factors)
    {
        var merged = new Dictionary<string, double>(Defaults);
        foreach (var kv in factors)
            if (kv.Value > 0) merged[kv.Key] = Math.Round(kv.Value, 3);
        _factors = merged;
        try
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            var json = JsonSerializer.Serialize(
                new { version = 2, updatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), factors = merged },
                new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            File.WriteAllText(Path.Combine(AppPaths.DataDir, "calibration.json"), json);
        }
        catch
        {
        }
    }

    /// <summary>每品质的缩放系数：蒙特卡洛抽样时把池子里的价值按它拉伸/压缩。</summary>
    public static Dictionary<string, double> Scales(IReadOnlyList<Item> pool, string? modeId = null)
    {
        var prior = Prior(pool);
        var model = Solve(pool, StatsDataRounds(), modeId);
        return Qualities.ToDictionary(
            q => q,
            q => prior[q] > 0 && model.TryGetValue(q, out var learned) ? learned / prior[q] : 1.0);
    }

    private static IReadOnlyList<RoundObservation> StatsDataRounds()
    {
        try
        {
            return Services.StatsData.Current.Rounds;
        }
        catch
        {
            return Array.Empty<RoundObservation>();
        }
    }

    /// <summary>高斯消元（带部分主元），奇异时返回 null。</summary>
    private static double[]? Gaussian(double[,] matrix, double[] vector)
    {
        var n = vector.Length;
        var a = (double[,])matrix.Clone();
        var b = (double[])vector.Clone();

        for (var col = 0; col < n; col++)
        {
            var pivot = col;
            for (var row = col + 1; row < n; row++)
                if (Math.Abs(a[row, col]) > Math.Abs(a[pivot, col]))
                    pivot = row;

            if (Math.Abs(a[pivot, col]) < 1e-9) return null;

            if (pivot != col)
            {
                for (var k = 0; k < n; k++) (a[col, k], a[pivot, k]) = (a[pivot, k], a[col, k]);
                (b[col], b[pivot]) = (b[pivot], b[col]);
            }

            for (var row = col + 1; row < n; row++)
            {
                var factor = a[row, col] / a[col, col];
                if (factor == 0) continue;
                for (var k = col; k < n; k++) a[row, k] -= factor * a[col, k];
                b[row] -= factor * b[col];
            }
        }

        var solution = new double[n];
        for (var row = n - 1; row >= 0; row--)
        {
            var sum = b[row];
            for (var k = row + 1; k < n; k++) sum -= a[row, k] * solution[k];
            solution[row] = sum / a[row, row];
        }

        return solution;
    }
}
