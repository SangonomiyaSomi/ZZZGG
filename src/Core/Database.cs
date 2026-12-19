using System;
using System.Collections.Generic;
using System.Data.OleDb;
using System.IO;

namespace DukeApp.Core;

/// <summary>读 Access 库（ACE 驱动）。表和字段与 build\create_db.ps1 一致。</summary>
public static class Database
{
    public const string FileName = "ZZZGG.accdb";

    /// <summary>读写 accdb 用的 OLEDB 提供程序；随 64 位 Access Runtime / 含 Access 的 Office 安装。</summary>
    public const string Provider = "Microsoft.ACE.OLEDB.12.0";

    /// <summary>
    /// 实际使用的提供程序。正常就是 <see cref="Provider"/>；调试/测试时可以用环境变量
    /// <c>DUKE_ACE_PROVIDER</c> 指向一个不存在的提供程序，模拟「缺少 Access 驱动」的机器。
    /// </summary>
    public static string ProviderName
    {
        get
        {
            var forced = Environment.GetEnvironmentVariable("DUKE_ACE_PROVIDER");
            return string.IsNullOrWhiteSpace(forced) ? Provider : forced.Trim();
        }
    }

    /// <summary>最近一次查找的起点目录，找不到时显示给用户排查。</summary>
    public static string SearchStart { get; private set; } = "";

    public static string? Find()
    {
        // 允许显式指定（拷到别的机器时用）
        var explicitPath = Environment.GetEnvironmentVariable("DUKE_DB");
        if (!string.IsNullOrWhiteSpace(explicitPath) && File.Exists(explicitPath))
        {
            SearchStart = Path.GetDirectoryName(explicitPath) ?? "";
            return explicitPath;
        }

        // 单文件发布时 AppContext.BaseDirectory 指向临时解压目录，
        // 必须用真实 exe 所在目录（Environment.ProcessPath）往上找。
        // DUKE_ROOT 存在时直接以它为根（测试工程靠它定位）。
        var exeDir = DukeApp.Services.AppPaths.Root;
        var start = exeDir is not null && Directory.Exists(exeDir) ? exeDir : AppContext.BaseDirectory;
        SearchStart = start;

        var dir = new DirectoryInfo(start);
        for (var i = 0; i < 6 && dir is not null; i++, dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, FileName);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    /// <summary>打开只读连接。失败时抛 <see cref="DatabaseUnavailableException"/>，由界面统一提示。</summary>
    public static OleDbConnection OpenRead(string path) => Open(path, readOnly: true);

    /// <summary>打开可写连接（学习、导入、重置概率表时用）。</summary>
    public static OleDbConnection OpenWrite(string path) => Open(path, readOnly: false);

    private static OleDbConnection Open(string path, bool readOnly)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            throw DatabaseUnavailableException.FileMissing(path);

        var connectionString =
            $@"Provider={ProviderName};Data Source={path};" + (readOnly ? "Mode=Read;" : "");
        var conn = new OleDbConnection(connectionString);
        try
        {
            conn.Open();
            return conn;
        }
        catch (Exception ex)
        {
            conn.Dispose();
            var kind = IsProviderMissing(ex)
                ? DatabaseErrorKind.DriverMissing
                : DatabaseErrorKind.LoadFailed;
            throw new DatabaseUnavailableException(
                kind, $"无法打开 Access 数据库（{ProviderName}）：{ex.Message}", path, ex);
        }
    }

    /// <summary>
    /// x64 进程找不到已注册的同位数 ACE 提供程序（没装 Runtime，或只装了 32 位版）时，
    /// OleDbConnection.Open 抛 InvalidOperationException：
    /// "The 'Microsoft.ACE.OLEDB.12.0' provider is not registered on the local machine."
    /// </summary>
    private static bool IsProviderMissing(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
        {
            // 新建的连接 Open 时抛 InvalidOperationException，只可能是提供程序没注册
            // （与系统语言无关，不用匹配被本地化的报错文本）。
            if (e is InvalidOperationException) return true;
            if ((e.Message ?? "").Contains("provider is not registered", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public static List<Item> LoadItems(string path)
    {
        const string sql = """
            SELECT AuctionId, ItemName, VariantLabel, QualityCode, CategoryName,
                   WidthCells, HeightCells, ItemValue, ImageFile
            FROM tbCollection
            ORDER BY QualityCode, ItemValue DESC
            """;

        var items = new List<Item>();
        using var conn = OpenRead(path);
        using var cmd = new OleDbCommand(sql, conn);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            items.Add(new Item
            {
                AuctionId = reader.IsDBNull(0) ? 0 : Convert.ToInt32(reader.GetValue(0)),
                Name = reader.IsDBNull(1) ? "" : reader.GetString(1).Trim(),
                Variant = reader.IsDBNull(2) ? "" : reader.GetString(2).Trim(),
                Quality = reader.IsDBNull(3) ? "" : reader.GetString(3).Trim(),
                Category = reader.IsDBNull(4) ? "" : reader.GetString(4).Trim(),
                Width = reader.IsDBNull(5) ? 0 : Convert.ToInt32(reader.GetValue(5)),
                Height = reader.IsDBNull(6) ? 0 : Convert.ToInt32(reader.GetValue(6)),
                Value = reader.IsDBNull(7) ? 0 : Convert.ToDouble(reader.GetValue(7)),
                // 爆率不再存在 tbCollection 里：三种场各有一张 ProbabilityN 表
                DropRate = 0,
                ImageFile = reader.IsDBNull(8) ? "" : reader.GetString(8).Trim(),
            });
        }

        // 条件概率表（Probability1/2/3）挂在每件藏品上；老库没有表就跳过
        ConditionTable.Attach(path, items);
        return items;
    }

    /// <summary>局内色相（tbQuality.InGameHue），识别时用它而不是色卡色相。</summary>
    public static Dictionary<string, double> LoadQualityHues(string path)
    {
        const string sql = "SELECT QualityCode, InGameHue FROM tbQuality ORDER BY SortOrder";
        var hues = new Dictionary<string, double>();
        using var conn = OpenRead(path);
        using var cmd = new OleDbCommand(sql, conn);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            if (reader.IsDBNull(1)) continue;
            hues[reader.GetString(0).Trim()] = Convert.ToDouble(reader.GetValue(1));
        }
        return hues;
    }

    /// <summary>
    /// 场次级盲盒价值模型（tbBlindBox）。老库没有这张表，读失败由调用方退回内置参数。
    /// </summary>
    public static List<BlindBoxModel> LoadBlindBoxModels(string path)
    {
        const string sql = """
            SELECT ModeId, K, LogSigma, MedianBox, SampleCount
            FROM tbBlindBox
            """;

        var models = new List<BlindBoxModel>();
        using var conn = OpenRead(path);
        using var cmd = new OleDbCommand(sql, conn);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var mode = reader.IsDBNull(0) ? "" : reader.GetString(0).Trim();
            if (mode.Length == 0) continue;

            var k = reader.IsDBNull(1) ? 0 : Convert.ToDouble(reader.GetValue(1));
            var sigma = reader.IsDBNull(2) ? -1 : Convert.ToDouble(reader.GetValue(2));
            // 只接受物理上说得通的参数，脏数据宁可不用
            if (k <= 0.05 || k > 100 || sigma < 0 || sigma > 3) continue;

            models.Add(new BlindBoxModel
            {
                ModeId = mode,
                K = k,
                LogSigma = sigma,
                MedianBox = reader.IsDBNull(3) ? 0 : Convert.ToDouble(reader.GetValue(3)),
                SampleCount = reader.IsDBNull(4) ? 0 : Convert.ToInt32(reader.GetValue(4)),
            });
        }
        return models;
    }
}
