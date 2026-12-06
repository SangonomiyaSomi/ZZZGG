using System;
using System.Collections.Generic;

namespace DukeApp.Core;

/// <summary>
/// 某一档场的「盲盒价值模型」。数据来自 data/history 的历史结算，拟合关系：
///
///     真实整箱价值 ≈ Σ(已识别藏品的数据库基准价) × K
///
/// 残差在 log 空间近似正态（log 后偏度≈0、与格数无关），所以上下限用
/// 对数正态的 ±1.2816σ（P10 / P90）给出，而不是拍一个 0.75 / 1.25 的系数。
/// 参数存 ZZZGG.accdb 的 tbBlindBox 表，实机打一局就能用脚本重新拟合。
/// </summary>
public sealed class BlindBoxModel
{
    public string ModeId { get; init; } = "";

    /// <summary>真实箱值 ÷ 已识别藏品基准价 的中位倍数。</summary>
    public double K { get; init; } = 1.2;

    /// <summary>log(真实箱值 ÷ (基准价 × K)) 的标准差。</summary>
    public double LogSigma { get; init; } = 0.40;

    /// <summary>该场次整箱价值的中位数，仅用于展示和兜底。</summary>
    public double MedianBox { get; init; }

    public int SampleCount { get; init; }
}

/// <summary>读取 tbBlindBox，并把「基准价 → 整箱分位」换算集中在这里。</summary>
public static class BlindBoxModels
{
    private const double Z90 = 1.2815515655446004;

    /// <summary>读不到库时的兜底（与 tbBlindBox 初始数据一致）。</summary>
    private static readonly Dictionary<string, BlindBoxModel> Fallback = new(StringComparer.OrdinalIgnoreCase)
    {
        ["common"] = new() { ModeId = "common", K = 1.13, LogSigma = 0.23, MedianBox = 282_100, SampleCount = 12 },
        ["newrich"] = new() { ModeId = "newrich", K = 1.44, LogSigma = 0.52, MedianBox = 2_955_500, SampleCount = 8 },
        ["rich"] = new() { ModeId = "rich", K = 1.61, LogSigma = 0.25, MedianBox = 5_826_900, SampleCount = 19 },
    };

    private static Dictionary<string, BlindBoxModel>? _models;
    private static HashSet<string> _fromDatabase = new(StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyDictionary<string, BlindBoxModel> All => Ensure();

    /// <summary>该场次的参数是否真的来自数据库表（而不是内置兜底）。</summary>
    public static bool IsFromDatabase(string? modeId) =>
        !string.IsNullOrEmpty(modeId) && Ensure() is not null && _fromDatabase.Contains(modeId);

    /// <summary>导入了新数据、或手动改了库之后调用。</summary>
    public static void Reload()
    {
        _models = null;
        _fromDatabase = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }

    public static BlindBoxModel ForMode(string? modeId)
    {
        var all = Ensure();
        if (!string.IsNullOrEmpty(modeId) && all.TryGetValue(modeId, out var model)) return model;
        return new BlindBoxModel { ModeId = modeId ?? "", K = 1.2, LogSigma = 0.40 };
    }

    public static double K(string? modeId) => ForMode(modeId).K;

    /// <summary>P90 / P50，即上限相对中位的倍数。</summary>
    public static double UpperFactor(string? modeId) => Math.Exp(Z90 * ForMode(modeId).LogSigma);

    /// <summary>P10 / P50，即下限相对中位的倍数。</summary>
    public static double LowerFactor(string? modeId) => Math.Exp(-Z90 * ForMode(modeId).LogSigma);

    /// <summary>已知具体藏品时的单件/整箱价值。</summary>
    public static double Estimate(double knownBaseValue, string? modeId) =>
        knownBaseValue > 0 ? knownBaseValue * K(modeId) : 0;

    private static Dictionary<string, BlindBoxModel> Ensure()
    {
        if (_models is not null) return _models;

        var loaded = new Dictionary<string, BlindBoxModel>(Fallback, StringComparer.OrdinalIgnoreCase);
        try
        {
            var path = Database.Find();
            if (path is not null)
                foreach (var model in Database.LoadBlindBoxModels(path))
                {
                    loaded[model.ModeId] = model;
                    _fromDatabase.Add(model.ModeId);
                }
        }
        catch
        {
            // 表不存在（老库）或驱动问题都退回内置参数，不影响估值主流程
        }

        return _models = loaded;
    }
}
