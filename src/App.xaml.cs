using DukeApp.Services;
using Microsoft.UI.Xaml;

namespace DukeApp;

public partial class App : Application
{
    public static MainWindow? CurrentWindow { get; private set; }

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var settings = AppSettings.Current;
        I18n.SetLanguage(settings.Language);
        Theme.Apply(settings.Accent, settings.Background);

        // 首次运行时把概率文件先落盘，玩家不用等第一次进局内
        _ = ProbabilityStore.Data;

        CurrentWindow = new MainWindow();
        CurrentWindow.Activate();
    }
}
