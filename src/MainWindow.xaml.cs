using System;
using System.Threading.Tasks;
using DukeApp.Pages;
using DukeApp.Services;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace DukeApp;

public sealed partial class MainWindow : Window
{
    private static readonly (string Id, int Width, int Height)[] Sizes =
    {
        ("main", 920, 772),
        ("auction", 1010, 790),
        ("settings", 760, 800),
        ("catalog", 1240, 820),
    };

    public MainWindow()
    {
        InitializeComponent();
        Title = I18n.T("ui.app_title");
        SetUpPresenter();
        var start = Environment.GetEnvironmentVariable("DUKE_START");
        NavigateTo(start is "settings" or "auction" or "catalog" ? start : "main");

        // 局内误点右上角叉号会直接丢一局，先拦一下
        AppWindow.Closing += OnAppWindowClosing;
    }

    private void SetUpPresenter()
    {
        var presenter = AppWindow.Presenter as OverlappedPresenter;
        if (presenter is not null)
        {
            presenter.IsResizable = true;
            presenter.IsMaximizable = false;
            presenter.IsAlwaysOnTop = AppSettings.Current.AlwaysOnTop;
            presenter.SetBorderAndTitleBar(true, true);
        }
        ApplyColors();
    }

    /// <summary>设置页切换「窗口置顶」时调用。</summary>
    public void SetTopmost(bool value)
    {
        if (AppWindow.Presenter is OverlappedPresenter presenter) presenter.IsAlwaysOnTop = value;
    }
    public void ApplyColors()
    {
        var titleBar = AppWindow.TitleBar;
        titleBar.BackgroundColor = Theme.Color(Theme.Background);
        titleBar.ForegroundColor = Colors.White;
        titleBar.ButtonBackgroundColor = Theme.Color(Theme.Background);
        titleBar.ButtonForegroundColor = Colors.White;
        titleBar.ButtonHoverBackgroundColor = Theme.Color("#2A3038");
        titleBar.ButtonHoverForegroundColor = Colors.White;
        titleBar.ButtonPressedBackgroundColor = Theme.Color("#343B45");
        SystemBackdrop = null;
    }

    public void NavigateTo(string page)
    {
        var size = Array.Find(Sizes, s => s.Id == page);
        if (size.Id is null) size = Sizes[0];
        CurrentPage = page;

        switch (page)
        {
            case "auction" when RootFrame.Content is not AuctionPage:
                RootFrame.Content = new AuctionPage();
                break;
            case "settings" when RootFrame.Content is not SettingsPage:
                RootFrame.Content = new SettingsPage();
                break;
            case "catalog" when RootFrame.Content is not CatalogPage:
                RootFrame.Content = new CatalogPage();
                break;
            case "main" when RootFrame.Content is not MainPage:
                RootFrame.Content = new MainPage();
                break;
        }

        AppWindow.Resize(new SizeInt32(size.Width, size.Height));
        ApplyColors();
        Activate();
    }

    public void RefreshCurrent()
    {
        if (RootFrame.Content is MainPage main) main.Refresh();
    }

    /// <summary>当前显示的页面 id（main / auction / catalog / settings）。</summary>
    public string CurrentPage { get; private set; } = "main";

    /// <summary>在这个时刻之前，主界面不要自动跳到局内页（结算刚学完时用）。</summary>
    public DateTime SuppressAutoJumpUntil { get; set; } = DateTime.MinValue;

    private bool _closing;
    private bool _leaving;

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_closing || CurrentPage != "auction") return;
        args.Cancel = true;
        _ = ConfirmThenCloseAsync();
    }

    private async Task ConfirmThenCloseAsync()
    {
        if (!await ConfirmLeaveAuctionAsync()) return;
        _closing = true;
        Close();
    }

    /// <summary>局内点返回 / 关窗口时问一句，防止误触丢掉一局。</summary>
    public async Task<bool> ConfirmLeaveAuctionAsync()
    {
        if (_leaving) return false;
        _leaving = true;
        try
        {
            var dialog = new ContentDialog
            {
                Title = I18n.T("ui.confirm_leave_title"),
                Content = I18n.T("ui.confirm_leave_body"),
                PrimaryButtonText = I18n.T("ui.confirm_leave_ok"),
                CloseButtonText = I18n.T("ui.cancel"),
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = RootFrame.XamlRoot,
            };
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        catch
        {
            // 同时有别的弹窗开着时 ShowAsync 会抛，当作取消处理
            return false;
        }
        finally
        {
            _leaving = false;
        }
    }
}
