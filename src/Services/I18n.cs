using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace DukeApp.Services;

/// <summary>
/// 外挂 JSON 语言包，放在 languages\{code}.json。
/// 结构是两层：{ "ui": { "app_title": "..." }, "settings": { ... } }，
/// 取的时候用 "ui.app_title"。
/// </summary>
public static class I18n
{
    public static readonly string[] Available =
    {
        "zh-CN", "zh-TW", "en-US", "ja-JP",
    };

    public static readonly Dictionary<string, string> Names = new()
    {
        ["zh-CN"] = "简体中文",
        ["zh-TW"] = "繁體中文",
        ["en-US"] = "English",
        ["ja-JP"] = "日本語",
    };

    private static readonly Dictionary<(string Code, string Key), string> Cache = new();

    public static string Current { get; private set; } = "zh-CN";

    /// <summary>语言切换时触发，页面据此刷新文案。</summary>
    public static event Action? Changed;

    public static void SetLanguage(string code)
    {
        if (!Names.ContainsKey(code)) code = "zh-CN";
        if (code == Current) return;
        Current = code;
        Changed?.Invoke();
    }

    /// <summary>取文案，缺失时退回键名本身（方便发现漏翻）。</summary>
    public static string T(string key, params object[] args)
    {
        var text = Lookup(Current, key) ?? Lookup("zh-CN", key) ?? key;
        try
        {
            return args.Length == 0 ? text : string.Format(text, args);
        }
        catch (FormatException)
        {
            return text;
        }
    }

    private static string? Lookup(string code, string key)
    {
        if (Cache.TryGetValue((code, key), out var hit)) return hit;

        var file = Path.Combine(AppPaths.I18nDir, code + ".json");
        if (!File.Exists(file)) return null;

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(file));
            foreach (var section in document.RootElement.EnumerateObject())
            {
                if (section.Value.ValueKind != JsonValueKind.Object) continue;
                foreach (var entry in section.Value.EnumerateObject())
                {
                    Cache[(code, section.Name + "." + entry.Name)] =
                        entry.Value.ValueKind == JsonValueKind.String
                            ? entry.Value.GetString() ?? ""
                            : entry.Value.ToString();
                }
            }
        }
        catch
        {
            // 语言文件坏了就当没找到键，界面会退化成显示键名
            return null;
        }

        return Cache.TryGetValue((code, key), out var value) ? value : null;
    }
}
