using System;
using System.IO;

namespace DukeApp.Services;

/// <summary>程序用到的目录。数据与语言包都放在 exe 所在目录（或项目根目录）。</summary>
public static class AppPaths
{
    public static string ExeDir
    {
        get
        {
            var dir = Path.GetDirectoryName(Environment.ProcessPath);
            return dir is not null && Directory.Exists(dir) ? dir : AppContext.BaseDirectory;
        }
    }

    /// <summary>从 exe 所在目录往上找项目根（有数据库的那个目录），找不到就用 exe 目录。</summary>
    public static string Root
    {
        get
        {
            // 调试时可以显式指定，省得从任意 exe 目录去猜
            var forced = Environment.GetEnvironmentVariable("DUKE_ROOT");
            if (!string.IsNullOrWhiteSpace(forced) && Directory.Exists(forced))
                return forced;

            var dir = new DirectoryInfo(ExeDir);
            for (var i = 0; i < 6 && dir is not null; i++, dir = dir.Parent)
            {
                if (File.Exists(Path.Combine(dir.FullName, "ZZZGG.accdb")))
                    return dir.FullName;
            }
            return ExeDir;
        }
    }

    public static string DataDir
    {
        get
        {
            var dir = Path.Combine(Root, "data");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string I18nDir
    {
        get
        {
            foreach (var baseDir in new[] { ExeDir, Root, Path.Combine(Root, "src"), AppContext.BaseDirectory })
            {
                var dir = Path.Combine(baseDir, "languages");
                if (Directory.Exists(dir)) return dir;
            }
            return Path.Combine(ExeDir, "languages");
        }
    }

    /// <summary>资源目录：藏品图、类型图标。</summary>
    public static string AssetsDir => Path.Combine(Root, "assets");

    /// <summary>355 张藏品图（文件名与数据库 ImageFile 列对应）。</summary>
    public static string ImageDir => Path.Combine(AssetsDir, "images");

    /// <summary>6 个类型图标，文件名就是类型名（如「战术装备.png」）。</summary>
    public static string TypeIconDir => Path.Combine(AssetsDir, "types");

    public static string SettingsFile => Path.Combine(DataDir, "settings.json");
    public static string StatsFile => Path.Combine(DataDir, "stats.json");
    public static string ProbabilityFile => Path.Combine(DataDir, "probability.json");
}
