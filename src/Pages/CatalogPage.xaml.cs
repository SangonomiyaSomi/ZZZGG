using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using DukeApp.Core;
using DukeApp.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace DukeApp.Pages;

/// <summary>藏品图鉴：左侧轮廓/稀有度/类型筛选，右侧卡片网格。</summary>
public sealed partial class CatalogPage : Page
{
    private static readonly string[] QualityOrder = { "C", "B", "A", "S", "Z" };
    private static readonly string[] TypeOrder =
    {
        "战术装备", "工业物资", "珠宝饰品", "音像文件", "收藏纪念", "日用服饰",
    };

    /// <summary>类型图标文件名与中文类型一一对应（assets\types\*.png）。</summary>
    private static readonly Dictionary<string, string> TypeIconFile = new()
    {
        ["战术装备"] = "战术装备.png",
        ["工业物资"] = "工业物资.png",
        ["珠宝饰品"] = "珠宝饰品.png",
        ["音像文件"] = "音像文件.png",
        ["收藏纪念"] = "收藏纪念.png",
        ["日用服饰"] = "日用服饰.png",
    };

    private readonly ObservableCollection<CatalogEntry> _view = new();
    private List<CatalogEntry> _all = new();
    private Exception? _loadError;

    // 三组筛选都支持多选；空集合 = 该组不过滤（等同「全部」）
    private readonly HashSet<string> _qualities = new();
    private readonly HashSet<string> _categories = new();
    private readonly HashSet<string> _outlines = new();
    private readonly List<Button> _qualityButtons = new();
    private readonly List<Button> _categoryButtons = new();
    private readonly List<Button> _outlineButtons = new();

    public CatalogPage()
    {
        InitializeComponent();
        ItemGrid.ItemsSource = _view;
        ApplyText();
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ApplyText();
        if (_all.Count == 0) LoadCatalog();
    }

    private void ApplyText()
    {
        TitleText.Text = I18n.T("ui.catalog_title");
        FilterTitle.Text = I18n.T("ui.filter");
        OutlineTitle.Text = I18n.T("ui.outline");
        QualityTitle.Text = I18n.T("ui.rarity");
        CategoryTitle.Text = I18n.T("ui.category");
        AverageLabel.Text = I18n.T("ui.average_value");
    }

    private void LoadCatalog()
    {
        _all = new List<CatalogEntry>();
        _loadError = null;
        try
        {
            var dbPath = Database.Find();
            if (dbPath is null) throw DatabaseUnavailableException.FileMissing();
            var pool = Database.LoadItems(dbPath);
            var imageDir = AppPaths.ImageDir;
            var typeDir = AppPaths.TypeIconDir;

            foreach (var item in pool)
            {
                _all.Add(new CatalogEntry
                {
                    Name = item.DisplayName,
                    Category = item.Category,
                    Quality = item.Quality,
                    Outline = $"{item.Width}×{item.Height}",
                    ValueText = item.Value.ToString("N0", CultureInfo.InvariantCulture),
                    Value = item.Value,
                    Width = item.Width,
                    Height = item.Height,
                    Icon = LoadBitmap(Path.Combine(imageDir, item.ImageFile)),
                    CategoryIcon = TypeIconFile.TryGetValue(item.Category, out var file)
                        ? LoadBitmap(Path.Combine(typeDir, file))
                        : null,
                });
            }
        }
        catch (Exception ex)
        {
            // 缺 ACE 驱动时以前这里会把异常抛回 UI 线程直接闪退；现在留在本页显示安装提示
            _all = new List<CatalogEntry>();
            _loadError = ex;
        }

        BuildFilters();
        ApplyFilter();
        UpdateLoadState();
    }

    private void UpdateLoadState()
    {
        if (_loadError is null)
        {
            ContentGrid.Visibility = Visibility.Visible;
            ErrorPanel.Visibility = Visibility.Collapsed;
            return;
        }

        var notice = DatabaseNotice.From(_loadError);
        ContentGrid.Visibility = Visibility.Collapsed;
        ErrorPanel.Visibility = Visibility.Visible;
        ErrorTitle.Text = notice.Title;
        ErrorBody.Text = notice.Body;
        ErrorRetryButton.Content = I18n.T("ui.db_retry");
        ErrorHelpButton.Content = I18n.T("ui.db_open_download");
        ErrorHelpButton.Visibility = notice.CanInstallRuntime ? Visibility.Visible : Visibility.Collapsed;
        ErrorBackButton.Content = I18n.T(HostWindow is null ? "ui.db_back_home" : "ui.close");
    }

    private void OnRetryClick(object sender, RoutedEventArgs e) => LoadCatalog();

    private async void OnOpenRuntimeDownloadClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await Windows.System.Launcher.LaunchUriAsync(new Uri(DatabaseNotice.RuntimeDownloadUrl));
        }
        catch
        {
            // 没有默认浏览器时忽略；提示正文里已经写明需要安装 64 位 Access Runtime
        }
    }

    private static BitmapImage? LoadBitmap(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            return new BitmapImage(new Uri(Path.GetFullPath(path)));
        }
        catch
        {
            return null;
        }
    }

    // ---------- 筛选器 ----------

    private void BuildFilters()
    {
        var outlines = _all.Select(x => (x.Width, x.Height)).Distinct()
            .OrderBy(x => x.Width * x.Height).ThenBy(x => x.Width).ToList();

        OutlineList.Items.Clear();
        _outlineButtons.Clear();

        AddFilter(OutlineList, _outlineButtons, I18n.T("ui.all"), "ALL", 66, _outlines,
            () => { _outlines.Clear(); ApplyFilter(); });

        foreach (var (w, h) in outlines)
        {
            var tag = $"{w}×{h}";
            AddFilter(OutlineList, _outlineButtons, tag, tag, 66, _outlines, ApplyFilter);
        }

        QualityList.Items.Clear();
        _qualityButtons.Clear();
        AddFilter(QualityList, _qualityButtons, I18n.T("ui.all"), "ALL", 140, _qualities,
            () => { _qualities.Clear(); ApplyFilter(); });

        foreach (var q in QualityOrder)
        {
            AddFilter(QualityList, _qualityButtons, q, q, 140, _qualities, ApplyFilter,
                Theme.QualityBrush(q));
        }

        CategoryList.Items.Clear();
        _categoryButtons.Clear();
        AddFilter(CategoryList, _categoryButtons, I18n.T("ui.all"), "ALL", 140, _categories,
            () => { _categories.Clear(); ApplyFilter(); });

        foreach (var c in TypeOrder)
        {
            var icon = TypeIconFile.TryGetValue(c, out var file)
                ? LoadBitmap(Path.Combine(AppPaths.TypeIconDir, file))
                : null;
            AddFilter(CategoryList, _categoryButtons, c, c, 140, _categories, ApplyFilter, null, icon);
        }

        HighlightSet(_outlineButtons, _outlines);
        HighlightSet(_qualityButtons, _qualities);
        HighlightSet(_categoryButtons, _categories);
    }

    private void AddFilter(ItemsControl host, List<Button> registry, string label,
        string tag, double width, HashSet<string> selected, Action refresh,
        Brush? accent = null, BitmapImage? icon = null)
    {
        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Center,
        };

        if (icon != null)
        {
            content.Children.Add(new Image { Source = icon, Width = 14, Height = 14 });
        }

        content.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var button = new Button
        {
            Content = content,
            Width = width,
            Height = 32,
            Margin = new Thickness(0, 0, 8, 8),
            Padding = new Thickness(6, 0, 6, 0),
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0x1F, 0x22, 0x28)),
            BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0x2A, 0x2E, 0x36)),
            BorderThickness = new Thickness(1),
            Foreground = accent ?? new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0xD8, 0xDC, 0xE2)),
        };

        button.Tag = tag;
        button.Click += (_, _) =>
        {
            if (tag == "ALL")
            {
                selected.Clear();
            }
            else if (!selected.Add(tag))
            {
                selected.Remove(tag);
            }

            HighlightSet(registry, selected);
            refresh();
        };

        registry.Add(button);
        host.Items.Add(button);
    }

    private static void HighlightSet(List<Button> buttons, HashSet<string> selected)
    {
        foreach (var button in buttons)
        {
            var tag = button.Tag as string ?? "";
            var on = tag == "ALL" ? selected.Count == 0 : selected.Contains(tag);
            button.Background = new SolidColorBrush(on
                ? Windows.UI.Color.FromArgb(255, 0x2E, 0x5A, 0x46)
                : Windows.UI.Color.FromArgb(255, 0x1F, 0x22, 0x28));
            button.BorderBrush = new SolidColorBrush(on
                ? Windows.UI.Color.FromArgb(255, 0x5F, 0xD3, 0x8D)
                : Windows.UI.Color.FromArgb(255, 0x2A, 0x2E, 0x36));
        }
    }

    private void ApplyFilter()
    {
        var query = _all.AsEnumerable();
        if (_qualities.Count > 0) query = query.Where(x => _qualities.Contains(x.Quality));
        if (_categories.Count > 0) query = query.Where(x => _categories.Contains(x.Category));
        if (_outlines.Count > 0) query = query.Where(x => _outlines.Contains($"{x.Width}×{x.Height}"));

        _view.Clear();
        foreach (var entry in query) _view.Add(entry);
        UpdateFooter();
    }

    /// <summary>底部的平均价值和件数要跟着筛选结果走，不是全库。</summary>
    private void UpdateFooter()
    {
        var count = _view.Count;
        var avg = count == 0 ? 0 : _view.Average(x => x.Value);
        AverageValue.Text = avg.ToString("N2", CultureInfo.InvariantCulture);
        CountLabel.Text = $"{I18n.T("ui.total_items")} {count}";
    }

    /// <summary>从结算弹窗打开的独立窗口时，返回就关窗口。</summary>
    public Window? HostWindow { get; set; }

    private void OnBackClick(object sender, RoutedEventArgs e)
    {
        if (HostWindow is not null)
        {
            HostWindow.Close();
            return;
        }

        App.CurrentWindow?.NavigateTo("main");
    }
}

/// <summary>图鉴卡片的数据。</summary>
public sealed class CatalogEntry
{
    public string Name { get; set; } = "";
    public string Category { get; set; } = "";
    public string Quality { get; set; } = "";
    public string Outline { get; set; } = "";
    public string ValueText { get; set; } = "";
    public double Value { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public BitmapImage? Icon { get; set; }
    public BitmapImage? CategoryIcon { get; set; }

    public Brush QualityBrush => Theme.QualityBrush(Quality);
    public Brush QualityForeground => Theme.TextOn(Quality);
}
