using System;
using System.Collections.Generic;
using System.Data.OleDb;
using System.Linq;

namespace DukeApp.Core;

/// <summary>
/// 藏品条件概率表（Probability1/2/3）：每行一件藏品，7 列对应「格子已知哪些信息」。
/// 归一化粒度是「类」——同一个类（同尺寸 / 同品质 / 同类型 / 组合）里概率和为 1。
/// 表里学出来的概率不直接替代单格期望，而是作为「相对偏离」修正价值权重：
/// 表在均分状态时比例全为 1，单格期望与旧版完全一致。
/// </summary>
public static class ConditionTable
{
    public static readonly string[] Columns =
    {
        "KnownOutline", "KnownQuality", "KnownType",
        "KnownOutlineQuality", "KnownOutlineType", "KnownQualityType", "KnownAll",
    };

    public const int Outline = 0;
    public const int Quality = 1;
    public const int Type = 2;
    public const int OutlineQuality = 3;
    public const int OutlineType = 4;
    public const int QualityType = 5;
    public const int All = 6;

    public static readonly string[] Modes = { "common", "newrich", "rich" };

    /// <summary>
    /// 当前场次。估值时用它选对应的概率表；主界面切换场次后由页面写入这里，
    /// 这样 Core 层不必反向依赖 Services。
    /// </summary>
    public static string Mode { get; set; } = "newrich";

    /// <summary>一局学习里的一条「某格认出了某件」观测。</summary>
    public readonly record struct Hit(string Mode, int AuctionId, int Condition);

    public static string TableFor(string mode) => mode switch
    {
        "common" => "Probability1",
        "newrich" => "Probability2",
        "rich" => "Probability3",
        _ => "",
    };

    /// <summary>已知信息 → 列下标（0~6）；什么都没识别出来返回 -1。</summary>
    public static int IndexFor(Observation obs)
    {
        var outline = obs.Width is not null && obs.Height is not null;
        var quality = !string.IsNullOrEmpty(obs.Quality);
        var type = !string.IsNullOrEmpty(obs.Category);
        return Index(outline, quality, type);
    }

    public static int Index(bool outline, bool quality, bool type)
    {
        if (outline && quality && type) return All;
        if (outline && quality) return OutlineQuality;
        if (outline && type) return OutlineType;
        if (quality && type) return QualityType;
        if (outline) return Outline;
        if (quality) return Quality;
        if (type) return Type;
        return -1;
    }

    private static string ClassKey(Item item, int condition) => condition switch
    {
        Outline => $"{item.Width}x{item.Height}",
        Quality => item.Quality,
        Type => item.Category,
        OutlineQuality => $"{item.Width}x{item.Height}|{item.Quality}",
        OutlineType => $"{item.Width}x{item.Height}|{item.Category}",
        QualityType => $"{item.Quality}|{item.Category}",
        _ => $"{item.Width}x{item.Height}|{item.Quality}|{item.Category}",
    };

    private static string ReadConnection(string dbPath) =>
        $@"Provider=Microsoft.ACE.OLEDB.12.0;Data Source={dbPath};Mode=Read;";

    private static string WriteConnection(string dbPath) =>
        $@"Provider=Microsoft.ACE.OLEDB.12.0;Data Source={dbPath};";

    /// <summary>把三张概率表挂到藏品上。表不存在（老库）时静默跳过。</summary>
    public static void Attach(string dbPath, IReadOnlyList<Item> pool)
    {
        if (pool.Count == 0) return;
        var byId = new Dictionary<int, Item>();
        foreach (var item in pool) byId[item.AuctionId] = item;

        using var conn = new OleDbConnection(ReadConnection(dbPath));
        try { conn.Open(); } catch { return; }

        foreach (var mode in Modes)
        {
            var table = TableFor(mode);
            if (table.Length == 0) continue;

            var rows = new Dictionary<int, double[]>();
            try
            {
                using var cmd = new OleDbCommand(
                    $"SELECT AuctionId, {string.Join(", ", Columns)} FROM {table}", conn);
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    if (reader.IsDBNull(0)) continue;
                    var id = Convert.ToInt32(reader.GetValue(0));
                    var values = new double[Columns.Length];
                    for (var i = 0; i < values.Length; i++)
                        values[i] = reader.IsDBNull(i + 1) ? 0 : Convert.ToDouble(reader.GetValue(i + 1));
                    rows[id] = values;
                }
            }
            catch
            {
                return; // 老库没有概率表，保持旧的估值方式
            }
            if (rows.Count == 0) continue;

            NormalizePerClass(rows, byId);

            foreach (var kv in rows)
            {
                if (!byId.TryGetValue(kv.Key, out var item)) continue;
                item.ConditionProbabilities ??= new Dictionary<string, double[]>();
                item.ConditionProbabilities[mode] = kv.Value;
            }
        }
    }

    /// <summary>按类把每列压成和为 1。表被旧版整列归一化破坏过也能自愈。</summary>
    private static void NormalizePerClass(
        Dictionary<int, double[]> rows, IReadOnlyDictionary<int, Item> byId)
    {
        for (var cond = 0; cond < Columns.Length; cond++)
        {
            var groups = new Dictionary<string, List<double[]>>();
            foreach (var kv in rows)
            {
                var key = byId.TryGetValue(kv.Key, out var item)
                    ? ClassKey(item, cond)
                    : "?" + kv.Key;
                if (!groups.TryGetValue(key, out var list)) groups[key] = list = new List<double[]>();
                list.Add(kv.Value);
            }

            foreach (var list in groups.Values)
            {
                var sum = list.Sum(v => Math.Max(0, v[cond]));
                if (sum <= 0) continue;
                foreach (var v in list) v[cond] = Math.Max(0, v[cond]) / sum;
            }
        }
    }

    /// <summary>
    /// 候选单价：表里学出来的相对概率（均值归一到 1）。条件无效、表缺失、
    /// 或整个类仍是均分时返回 null，调用方继续用原来的价值权重。
    /// </summary>
    public static double[]? Ratios(IReadOnlyList<Item> candidates, string mode, int condition)
    {
        if (condition < 0 || candidates.Count < 2) return null;

        var values = new double[candidates.Count];
        for (var i = 0; i < candidates.Count; i++)
        {
            var byMode = candidates[i].ConditionProbabilities;
            if (byMode is null || !byMode.TryGetValue(mode, out var row)) return null;
            var p = row[condition];
            if (p <= 0) return null;
            values[i] = p;
        }

        var mean = values.Average();
        if (mean <= 0) return null;
        // 均分表不修正任何东西，避免把「没有信息」当成有信息
        if (values.Max() - values.Min() <= 1e-6 * mean) return null;

        for (var i = 0; i < values.Length; i++) values[i] /= mean;
        return values;
    }

    /// <summary>跨场次迁移强度：目标场次的先验里，其他场次占的比例。</summary>
    public const double MigrationWeight = 0.7;

    /// <summary>
    /// 学习强度（Dirichlet 先验等价观测数）。按类池大小自适应：
    /// 池子大 → 先验更稳；池子小 → 少量样本就能改写。
    /// </summary>
    public static double PriorWeightFor(int poolSize) =>
        Math.Clamp(poolSize * 0.5, 6.0, 24.0);

    /// <summary>
    /// 把一批观测混进概率表。
    /// - 先验 p0 先和「其他场次同类件的分布」按 0.3/0.7 混合（跨场次迁移），
    /// - 再做类内 Dirichlet 后验 p = (p0·W + hit) / (W + total)，W 按池大小自适应，
    /// - 最后按类归一。返回写入的行数。
    /// </summary>
    public static int Apply(
        string dbPath,
        IReadOnlyList<Item> pool,
        IReadOnlyList<Hit> hits,
        double priorWeight = 0)
    {
        if (hits.Count == 0 || pool.Count == 0) return 0;

        var byId = new Dictionary<int, Item>();
        foreach (var item in pool) byId[item.AuctionId] = item;

        var valid = hits
            .Where(h => h.AuctionId > 0 && byId.ContainsKey(h.AuctionId) && h.Condition >= 0)
            .ToList();
        if (valid.Count == 0) return 0;

        using var conn = new OleDbConnection(WriteConnection(dbPath));
        conn.Open();

        // 先把三张表都读进来并压回「类内和为 1」：迁移要用到其他场次的分布，
        // 也避免旧版整列归一化留下的脏值把 Dirichlet 结果带偏。
        var rowsByMode = new Dictionary<string, Dictionary<int, double[]>>();
        foreach (var mode in Modes)
        {
            var table = TableFor(mode);
            if (table.Length == 0) continue;
            var rows = ReadRows(conn, table);
            if (rows.Count == 0) continue;
            NormalizePerClass(rows, byId);
            rowsByMode[mode] = rows;
        }

        var total = 0;
        foreach (var mode in Modes)
        {
            var table = TableFor(mode);
            if (table.Length == 0 || !rowsByMode.TryGetValue(mode, out var rows)) continue;

            // 每个条件列：类键 → (auctionId → 观测次数)
            var byCond = valid.Where(h => h.Mode == mode)
                .GroupBy(h => h.Condition)
                .ToDictionary(
                    g => g.Key,
                    g => g.GroupBy(h => h.AuctionId).ToDictionary(x => x.Key, x => x.Count()));
            if (byCond.Count == 0) continue;

            var touched = new HashSet<int>();
            foreach (var kv in byCond)
            {
                var cond = kv.Key;
                var byClass = kv.Value
                    .GroupBy(h => ClassKey(byId[h.Key], cond))
                    .ToDictionary(g => g.Key, g => g.ToDictionary(x => x.Key, x => x.Value));

                foreach (var cls in byClass)
                {
                    var members = rows.Where(r => byId.TryGetValue(r.Key, out var it)
                                                  && ClassKey(it, cond) == cls.Key).ToList();
                    if (members.Count == 0) continue;
                    var observed = cls.Value.Values.Sum();
                    if (observed <= 0) continue;

                    var weight = priorWeight > 0 ? priorWeight : PriorWeightFor(members.Count);
                    // 其他场次同类件的平均分布（类内已归一，这里再归一次防缺行）
                    var other = OtherModeDistribution(rowsByMode, mode, cond, cls.Key, byId, members);

                    foreach (var member in members)
                    {
                        var old = member.Value[cond];
                        var migrated = other.TryGetValue(member.Key, out var op)
                            ? old * (1 - MigrationWeight) + op * MigrationWeight
                            : old;
                        var hit = cls.Value.GetValueOrDefault(member.Key);
                        member.Value[cond] = (migrated * weight + hit) / (weight + observed);
                        touched.Add(member.Key);
                    }

                    var sum = members.Sum(m => Math.Max(0, m.Value[cond]));
                    if (sum > 0)
                        foreach (var m in members) m.Value[cond] = Math.Max(0, m.Value[cond]) / sum;
                }
            }

            if (touched.Count == 0) continue;
            total += WriteRows(conn, table, rows.Where(r => touched.Contains(r.Key)).ToList());
        }
        return total;
    }

    /// <summary>其他场次在同一个类里的平均概率分布（类内归一）。</summary>
    private static Dictionary<int, double> OtherModeDistribution(
        IReadOnlyDictionary<string, Dictionary<int, double[]>> rowsByMode,
        string mode, int cond, string cls,
        IReadOnlyDictionary<int, Item> byId,
        List<KeyValuePair<int, double[]>> members)
    {
        var result = new Dictionary<int, double>();
        var others = rowsByMode.Where(kv => kv.Key != mode).Select(kv => kv.Value).ToList();
        if (others.Count == 0) return result;

        var sum = 0.0;
        foreach (var member in members)
        {
            var v = 0.0;
            var cnt = 0;
            foreach (var other in others)
            {
                if (other.TryGetValue(member.Key, out var row))
                {
                    v += row[cond];
                    cnt++;
                }
            }
            if (cnt == 0) continue;
            v /= cnt;
            result[member.Key] = v;
            sum += v;
        }
        if (sum <= 0) return result;
        foreach (var key in result.Keys.ToList()) result[key] /= sum;
        return result;
    }

    /// <summary>
    /// 把三张概率表还原成初始值（ProbabilityInitial1/2/3），同时刷新挂到藏品上的概率。
    /// 返回写入的行数；老库没有初始表时返回 0。
    /// </summary>
    public static int ResetToInitial(string dbPath, IReadOnlyList<Item> pool)
    {
        if (pool.Count == 0) return 0;
        var byId = new Dictionary<int, Item>();
        foreach (var item in pool) byId[item.AuctionId] = item;

        using var conn = new OleDbConnection(WriteConnection(dbPath));
        conn.Open();

        var total = 0;
        foreach (var mode in Modes)
        {
            var table = TableFor(mode);
            if (table.Length == 0) continue;
            var init = "ProbabilityInitial" + table[^1];

            Dictionary<int, double[]> rows;
            try { rows = ReadRows(conn, init); }
            catch { continue; }
            if (rows.Count == 0) continue;
            NormalizePerClass(rows, byId);

            total += WriteRows(conn, table, rows.ToList());

            foreach (var kv in rows)
            {
                if (!byId.TryGetValue(kv.Key, out var item)) continue;
                item.ConditionProbabilities ??= new Dictionary<string, double[]>();
                item.ConditionProbabilities[mode] = kv.Value;
            }
        }
        return total;
    }

    private static Dictionary<int, double[]> ReadRows(OleDbConnection conn, string table)
    {
        var rows = new Dictionary<int, double[]>();
        using var cmd = new OleDbCommand(
            $"SELECT AuctionId, {string.Join(", ", Columns)} FROM {table}", conn);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            if (reader.IsDBNull(0)) continue;
            var id = Convert.ToInt32(reader.GetValue(0));
            var values = new double[Columns.Length];
            for (var i = 0; i < values.Length; i++)
                values[i] = reader.IsDBNull(i + 1) ? 0 : Convert.ToDouble(reader.GetValue(i + 1));
            rows[id] = values;
        }
        return rows;
    }

    private static int WriteRows(OleDbConnection conn, string table, List<KeyValuePair<int, double[]>> rows)
    {
        if (rows.Count == 0) return 0;
        using var transaction = conn.BeginTransaction();
        var updated = 0;
        foreach (var row in rows)
        {
            using var update = conn.CreateCommand();
            update.Transaction = transaction;
            update.CommandText =
                $"UPDATE {table} SET " +
                string.Join(", ", Columns.Select((c, i) => $"{c} = ?")) +
                " WHERE AuctionId = ?";
            for (var i = 0; i < Columns.Length; i++) update.Parameters.AddWithValue("?", row.Value[i]);
            update.Parameters.AddWithValue("?", row.Key);
            updated += update.ExecuteNonQuery();
        }
        transaction.Commit();
        return updated;
    }
}
