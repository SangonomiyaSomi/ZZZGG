using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DukeApp.Core;
using DukeApp.Services;
using OpenCvSharp;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace DukeApp.Pages;

public sealed partial class MainPage : Page
{
    private List<Item> _pool = new();
    private Dictionary<string, double> _hues = new();
    private string? _pendingMode;
    private CancellationTokenSource? _watch;
    private Exception? _dataError;

    public MainPage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            Refresh();
            StartWatch();
        };
        Unloaded += (_, _) => StopWatch();
        Theme.Changed += OnThemeChanged;
        I18n.Changed += OnThemeChanged;
    }

    private void StopWatch()
    {
        _watch?.Cancel();
        _watch?.Dispose();
        _watch = null;
    }

    /// <summary>主界面盯着屏幕：一旦看到局内/结算界面就自动切到局内页。</summary>
    private void StartWatch()
    {
        StopWatch();
        _pendingMode = null;
        try
        {
            var dbPath = Database.Find();
            if (dbPath is null) throw DatabaseUnavailableException.FileMissing();
            _pool = Database.LoadItems(dbPath);
            _hues = Database.LoadQualityHues(dbPath);
            _dataError = null;
            // 首次失败时 BlindBoxModels 会缓存内置兜底；重试成功或换库后让它下次重新读
            BlindBoxModels.Reload();
        }
        catch (Exception ex)
        {
            // 不能静默 return：缺驱动时界面看似正常，却不启动抓屏，也没告诉用户原因
            _pool = new List<Item>();
            _hues = new Dictionary<string, double>();
            _dataError = ex;
            UpdateDataNotice();
            return;
        }
        UpdateDataNotice();

        var token = (_watch = new CancellationTokenSource()).Token;
        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try { await Task.Delay(60, token); }
                catch (TaskCanceledException) { break; }
                if (token.IsCancellationRequested) break;

                var window = App.CurrentWindow;
                if (window is null || window.CurrentPage != "main") continue;
                if (DateTime.Now < window.SuppressAutoJumpUntil) continue;

                try
                {
                    using var mat = ScreenCapture.Grab();
                    // 场次选择界面上，被选中的卡片有一圈黄绿描边；顺手把当前场次记下来
                    // 连续两帧都认到同一个场次才采纳，避免过场动画的单帧误判
                    var mode = ModeDetector.Detect(mat);
                    if (mode is not null)
                    {
                        if (mode == _pendingMode && StatsData.Current.Mode != mode)
                        {
                            StatsData.Current.Mode = mode;
                            StatsData.Current.Save();
                            DispatcherQueue.TryEnqueue(Refresh);
                        }
                        _pendingMode = mode;
                        continue;   // 明确还在场次选择界面，不必做整板识别
                    }
                    _pendingMode = null;

                    // 进局检测：单帧命中就切，进局是安全动作，不用两帧确认
                    var scan = Scanner.ReadBoard(mat, _pool, _hues, 8);
                    // 只有「局内板面」才从主界面切进去；结算画面不归这里管
                    if (scan is not { Kind: BoardKind.Auction }) continue;
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (App.CurrentWindow is { CurrentPage: "main" })
                            App.CurrentWindow.NavigateTo("auction");
                    });
                }
                catch
                {
                    // 抓屏失败（比如独占全屏）就静静等下一轮
                }
            }
        }, token);
    }

    private void OnThemeChanged()
    {
        if (DispatcherQueue.HasThreadAccess) Refresh();
        else DispatcherQueue.TryEnqueue(Refresh);
    }

    public void Refresh()
    {
        Root.Background = Theme.Brush(Theme.Background);

        TitleText.Text = I18n.T("ui.app_title");
        SettingsButton.Content = "!";

        var stats = StatsData.Current;
        var hasLast = stats.LastExpected > 0 || stats.LastBoxValue is not null;
        var modeKey = stats.LastMode.Length > 0 ? stats.LastMode : stats.Mode;

        // 顶部三格改成「上一局」的信息：盈亏 / 藏品价值（什么场） / 我方估值
        WinRateLabel.Text = I18n.T("ui.last_profit");
        WinRateValue.Text = hasLast
            ? (stats.LastProfit >= 0 ? "+" : "") + stats.LastProfit.ToString("N0")
            : "—";
        WinRateValue.Foreground = !hasLast
            ? Theme.TextSecondary
            : stats.LastProfit >= 0 ? Theme.AccentBrush : Theme.Brush("#E5484D");

        NetLabel.Text = I18n.T("ui.last_value") + " · " + I18n.T("ui." + ModeKey(modeKey));
        NetValue.Text = stats.LastBoxValue is { } bv ? bv.ToString("N0") : "—";
        NetValue.Foreground = Theme.TextPrimary;

        // 第三格：按三种估值出价的胜率（赚的次数 ÷ 总次数）
        BestLabel.Text = I18n.T("ui.rate_title");
        BestValue.Children.Clear();
        void AddRateText(int column, string label, int wins, int total)
        {
            var block = new StackPanel
            {
                Spacing = 1,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            block.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 10,
                Foreground = Theme.TextSecondary,
                HorizontalAlignment = HorizontalAlignment.Center,
            });
            var percent = new TextBlock
            {
                Text = StatsData.WinRate(wins, total) is { } r
                    ? (r * 100).ToString("0") + "%"
                    : "—",
                FontSize = 14,
                Foreground = Theme.AccentBrush,
                // 悬停看原始计数
                Tag = total > 0 ? $"{wins} / {total}" : null,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            ToolTipService.SetToolTip(
                percent,
                total > 0 ? I18n.T("ui.rate_tooltip", wins, total) : I18n.T("ui.rate_tooltip_empty"));
            block.Children.Add(percent);
            BestValue.Children.Add(block);
            Microsoft.UI.Xaml.Controls.Grid.SetColumn(block, column);
        }

        if (stats.ExpectedTotal > 0 || stats.ConservativeTotal > 0 || stats.CapTotal > 0)
        {
            AddRateText(0, I18n.T("ui.rate_expected"), stats.ExpectedWins, stats.ExpectedTotal);
            AddRateText(1, I18n.T("ui.rate_conservative"),
                stats.ConservativeWins, stats.ConservativeTotal);
            AddRateText(2, I18n.T("ui.rate_cap"), stats.CapWins, stats.CapTotal);
        }
        else
        {
            BestValue.Children.Add(new TextBlock
            {
                Text = "—",
                FontSize = 12,
                Foreground = Theme.TextSecondary,
                VerticalAlignment = VerticalAlignment.Center,
            });
        }
        ModeHint.Text = I18n.T("ui.mode_now", I18n.T("ui." + ModeKey(stats.Mode)));

        CommonName.Text = I18n.T("ui.mode_common");
        NewRichName.Text = I18n.T("ui.mode_newrich");
        RichName.Text = I18n.T("ui.mode_rich");

        CommonFeeLabel.Text = I18n.T("ui.entry_fee");
        CommonCapitalLabel.Text = I18n.T("ui.recommended");
        NewRichFeeLabel.Text = I18n.T("ui.entry_fee");
        NewRichCapitalLabel.Text = I18n.T("ui.recommended");
        RichFeeLabel.Text = I18n.T("ui.entry_fee");
        RichCapitalLabel.Text = I18n.T("ui.recommended");

        CommonFee.Text = "0";
        CommonCapital.Text = "300,000";
        NewRichFee.Text = "50,000";
        NewRichCapital.Text = "4,000,000";
        RichFee.Text = "100,000";
        RichCapital.Text = "8,000,000";

        CommonButton.Content = I18n.T("ui.match");
        NewRichButton.Content = I18n.T("ui.match");
        RichButton.Content = I18n.T("ui.match");
        GalleryButton.Content = I18n.T("ui.gallery");
        ImportButton.Content = I18n.T("ui.import");
        // 强调色描边
        SettingsButton.BorderBrush = Theme.Line;
        WinRateLabel.Foreground = Theme.TextSecondary;
        NetLabel.Foreground = Theme.TextSecondary;
        BestLabel.Foreground = Theme.TextSecondary;
        UpdateDataNotice();
    }

    /// <summary>把数据加载失败的原因摊在主界面上：只有装好驱动/修好库并重试成功才收起。</summary>
    private void UpdateDataNotice()
    {
        if (_dataError is null)
        {
            DbBanner.Visibility = Visibility.Collapsed;
            return;
        }

        var notice = DatabaseNotice.From(_dataError);
        DbBannerTitle.Text = notice.Title;
        DbBannerText.Text = notice.Body;
        DbRetryButton.Content = I18n.T("ui.db_retry");
        DbHelpButton.Content = I18n.T("ui.db_open_download");
        DbHelpButton.Visibility = notice.CanInstallRuntime ? Visibility.Visible : Visibility.Collapsed;
        DbBanner.Visibility = Visibility.Visible;
    }

    private void OnRetryDataClick(object sender, RoutedEventArgs e) => StartWatch();

    private async void OnOpenRuntimeDownloadClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await Windows.System.Launcher.LaunchUriAsync(new Uri(DatabaseNotice.RuntimeDownloadUrl));
        }
        catch
        {
            // 没有可用的默认浏览器时忽略；提示正文里已经写明要装什么
        }
    }

    public static string ModeKey(string modeId) => modeId switch
    {
        ProbabilityStore.Common => "mode_common",
        ProbabilityStore.Rich => "mode_rich",
        _ => "mode_newrich",
    };

    private void OnBackClick(object sender, RoutedEventArgs e)
    {
        // 主界面就是最外层，返回键不做跳转
    }

        private void OnGalleryClick(object sender, RoutedEventArgs e)
    {
        App.CurrentWindow?.NavigateTo("catalog");
    }

    /// <summary>批量导入导出的 settle-*.json：重算场次系数、更新概率表。</summary>
    private async void OnImportClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker();
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.CurrentWindow!);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
            picker.FileTypeFilter.Add(".json");
            picker.SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary;
            var files = await picker.PickMultipleFilesAsync();
            if (files is null || files.Count == 0) return;

            var db = Database.Find();
            if (db is null)
            {
                await ShowNoticeAsync(DatabaseNotice.From(DatabaseUnavailableException.FileMissing()));
                return;
            }

            ModeHint.Text = string.Format(I18n.T("ui.importing"), files.Count);
            var pool = Database.LoadItems(db);
            var report = await Task.Run(() => ImportPipeline.Run(files.Select(f => f.Path).ToList(), pool, db));

            var body = string.Format(
                I18n.T("ui.import_done"),
                report.Files, report.Rounds, report.Observations, report.ProbabilityRows);
            if (report.Skipped.Count > 0)
                body += "\n" + string.Format(I18n.T("ui.import_skipped"), report.Skipped.Count);
            if (report.Factors.Count > 0)
                body += "\n" + string.Join("  ", report.Factors.Select(kv => $"{kv.Key} ×{kv.Value:F2}"));

            ModeHint.Text = I18n.T("ui.import_done_status");

            var dialog = new ContentDialog
            {
                XamlRoot = Root.XamlRoot,
                Title = I18n.T("ui.import_title"),
                Content = new TextBlock { Text = body, TextWrapping = TextWrapping.Wrap, FontSize = 13 },
                CloseButtonText = I18n.T("ui.close"),
                DefaultButton = ContentDialogButton.Close,
                RequestedTheme = ElementTheme.Dark,
            };
            await dialog.ShowAsync();
        }
        catch (Exception ex)
        {
            if (ex is DatabaseUnavailableException or System.Data.OleDb.OleDbException)
            {
                var notice = DatabaseNotice.From(ex);
                ModeHint.Text = notice.Title;
                await ShowNoticeAsync(notice);
            }
            else
            {
                ModeHint.Text = ex.Message;
            }
        }
    }

    /// <summary>缺驱动等无法继续操作的情况：弹窗把原因和解决办法说清楚，不让异常冒到 UI 线程。</summary>
    private async Task ShowNoticeAsync(DatabaseNotice notice)
    {
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = Root.XamlRoot,
                Title = notice.Title,
                Content = new TextBlock { Text = notice.Body, TextWrapping = TextWrapping.Wrap, FontSize = 13 },
                CloseButtonText = I18n.T("ui.close"),
                DefaultButton = ContentDialogButton.Close,
                RequestedTheme = ElementTheme.Dark,
            };
            await dialog.ShowAsync();
        }
        catch
        {
            ModeHint.Text = notice.Title;
        }
    }

private void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        App.CurrentWindow?.NavigateTo("settings");
    }

    // 场次现在由画面自动识别（黄绿描边），点哪张卡都进同一个局内界面，
    // 用哪个场次的概率以 StatsData.Mode 为准，不再由点击的卡片决定。
    private void OnCommonClick(object sender, RoutedEventArgs e) => Start(StatsData.Current.Mode);
    private void OnNewRichClick(object sender, RoutedEventArgs e) => Start(StatsData.Current.Mode);
    private void OnRichClick(object sender, RoutedEventArgs e) => Start(StatsData.Current.Mode);

    private void Start(string mode)
    {
        StatsData.Current.Mode = mode;
        StatsData.Current.Save();
        App.CurrentWindow?.NavigateTo("auction");
    }

    private void OnMatchClick(object sender, RoutedEventArgs e)
    {
        Start(StatsData.Current.Mode);
    }
}
