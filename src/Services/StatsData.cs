using System.Collections.Generic;
using System;
using System.IO;
using System.Text.Json;
using DukeApp.Core;

namespace DukeApp.Services;

/// <summary>玩家战绩：当前场次 + 上一局的盈亏/藏品价值/我方估值。存 data\stats.json。</summary>
public sealed class StatsData
{
    public string Mode { get; set; } = ProbabilityStore.NewRich;

    // 最近一局的三个数字，主界面顶部直接显示
    public long LastProfit { get; set; }
    public long? LastBoxValue { get; set; }
    public long LastExpected { get; set; }
    public long LastConservative { get; set; }
    public long LastBidCap { get; set; }
    public string LastMode { get; set; } = "";

    // 累计：按三种估值出价时，赚的次数 / 总次数（只做展示，不参与概率学习）
    public int ExpectedTotal { get; set; }
    public int ExpectedWins { get; set; }
    public int ConservativeTotal { get; set; }
    public int ConservativeWins { get; set; }
    public int CapTotal { get; set; }
    public int CapWins { get; set; }

    /// <summary>
    /// 每局结算时记一条：各品质件数 + 实际价值。
    /// 用来反解各品质的有效单价（ValueModel），这是真正会随游玩变准的部分。
    /// </summary>
    public List<RoundObservation> Rounds { get; set; } = new();

    /// <summary>只保留最近这么多局，避免文件无限长。</summary>
    private const int MaxRounds = 500;

    private static StatsData? _current;

    public static StatsData Current => _current ??= Load();

    public static StatsData Load()
    {
        try
        {
            if (File.Exists(AppPaths.StatsFile))
            {
                var data = JsonSerializer.Deserialize<StatsData>(File.ReadAllText(AppPaths.StatsFile));
                if (data is not null) return data;
            }
        }
        catch
        {
        }
        return new StatsData();
    }

    public void Save()
    {
        try
        {
            File.WriteAllText(
                AppPaths.StatsFile,
                JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
        }
    }

    /// <summary>记下最近一局的盈亏、藏品价值、我方三个估值和场次。</summary>
    public void RecordLast(
        long profit, long? boxValue, long expected, long conservative, long bidCap, string mode)
    {
        LastProfit = profit;
        LastBoxValue = boxValue;
        LastExpected = expected;
        LastConservative = conservative;
        LastBidCap = bidCap;
        LastMode = mode;

        // 实际价值高于该估值就算这一档赚了
        if (boxValue is { } value)
        {
            ExpectedTotal++;
            if (value > expected) ExpectedWins++;
            ConservativeTotal++;
            if (value > conservative) ConservativeWins++;
            CapTotal++;
            if (value > bidCap) CapWins++;
        }

        Save();
    }

    /// <summary>
    /// 这一档估值的胜率：按它出价能赚的次数占总次数的比例。
    /// </summary>
    public static double? WinRate(int wins, int total)
    {
        return total > 0 ? (double)wins / total : null;
    }

    /// <summary>清零三档盈亏计数（不动上一局的记录和场次）。</summary>
    public void ResetRates()
    {
        ExpectedTotal = ExpectedWins = 0;
        ConservativeTotal = ConservativeWins = 0;
        CapTotal = CapWins = 0;
        Save();
    }

    /// <summary>记一局观测（各品质件数 + 实际总价值），供 ValueModel 反解单价。</summary>
    public void RecordObservation(string mode, Dictionary<string, int> counts, double totalValue)
    {
        if (counts.Count == 0 || totalValue <= 0) return;

        Rounds.Add(new RoundObservation
        {
            Mode = mode,
            Counts = counts,
            TotalValue = totalValue,
            At = DateTime.Now,
        });

        if (Rounds.Count > MaxRounds) Rounds.RemoveRange(0, Rounds.Count - MaxRounds);
        Save();
    }
}
