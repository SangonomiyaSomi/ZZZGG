using System;
using System.IO;
using System.Text.Json;

namespace DukeApp.Services;

/// <summary>玩家战绩：当前场次、对局数、得拍数、累计净收益、最佳单局。存 data\stats.json。</summary>
public sealed class StatsData
{
    public string Mode { get; set; } = ProbabilityStore.NewRich;
    public int Played { get; set; }
    public int Won { get; set; }
    public long NetProfit { get; set; }
    public long BestRound { get; set; }

    public double WinRate => Played <= 0 ? 0 : (double)Won / Played * 100.0;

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

    /// <summary>一局结束时记账。profit 为负表示没拍到（只亏入场费）。</summary>
    public void RecordRound(bool won, long profit)
    {
        Played += 1;
        if (won) Won += 1;
        NetProfit += profit;
        if (profit > BestRound) BestRound = profit;
        Save();
    }
}
