using System;
using DukeApp.Core;
using DukeApp.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace DukeApp.Pages;

public sealed partial class SettingsPage : Page
{
    private bool _ready;
    private bool _syncing;

    public SettingsPage()
    {
        InitializeComponent();
        Loaded += (_, _) => Refresh();
        I18n.Changed += OnLanguageSwitched;
    }

    private void OnLanguageSwitched()
    {
        if (DispatcherQueue.HasThreadAccess) Refresh();
        else DispatcherQueue.TryEnqueue(Refresh);
    }

    private void Refresh()
    {
        _ready = false;
        Root.Background = Theme.Brush(Theme.Background);
        TitleText.Text = I18n.T("settings.title");
        LanguageLabel.Text = I18n.T("settings.language");
        WindowLabel.Text = I18n.T("settings.window");
        TopmostText.Text = I18n.T("settings.always_on_top");
        AppearanceLabel.Text = I18n.T("settings.appearance");
        AccentLabel.Text = I18n.T("settings.accent");
        BgLabel.Text = I18n.T("settings.bg");
        AccentHexLabel.Text = "HEX";
        AccentRgbLabel.Text = "R / G / B";
        BgHexLabel.Text = "HEX";
        BgRgbLabel.Text = "R / G / B";
        ResetLabel.Text = I18n.T("settings.reset_prob");
        ResetButton.Content = I18n.T("settings.reset_prob");
        ResetRateLabel.Text = I18n.T("settings.reset_rate");
        ResetRateButton.Content = I18n.T("settings.reset_rate");
        LearnLabel.Text = I18n.T("settings.learn_info_label");
        LearnInfo.Text = BuildLearnInfo();
        var capture = GameCapture.Grab();
        capture?.Dispose();
        CaptureInfo.Text = I18n.T(
            "settings.capture_value",
            GameCapture.IsReady ? $"{GameCapture.GameSize.Width}×{GameCapture.GameSize.Height}"
                : GameCapture.LastError);
        NoteLabel.Text = I18n.T("settings.note");
        AuthorLabel.Text = I18n.T("settings.author");
        DisclaimerLabel.Text = I18n.T("settings.disclaimer");
        NoteText.Text = I18n.T("text.note_text");
        AuthorText.Text = I18n.T("text.author_text");
        DisclaimerText.Text = I18n.T("text.disclaimer_text");
        // 从程序集元数据读，避免改了 csproj 的版本号这里还停在旧数字
        var version = typeof(App).Assembly.GetName().Version;
        VersionText.Text = I18n.T("settings.version") + " " + (version is null ? "?" : version.ToString(3));
        BackButton.Content = "\u21A9";

        LanguageBox.Items.Clear();
        foreach (var code in I18n.Available)
        {
            LanguageBox.Items.Add($"{I18n.Names[code]}");
        }
        var index = Array.IndexOf(I18n.Available, AppSettings.Current.Language);
        LanguageBox.SelectedIndex = index < 0 ? 0 : index;

        TopmostSwitch.IsOn = AppSettings.Current.AlwaysOnTop;

        LoadColorInputs(AppSettings.Current.Accent, AppSettings.Current.Background);
        _ready = true;

        ResetButton.Background = Theme.Panel;
        ResetButton.BorderBrush = Theme.Line;
        ResetButton.CornerRadius = new CornerRadius(8);
        ResetButton.Foreground = Theme.TextPrimary;
    }

    /// <summary>把「每个场学了多少局、攒了多少条价值观测」摊开给用户看。</summary>
    private static string BuildLearnInfo()
    {
        static int Samples(string mode)
        {
            var stat = ProbabilityStore.GetMode(mode);
            return stat.Qualities.TryGetValue("C", out var c) ? c.Samples : 0;
        }

        var rounds = StatsData.Current.Rounds;
        var valueSamples = rounds.Count(r => r.TotalValue > 0);
        return I18n.T(
            "settings.learn_info",
            Samples("common"),
            Samples("newrich"),
            Samples("rich"),
            valueSamples);
    }

    private void OnLanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || LanguageBox.SelectedIndex < 0) return;
        var code = I18n.Available[LanguageBox.SelectedIndex];
        AppSettings.Current.Language = code;
        AppSettings.Current.Save();
        I18n.SetLanguage(code);
        Theme.Apply(AppSettings.Current.Accent, AppSettings.Current.Background);
    }

    private void OnTopmostToggled(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        AppSettings.Current.AlwaysOnTop = TopmostSwitch.IsOn;
        AppSettings.Current.Save();
        App.CurrentWindow?.SetTopmost(TopmostSwitch.IsOn);
    }

    // ---------- 颜色：HEX 与 RGB 双向输入，色板只做预览 ----------

    private void LoadColorInputs(string accent, string background)
    {
        _syncing = true;
        AccentHex.Text = accent.ToUpperInvariant();
        BgHex.Text = background.ToUpperInvariant();
        WriteRgb(AccentR, AccentG, AccentB, accent);
        WriteRgb(BgR, BgG, BgB, background);
        AccentPreview.Background = Theme.Brush(accent);
        BgPreview.Background = Theme.Brush(background);
        _syncing = false;
    }

    private static void WriteRgb(TextBox r, TextBox g, TextBox b, string hex)
    {
        var c = Theme.Color(hex);
        r.Text = c.R.ToString();
        g.Text = c.G.ToString();
        b.Text = c.B.ToString();
    }

    private void OnAccentHexChanged(object sender, TextChangedEventArgs e)
    {
        if (!_ready || _syncing) return;
        var hex = NormalizeHex(AccentHex.Text);
        if (hex == null) return;

        _syncing = true;
        WriteRgb(AccentR, AccentG, AccentB, hex);
        _syncing = false;
        AccentPreview.Background = Theme.Brush(hex);

        AppSettings.Current.Accent = hex;
        AppSettings.Current.Save();
        Theme.Apply(hex, AppSettings.Current.Background);
    }

    private void OnAccentRgbChanged(object sender, TextChangedEventArgs e)
    {
        if (!_ready || _syncing) return;
        var hex = ReadRgb(AccentR, AccentG, AccentB);
        if (hex == null) return;

        _syncing = true;
        AccentHex.Text = hex;
        _syncing = false;
        AccentPreview.Background = Theme.Brush(hex);

        AppSettings.Current.Accent = hex;
        AppSettings.Current.Save();
        Theme.Apply(hex, AppSettings.Current.Background);
    }

    private void OnBgHexChanged(object sender, TextChangedEventArgs e)
    {
        if (!_ready || _syncing) return;
        var hex = NormalizeHex(BgHex.Text);
        if (hex == null) return;

        _syncing = true;
        WriteRgb(BgR, BgG, BgB, hex);
        _syncing = false;
        BgPreview.Background = Theme.Brush(hex);

        AppSettings.Current.Background = hex;
        AppSettings.Current.Save();
        Theme.Apply(AppSettings.Current.Accent, hex);
        Root.Background = Theme.Brush(hex);
    }

    private void OnBgRgbChanged(object sender, TextChangedEventArgs e)
    {
        if (!_ready || _syncing) return;
        var hex = ReadRgb(BgR, BgG, BgB);
        if (hex == null) return;

        _syncing = true;
        BgHex.Text = hex;
        _syncing = false;
        BgPreview.Background = Theme.Brush(hex);

        AppSettings.Current.Background = hex;
        AppSettings.Current.Save();
        Theme.Apply(AppSettings.Current.Accent, hex);
        Root.Background = Theme.Brush(hex);
    }

    /// <summary>接受 #RGB / #RRGGBB / 省略 # 的写法。</summary>
    private static string? NormalizeHex(string raw)
    {
        var text = raw.Trim();
        if (text.StartsWith("#")) text = text[1..];
        if (text.Length == 3)
        {
            text = $"{text[0]}{text[0]}{text[1]}{text[1]}{text[2]}{text[2]}";
        }
        if (text.Length != 6) return null;
        foreach (var ch in text)
        {
            if (!Uri.IsHexDigit(ch)) return null;
        }
        return "#" + text.ToUpperInvariant();
    }

    private static string? ReadRgb(TextBox r, TextBox g, TextBox b)
    {
        if (!byte.TryParse(r.Text.Trim(), out var rv)) return null;
        if (!byte.TryParse(g.Text.Trim(), out var gv)) return null;
        if (!byte.TryParse(b.Text.Trim(), out var bv)) return null;
        return $"#{rv:X2}{gv:X2}{bv:X2}";
    }

    private async void OnResetClick(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            Title = I18n.T("settings.reset_prob"),
            Content = I18n.T("settings.reset_confirm"),
            PrimaryButtonText = "OK",
            CloseButtonText = "取消",
            XamlRoot = XamlRoot,
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        ProbabilityStore.Reset();
        // 除了旧的 JSON 先验，还要把数据库里三张条件概率表还原成初始值。
        var restored = 0;
        DatabaseNotice? dbNotice = null;
        try
        {
            var dbPath = Database.Find();
            if (dbPath is null) throw DatabaseUnavailableException.FileMissing();
            var pool = Database.LoadItems(dbPath);
            restored = ConditionTable.ResetToInitial(dbPath, pool);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"重置概率表失败: {ex.Message}");
            dbNotice = DatabaseNotice.From(ex);
        }
        if (dbNotice is not null)
        {
            // JSON 概率已经重置成功，但数据库概率表没动；明确告诉用户原因，不假装全部还原
            StatusInfo($"{I18n.T("settings.reset_done")}\n\n{dbNotice.Title}\n{dbNotice.Body}");
        }
        else
        {
            StatusInfo(restored > 0
                ? $"{I18n.T("settings.reset_done")}\n（概率表 {restored} 行已还原，重新进入场次生效）"
                : I18n.T("settings.reset_done"));
        }
    }

    private async void OnResetRateClick(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            Title = I18n.T("settings.reset_rate"),
            Content = I18n.T("settings.reset_rate_confirm"),
            PrimaryButtonText = "OK",
            CloseButtonText = I18n.T("ui.cancel"),
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        StatsData.Current.ResetRates();
        StatusInfo(I18n.T("settings.reset_rate_done"));
    }

    private async void StatusInfo(string message)
    {
        var dialog = new ContentDialog
        {
            Title = I18n.T("settings.title"),
            Content = message,
            CloseButtonText = "OK",
            XamlRoot = XamlRoot,
        };
        await dialog.ShowAsync();
    }

    private void OnBackClick(object sender, RoutedEventArgs e) => App.CurrentWindow?.NavigateTo("main");
}
