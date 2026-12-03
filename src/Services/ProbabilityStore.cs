using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DukeApp.Services;

public sealed class QualityStat
{
    /// <summary>该品质在一局里的期望件数。</summary>
    public double Count { get; set; }

    /// <summary>已参与修正的样本局数。</summary>
    public int Samples { get; set; }
}

public sealed class ModeStat
{
    public Dictionary<string, QualityStat> Qualities { get; set; } = new();

    /// <summary>一局盲盒实际装了多少格（板面 12×10，但常常装不满）。</summary>
    public double Cells { get; set; }

    /// <summary>参与修正的占格样本数。</summary>
    public int CellSamples { get; set; }
}

public sealed class ProbabilityData
{
    public int Version { get; set; } = 1;
    public Dictionary<string, ModeStat> Modes { get; set; } = new();
}

/// <summary>
/// 各场次、各品质的件数先验。初始值按全库分布给出，之后靠结算界面反复修正。
/// 存 data\probability.json（玩家不用看，不写文本文件）。
/// </summary>
public static class ProbabilityStore
{
    public const string Common = "common";
    public const string NewRich = "newrich";
    public const string Rich = "rich";

    public static readonly string[] ModeIds = { Common, NewRich, Rich };
    public static readonly string[] Qualities = { "C", "B", "A", "S", "Z" };

    private static ProbabilityData? _data;

    public static ProbabilityData Data => _data ??= Load();

    /// <summary>一局平均件数（355 件库、平均 2.57 格、约百格板面）。</summary>
    public const double ItemsPerRound = 21.0;

    /// <summary>板面满格数。实际每局装 96~120 格，装多装少本身也是信息。</summary>
    public const double FullCells = 120.0;

    /// <summary>观测到的最少占格（用户实测遇到过 96 格）。</summary>
    public const double MinCells = 96.0;

    public static double ExpectedItems(string modeId)
    {
        var stat = GetMode(modeId);
        return stat.Qualities.Values.Sum(v => v.Count * Math.Max(1, v.Samples));
    }

    public static double CountOf(string modeId, string quality)
        => GetMode(modeId).Qualities.TryGetValue(quality, out var s) ? s.Count : 0;

    public static ModeStat GetMode(string modeId)
    {
        if (!Data.Modes.TryGetValue(modeId, out var stat))
        {
            stat = CreateDefault(modeId);
            Data.Modes[modeId] = stat;
        }
        return stat;
    }

    /// <summary>
    /// 初始先验：全库品质占比 × 21 件。
    /// 场次规则：大众场不可能出 Z（红），富豪场按高档倾斜但 C（绿）仍可能出现，权重不能置 0。
    /// </summary>
    private static ModeStat CreateDefault(string modeId)
    {
        var stat = new ModeStat();
        var weights = modeId switch
        {
            Common => new[] { 0.104, 0.175, 0.328, 0.393, 0.0 },
            Rich => new[] { 0.03, 0.14, 0.29, 0.38, 0.16 },
            _ => new[] { 0.090, 0.152, 0.285, 0.341, 0.132 },
        };

        var sum = weights.Sum();
        for (var i = 0; i < Qualities.Length; i++)
        {
            stat.Qualities[Qualities[i]] = new QualityStat
            {
                Count = Math.Round(ItemsPerRound * weights[i] / sum, 2),
                Samples = 0,
            };
        }
        stat.Cells = 108;
        return stat;
    }

    /// <summary>用一局的观测件数（和总占格）修正先验（指数滑动平均）。</summary>
    public static void Learn(string modeId, IReadOnlyDictionary<string, int> observed,
        int observedCells = 0, double alpha = 0.15)
    {
        var stat = GetMode(modeId);
        foreach (var q in Qualities)
        {
            if (!observed.TryGetValue(q, out var n)) continue;
            if (!stat.Qualities.TryGetValue(q, out var s))
                stat.Qualities[q] = s = new QualityStat { Count = n };

            // 样本越少，越信任先验；样本多了让观测说话
            var w = Math.Max(alpha, 1.0 / (s.Samples + 2.0));
            s.Count = s.Count * (1 - w) + n * w;
            s.Samples += 1;
        }

        if (observedCells > 0)
        {
            var w = Math.Max(alpha, 1.0 / (stat.CellSamples + 2.0));
            stat.Cells = stat.Cells * (1 - w) + observedCells * w;
            stat.CellSamples += 1;
        }
        EnforceRules(modeId, stat);
        Save();
    }

    /// <summary>大众场不出 Z 是硬规则；万一某局因识别误差记到 Z，也要压回 0。</summary>
    private static void EnforceRules(string modeId, ModeStat stat)
    {
        if (modeId == Common && stat.Qualities.TryGetValue("Z", out var z) && z.Count > 0)
            z.Count = 0;
    }

    public static void Reset()
    {
        _data = new ProbabilityData();
        foreach (var id in ModeIds) _data.Modes[id] = CreateDefault(id);
        Save();
    }

    private static ProbabilityData Load()
    {
        try
        {
            if (File.Exists(AppPaths.ProbabilityFile))
            {
                var data = JsonSerializer.Deserialize<ProbabilityData>(
                    File.ReadAllText(AppPaths.ProbabilityFile));
                if (data is not null)
                {
                    foreach (var id in ModeIds)
                    {
                        if (!data.Modes.ContainsKey(id)) data.Modes[id] = CreateDefault(id);
                        else if (data.Modes[id].Cells <= 0) data.Modes[id].Cells = 108;
                        EnforceRules(id, data.Modes[id]);
                    }
                    return data;
                }
            }
        }
        catch
        {
            // 文件坏了就重建
        }

        var fresh = new ProbabilityData();
        foreach (var id in ModeIds) fresh.Modes[id] = CreateDefault(id);
        try
        {
            File.WriteAllText(
                AppPaths.ProbabilityFile,
                JsonSerializer.Serialize(fresh, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // 写不了也不影响本次运行
        }
        return fresh;
    }

    public static void Save()
    {
        try
        {
            File.WriteAllText(
                AppPaths.ProbabilityFile,
                JsonSerializer.Serialize(Data, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
        }
    }

    /// <summary>把板面识别到的品质分布折算成整箱期望（各品质均值 × 件数）。</summary>
    public static double EstimateTotal(string modeId, IReadOnlyList<Core.Item> pool,
        IReadOnlyDictionary<string, double> averageValue)
    {
        var stat = GetMode(modeId);
        var total = 0.0;
        foreach (var q in Qualities)
        {
            if (!stat.Qualities.TryGetValue(q, out var s)) continue;
            if (!averageValue.TryGetValue(q, out var avg)) continue;
            total += s.Count * avg;
        }
        return total;
    }
}
