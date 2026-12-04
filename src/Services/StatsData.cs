using System;
using System.IO;
using System.Text.Json;

namespace DukeApp.Services;

/// <summary>玩家战绩：当前场次 + 上一局的盈亏/藏品价值/我方估值。存 data\stats.json。</summary>
public sealed class StatsData
{
    public string Mode { get; set; } = ProbabilityStore.NewRich;

    // 最近一局的三个数字，主界面顶部直接显示
    public long LastProfit { get; set; }
    public long? LastBoxValue { get; set; }
    public long LastExpected { get; set; }
    public string LastMode { get; set; } = "";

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

    /// <summary>记下最近一局的盈亏、藏品价值、我方估值和场次。</summary>
    public void RecordLast(long profit, long? boxValue, long expected, string mode)
    {
        LastProfit = profit;
        LastBoxValue = boxValue;
        LastExpected = expected;
        LastMode = mode;
        Save();
    }
}
