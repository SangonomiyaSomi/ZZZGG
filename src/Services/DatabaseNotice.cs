using System;
using DukeApp.Core;

namespace DukeApp.Services;

/// <summary>
/// 把数据库异常翻译成当前语言的界面提示。Core 层只抛 <see cref="DatabaseErrorKind"/>，
/// 文案与官方下载地址集中在这里，首页 / 图鉴 / 局内 / 导入 / 设置共用。
/// </summary>
public sealed record DatabaseNotice(DatabaseErrorKind Kind, string Title, string Body)
{
    /// <summary>微软官方《下载并安装 Microsoft 365 Access Runtime》（含 32/64 位下载表）。</summary>
    public const string RuntimeDownloadUrl =
        "https://support.microsoft.com/office/download-and-install-microsoft-365-access-runtime-185c5a32-8ba9-491e-ac76-91cbe3ea09c9";

    /// <summary>只有驱动缺失时才需要展示「打开下载页面」。</summary>
    public bool CanInstallRuntime => Kind == DatabaseErrorKind.DriverMissing;

    public static DatabaseNotice From(Exception exception)
    {
        var kind = exception is DatabaseUnavailableException unavailable
            ? unavailable.Kind
            : DatabaseErrorKind.LoadFailed;

        // 给用户看的细节取底层异常原文（例如「找不到文件」「字段不存在」），
        // 而不是包装层带提供程序名的诊断消息。
        var detail = exception is DatabaseUnavailableException { InnerException: { } inner }
            ? inner.Message
            : exception.Message;
        if (string.IsNullOrWhiteSpace(detail)) detail = exception.GetType().Name;

        return kind switch
        {
            DatabaseErrorKind.DriverMissing => new(kind,
                I18n.T("ui.db_driver_missing_title"),
                I18n.T("ui.db_driver_missing_body")),
            DatabaseErrorKind.FileMissing => new(kind,
                I18n.T("ui.db_file_missing_title"),
                I18n.T("ui.db_file_missing_body")),
            _ => new(kind,
                I18n.T("ui.db_load_failed_title"),
                I18n.T("ui.db_load_failed_body", detail)),
        };
    }
}
