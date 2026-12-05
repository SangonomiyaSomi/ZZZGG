using System;
using System.IO;
using System.Text.Json;

namespace DukeApp.Services;

/// <summary>用户偏好：语言、强调色、背景色。存 data\settings.json。</summary>
public sealed class AppSettings
{
    public string Language { get; set; } = "zh-CN";
    public string Accent { get; set; } = "#5FD38D";
    public string Background { get; set; } = "#15171B";

    /// <summary>窗口是否置顶。多显示器下一直置顶会挡住别的窗口，所以默认关。</summary>
    public bool AlwaysOnTop { get; set; }

    /// <summary>盲盒格数区间。全局生效，不随单局重置。</summary>
    public int MinCells { get; set; } = 96;
    public int MaxCells { get; set; } = 120;

    private static AppSettings? _current;

    public static AppSettings Current
    {
        get
        {
            if (_current is not null) return _current;
            try
            {
                var json = File.ReadAllText(AppPaths.SettingsFile);
                _current = JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
            }
            catch
            {
                _current = new AppSettings();
            }
            return _current;
        }
    }

    public void Save()
    {
        try
        {
            File.WriteAllText(
                AppPaths.SettingsFile,
                JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // 配置写不进去不该影响主流程
        }
    }

    public void Apply()
    {
        Theme.Apply(Accent, Background);
        I18n.SetLanguage(Language);
        global::DukeApp.App.CurrentWindow?.SetTopmost(AlwaysOnTop);
    }
}
