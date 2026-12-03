using System;
using Microsoft.UI;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace DukeApp.Services;

/// <summary>配色：强调色与背景色都可改，页面加载时读取。</summary>
public static class Theme
{
    public const string DefaultAccent = "#5FD38D";
    public const string DefaultBackground = "#15171B";

    public static string Accent { get; private set; } = DefaultAccent;
    public static string Background { get; private set; } = DefaultBackground;

    public static event Action? Changed;

    public static void Apply(string accent, string background)
    {
        Accent = string.IsNullOrWhiteSpace(accent) ? DefaultAccent : accent;
        Background = string.IsNullOrWhiteSpace(background) ? DefaultBackground : background;
        Changed?.Invoke();
    }

    public static Color Color(string hex)
    {
        hex = (hex ?? "").Trim().TrimStart('#');
        if (hex.Length == 3)
            hex = $"{hex[0]}{hex[0]}{hex[1]}{hex[1]}{hex[2]}{hex[2]}";
        if (hex.Length != 6) hex = "15171B";
        try
        {
            return ColorHelper.FromArgb(
                255,
                Convert.ToByte(hex[..2], 16),
                Convert.ToByte(hex.Substring(2, 2), 16),
                Convert.ToByte(hex.Substring(4, 2), 16));
        }
        catch
        {
            return ColorHelper.FromArgb(255, 0x15, 0x17, 0x1B);
        }
    }

    public static SolidColorBrush Brush(string hex) => new(Color(hex));

    /// <summary>与背景混合出不同明度，用于卡片、边框、次级文字。</summary>
    public static SolidColorBrush Mix(string hex, string other, double ratio)
    {
        var a = Color(hex);
        var b = Color(other);
        return new SolidColorBrush(ColorHelper.FromArgb(
            255,
            (byte)(a.R + (b.R - a.R) * ratio),
            (byte)(a.G + (b.G - a.G) * ratio),
            (byte)(a.B + (b.B - a.B) * ratio)));
    }

    public static SolidColorBrush Panel => Mix(Background, "#FFFFFF", 0.06);
    public static SolidColorBrush PanelStrong => Mix(Background, "#FFFFFF", 0.10);
    public static SolidColorBrush Line => Mix(Background, "#FFFFFF", 0.16);
    public static SolidColorBrush TextPrimary => Mix(Background, "#FFFFFF", 0.92);
    public static SolidColorBrush TextSecondary => Mix(Background, "#FFFFFF", 0.62);
    public static SolidColorBrush AccentBrush => Brush(Accent);

    public static readonly (string Code, string Hex)[] QualityPalette =
    {
        ("C", "#379C71"), ("B", "#3578CE"), ("A", "#9554C6"),
        ("S", "#E1AA37"), ("Z", "#ED1E2A"),
    };

    public static string QualityHex(string quality) => quality switch
    {
        "C" => "#379C71",
        "B" => "#3578CE",
        "A" => "#9554C6",
        "S" => "#E1AA37",
        "Z" => "#ED1E2A",
        _ => "#787878",
    };

    public static SolidColorBrush QualityBrush(string quality) => Brush(QualityHex(quality));

    /// <summary>按底色亮度选黑字或白字。</summary>
    public static SolidColorBrush TextOn(string hex)
    {
        var c = Color(hex);
        var luma = (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0;
        return luma > 0.60 ? Brush("#101010") : Brush("#FFFFFF");
    }
}
