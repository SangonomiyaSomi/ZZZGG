using System;
using System.Collections.Generic;
using System.Data.OleDb;
using System.IO;
using System.Linq;
using System.Text.Json;
using DukeApp.Services;

namespace DukeApp.Core;

/// <summary>把导出的 settle-*.json 批量吃回来：重算场次系数、更新概率表。</summary>
public static class ImportPipeline
{
    private const double PriorWeight = 20.0;

    public sealed class Report
    {
        public int Files { get; set; }
        public int Rounds { get; set; }
        public int Cells { get; set; }
        public int Observations { get; set; }
        public int ProbabilityRows { get; set; }
        public Dictionary<string, int> Modes { get; } = new();
        public List<string> Skipped { get; } = new();
        public Dictionary<string, double> Factors { get; } = new();
    }

    private sealed class Round
    {
        public string Mode = "";
        public long Value;
        public double Expected;
        public List<(int Col, int Row, string? Quality, string? Type, bool Outline)> Cells = new();
        public List<(int Col, int Row, int ItemId, string? Name)> Items = new();
    }

    private static readonly string[] ConditionColumns =
    {
        "KnownOutline", "KnownQuality", "KnownType",
        "KnownOutlineQuality", "KnownOutlineType", "KnownQualityType", "KnownAll",
    };

    /// <summary>条件 → 列下标（0~6）；没有任何已知信息返回 -1。</summary>
    private static int ConditionIndex(bool outline, bool quality, bool type)
    {
        if (outline && quality && type) return 6;
        if (outline && quality) return 3;
        if (outline && type) return 4;
        if (quality && type) return 5;
        if (outline) return 0;
        if (quality) return 1;
        if (type) return 2;
        return -1;
    }

    /// <summary>读属性：先按 camelCase，失败再按 PascalCase（兼容 1.1.0 导出的旧文件）。</summary>
    private static bool TryProp(JsonElement element, string name, out JsonElement value)
    {
        if (element.TryGetProperty(name, out value)) return true;
        if (name.Length > 0)
        {
            var pascal = char.ToUpperInvariant(name[0]) + name[1..];
            if (element.TryGetProperty(pascal, out value)) return true;
        }
        return false;
    }
    public static Report Run(IReadOnlyList<string> paths, IReadOnlyList<Item> pool, string dbPath)
    {
        var report = new Report();
        var rounds = new List<Round>();

        foreach (var path in paths)
        {
            report.Files++;
            try
            {
                var round = Parse(path);
                if (round is null || round.Value <= 0)
                {
                    report.Skipped.Add(Path.GetFileName(path));
                    continue;
                }
                rounds.Add(round);
            }
            catch
            {
                report.Skipped.Add(Path.GetFileName(path));
            }
        }

        if (rounds.Count == 0) return report;

        // ---------- 1. 场次系数：真实价值 ÷ 程序当时的估值 ----------
        var perMode = new Dictionary<string, List<double>>();
        foreach (var round in rounds)
        {
            if (round.Expected <= 0) continue;
            if (!perMode.TryGetValue(round.Mode, out var list)) perMode[round.Mode] = list = new List<double>();

            // round.Expected 里已经乘过当时生效的系数，先除回去再算比值，
            // 否则「旧系数 × 新比值」会把误差越放越大。
            var applied = Math.Max(0.05, ValueModel.ModeFactor(round.Mode));
            list.Add(round.Value / (round.Expected / applied));
        }

        // tbBlindBox 已经用「基准价 × K」描述场次级倍数；再按「真实 ÷ 当时估值」
        // 调 factors 会二次校准，让未识别块的期望逐局漂移。只有老库（没有这张表）
        // 才继续用过去那种自我校准。
        foreach (var kv in perMode.OrderBy(k => k.Key))
        {
            if (BlindBoxModels.IsFromDatabase(kv.Key)) continue;
            var sorted = kv.Value.OrderBy(x => x).ToList();
            var median = sorted[sorted.Count / 2];
            report.Factors[kv.Key] = Math.Round(median, 3);
        }
        if (report.Factors.Count > 0) ValueModel.ApplyFactors(report.Factors);

        // ---------- 2. 条件概率观测 ----------
        var hits = new Dictionary<(string Mode, int Condition), Dictionary<int, int>>();
        foreach (var round in rounds)
        {
            report.Rounds++;
            if (!report.Modes.ContainsKey(round.Mode)) report.Modes[round.Mode] = 0;
            report.Modes[round.Mode]++;
            report.Cells += round.Cells.Count;

            foreach (var cell in round.Cells)
            {
                var item = round.Items.FirstOrDefault(i => i.Col == cell.Col && i.Row == cell.Row);
                if (item.ItemId <= 0) continue;
                var index = ConditionIndex(cell.Outline, cell.Quality is not null, cell.Type is not null);
                if (index < 0) continue;
                var key = (round.Mode, index);
                if (!hits.TryGetValue(key, out var map)) hits[key] = map = new Dictionary<int, int>();
                map[item.ItemId] = map.GetValueOrDefault(item.ItemId) + 1;
                report.Observations++;
            }
        }

        // ---------- 3. 写回 Probability1/2/3 ----------
        foreach (var mode in new[] { "common", "newrich", "rich" })
        {
            var table = mode switch { "common" => "Probability1", "newrich" => "Probability2", _ => "Probability3" };
            var modeHits = hits.Where(h => h.Key.Mode == mode).ToDictionary(h => h.Key.Condition, h => h.Value);
            report.ProbabilityRows += UpdateProbabilityTable(dbPath, table, modeHits);
        }

        // ---------- 4. 各品质件数先验 ----------
        foreach (var round in rounds)
        {
            var counts = round.Cells
                .Where(c => c.Quality is not null)
                .GroupBy(c => c.Quality!)
                .ToDictionary(g => g.Key, g => g.Count());
            if (counts.Count > 0) ProbabilityStore.Learn(round.Mode, counts, round.Cells.Count, 0.12);
        }

        return report;
    }

    private static Round? Parse(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var root = doc.RootElement;
        if (!TryProp(root, "auction", out var auction) || auction.ValueKind != JsonValueKind.Object) return null;
        if (!TryProp(root, "boxValue", out var box) || box.ValueKind != JsonValueKind.Number) return null;

        var round = new Round
        {
            Mode = TryProp(auction, "mode", out var m) ? m.GetString() ?? "" : "",
            Value = box.GetInt64(),
            Expected = TryProp(auction, "expected", out var e) && e.ValueKind == JsonValueKind.Number
                ? e.GetDouble()
                : 0,
        };
        if (string.IsNullOrEmpty(round.Mode)) round.Mode = "common";

        if (TryProp(auction, "cells", out var cells) && cells.ValueKind == JsonValueKind.Array)
        {
            foreach (var cell in cells.EnumerateArray())
            {
                round.Cells.Add((
                    TryProp(cell, "col", out var c) ? c.GetInt32() : 0,
                    TryProp(cell, "row", out var r) ? r.GetInt32() : 0,
                    TryProp(cell, "quality", out var q) && q.ValueKind == JsonValueKind.String ? q.GetString() : null,
                    TryProp(cell, "type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null,
                    TryProp(cell, "outlineKnown", out var o) && o.ValueKind == JsonValueKind.True));
            }
        }

        if (TryProp(root, "items", out var items) && items.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in items.EnumerateArray())
            {
                var id = item.TryGetProperty("itemId", out var i) && i.ValueKind == JsonValueKind.Number ? i.GetInt32() : 0;
                if (id <= 0) continue;
                round.Items.Add((
                    item.TryGetProperty("col", out var c) ? c.GetInt32() : 0,
                    item.TryGetProperty("row", out var r) ? r.GetInt32() : 0,
                    id,
                    item.TryGetProperty("itemName", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null));
            }
        }

        return round;
    }

    /// <summary>用 Dirichlet 后验把观测混进旧概率：p = (p0*W + hit) / (W + total)。</summary>
    private static int UpdateProbabilityTable(
        string dbPath,
        string table,
        Dictionary<int, Dictionary<int, int>> hits)
    {
        if (hits.Count == 0) return 0;

        var conn = $"Provider=Microsoft.ACE.OLEDB.12.0;Data Source={dbPath};";
        using var connection = new OleDbConnection(conn);
        connection.Open();

        var rows = new Dictionary<int, double[]>();
        var command = connection.CreateCommand();
        command.CommandText = $"SELECT AuctionId, {string.Join(", ", ConditionColumns)} FROM {table}";
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                if (reader.IsDBNull(0)) continue;
                var id = Convert.ToInt32(reader.GetValue(0));
                var values = new double[ConditionColumns.Length];
                for (var i = 0; i < values.Length; i++)
                    values[i] = reader.IsDBNull(i + 1) ? 0 : Convert.ToDouble(reader.GetValue(i + 1));
                rows[id] = values;
            }
        }

        foreach (var kv in hits)
        {
            var index = kv.Key;
            var total = kv.Value.Values.Sum();
            if (total <= 0) continue;

            foreach (var row in rows)
            {
                var hit = kv.Value.GetValueOrDefault(row.Key);
                var old = row.Value[index];
                row.Value[index] = (old * PriorWeight + hit) / (PriorWeight + total);
            }
        }

        // 每一列归一化（去掉浮点漂移）
        for (var i = 0; i < ConditionColumns.Length; i++)
        {
            var columnSum = rows.Values.Sum(v => v[i]);
            if (columnSum <= 0) continue;
            foreach (var row in rows.Values) row[i] /= columnSum;
        }

        using var transaction = connection.BeginTransaction();
        var updated = 0;
        foreach (var row in rows)
        {
            using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText =
                $"UPDATE {table} SET " +
                string.Join(", ", ConditionColumns.Select((c, i) => $"{c} = ?")) +
                " WHERE AuctionId = ?";
            for (var i = 0; i < ConditionColumns.Length; i++) update.Parameters.AddWithValue("?", row.Value[i]);
            update.Parameters.AddWithValue("?", row.Key);
            updated += update.ExecuteNonQuery();
        }
        transaction.Commit();
        return updated;
    }
}
