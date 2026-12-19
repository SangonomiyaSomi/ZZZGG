using System;

namespace DukeApp.Core;

/// <summary>数据库不可用的三类原因；界面按它决定给用户看哪条安装/排查提示。</summary>
public enum DatabaseErrorKind
{
    /// <summary>程序目录附近找不到 ZZZGG.accdb。</summary>
    FileMissing,
    /// <summary>缺少与进程位数匹配的 ACE OLEDB 提供程序（通常是没装 64 位 Access Runtime）。</summary>
    DriverMissing,
    /// <summary>驱动在，但打开或读取数据库失败（文件损坏、被独占、权限不足等）。</summary>
    LoadFailed,
}

/// <summary>
/// 读库失败。<see cref="Database.OpenRead"/> / <see cref="Database.OpenWrite"/> 负责把
/// OLEDB 的底层异常归类成这三种，界面只认 Kind，不再到处匹配驱动报错字符串。
/// </summary>
public sealed class DatabaseUnavailableException : Exception
{
    public DatabaseErrorKind Kind { get; }

    /// <summary>出问题时正在访问的 accdb 路径（可能为空）。</summary>
    public string? DatabasePath { get; }

    public DatabaseUnavailableException(
        DatabaseErrorKind kind, string message, string? databasePath = null, Exception? innerException = null)
        : base(message, innerException)
    {
        Kind = kind;
        DatabasePath = databasePath;
    }

    public static DatabaseUnavailableException FileMissing(string? path = null) =>
        new(DatabaseErrorKind.FileMissing,
            path is null ? "Database file was not found." : $"Database file was not found: {path}", path);
}
