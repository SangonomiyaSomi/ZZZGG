using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DukeApp.Core;
using DukeApp.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using OpenCvSharp;
using XamlGrid = Microsoft.UI.Xaml.Controls.Grid;

namespace DukeApp.Pages;

public sealed partial class AuctionPage : Page
{
    private sealed class StatRow
    {
        public string Key = "";
        public string Label = "";
        public string Quality = "";
        public bool IsType;
        public int Items;
        public long Value;
        public int Cells;

        // 玩家手填过的格子，本局内不再被识别结果覆盖
        public bool ItemsManual;
        public bool ValueManual;
        public bool CellsManual;

        // 平均单价：手填过就锁定，本局不再按 总值/件数 重算
        public bool AvgManual;
        public long AvgManualValue;

        public long Avg => AvgManual ? AvgManualValue : (Items > 0 ? Value / Items : 0);
    }

    private readonly List<StatRow> _rarityRows = new();
    private readonly List<StatRow> _typeRows = new();
    private CancellationTokenSource? _cts;
    private string _signature = "";
    private ScanResult? _lastScan;
    private TableEstimator.Result? _lastTable;
    private AuctionCapture? _lastCapture;
    // 界面上「整箱期望 / 保守 / 上限」三个数字的当前显示值（导出用）
    private double _uiExpected, _uiConservative, _uiCap;
    // 估值有没有用到玩家填的表格：uniform = 纯按品质均匀，table_weighted = 用了表格约束
    private string _probabilitySource = "uniform";
    // 玩家手填数据的权重：一局内他填的是已知量，数据库里的参数只是历史猜测。
    // 整箱总价值给 0.80，每格平均单价（更直接）给 0.85。
    private const double PlayerBoxWeight = 0.80;
    private const double PlayerPerCellWeight = 0.85;

    /// <summary>把一帧识别结果压成可序列化的快照。</summary>
    private AuctionCapture Capture(ScanResult scan, (long Low, long High)? reference)
    {
        var layout = BoardLayout.Build(scan.Board);
        var capture = new AuctionCapture
        {
            CapturedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            Mode = StatsData.Current.Mode,
            RefLow = reference?.Low,
            RefHigh = reference?.High,
            Items = scan.Board.Items.Count,
            KnownCells = layout.KnownCells,
            HiddenCells = layout.HiddenCells,
            BlindBoxCells = layout.BlindBoxCells,
            Expected = scan.Expected,
            Conservative = scan.Conservative,
            Cap = scan.BidCap,
        };
        for (var i = 0; i < scan.Board.Items.Count; i++)
        {
            var item = scan.Board.Items[i];
            var expected = i < scan.Estimates.Count ? scan.Estimates[i].Expected : 0;
            capture.Cells.Add(new CapturedCell
            {
                Col = item.Col,
                Row = item.Row,
                SpanCols = item.SpanCols,
                SpanRows = item.SpanRows,
                Quality = item.Quality,
                Type = item.Type,
                Hue = item.Hue is { } hue ? Math.Round(hue, 1) : null,
                OutlineKnown = item.OutlineKnown,
                ItemId = item.ItemId,
                ItemName = item.ItemName,
                Score = Math.Round(item.ItemScore, 4),
                Expected = Math.Round(expected, 0),
            });
        }
        foreach (var row in _rarityRows.Concat(_typeRows))
        {
            capture.Table.Add(new CapturedStat
            {
                Key = row.Key,
                Items = row.Items,
                Value = row.Value,
                Cells = row.Cells,
                ItemsManual = row.ItemsManual,
                ValueManual = row.ValueManual,
                CellsManual = row.CellsManual,
            });
        }
        capture.PerCellAvg = _avgValueInput;
        capture.UserCells = _userCellsInput;
        capture.MinCells = _minCellsInput ?? 96;
        capture.MaxCells = _maxCellsInput ?? 120;

        // 这些数是「局内最后一块稳定板面」的，就地算进快照。
        // 不能等到导出时再从 _lastScan 推——那可能已经是结算界面的识别结果。
        var revealed = scan.Board.Items.Sum(i => i.AreaCells);
        var inferred = _lastTable?.InferredCells ?? 0;
        var rate = layout.BlindBoxCells > 0 ? (double)revealed / layout.BlindBoxCells : 0;
        capture.RevealedCells = revealed;
        capture.InferredCells = inferred;
        capture.TotalCells = Math.Max(revealed + inferred, _userCellsInput ?? 0);
        capture.RevealRate = Math.Round(rate, 4);
        capture.Confidence = rate >= 0.80 ? "high" : rate >= 0.50 ? "mid" : "low";
        capture.EnclosedRegions = (_lastTable?.EnclosedRegions ?? new())
            .Where(r => r.Cells <= 12 && r.Width <= 4 && r.Height <= 4)
            .Select(r => $"{r.Quality}{r.Width}x{r.Height}")
            .ToList();
        return capture;
    }

    /// <summary>局内最后一块稳定板面的快照（结算一出来画面就不可靠了）。</summary>
    private sealed class AuctionCapture
    {
        public string CapturedAt { get; set; } = "";
        public string Mode { get; set; } = "";
        public long? RefLow { get; set; }
        public long? RefHigh { get; set; }
        public int Items { get; set; }
        public int KnownCells { get; set; }
        public int HiddenCells { get; set; }
        public int BlindBoxCells { get; set; }
        public double Expected { get; set; }
        public double Conservative { get; set; }
        public double Cap { get; set; }
        public long? PerCellAvg { get; set; }
        public int? UserCells { get; set; }
        public int MinCells { get; set; }
        public int MaxCells { get; set; }
        // 界面上另外几处玩家能看到的数：三档估值、已揭示/推断/总格数、揭示率、可信度
        public double? DisplayExpected { get; set; }
        public double? DisplayConservative { get; set; }
        public double? DisplayCap { get; set; }
        public int RevealedCells { get; set; }
        public int InferredCells { get; set; }
        public int TotalCells { get; set; }
        public double RevealRate { get; set; }
        public string Confidence { get; set; } = "";
        public string ProbabilitySource { get; set; } = "";
        public List<string> EnclosedRegions { get; set; } = new();
        public List<CapturedCell> Cells { get; set; } = new();
        public List<CapturedStat> Table { get; set; } = new();
    }

    private sealed class CapturedCell
    {
        public int Col { get; set; }
        public int Row { get; set; }
        public int SpanCols { get; set; }
        public int SpanRows { get; set; }
        public string? Quality { get; set; }
        public string? Type { get; set; }
        public double? Hue { get; set; }
        public bool OutlineKnown { get; set; }
        public int? ItemId { get; set; }
        public string? ItemName { get; set; }
        public double Score { get; set; }
        public double Expected { get; set; }
        public string? CorrectedName { get; set; }
        // 玩家在界面上做过什么：勾选「已知」、手填期望价、手改轮廓
        public bool UserKnown { get; set; }
        public double? UserValue { get; set; }
        public bool OutlineOverridden { get; set; }
        // 界面上「期望价值」那一列实际显示的数字
        public double? DisplayValue { get; set; }
    }

    private sealed class CapturedStat
    {
        public string Key { get; set; } = "";
        public int? Items { get; set; }
        public long? Value { get; set; }
        public int? Cells { get; set; }
        public bool ItemsManual { get; set; }
        public bool ValueManual { get; set; }
        public bool CellsManual { get; set; }
        public long? Avg { get; set; }
        public bool AvgManual { get; set; }
        public long AvgManualValue { get; set; }
    }
    private MonteCarlo.Result? _lastMonteCarlo;
    /// <summary>
    /// 场次级校准：ModeFactor 是「真实箱值 ÷ 候选池期望」的实测中位比倒数，
    /// 乘到每个格子的期望上。v1.3.0 用 68 局回放重新拟合为 0.88 / 1.43 / 1.22
    /// （旧值 1.04 / 2.97 / 2.09 会把信息很全的局抬到实际的 2 倍以上）。
    /// 已认出具体藏品时不再乘任何系数（见 <see cref="KnownValue"/>）。
    /// </summary>
    private static Dictionary<string, double> BuildScale(string modeId)
    {
        var factor = ValueModel.ModeFactor(modeId);
        return ValueModel.Qualities.ToDictionary(q => q, _ => factor);
    }
    private Dictionary<string, double> _valueScale = new();

    /// <summary>藏品 ID → 数据库基准价，认出具体藏品时直接把真实价值算出来。</summary>
    private Dictionary<int, double> _poolValueById = new();

    /// <summary>
    /// 这一格认出具体藏品时，价值就是数据库里的基准价（结算箱值 = 件值之和，
    /// 实测 ratio≈1.00，不要再乘 tbBlindBox.K，否则整箱会系统性高估）。
    /// 认不出来返回 null，交给候选池期望去估。
    /// </summary>
    private double? KnownValue(PlacedItem item)
    {
        if (item.ItemId is not { } id) return null;
        if (!_poolValueById.TryGetValue(id, out var value) || value <= 0) return null;
        return value;
    }

    // 玩家手标的「这格我知道是什么藏品」：勾上之后期望价值可以手动填真实价格
    private readonly HashSet<string> _knownCells = new();
    private readonly Dictionary<string, string> _qualityOverrides = new();
    // 结算弹窗里玩家手动改对的藏品名（本局有效，导出时带上）
    private readonly Dictionary<string, string> _settleCorrections = new();
    private readonly Dictionary<string, string> _settleQualityFixes = new();
    /// <summary>本局自动归档的 json 路径，手动修正后要按它重写一份。</summary>
    private string? _lastArchiveJson;
    private string _filterQuality = "";
    private string _filterOutline = "";
    private string _filterKnown = "";
    private readonly Dictionary<string, long> _cellValues = new();
    // 玩家手改的轮廓（未知轮廓时识别成 1×1，人可以照着虚线框自己判断）
    private readonly Dictionary<string, (int Cols, int Rows)> _outlineOverrides = new();
    // 表格下方的四个输入：每格平均价值、最少格数、最多格数、用户觉得的总格数
    private long? _avgValueInput;
    private int? _minCellsInput;
    private int? _maxCellsInput;
    private int? _userCellsInput;
    private string _settleSignature = "";
    private bool _settleLearned;
    private DateTime? _settleSeenAt;
    private DateTime _settleOcrAt = DateTime.MinValue;
    private long? _lastBoxValue;
    private long? _lastWinnerCost;
    private int _settleCells;
    private DateTime _settleCellsAt = DateTime.MinValue;
    private string? _pendingMode;
    private bool _ready;
    private DateTime _lastOcr = DateTime.MinValue;
    private IReadOnlyList<Item> _pool = Array.Empty<Item>();
    private Dictionary<string, double> _hues = new();
    private bool _loaded;
    private Exception? _dataError;

    public AuctionPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        Theme.Changed += OnThemeChanged;
        I18n.Changed += OnThemeChanged;
        BuildTables();
        BuildFilters();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_loaded) return;
        _loaded = true;
        RefreshLabels();

        // 最少/最多格数是全局的，从设置里带出来
        var set = AppSettings.Current;
        MinCellsInput.Text = set.MinCells.ToString();
        MaxCellsInput.Text = set.MaxCells.ToString();
        _ready = true;

        // 调试用：DUKE_TABLE_HINT="C:74:27,B:32:11" = 品质:占格:件数
        var preset = Environment.GetEnvironmentVariable("DUKE_TABLE_HINT");
        if (!string.IsNullOrEmpty(preset))
        {
            foreach (var part in preset.Split(','))
            {
                var bits = part.Split(':');
                if (bits.Length < 2) continue;
                var row = _rarityRows.FirstOrDefault(r => r.Key == bits[0].Trim());
                if (row is null || !int.TryParse(bits[1].Trim(), out var cells)) continue;
                row.Cells = cells;
                row.CellsManual = true;
                if (bits.Length > 2 && int.TryParse(bits[2].Trim(), out var items))
                {
                    row.Items = items;
                    row.ItemsManual = true;
                }
            }
        }

        // 用已积累的实战数据反解各品质有效单价（局数少时会自动缩回全库均值）
        try
        {
            _valueScale = BuildScale(StatsData.Current.Mode);
        }
        catch
        {
            _valueScale = new Dictionary<string, double>();
        }

        StartPolling();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
    }

    private void OnThemeChanged()
    {
        if (DispatcherQueue.HasThreadAccess) RefreshLabels();
        else DispatcherQueue.TryEnqueue(RefreshLabels);
    }

    private void BuildTables()
    {
        foreach (var q in ProbabilityStore.Qualities)
        {
            _rarityRows.Add(new StatRow { Key = q, Label = q, Quality = q });
        }
        var types = new[] { "战术装备", "工业物资", "珠宝饰品", "音像文件", "收藏纪念", "日用服饰" };
        foreach (var t in types)
        {
            _typeRows.Add(new StatRow { Key = t, Label = t, IsType = true });
        }
    }

    private void RefreshLabels()
    {
        Root.Background = Theme.Brush(Theme.Background);
        ExpectedTitle.Text = I18n.T("ui.expected");
        LowLabel.Text = I18n.T("ui.conservative");
        CapLabel.Text = I18n.T("ui.cap");
        RefLabel.Text = I18n.T("ui.reference");
        RefValue.Text = "—";
        HdrItems.Text = I18n.T("ui.total_items");
        HdrValue.Text = I18n.T("ui.total_value");
        HdrAvg.Text = I18n.T("ui.avg_price");
        HdrCells.Text = I18n.T("ui.total_cells");
        RaritySection.Text = I18n.T("ui.rarity");
        TypeSection.Text = I18n.T("ui.type");
        EditHint.Text = I18n.T("ui.edit_hint");
        AvgValueLabel.Text = I18n.T("ui.avg_value_label");
        CellsLabel.Text = I18n.T("ui.cells_label");
        MinCellsLabel.Text = I18n.T("ui.min_cells");
        MaxCellsLabel.Text = I18n.T("ui.max_cells");
        UserCellsLabel.Text = I18n.T("ui.user_cells");
        ToolTipService.SetToolTip(AvgValueInput, I18n.T("ui.avg_value_hint"));
        ToolTipService.SetToolTip(MinCellsInput, I18n.T("ui.min_cells"));
        ToolTipService.SetToolTip(MaxCellsInput, I18n.T("ui.max_cells"));
        ToolTipService.SetToolTip(UserCellsInput, I18n.T("ui.user_cells"));
        ColPos.Text = I18n.T("ui.position");
        ColOutline.Text = I18n.T("ui.outline");
        ColQuality.Text = I18n.T("ui.quality");
        ColNote.Text = I18n.T("ui.note");
        ColExpected.Text = I18n.T("ui.expected_value");
        ColKnown.Text = I18n.T("ui.known_short");
        BackButton.Content = "\u21A9";
        SettingsButton.Content = "!";
        UpdateRoundText();
        RebuildTableViews();
        RefreshDataErrorText();
    }

    private void UpdateRoundText()
    {
        var stats = StatsData.Current;
        RoundText.Text = I18n.T("ui.mode_now", I18n.T("ui." + MainPage.ModeKey(stats.Mode)));
    }

    private void StartPolling()
    {
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;

        Task.Run(async () =>
        {
            List<Item> loadedPool;
            Dictionary<string, double> hues;
            try
            {
                var db = Database.Find();
                if (db is null) throw DatabaseUnavailableException.FileMissing();
                loadedPool = Database.LoadItems(db);
                hues = Database.LoadQualityHues(db);
            }
            catch (Exception ex)
            {
                // 读库失败以前会被无声地留在后台任务里：界面一直空等，用户不知道要装 Access Runtime
                DispatcherQueue.TryEnqueue(() => ShowDataError(ex));
                return;
            }

            var valueById = new Dictionary<int, double>(loadedPool.Count);
            foreach (var p in loadedPool)
                if (p.Value > 0) valueById[p.AuctionId] = p.Value;
            _pool = loadedPool;
            _poolValueById = valueById;
            _hues = hues;
            DispatcherQueue.TryEnqueue(() =>
            {
                HideDataError();
                StatusText.Text = I18n.T("ui.loaded", _pool.Count);
            });

            try
            {
                var debugImage = Environment.GetEnvironmentVariable("DUKE_IMAGE");
                while (!token.IsCancellationRequested)
                {
                    Mat? frame = null;
                    ScanResult? scan = null;
                    (long Low, long High)? valuation = null;
                    long? boxValue = null;
                    long? winnerCost = null;
                    try
                    {
                        frame = !string.IsNullOrEmpty(debugImage)
                            ? Cv2.ImRead(debugImage, ImreadModes.Color)
                            : ScreenCapture.Grab();

                        // 先用 ~10ms 判断是不是已经回到场次选择界面。是的话不必做整板识别（省 ~160ms），
                        // 这样从「点继续」到窗口切回主界面能压在 0.5 秒内。
                        var lobby = frame is null || frame.Empty() ? null : ModeDetector.Detect(frame);
                        if (lobby is not null && _settleLearned)
                        {
                            if (lobby == _pendingMode)
                            {
                                DispatcherQueue.TryEnqueue(() => App.CurrentWindow?.NavigateTo("main"));
                                frame?.Dispose();
                                continue;
                            }

                            _pendingMode = lobby;
                            await Task.Delay(60, token).ConfigureAwait(false);
                            frame?.Dispose();
                            continue;
                        }
                        _pendingMode = null;

                        scan = Scanner.ReadBoard(frame!, _pool, _hues, 8, _valueScale);

                        if (scan is { Kind: BoardKind.Auction })
                        {
                            // 板面变了立刻 OCR；板面没变但隔了 1.5 秒也重读一次，
                            // 因为参考估值会跟着回合推进自己变，不对应板面变化
                            if (scan.Signature != _signature
                                || (DateTime.UtcNow - _lastOcr).TotalSeconds >= 1.5)
                            {
                                valuation = ValuationReader.Read(frame!);
                                _lastOcr = DateTime.UtcNow;
                            }
                        }
                        else if (scan is { Kind: BoardKind.Settlement })
                        {
                            // 结算画面的藏品是一件一件飞进来的，数字也是最后才亮。
                            // 判据：占格数 >= 96（最少一局也不低于这个数）且 2 秒内不再变化，
                            // 说明飞入动画放完了，这时候再去读数字；读不到就每 0.5 秒重试。
                            _settleSeenAt ??= DateTime.UtcNow;

                            var (_, cellsNow, _) = Scanner.Summarize(scan.Board);
                            if (cellsNow != _settleCells)
                            {
                                _settleCells = cellsNow;
                                _settleCellsAt = DateTime.UtcNow;
                            }

                            // 藏品是一件一件飞进来的，占格数只要连续 2 秒不再变化就说明放完了。
                            // 门槛 60 格：真结算最少 96 格（识别会低估），局内被误判时通常远小于这个数。
                            var boardReady = _settleCells >= 60
                                && (DateTime.UtcNow - _settleCellsAt).TotalSeconds >= 2.0;
                            var settleGiveUp =
                                (DateTime.UtcNow - _settleSeenAt.Value).TotalSeconds >= 10.0;

                            if (!_settleLearned && (boardReady || settleGiveUp)
                                && (DateTime.UtcNow - _settleOcrAt).TotalSeconds >= 0.5)
                            {
                                _settleOcrAt = DateTime.UtcNow;
                                var nums = ValuationReader.ReadSettlementNumbers(frame!);
                                boxValue = nums.BoxValue;
                                winnerCost = nums.WinnerCost;

                                // 记住最后读到的一次，后面那帧没读出来也别丢
                                if (boxValue is not null) _lastBoxValue = boxValue;
                                if (winnerCost is not null) _lastWinnerCost = winnerCost;
                            }

                            boxValue ??= _lastBoxValue;
                            winnerCost ??= _lastWinnerCost;
                        }
                    }
                    catch (Exception ex)
                    {
                        // 抓屏或识别失败：写下来方便排查，下一轮再试
                        try
                        {
                            System.IO.File.WriteAllText(
                                System.IO.Path.Combine(AppPaths.DataDir, "last_error.txt"),
                                $"{DateTime.Now:O}{Environment.NewLine}{ex}");
                        }
                        catch
                        {
                        }
                    }

                    if (scan is not null)
                    {
                        _pendingMode = null;
                        if (scan.Kind == BoardKind.Settlement)
                        {
                            // 结算界面：占格数稳定（动画放完）后学习，同一局只学一次
                            _settleSeenAt ??= DateTime.UtcNow;

                            var (_, cellsNow, _) = Scanner.Summarize(scan.Board);
                            if (cellsNow != _settleCells)
                            {
                                _settleCells = cellsNow;
                                _settleCellsAt = DateTime.UtcNow;
                            }

                            var boardReady = _settleCells >= 60
                                && (DateTime.UtcNow - _settleCellsAt).TotalSeconds >= 2.0;
                            var giveUp = (DateTime.UtcNow - _settleSeenAt.Value).TotalSeconds >= 25.0;

                            // 至少要读到「盲盒价值」才学习——没有它就只能学件数，
                            // 而「件数 → 实际价值」这条观测是反解有效单价的唯一数据源。
                            // 25 秒还读不到才认栽，先把件数学掉。
                            var haveValue = boxValue is not null;

                            if (!_settleLearned && (boardReady || giveUp)
                                && scan.Signature != _settleSignature
                                && (haveValue || giveUp))
                            {
                                _settleSignature = scan.Signature;
                                _settleLearned = true;
                                LearnFromSettlement(scan, boxValue, winnerCost, frame);
                            }
                        }
                        else
                        {
                            if (_settleLearned)
                            {
                                // 刚结束一局，清掉上一局的数字，免得下一局 OCR 失败时被沿用
                                _lastBoxValue = null;
                                _lastWinnerCost = null;
                                _settleOcrAt = DateTime.MinValue;
                                _settleCells = 0;
                                _settleCellsAt = DateTime.MinValue;
                            }

                            _settleLearned = false;
                            _settleSeenAt = null;
                            // 不在结算界面时也要把占格记录清掉，否则两次误判之间会
                            // 用同一个 _settleCellsAt 凑出「稳定 2 秒」而提前弹窗
                            _settleCells = 0;
                            _settleCellsAt = DateTime.MinValue;
                            var sig = scan.Signature;
                            if (sig != _signature)
                            {
                                _signature = sig;
                                var captured = scan;
                                var value = valuation;
                                // 最后一块稳定板面留档：结算弹出来画面就变了，导出要靠它
                                _lastCapture = Capture(captured, value);
                                DispatcherQueue.TryEnqueue(() => Render(captured, value));
                            }
                            else if (valuation is { } fresh)
                            {
                                // 板面没变，但游戏给的参考估值变了，单独刷新那一块
                                DispatcherQueue.TryEnqueue(() =>
                                    RefValue.Text = $"{fresh.Low:N0} ~ {fresh.High:N0}");
                            }
                        }
                    }
                    // 识别不到板面就什么都不做：过场动画期间界面保持不变，等下一帧

                    await Task.Delay(60, token).ConfigureAwait(false);
                    frame?.Dispose();
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                // 抓屏/识别循环之外的意外错误：写日志并放到状态栏，别让任务静默失败
                try
                {
                    File.WriteAllText(
                        Path.Combine(AppPaths.DataDir, "last_error.txt"),
                        $"{DateTime.Now:O}{Environment.NewLine}{ex}");
                }
                catch
                {
                }
                DispatcherQueue.TryEnqueue(() => StatusText.Text = ex.Message);
            }
        }, token);
    }

    /// <summary>整页显示数据库不可用原因，保留重试 / 下载 / 返回首页。</summary>
    private void ShowDataError(Exception exception)
    {
        _dataError = exception;
        RefreshDataErrorText();
        BodyGrid.Visibility = Visibility.Collapsed;
        StatusText.Visibility = Visibility.Collapsed;
        DataErrorPanel.Visibility = Visibility.Visible;
    }

    private void HideDataError()
    {
        _dataError = null;
        DataErrorPanel.Visibility = Visibility.Collapsed;
        BodyGrid.Visibility = Visibility.Visible;
        StatusText.Visibility = Visibility.Visible;
    }

    private void RefreshDataErrorText()
    {
        if (_dataError is null) return;
        var notice = DatabaseNotice.From(_dataError);
        DataErrorTitle.Text = notice.Title;
        DataErrorBody.Text = notice.Body;
        DataErrorRetryButton.Content = I18n.T("ui.db_retry");
        DataErrorHelpButton.Content = I18n.T("ui.db_open_download");
        DataErrorHelpButton.Visibility = notice.CanInstallRuntime ? Visibility.Visible : Visibility.Collapsed;
        DataErrorBackButton.Content = I18n.T("ui.db_back_home");
    }

    private void OnRetryDataClick(object sender, RoutedEventArgs e) => StartPolling();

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

    private void OnLeaveErrorClick(object sender, RoutedEventArgs e) => App.CurrentWindow?.NavigateTo("main");

    /// <summary>
    /// 把这局「认出来 / 被手动修正过」的藏品写回 Probability1/2/3 的条件概率表。
    /// 只信两种来源：玩家手动修正的名字，或图案匹配得分够高的结果；其余不动表。
    /// 写库放后台线程，失败不影响结算流程。
    /// </summary>
    private void LearnConditionTable(ScanResult scan)
    {
        var dbPath = Database.Find();
        if (dbPath is null || _pool.Count == 0) return;

        var mode = StatsData.Current.Mode;
        var hits = new List<ConditionTable.Hit>();
        foreach (var item in scan.Board.Items)
        {
            var key = $"c{item.Col}r{item.Row}";
            var id = 0;
            if (_settleCorrections.TryGetValue(key, out var fixedName))
            {
                id = _pool.FirstOrDefault(p => p.DisplayName == fixedName || p.Name == fixedName)
                    ?.AuctionId ?? 0;
            }
            else if (item.ItemId is { } matched && item.ItemScore >= 0.50)
            {
                id = matched;
            }
            if (id <= 0) continue;

            var condition = ConditionTable.IndexFor(Scanner.ToObservation(item));
            if (condition < 0) continue;
            hits.Add(new ConditionTable.Hit(mode, id, condition));
        }
        if (hits.Count == 0) return;

        var pool = _pool.ToList();
        _ = Task.Run(() =>
        {
            try
            {
                ConditionTable.Apply(dbPath, pool, hits);
            }
            catch
            {
                // 数据库被占用 / 只读时跳过，下次导入历史时还会再学
            }
        });
    }

    /// <summary>结算界面：统计本局各品质件数与总占格，修正概率，然后回主界面。</summary>
    private void LearnFromSettlement(ScanResult scan, long? boxValue, long? winnerCost, Mat? frame)
    {
        var (counts, cells, items) = Scanner.Summarize(scan.Board);
        var stats = StatsData.Current;
        ProbabilityStore.Learn(stats.Mode, counts, cells);
        LearnConditionTable(scan);

        // 这一局的账：赚/亏 = 盲盒价值 − 获拍者花费
        long? profit = boxValue is { } bv && winnerCost is { } wc ? bv - wc : null;

        // 主界面顶部显示「上一局」的盈亏比例（实际价值 ÷ 我方三种估值）
        var estimates = scan.Board.Items
            .Select(i => Valuation.EstimateFor(_pool.ToList(), Scanner.ToObservation(i), _valueScale))
            .ToList();
        var advice = Valuation.Advice(estimates);
        var expected = (long)advice.Expected;
        stats.RecordLast(
            profit ?? 0, boxValue, expected, (long)advice.Conservative, (long)advice.BidCap, stats.Mode);

        // 留一条「品质分布 → 实际价值」的观测，攒够局数后 ValueModel 会反解各品质有效单价
        if (boxValue is { } observedValue)
            stats.RecordObservation(stats.Mode, counts, observedValue);

        // 每局学完自动归档一份（不依赖用户点「导出」），以后打包/换版本都不会丢
        try
        {
            var autoSnapshot = frame?.Clone();
            _lastArchiveJson = ExportSettlement(
                scan, autoSnapshot, _settleCorrections, _settleQualityFixes, _lastCapture, boxValue, winnerCost, "history");
        }
        catch
        {
            // 归档失败不影响学习
        }

        try
        {
            _valueScale = BuildScale(StatsData.Current.Mode);
        }
        catch
        {
            // 解不出来就算了，保持上一次的缩放
        }

        DispatcherQueue.TryEnqueue(() =>
        {
            // 局内状态栏不再显示「已学习 N 件」，这条信息只在结算弹窗里给
            // 学完之后先别让主界面把同一张结算图再抓回来
            if (App.CurrentWindow is not null)
                App.CurrentWindow.SuppressAutoJumpUntil = DateTime.Now.AddSeconds(3);
            // 新的一局：手填保护清零
            ResetManualFlags();
            _ = ShowSettlementDialogAsync(profit, boxValue, winnerCost, items, scan, frame);
        });
    }

    /// <summary>底部三组筛选：品质 / 轮廓 / 已知。</summary>
    private void BuildFilters()
    {
        var all = I18n.T("ui.all");
        FillCombo(FQuality, new[] { ("", all) }
            .Concat(new[] { "C", "B", "A", "S", "Z" }.Select(q => (q, q))));
        FillCombo(FOutline, new[] { ("", all) }
            .Concat(OutlineSizes.Select(s => (s, s.Replace("x", "x")))));
        FillCombo(FKnown, new[] { ("", all), ("known", I18n.T("ui.known_only")), ("unknown", I18n.T("ui.unknown_only")) });
    }

    private static readonly string[] OutlineSizes =
    {
        "1x1", "1x2", "2x1", "2x2", "2x3", "3x2", "3x3", "3x4", "4x3",
    };

    private static void FillCombo(ComboBox box, IEnumerable<(string Value, string Text)> items)
    {
        box.Items.Clear();
        foreach (var (value, text) in items)
        {
            box.Items.Add(new ComboBoxItem { Content = text, Tag = value });
        }
        box.SelectedIndex = 0;
    }

    private void OnFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        _filterQuality = ReadTag(FQuality);
        _filterOutline = ReadTag(FOutline);
        _filterKnown = ReadTag(FKnown);
        if (_lastScan is not null) RenderItems(_lastScan);
    }

    private static string ReadTag(ComboBox box) =>
        (box.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
    private void ResetManualFlags()
    {
        foreach (var row in _rarityRows.Concat(_typeRows))
        {
            row.ItemsManual = false;
            row.ValueManual = false;
            row.CellsManual = false;
            row.AvgManual = false;
            row.AvgManualValue = 0;
        }
        _knownCells.Clear();
        _cellValues.Clear();
        _qualityOverrides.Clear();
        _settleCorrections.Clear();
        _settleQualityFixes.Clear();
        _outlineOverrides.Clear();
        _avgValueInput = null;
        _userCellsInput = null;
        // 最少/最多格数是全局设定，不跟着单局清
    }

    /// <summary>
    /// 把这一局的截图和逐块识别结果写进 data\exports\，方便离线比对调算法。
    /// </summary>
    private string ExportSettlement(
        ScanResult scan,
        Mat? snapshot,
        IReadOnlyDictionary<string, string> corrections,
        IReadOnlyDictionary<string, string> qualityFixes,
        AuctionCapture? auction,
        long? boxValue,
        long? winnerCost)
    {
        return ExportSettlement(scan, snapshot, corrections, qualityFixes, auction, boxValue, winnerCost, "exports");
    }

    /// <summary>写一份结算快照（png + json）。folder 是 data 下的子目录名。</summary>
    private string ExportSettlement(
        ScanResult scan,
        Mat? snapshot,
        IReadOnlyDictionary<string, string> corrections,
        IReadOnlyDictionary<string, string> qualityFixes,
        AuctionCapture? auction,
        long? boxValue,
        long? winnerCost,
        string folder)
    {
        var dir = Path.Combine(AppPaths.DataDir, folder);
        Directory.CreateDirectory(dir);
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");

        if (snapshot is not null)
        {
            Cv2.ImWrite(Path.Combine(dir, $"settle-{stamp}.png"), snapshot);
        }

        var json = BuildPayload(scan, corrections, qualityFixes, auction, boxValue, winnerCost);
        // 不写 BOM：Python 的 json.load 默认不吃 BOM
        var jsonPath = Path.Combine(dir, $"settle-{stamp}.json");
        File.WriteAllText(jsonPath, json, new System.Text.UTF8Encoding(false));

        snapshot?.Dispose();
        return jsonPath;
    }

    /// <summary>
    /// 导出前把「玩家现在改成了什么、界面上正显示什么」刷进快照。
    /// 快照本身只在识别结果变化时生成，玩家手填/勾选之后不会重算，所以这里补一次。
    /// </summary>
    private void RefreshCapture(AuctionCapture cap)
    {
        foreach (var cell in cap.Cells)
        {
            var key = $"c{cell.Col}r{cell.Row}";
            cell.UserKnown = _knownCells.Contains(key);
            cell.UserValue = _cellValues.TryGetValue(key, out var manual) ? manual : null;
            cell.OutlineOverridden = _outlineOverrides.ContainsKey(key);

            double? known = cell.ItemId is { } id && _poolValueById.TryGetValue(id, out var poolValue)
                ? poolValue
                : null;
            cell.DisplayValue = cell.UserKnown && cell.UserValue is { } uv
                ? uv
                : known ?? cell.Expected;
        }

        // 右侧统计表：数字是「现在」的，标记说明这些数字是自动填的还是玩家改的
        cap.Table.Clear();
        foreach (var row in _rarityRows.Concat(_typeRows))
        {
            cap.Table.Add(new CapturedStat
            {
                Key = row.Key,
                Items = row.Items,
                Value = row.Value,
                Cells = row.Cells,
                Avg = row.Avg,
                AvgManual = row.AvgManual,
                AvgManualValue = row.AvgManualValue,
                ItemsManual = row.ItemsManual,
                ValueManual = row.ValueManual,
                CellsManual = row.CellsManual,
            });
        }

        cap.PerCellAvg = _avgValueInput;
        cap.UserCells = _userCellsInput;
        cap.MinCells = _minCellsInput ?? 96;
        cap.MaxCells = _maxCellsInput ?? 120;
        cap.DisplayExpected = Math.Round(_uiExpected > 0 ? _uiExpected : cap.Expected, 0);
        cap.DisplayConservative = Math.Round(_uiConservative > 0 ? _uiConservative : cap.Conservative, 0);
        cap.DisplayCap = Math.Round(_uiCap > 0 ? _uiCap : cap.Cap, 0);
        cap.ProbabilitySource = _probabilitySource;

        // 快照里已经带着局内板面算好的格数/揭示率，这里只在它缺失时兜底，
        // 绝不用当前 _lastScan 重算——那可能已经是结算界面的识别结果。
        if (cap.TotalCells == 0 && _lastScan is { } scan)
        {
            var revealed = scan.Board.Items.Sum(i => i.AreaCells);
            var inferred = _lastTable?.InferredCells ?? 0;
            var layout = BoardLayout.Build(scan.Board);
            var rate = layout.BlindBoxCells > 0 ? (double)revealed / layout.BlindBoxCells : 0;

            cap.RevealedCells = revealed;
            cap.InferredCells = inferred;
            cap.TotalCells = Math.Max(revealed + inferred, _userCellsInput ?? 0);
            cap.RevealRate = Math.Round(rate, 4);
            cap.Confidence = rate >= 0.80 ? "high" : rate >= 0.50 ? "mid" : "low";
            cap.EnclosedRegions = (_lastTable?.EnclosedRegions ?? new())
                .Where(r => r.Cells <= 12 && r.Width <= 4 && r.Height <= 4)
                .Select(r => $"{r.Quality}{r.Width}x{r.Height}")
                .ToList();
        }
    }

    /// <summary>把一次结算的全部信息序列化成 JSON（导出与归档共用）。</summary>
    private string BuildPayload(
        ScanResult scan,
        IReadOnlyDictionary<string, string> corrections,
        IReadOnlyDictionary<string, string> qualityFixes,
        AuctionCapture? auction,
        long? boxValue,
        long? winnerCost)
    {
        if (auction is not null) RefreshCapture(auction);
        var payload = new
        {
            exportedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            kind = scan.Kind.ToString(),
            // 顶层也放一份场次，万一 auction 段缺了（早期版本归档）还能对上
            mode = StatsData.Current.Mode,
            grid = new
            {
                x0 = Math.Round(scan.Board.Grid.X0, 2),
                y0 = Math.Round(scan.Board.Grid.Y0, 2),
                pitchX = Math.Round(scan.Board.Grid.PitchX, 3),
                pitchY = Math.Round(scan.Board.Grid.PitchY, 3),
                cols = scan.Board.Grid.Cols,
                rows = scan.Board.Grid.Rows,
            },
            items = scan.Board.Items.Select(i => new
            {
                col = i.Col,
                row = i.Row,
                spanCols = i.SpanCols,
                spanRows = i.SpanRows,
                quality = i.Quality,
                type = i.Type,
                hue = Math.Round((double)i.Hue, 1),
                outlineKnown = i.OutlineKnown,
                itemId = i.ItemId,
                itemName = i.ItemName,
                score = Math.Round(i.ItemScore, 4),
                correctedName = corrections.TryGetValue($"c{i.Col}r{i.Row}", out var fix) ? fix : null,
                correctedQuality = qualityFixes.TryGetValue($"c{i.Col}r{i.Row}", out var fixQ) ? fixQ : null,
                bbox = new { x = i.Bbox.X, y = i.Bbox.Y, w = i.Bbox.W, h = i.Bbox.H },
            }).ToList(),
            boxValue,
            winnerCost,
            profit = boxValue is { } bv && winnerCost is { } wc ? bv - wc : (long?)null,
            auction,
        };

        var json = System.Text.Json.JsonSerializer.Serialize(payload, new System.Text.Json.JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            // auction 段是 AuctionCapture 类，属性是 PascalCase；统一成 camelCase 便于外部脚本读取
            PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
                });
        return json;
    }
    /// <summary>结算学完弹个小窗，顺便把游戏给的真实盲盒价值和我们的估值摆在一起对比。</summary>
    private async Task ShowSettlementDialogAsync(
        long? profit,
        long? boxValue,
        long? winnerCost,
        int items,
        ScanResult scan,
        Mat? frame)
    {
        var boardItems = scan.Board.Items;
        var panel = new StackPanel { Spacing = 10, MinWidth = 280 };

        var boxText = new TextBlock
        {
            Text = I18n.T("ui.box_value"),
            FontSize = 12,
            Foreground = Theme.Brush("#8A9098"),
            Margin = new Thickness(0, 6, 0, 0),
        };
        var boxNumber = new TextBlock
        {
            Text = boxValue is { } boxVal ? boxVal.ToString("N0") : "—",
            FontSize = 22,
            FontFamily = new FontFamily("Consolas"),
            Foreground = Theme.Brush("#E8E8E8"),
        };
        var costText = new TextBlock
        {
            Text = I18n.T("ui.winner_cost"),
            FontSize = 12,
            Foreground = Theme.Brush("#8A9098"),
        };
        var costNumber = new TextBlock
        {
            Text = winnerCost is { } costVal ? costVal.ToString("N0") : "—",
            FontSize = 22,
            FontFamily = new FontFamily("Consolas"),
            Foreground = Theme.Brush("#E8E8E8"),
        };
        var hint = new TextBlock
        {
            Text = I18n.T("ui.settle_learned", items),
            FontSize = 12,
            Foreground = Theme.Brush("#C9A227"),
            TextWrapping = TextWrapping.Wrap,
        };

        var profitText = new TextBlock
        {
            Text = I18n.T("ui.profit"),
            FontSize = 12,
            Foreground = Theme.Brush("#8A9098"),
        };
        var profitNumber = new TextBlock
        {
            Text = profit is { } p ? (p >= 0 ? "+" : "") + p.ToString("N0") : "—",
            FontSize = 40,
            FontFamily = new FontFamily("Consolas"),
            Foreground = Theme.Brush((profit ?? 0) >= 0 ? "#5FD38D" : "#E5484D"),
        };

        // 盲盒价值和获拍者花费并排，同一高度
        var valueRow = new XamlGrid { ColumnSpacing = 12 };
        valueRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        valueRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var boxBlock = new StackPanel { Spacing = 2 };
        boxBlock.Children.Add(boxText);
        boxBlock.Children.Add(boxNumber);
        var costBlock = new StackPanel { Spacing = 2 };
        costBlock.Children.Add(costText);
        costBlock.Children.Add(costNumber);
        valueRow.Children.Add(boxBlock);
        XamlGrid.SetColumn(boxBlock, 0);
        valueRow.Children.Add(costBlock);
        XamlGrid.SetColumn(costBlock, 1);

        // 弹窗下半部分：这一局的价值/花费 + 上一局的三项（替代原来的估值）
        var stats = StatsData.Current;
        var statsRow = new XamlGrid { ColumnSpacing = 12, Margin = new Thickness(0, 4, 0, 0) };
        for (var i = 0; i < 3; i++)
            statsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        StackPanel MakeStat(string label, string value, Brush brush)
        {
            var block = new StackPanel { Spacing = 2 };
            block.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 11,
                Foreground = Theme.Brush("#8A9098"),
            });
            block.Children.Add(new TextBlock
            {
                Text = value,
                FontSize = 16,
                FontFamily = new FontFamily("Consolas"),
                Foreground = brush,
            });
            return block;
        }

        var lastProfitBlock = MakeStat(I18n.T("ui.last_profit"),
            (profit is { } lp ? (lp >= 0 ? "+" : "") + lp.ToString("N0") : "—"),
            (profit ?? 0) >= 0 ? Theme.Brush("#5FD38D") : Theme.Brush("#E5484D"));
        var lastValueBlock = MakeStat(
            I18n.T("ui.last_value") + " · " + I18n.T("ui." + MainPage.ModeKey(stats.Mode)),
            boxValue is { } lbv ? lbv.ToString("N0") : "—", Theme.TextPrimary);
        // 第三格换成盈亏比例：实际价值 ÷ 我方三种估值，>1 说明估低了
        var rateBlock = new StackPanel { Spacing = 2 };
        rateBlock.Children.Add(new TextBlock
        {
            Text = I18n.T("ui.rate_title"),
            FontSize = 11,
            Foreground = Theme.Brush("#8A9098"),
        });
        var rateRow = new XamlGrid { ColumnSpacing = 10 };
        for (var i = 0; i < 3; i++)
            rateRow.ColumnDefinitions.Add(
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        void AddRate(int column, string label, int wins, int total)
        {
            var block = new StackPanel { Spacing = 1 };
            block.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 10,
                Foreground = Theme.Brush("#8A9098"),
            });
            block.Children.Add(new TextBlock
            {
                Text = StatsData.WinRate(wins, total) is { } r
                    ? (r * 100).ToString("0") + "%"
                    : "—",
                FontSize = 14,
                FontFamily = new FontFamily("Consolas"),
                Foreground = Theme.Brush("#5FD38D"),
            });
            var last = block.Children[block.Children.Count - 1];
            ToolTipService.SetToolTip(
                last,
                total > 0 ? I18n.T("ui.rate_tooltip", wins, total) : I18n.T("ui.rate_tooltip_empty"));
            rateRow.Children.Add(block);
            XamlGrid.SetColumn(block, column);
        }

        AddRate(0, I18n.T("ui.rate_expected"), stats.ExpectedWins, stats.ExpectedTotal);
        AddRate(1, I18n.T("ui.rate_conservative"),
            stats.ConservativeWins, stats.ConservativeTotal);
        AddRate(2, I18n.T("ui.rate_cap"), stats.CapWins, stats.CapTotal);
        rateBlock.Children.Add(rateRow);

        var winRateHost = new StackPanel();
        winRateHost.Children.Add(lastProfitBlock);
        var netHost = new StackPanel();
        netHost.Children.Add(lastValueBlock);
        var bestHost = new StackPanel();
        bestHost.Children.Add(rateBlock);
        statsRow.Children.Add(winRateHost);
        XamlGrid.SetColumn(winRateHost, 0);
        statsRow.Children.Add(netHost);
        XamlGrid.SetColumn(netHost, 1);
        statsRow.Children.Add(bestHost);
        XamlGrid.SetColumn(bestHost, 2);

        panel.Children.Add(profitText);
        panel.Children.Add(profitNumber);
        panel.Children.Add(valueRow);
        panel.Children.Add(statsRow);

        // 这一局箱子里的每一件（认得出来的显示名字，认不出的标灰）
        var found = boardItems.Count(i => i.ItemId is not null);
        // 行内修正：点 ✎ 后在下方的输入框里改名字
        string? pendingKey = null;
        PlacedItem? pendingItem = null;
        var rowTexts = new Dictionary<string, TextBlock>();
        var editBox = new TextBox
        {
            FontSize = 12,
            Width = 190,
            PlaceholderText = I18n.T("ui.fix_name_hint"),
        };
        var saveEdit = new Button { Content = I18n.T("ui.save"), FontSize = 11, MinWidth = 0 };
        var cancelEdit = new Button { Content = I18n.T("ui.cancel"), FontSize = 11, MinWidth = 0 };
        var correctionRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Visibility = Visibility.Collapsed,
            Margin = new Thickness(0, 6, 0, 0),
        };
        correctionRow.Children.Add(editBox);
        correctionRow.Children.Add(saveEdit);
        correctionRow.Children.Add(cancelEdit);

        // 点「图鉴」展开这一格（同品质同轮廓）的全部候选，照着点就能填对名字
        var candidateList = new StackPanel { Spacing = 1 };
        var candidateScroll = new ScrollViewer
        {
            MaxHeight = 150,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = candidateList,
            Visibility = Visibility.Collapsed,
            Margin = new Thickness(0, 4, 0, 0),
        };

        var listPanel = new StackPanel { Spacing = 2 };
        foreach (var item in boardItems.OrderBy(i => i.Row).ThenBy(i => i.Col))
        {
            double? value = item.ItemId is { } nid
                ? _pool.FirstOrDefault(p => p.AuctionId == nid)?.Value
                : null;

            var row = new XamlGrid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = new GridLength(1, GridUnitType.Star),
            });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            // 最左边标坐标，方便对照游戏画面报「哪一格认错了」
            var coord = new TextBlock
            {
                Text = $"r{item.Row}c{item.Col}",
                FontSize = 10,
                FontFamily = new FontFamily("Consolas"),
                Foreground = Theme.Brush("#6E747C"),
                VerticalAlignment = VerticalAlignment.Center,
            };
            XamlGrid.SetColumn(coord, 0);
            row.Children.Add(coord);

            var chip = new Border
            {
                Width = 10,
                Height = 10,
                CornerRadius = new CornerRadius(2),
                Background = Theme.QualityBrush(item.Quality ?? "?"),
                VerticalAlignment = VerticalAlignment.Center,
            };
            XamlGrid.SetColumn(chip, 1);
            row.Children.Add(chip);

            // 点色块改品质（本局有效，会写进导出文件供学习）
            var chipKey = $"c{item.Col}r{item.Row}";
            chip.Tapped += (_, e) =>
            {
                e.Handled = true;
                var fly = new MenuFlyout();
                foreach (var code in new[] { "C", "B", "A", "S", "Z" })
                {
                    var mi = new MenuFlyoutItem
                    {
                        Text = code,
                        Icon = new FontIcon
                        {
                            Glyph = "\u25A0",
                            Foreground = Theme.QualityBrush(code),
                            FontSize = 12,
                        },
                    };
                    mi.Click += (_, _) =>
                    {
                        _settleQualityFixes[chipKey] = code;
                        chip.Background = Theme.QualityBrush(code);
                    };
                    fly.Items.Add(mi);
                }
                fly.ShowAt(chip);
            };
            ToolTipService.SetToolTip(chip, I18n.T("ui.pick_quality"));

            var nameText = new TextBlock
            {
                Text = $"{item.SpanCols}×{item.SpanRows}  " +
                       (item.ItemName ?? I18n.T("ui.unknown")),
                FontSize = 12,
                Foreground = item.ItemId is null ? Theme.Brush("#8A9098") : Theme.TextPrimary,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            XamlGrid.SetColumn(nameText, 2);
            row.Children.Add(nameText);

            var valueText = new TextBlock
            {
                Text = value is { } nv ? nv.ToString("N0") : "",
                FontSize = 12,
                FontFamily = new FontFamily("Consolas"),
                Foreground = Theme.Brush("#8A9098"),
            };
            XamlGrid.SetColumn(valueText, 3);
            row.Children.Add(valueText);

            var cellKey = $"c{item.Col}r{item.Row}";
            rowTexts[cellKey] = nameText;
            if (_settleCorrections.TryGetValue(cellKey, out var alreadyFixed))
            {
                nameText.Text = $"{item.SpanCols}×{item.SpanRows}  {alreadyFixed}";
                nameText.Foreground = Theme.AccentBrush;
            }

            // 点名称改名字（代替原来的「改」按钮）
            nameText.Tapped += (_, e) =>
            {
                e.Handled = true;
                pendingKey = cellKey;
                pendingItem = item;
                editBox.Text = _settleCorrections.TryGetValue(cellKey, out var fixedName)
                    ? fixedName
                    : (item.ItemName ?? "");
                correctionRow.Visibility = Visibility.Visible;
                candidateScroll.Visibility = Visibility.Collapsed;
                editBox.Focus(FocusState.Programmatic);
                editBox.SelectAll();
            };
            ToolTipService.SetToolTip(nameText, I18n.T("ui.fix_name_hint"));

            listPanel.Children.Add(row);
        }

        panel.Children.Add(new TextBlock
        {
            Text = I18n.T("ui.settle_items", boardItems.Count, found),
            FontSize = 11,
            Foreground = Theme.Brush("#8A9098"),
            Margin = new Thickness(0, 8, 0, 0),
        });
        panel.Children.Add(new ScrollViewer
        {
            MaxHeight = 220,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = listPanel,
        });

        saveEdit.Click += (_, _) =>
        {
            if (pendingKey is null) return;
            var name = editBox.Text.Trim();
            if (name.Length == 0) return;
            _settleCorrections[pendingKey] = name;
            if (rowTexts.TryGetValue(pendingKey, out var text))
            {
                var head = text.Text.Split("  ")[0];
                text.Text = $"{head}  {name}";
                text.Foreground = Theme.AccentBrush;
            }
            correctionRow.Visibility = Visibility.Collapsed;
            pendingKey = null;
        };
        cancelEdit.Click += (_, _) =>
        {
            correctionRow.Visibility = Visibility.Collapsed;
            pendingKey = null;
        };
        panel.Children.Add(correctionRow);
        panel.Children.Add(candidateScroll);

        panel.Children.Add(hint);

        // 自定义按钮区：图鉴 / 导出 / 关闭（ContentDialog 自带的只能放三个且固定顺序）
        var catalogHere = new Button
        {
            Content = I18n.T("ui.catalog_title"),
            FontSize = 12,
            Padding = new Thickness(14, 4, 14, 4),
        };
        var exportHere = new Button
        {
            Content = I18n.T("ui.export"),
            FontSize = 12,
            Padding = new Thickness(14, 4, 14, 4),
        };
        var closeHere = new Button
        {
            Content = I18n.T("ui.close"),
            FontSize = 12,
            Padding = new Thickness(14, 4, 14, 4),
        };
        var buttonRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0),
        };
        buttonRow.Children.Add(catalogHere);
        buttonRow.Children.Add(exportHere);
        buttonRow.Children.Add(closeHere);
        panel.Children.Add(buttonRow);

        var dialog = new ContentDialog
        {
            Title = I18n.T("ui.settle_done_title"),
            Content = panel,
            XamlRoot = XamlRoot,
            RequestedTheme = ElementTheme.Dark,
        };

        // 导出这一局的截图和逐块识别结果，方便离线比对、调算法
        var snapshot = frame?.Clone();
        exportHere.Click += (_, _) =>
        {
            try
            {
                var path = ExportSettlement(scan, snapshot, _settleCorrections, _settleQualityFixes, _lastCapture, boxValue, winnerCost);
                hint.Text = I18n.T("ui.exported", path);
                hint.Foreground = Theme.AccentBrush;
            }
            catch (Exception ex)
            {
                hint.Text = ex.Message;
                hint.Foreground = Theme.Brush("#E5484D");
            }
        };

        // 打开独立窗口的图鉴，不改动主窗口，弹窗也不会被关掉
        catalogHere.Click += (_, _) =>
        {
            try
            {
                var win = new Microsoft.UI.Xaml.Window { Title = I18n.T("ui.catalog_title") };
                var frameHost = new Frame();
                frameHost.Navigate(typeof(CatalogPage));
                win.Content = frameHost;
                win.AppWindow.Resize(new Windows.Graphics.SizeInt32(1240, 820));
                if (frameHost.Content is CatalogPage page) page.HostWindow = win;
                win.Activate();
            }
            catch (Exception ex)
            {
                hint.Text = ex.Message;
                hint.Foreground = Theme.Brush("#E5484D");
            }
        };

        closeHere.Click += (_, _) => dialog.Hide();

        try
        {
            await dialog.ShowAsync();
        }
        catch
        {
            // 同时有别的弹窗时忽略
        }

        // 手动修正是在弹窗里做的，归档时还没发生；关了弹窗按同一路径重写一份
        if (_lastArchiveJson is { } archivePath
            && (_settleCorrections.Count > 0 || _settleQualityFixes.Count > 0))
        {
            try
            {
                var json = BuildPayload(
                    scan, _settleCorrections, _settleQualityFixes, _lastCapture, boxValue, winnerCost);
                File.WriteAllText(archivePath, json, new System.Text.UTF8Encoding(false));
            }
            catch
            {
                // 重写失败就保留原样
            }
        }

        DispatcherQueue.TryEnqueue(() => App.CurrentWindow?.NavigateTo("main"));
    }

    private void Render(ScanResult scan, (long Low, long High)? valuation = null)
    {
        var stats = StatsData.Current;
        var poolList = _pool.ToList();
        var estimates = scan.Board.Items
            .Select(i => Valuation.EstimateFor(poolList, Scanner.ToObservation(i), _valueScale))
            .ToList();
        var advice = Valuation.Advice(estimates);

        var expected = advice.Expected;
        var conservative = advice.Conservative;
        var cap = advice.BidCap;

        // 统计表自动填：品质已知的块计入对应行
        foreach (var row in _rarityRows)
        {
            var matched = scan.Board.Items.Where(i => i.Quality == row.Key).ToList();
            // 玩家自己填过的格子本局内不能被识别结果改回去
            if (!row.ItemsManual) row.Items = matched.Count;
            if (!row.CellsManual) row.Cells = matched.Sum(i => i.AreaCells);
        }
        // 类型行同理，靠格子里的剪影图标认出来
        foreach (var row in _typeRows)
        {
            var matched = scan.Board.Items.Where(i => i.Type == row.Key).ToList();
            if (!row.ItemsManual) row.Items = matched.Count;
            if (!row.CellsManual) row.Cells = matched.Sum(i => i.AreaCells);
        }

        var tableValue = _rarityRows.Sum(r => r.Value);
        _lastScan = scan;
        var (finalExpected, finalConservative, finalCap) =
            UpdateExpected(scan, expected, tableValue, conservative, cap);
        _uiExpected = finalExpected;
        _uiConservative = finalConservative;
        _uiCap = finalCap;
        _probabilitySource = tableValue > 0 ? "table_weighted" : "uniform";
        LowValue.Text = finalConservative.ToString("N0");
        CapValue.Text = finalCap.ToString("N0");
        ExpectedValue.Text = finalExpected.ToString("N0");
        RefValue.Text = valuation is { } range
            ? $"{range.Low:N0} ~ {range.High:N0}"
            : "—";
        var typed = scan.Board.Items.Count(i => i.Type is not null);
        StatusText.Text = I18n.T("ui.recognized", scan.Board.Items.Count)
            + (typed > 0 ? $" · {I18n.T("ui.type_recognized", typed)}" : "")
            + (scan.KnownCount > 0 ? $" · {I18n.T("ui.confirmed", scan.KnownCount)}" : "")
            + (_lastTable?.EnclosedRegions
                    .Where(r => r.Cells <= 12 && r.Width <= 4 && r.Height <= 4)
                    .ToList() is { Count: > 0 } regions
                ? " · " + I18n.T(
                    "ui.enclosed",
                    regions.Count,
                    string.Join(" ", regions.Take(3).Select(r => $"{r.Quality}{r.Width}×{r.Height}")))
                : "")
            + (tableValue > 0 ? " · " + I18n.T("ui.weighted_hint") : " · " + I18n.T("ui.uniform_hint"));

        RenderItems(scan);
        RebuildTableViews();
    }

    /// <summary>整箱期望：勾了「已知」并填了价格的格子用真实价，其余用识别出来的期望。</summary>
    private (double Final, double Conservative, double Cap) UpdateExpected(
        ScanResult scan, double fallback, double tableValue, double conservative, double cap)
    {
        var mode = StatsData.Current.Mode;
        // 估值读哪张概率表由当前场次决定（Core 层不能反向依赖 StatsData）
        ConditionTable.Mode = mode;
        var upperFactor = BlindBoxModels.UpperFactor(mode);
        var lowerFactor = BlindBoxModels.LowerFactor(mode);

        // 认出来的格子用真实价值，认不出的用候选池期望。覆盖率越高越信前者：
        // 覆盖率 100% 时完全不信池期望（池期望在认出大半之后会系统性偏高）。
        double knownSum = 0, unknownSum = 0;
        int knownCells = 0, allCells = 0;
        for (var i = 0; i < scan.Board.Items.Count && i < scan.Estimates.Count; i++)
        {
            var item = scan.Board.Items[i];
            var key = $"c{item.Col}r{item.Row}";
            allCells += item.AreaCells;

            if (_knownCells.Contains(key) && _cellValues.TryGetValue(key, out var manual))
            {
                knownSum += manual;
                knownCells += item.AreaCells;
                continue;
            }

            if (KnownValue(item) is { } known)
            {
                knownSum += known;
                knownCells += item.AreaCells;
            }
            else
            {
                unknownSum += scan.Estimates[i].Expected;
            }
        }

        var coverage = allCells > 0 ? (double)knownCells / allCells : 0;
        // 场次校准只乘「没认出来的部分」：已识别件用数据库真值（实测箱值≈件值之和），
        // 单格期望本身不能超过候选最高价，否则 S/Z 会出现「期望 > 候选最高」的荒唐数字。
        var modeFactor = ValueModel.ModeFactor(mode);
        var sum = knownSum + unknownSum * (1 - coverage) * modeFactor;

        var baseValue = sum > 0 ? sum : fallback;

        // —— 分层融合 ——
        // 界面上的数字互相影响，但可信度不同：识别出的藏品价值来自数据库的历史猜测，
        // 表格约束来自玩家在局内看到的线索，而玩家亲手填的整箱值/每格单价/件数
        // 在一局内是已知量。所以这里不再用「谁大听谁」的覆盖式逻辑，而是按可信度加权。
        var model = baseValue;
        var modelLow = conservative;
        var modelCap = cap;

        // 模型层一：表格里填了占格/价值，就把「没揭示的格子里还藏着多少高级藏品」估进来。
        // 它与基准价模型都是模型推断，等权。
        var hints = _rarityRows
            .Where(r => r.Cells is > 0 || r.Value is > 0)
            .Select(r => new TableHint
            {
                Key = r.Key,
                Items = r.Items,
                Value = r.Value,
                Cells = r.Cells,
            })
            .ToList();

        var estimate = TableEstimator.Evaluate(
            scan.Board, _pool.ToList(), hints, StatsData.Current.Mode);
        _lastTable = estimate;

        if (estimate.Expected - estimate.RevealedValue > 1)
        {
            // 手填价与估算的差额，直接补到推断结果上
            var delta = sum - estimate.RevealedValue;
            var inferred = estimate.Expected + delta;
            model = model * 0.5 + inferred * 0.5;
            modelLow = estimate.Conservative + delta;
        }

        // 模型层二：填了各品质件数就蒙特卡洛，得到该件数下的完整分布，与当前模型等权。
        // 手填的优先，没填的用识别出来的——只把「手填过」的行塞进来会让没填的品质整段丢掉。
        var counts = _rarityRows
            .Where(r => r.Items > 0)
            .ToDictionary(r => r.Key, r => r.Items);
        if (counts.Count > 0)
        {
            var targetCells = (int)Math.Round(_rarityRows.Sum(r => (double)r.Cells));
            if (targetCells <= 0) targetCells = scan.Board.Items.Sum(i => i.AreaCells);

            var simulation = MonteCarlo.Simulate(
                _pool.ToList(), counts, targetCells, valueScale: _valueScale);
            _lastMonteCarlo = simulation;
            if (simulation is not null)
            {
                model = model * 0.5 + simulation.P50 * 0.5;
                modelLow = simulation.P10;
                modelCap = simulation.P90;
            }
        }
        else
        {
            _lastMonteCarlo = null;
        }

        // 玩家层：整箱总价值 < 每格平均单价（后者更直接）。一局内这是已知量，
        // 但「只填了某一行的总价值」只代表那一块的信息，所以权重按手动行覆盖的格数缩放：
        // 填 1 行 ≈ 0.18，全部行都填 ≈ 0.80。
        double playerBox = 0, playerWeight = 0;
        if (tableValue > 0)
        {
            var totalCells = _userCellsInput
                             ?? (scan.Board.Items.Sum(i => i.AreaCells) + (_lastTable?.InferredCells ?? 0));
            if (totalCells <= 0) totalCells = 100;
            var manualCells = _rarityRows
                .Where(r => r.ValueManual || r.ItemsManual)
                .Sum(r => r.Cells);
            var share = Math.Clamp((double)manualCells / totalCells, 0, 1);
            playerBox = tableValue;
            playerWeight = PlayerBoxWeight * (0.20 + 0.80 * share);
        }
        if (_avgValueInput is { } perCellValue)
        {
            var totalCells = _userCellsInput
                             ?? Math.Max(_minCellsInput ?? 0, _maxCellsInput ?? 0);
            if (totalCells <= 0)
            {
                var revealed = scan.Board.Items.Sum(i => i.AreaCells);
                totalCells = revealed + (_lastTable?.InferredCells ?? 0);
            }
            if (totalCells > 0)
            {
                playerBox = (double)perCellValue * totalCells;
                playerWeight = PlayerPerCellWeight;
            }
        }

        var final = playerWeight > 0
            ? playerBox * playerWeight + model * (1 - playerWeight)
            : model;

        // 三档：玩家给了整箱值就围绕它按场次分布展开；否则用模型自己的分布。
        if (playerWeight > 0)
        {
            conservative = final * lowerFactor;
            cap = final * upperFactor;
        }
        else
        {
            conservative = modelLow;
            cap = modelCap;
        }

        ExpectedValue.Text = final.ToString("N0");
        // 三档必须单调：保守 ≤ 期望 ≤ 上限，且都不为负
        final = Math.Max(0, final);
        conservative = Math.Max(0, Math.Min(conservative, final));
        cap = Math.Max(cap, final);
        return (final, conservative, cap);
    }

    private void RenderItems(ScanResult scan)
    {
        ItemList.Items.Clear();
        // 用 Scanner 算好的 Estimate，不能重算：图标匹配认出来的 Known 在里面
        var ordered = scan.Board.Items
            .Select((item, index) => new
            {
                Item = item,
                Quality = item.Quality ?? "?",
                Estimate = index < scan.Estimates.Count
                    ? scan.Estimates[index]
                    : Valuation.EstimateFor(_pool.ToList(), Scanner.ToObservation(item), _valueScale),
            })
            .OrderBy(x => x.Item.Row).ThenBy(x => x.Item.Col)
            .ToList();

        // 按筛选条件筛一遍；顶部整箱期望永远是全部，底部合计才是筛完的
        var visible = ordered.Where(row =>
        {
            if (_filterQuality.Length > 0 && row.Quality != _filterQuality) return false;
            if (_filterOutline.Length > 0 && $"{row.Item.SpanCols}x{row.Item.SpanRows}" != _filterOutline)
                return false;
            if (_filterKnown == "known" && !_knownCells.Contains($"c{row.Item.Col}r{row.Item.Row}"))
                return false;
            if (_filterKnown == "unknown" && _knownCells.Contains($"c{row.Item.Col}r{row.Item.Row}"))
                return false;
            return true;
        }).ToList();

        var visibleSum = visible.Sum(row =>
            _knownCells.Contains($"c{row.Item.Col}r{row.Item.Row}")
                && _cellValues.TryGetValue($"c{row.Item.Col}r{row.Item.Row}", out var manual)
                ? manual
                : KnownValue(row.Item) ?? row.Estimate.Expected);

        FilterSummary.Text = string.Format(I18n.T("ui.filter_summary"), visible.Count, ordered.Count);
        FilterSum.Text = $"Σ {visibleSum:N0}";

        // 表格下方那两行的「程序评估」跟着刷新
        UpdateCellSummary(scan, scan.Expected);

        foreach (var row in visible)
        {
            var item = row.Item;
            var grid = new XamlGrid { Margin = new Thickness(8, 1, 8, 1) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(74) });

            var pos = new TextBlock
            {
                Text = $"c{row.Item.Col}r{row.Item.Row}",
                FontFamily = new FontFamily("Consolas"),
                FontSize = 11,
                Foreground = Theme.TextSecondary,
                VerticalAlignment = VerticalAlignment.Center,
            };

            // 轮廓未知时点一下可以自己指定 —— 游戏只给 1×1 虚线格，玩家能看出真实尺寸
            var sizeKey = $"c{item.Col}r{item.Row}";
            var overridden = _outlineOverrides.TryGetValue(sizeKey, out var fixedSize);
            var size = new TextBlock
            {
                Text = overridden
                    ? $"{fixedSize.Cols}x{fixedSize.Rows}"
                    : $"{item.SpanCols}x{item.SpanRows}",
                FontFamily = new FontFamily("Consolas"),
                FontSize = 11,
                Foreground = overridden || !item.OutlineKnown ? Theme.AccentBrush : Theme.TextPrimary,
                VerticalAlignment = VerticalAlignment.Center,
            };
            ToolTipService.SetToolTip(size, I18n.T("ui.outline_pick"));
            size.Tapped += (_, _) => PickOutline(sizeKey, item, scan, size);

            var badge = new Border
            {
                Width = 20,
                Height = 20,
                CornerRadius = new CornerRadius(4),
                Background = Theme.QualityBrush(item.Quality ?? "?"),
                VerticalAlignment = VerticalAlignment.Center,
            };
            badge.Child = new TextBlock
            {
                Text = item.Quality ?? "?",
                FontSize = 11,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = Theme.TextOn(Theme.QualityHex(item.Quality ?? "?")),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };

            // 品质未知但轮廓已知的格子，允许玩家手动指定品质并固定下来
            if (item.Quality is null)
            {
                ToolTipService.SetToolTip(badge, I18n.T("ui.pick_quality"));
                var anchor = badge;
                var target = item;
                badge.Tapped += (_, _) => PickQuality(target, scan, anchor);
            }

            // 候选收敛到一件时，这格其实已经确定了：显示它的名字，价格用真实价
            var known = row.Estimate.Only;
            var candidates = row.Estimate.Candidates.Count;
            var note = new TextBlock
            {
                Text = known is not null
                    ? known.Name
                    : item.Quality is null ? I18n.T("ui.quality_unknown")
                    : !item.OutlineKnown ? I18n.T("ui.outline_unknown")
                    : candidates is > 1 and <= 5 ? I18n.T("ui.candidates", candidates)
                    : "",
                FontSize = 10,
                Foreground = known is not null ? Theme.AccentBrush : Theme.TextSecondary,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };

            // 勾上「已知」之后这格的期望价值可以自己填
            var cellKey = $"c{item.Col}r{item.Row}";
            var marked = _knownCells.Contains(cellKey);
            // 用自绘小方块代替 CheckBox：内置控件在窄列里会被压成一条线
            var tick = new TextBlock
            {
                Text = "✓",
                FontSize = 11,
                Foreground = Theme.Brush("#10131A"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = marked ? Visibility.Visible : Visibility.Collapsed,
            };
            var check = new Border
            {
                Width = 16,
                Height = 16,
                CornerRadius = new CornerRadius(3),
                BorderThickness = new Thickness(1),
                BorderBrush = Theme.Brush("#5A616B"),
                Background = marked ? Theme.AccentBrush : Theme.Brush("#00000000"),
                Child = tick,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            check.Tapped += (_, _) =>
            {
                if (_knownCells.Remove(cellKey))
                {
                    tick.Visibility = Visibility.Collapsed;
                    check.Background = Theme.Brush("#00000000");
                }
                else
                {
                    _knownCells.Add(cellKey);
                    tick.Visibility = Visibility.Visible;
                    check.Background = Theme.AccentBrush;
                }
                RefreshKnown(scan);
            };

            var shown = marked && _cellValues.TryGetValue(cellKey, out var manual)
                ? manual
                : (long)(KnownValue(item) ?? row.Estimate.Expected);
            var value = new TextBlock
            {
                Text = shown.ToString("N0"),
                FontFamily = new FontFamily("Consolas"),
                FontSize = 11,
                Foreground = marked || known is not null ? Theme.AccentBrush : Theme.TextPrimary,
                TextAlignment = TextAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
            };
            if (marked)
                value.Tapped += async (_, _) => await EditExpected(cellKey, value, grid, shown);

            XamlGrid.SetColumn(pos, 0);
            XamlGrid.SetColumn(size, 1);
            XamlGrid.SetColumn(badge, 2);
            XamlGrid.SetColumn(note, 3);
            XamlGrid.SetColumn(check, 4);
            XamlGrid.SetColumn(value, 5);
            grid.Children.Add(pos);
            grid.Children.Add(size);
            grid.Children.Add(badge);
            grid.Children.Add(note);
            grid.Children.Add(check);
            grid.Children.Add(value);
            ItemList.Items.Add(grid);
        }
    }

    private void RefreshKnown(ScanResult scan)
    {
        ApplyQualityOverrides(scan);
        RefreshKnownCore(scan);
    }

    /// <summary>把玩家指定的品质套回去，并重算这几格的估值。</summary>
    private void ApplyQualityOverrides(ScanResult scan)
    {
        if (_qualityOverrides.Count == 0) return;
        var pool = _pool.ToList();
        for (var i = 0; i < scan.Board.Items.Count; i++)
        {
            var item = scan.Board.Items[i];
            if (!_qualityOverrides.TryGetValue($"c{item.Col}r{item.Row}", out var quality)) continue;
            if (item.Quality == quality) continue;
            item.Quality = quality;
            if (i < scan.Estimates.Count)
            {
                scan.Estimates[i] = Valuation.EstimateFor(pool, Scanner.ToObservation(item), _valueScale);
            }
        }
    }

    /// <summary>点品质色块，选一个品质固定下来。</summary>
    private void PickQuality(PlacedItem item, ScanResult scan, FrameworkElement anchor)
    {
        var key = $"c{item.Col}r{item.Row}";
        var flyout = new MenuFlyout();

        foreach (var quality in new[] { "C", "B", "A", "S", "Z" })
        {
            var choice = new MenuFlyoutItem { Text = quality };
            choice.Click += (_, _) =>
            {
                _qualityOverrides[key] = quality;
                RefreshKnown(scan);
            };
            flyout.Items.Add(choice);
        }

        if (_qualityOverrides.ContainsKey(key))
        {
            var clear = new MenuFlyoutItem { Text = I18n.T("ui.clear_quality") };
            clear.Click += (_, _) =>
            {
                _qualityOverrides.Remove(key);
                RefreshKnown(scan);
            };
            flyout.Items.Add(clear);
        }

        flyout.ShowAt(anchor);
    }

    private void RefreshKnownCore(ScanResult scan)
    {
        RenderItems(scan);
        var estimates = scan.Estimates;
        var tableValue = _rarityRows.Sum(r => r.Value);
        var (expected, conservative, cap) = UpdateExpected(
            scan, estimates.Sum(e => e.Expected), tableValue,
            Valuation.Advice(estimates).Conservative, Valuation.Advice(estimates).BidCap);
        _uiExpected = expected;
        _uiConservative = conservative;
        _uiCap = cap;
        _probabilitySource = tableValue > 0 ? "table_weighted" : "uniform";
        LowValue.Text = conservative.ToString("N0");
        CapValue.Text = cap.ToString("N0");
        ExpectedValue.Text = expected.ToString("N0");
    }

    /// <summary>点一下期望价值就地改数字（只有勾了「已知」的格子能点）。</summary>
    private async Task EditExpected(string key, TextBlock host, XamlGrid grid, long current)
    {
        var column = XamlGrid.GetColumn(host);
        var index = grid.Children.IndexOf(host);
        var tcs = new TaskCompletionSource<bool>();

        var box = new TextBox
        {
            Text = current.ToString(),
            FontFamily = new FontFamily("Consolas"),
            FontSize = 11,
            TextAlignment = TextAlignment.Right,
            Padding = new Thickness(0, 0, 0, 0),
            BorderThickness = new Thickness(1),
            BorderBrush = Theme.AccentBrush,
            Background = Theme.Brush("#22262D"),
            Foreground = Theme.TextPrimary,
            VerticalAlignment = VerticalAlignment.Center,
        };

        box.Loaded += (_, _) =>
        {
            box.Focus(FocusState.Programmatic);
            box.SelectAll();
        };
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter)
            {
                e.Handled = true;
                tcs.TrySetResult(true);
            }
            else if (e.Key == Windows.System.VirtualKey.Escape)
            {
                e.Handled = true;
                tcs.TrySetResult(false);
            }
        };
        box.LostFocus += (_, _) => tcs.TrySetResult(true);

        if (index >= 0)
        {
            grid.Children.RemoveAt(index);
            grid.Children.Insert(index, box);
        }
        XamlGrid.SetColumn(box, column);

        var commit = await tcs.Task;
        grid.Children.Remove(box);
        if (index >= 0) grid.Children.Insert(index, host);
        XamlGrid.SetColumn(host, column);

        if (!commit) return;
        if (!long.TryParse(box.Text.Trim(), out var number) || number < 0) return;

        _cellValues[key] = number;
        if (_lastScan is { } scan) RefreshKnown(scan);
    }

    private void RebuildTableViews()
    {
        RarityTable.Items.Clear();
        foreach (var row in _rarityRows) RarityTable.Items.Add(MakeRow(row, false));

        TypeTable.Items.Clear();
        foreach (var row in _typeRows) TypeTable.Items.Add(MakeRow(row, true));
    }

    private UIElement MakeRow(StatRow row, bool isType)
    {
        var grid = new XamlGrid { Margin = new Thickness(0, 1, 0, 1), Height = 26 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(86) });
        for (var i = 0; i < 4; i++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var labelPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        if (!isType)
        {
            var dot = new Border
            {
                Width = 14,
                Height = 14,
                CornerRadius = new CornerRadius(3),
                Background = Theme.QualityBrush(row.Quality),
            };
            labelPanel.Children.Add(dot);
        }
        else if (LoadTypeIcon(row.Key) is { } icon)
        {
            // 游戏里类型只有图标没有字，这里也把图标补上
            labelPanel.Children.Add(new Image
            {
                Source = icon,
                Width = 14,
                Height = 14,
                VerticalAlignment = VerticalAlignment.Center,
            });
        }

        labelPanel.Children.Add(new TextBlock
        {
            Text = isType ? TypeLabel(row.Key) : row.Label,
            FontSize = 12,
            Foreground = Theme.TextPrimary,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });

        XamlGrid.SetColumn(labelPanel, 0);
        grid.Children.Add(labelPanel);

        // 未知（从没填过）才显示 ???；玩家手填的 0 是「确实一个都没有」，要原样显示
        AddCell(grid, 1,
            row.Items > 0 || row.ItemsManual ? row.Items.ToString() : I18n.T("ui.unknown"),
            row, "items", row.ItemsManual);
        AddCell(grid, 2,
            row.Value > 0 || row.ValueManual ? row.Value.ToString("N0") : I18n.T("ui.unknown"),
            row, "value", row.ValueManual);
        // 平均单价 = 总价值 ÷ 总件数。只有玩家直接填了平均单价，或者总价值与总件数
        // 都是玩家自己填的，这个数才是「已知」的；任何一项来自识别，除出来的均价都不可信。
        var avgKnown = row.AvgManual || (row.ValueManual && row.ItemsManual);
        AddCell(grid, 3,
            avgKnown ? row.Avg.ToString("N0") : I18n.T("ui.unknown"),
            row, "avg", row.AvgManual);
        AddCell(grid, 4,
            row.Cells > 0 || row.CellsManual ? row.Cells.ToString() : I18n.T("ui.unknown"),
            row, "cells", row.CellsManual);

        return grid;
    }

    private static readonly Dictionary<string, BitmapImage> TypeIcons = new();

    private static BitmapImage? LoadTypeIcon(string type)
    {
        if (TypeIcons.TryGetValue(type, out var hit)) return hit;
        try
        {
            var path = Path.Combine(AppPaths.TypeIconDir, type + ".png");
            if (!File.Exists(path)) return null;

            var bitmap = new BitmapImage();
            bitmap.UriSource = new Uri(path);
            TypeIcons[type] = bitmap;
            return bitmap;
        }
        catch
        {
            return null;
        }
    }

    private void AddCell(XamlGrid grid, int column, string text, StatRow row, string field, bool manual = false)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 12,
            // 玩家自己填的用强调色标出来，跟识别出来的分开
            Foreground = manual ? Theme.Brush("#7FB0E0") : Theme.TextPrimary,
            TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        tb.Tapped += async (_, _) => await EditCell(row, field, grid, tb);
        XamlGrid.SetColumn(tb, column);
        grid.Children.Add(tb);
    }

    private async Task EditCell(StatRow row, string field, XamlGrid grid, TextBlock host)
    {
        var current = field switch
        {
            "items" => row.Items.ToString(),
            "value" => row.Value.ToString(),
            "avg" => row.AvgManual
                ? row.AvgManualValue.ToString()
                : row.ValueManual && row.ItemsManual
                    ? row.Avg.ToString()
                    : "",
            _ => row.Cells.ToString(),
        };

        // 就地编辑：点一下把文本换成输入框，回车/点别处提交，Esc 取消
        var column = XamlGrid.GetColumn(host);
        var index = grid.Children.IndexOf(host);
        var tcs = new TaskCompletionSource<bool>();

        var box = new TextBox
        {
            Text = current,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 12,
            TextAlignment = TextAlignment.Center,
            Padding = new Thickness(0, 0, 0, 0),
            BorderThickness = new Thickness(1),
            BorderBrush = Theme.AccentBrush,
            Background = Theme.Brush("#22262D"),
            Foreground = Theme.TextPrimary,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,
        };

        box.Loaded += (_, _) =>
        {
            box.Focus(FocusState.Programmatic);
            box.SelectAll();      // 进来就全选，直接打字即可覆盖
        };
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter)
            {
                e.Handled = true;
                tcs.TrySetResult(true);
            }
            else if (e.Key == Windows.System.VirtualKey.Escape)
            {
                e.Handled = true;
                tcs.TrySetResult(false);
            }
        };
        box.LostFocus += (_, _) => tcs.TrySetResult(true);

        if (index >= 0)
        {
            grid.Children.RemoveAt(index);
            grid.Children.Insert(index, box);
        }
        else
        {
            grid.Children.Add(box);
        }
        XamlGrid.SetColumn(box, column);

        var commit = await tcs.Task;

        grid.Children.Remove(box);
        if (index >= 0) grid.Children.Insert(index, host);
        else grid.Children.Add(host);
        XamlGrid.SetColumn(host, column);

        if (!commit) return;
        if (!long.TryParse(box.Text.Trim(), out var number) || number < 0) return;

        switch (field)
        {
            case "items":
                row.Items = (int)number;
                row.ItemsManual = true;
                break;
            case "value":
                row.Value = number;
                row.ValueManual = true;
                break;
            case "avg":
                row.AvgManualValue = number;
                row.AvgManual = true;
                break;
            default:
                row.Cells = (int)number;
                row.CellsManual = true;
                break;
        }
        RebuildTableViews();
        UpdateTotalsOnly();
    }

    private void UpdateTotalsOnly()
    {
        var tableValue = _rarityRows.Sum(r => r.Value);
        if (_lastScan is not null)
        {
            // 改了表格里的任何一个数字，都要重走「分层融合」，不能直接把整箱期望
            // 设成表格总价值——那会让玩家填的 B 行总价值变成整箱期望（v1.2.5 的 bug）。
            var estimates = _lastScan.Estimates;
            var advice = Valuation.Advice(estimates);
            var (expected, conservative, cap) = UpdateExpected(
                _lastScan, estimates.Sum(e => e.Expected), tableValue,
                advice.Conservative, advice.BidCap);
            _uiExpected = expected;
            _uiConservative = conservative;
            _uiCap = cap;
            _probabilitySource = tableValue > 0 ? "table_weighted" : "uniform";
            ExpectedValue.Text = expected.ToString("N0");
            LowValue.Text = conservative.ToString("N0");
            CapValue.Text = cap.ToString("N0");
        }

        UpdateCellSummary(_lastScan, _lastScan?.Expected ?? 0);
    }

    private static string TypeLabel(string key) => I18n.T("ui.type_" + key) is var t && t.StartsWith("ui.") ? key : t;

    /// <summary>表格下方四个输入框的公共入口。只记值，重算交给 UpdateTotalsOnly。</summary>
    private void OnCellInputChanged(object sender, TextChangedEventArgs e)
    {
        if (!_ready) return;

        _avgValueInput = ParseLong(AvgValueInput.Text);
        _minCellsInput = ParseInt(MinCellsInput.Text);
        _maxCellsInput = ParseInt(MaxCellsInput.Text);
        _userCellsInput = ParseInt(UserCellsInput.Text);

        // 最少/最多写回设置，下一局还认这两个数
        if (_minCellsInput is { } minValue && minValue != AppSettings.Current.MinCells
            || _maxCellsInput is { } maxValue && maxValue != AppSettings.Current.MaxCells)
        {
            if (_minCellsInput is { } minCells) AppSettings.Current.MinCells = minCells;
            if (_maxCellsInput is { } maxCells) AppSettings.Current.MaxCells = maxCells;
            AppSettings.Current.Save();
        }

        var manual = _avgValueInput.HasValue || _userCellsInput.HasValue
                     || _minCellsInput.HasValue || _maxCellsInput.HasValue;
        AvgValueInput.Foreground = _avgValueInput.HasValue ? Theme.Brush("#7FB0E0") : Theme.TextPrimary;
        MinCellsInput.Foreground = _minCellsInput.HasValue ? Theme.Brush("#7FB0E0") : Theme.TextPrimary;
        MaxCellsInput.Foreground = _maxCellsInput.HasValue ? Theme.Brush("#7FB0E0") : Theme.TextPrimary;
        UserCellsInput.Foreground = _userCellsInput.HasValue ? Theme.Brush("#7FB0E0") : Theme.TextPrimary;

        if (manual) UpdateTotalsOnly();
    }

    private static long? ParseLong(string text)
        => long.TryParse(text.Trim(), out var v) && v >= 0 ? v : null;

    private static int? ParseInt(string text)
        => int.TryParse(text.Trim(), out var v) && v >= 0 ? v : null;

    /// <summary>点轮廓列手动指定尺寸（游戏里未知轮廓只画一个 1×1 虚线格，人眼能看出真实大小）。</summary>
    private void PickOutline(string key, PlacedItem item, ScanResult scan, FrameworkElement anchor)
    {
        var flyout = new MenuFlyout();
        foreach (var text in OutlineSizes)
        {
            var parts = text.Split('x');
            if (parts.Length != 2) continue;
            var cols = int.Parse(parts[0]);
            var rows = int.Parse(parts[1]);

            var child = new MenuFlyoutItem { Text = text };
            child.Click += (_, _) =>
            {
                _outlineOverrides[key] = (cols, rows);
                ApplyOutlineOverrides(scan);
                RefreshKnown(scan);
            };
            flyout.Items.Add(child);
        }

        if (_outlineOverrides.ContainsKey(key))
        {
            var clear = new MenuFlyoutItem { Text = I18n.T("ui.clear_outline") };
            clear.Click += (_, _) =>
            {
                _outlineOverrides.Remove(key);
                ApplyOutlineOverrides(scan);
                RefreshKnown(scan);
            };
            flyout.Items.Add(new MenuFlyoutSeparator());
            flyout.Items.Add(clear);
        }

        flyout.ShowAt(anchor);
    }

    /// <summary>把手选轮廓写回板面数据，并按新尺寸重算候选池与单价。</summary>
    private void ApplyOutlineOverrides(ScanResult scan)
    {
        var poolList = _pool.ToList();
        for (var i = 0; i < scan.Board.Items.Count; i++)
        {
            var item = scan.Board.Items[i];
            if (_outlineOverrides.TryGetValue($"c{item.Col}r{item.Row}", out var size))
            {
                item.SpanCols = size.Cols;
                item.SpanRows = size.Rows;
                item.OutlineKnown = true;
            }
            scan.Estimates[i] = Valuation.EstimateFor(poolList, Scanner.ToObservation(item), _valueScale);
        }
    }

    /// <summary>把「程序评估」的两个数字刷新到界面：每格平均价值、估计总格数。</summary>
    private void UpdateCellSummary(ScanResult? scan, double expected)
    {
        if (scan is null)
        {
            AvgValueEval.Text = "";
            EvalCells.Text = "";
            ConfidenceText.Text = "";
            return;
        }

        var revealedCells = scan.Board.Items.Sum(i => i.AreaCells);
        var inferred = _lastTable?.InferredCells ?? 0;
        var totalCells = Math.Max(revealedCells + inferred, _userCellsInput ?? 0);

        // 每格平均价值：整箱期望 ÷ 总格数，玩家填了就用玩家的
        var perCell = totalCells > 0 ? expected / totalCells : 0;
        var shown = _avgValueInput ?? (long)Math.Round(perCell);
        AvgValueEval.Text = _avgValueInput.HasValue
            ? string.Format(I18n.T("ui.eval_hint"), perCell.ToString("N0"))
            : "";

        EvalCells.Text = string.Format(I18n.T("ui.cells_eval"), totalCells, revealedCells);

        // 揭示率越低，猜的成分越多，估值越不可靠
        var layout = BoardLayout.Build(scan.Board);
        var blind = layout.BlindBoxCells;
        var rate = blind > 0 ? (double)revealedCells / blind : 0;
        var (label, brush) = rate >= 0.80
            ? (I18n.T("ui.confidence_high"), Theme.Brush("#5FD38D"))
            : rate >= 0.50
                ? (I18n.T("ui.confidence_mid"), Theme.Brush("#E1AA37"))
                : (I18n.T("ui.confidence_low"), Theme.Brush("#E5484D"));
        ConfidenceText.Text = string.Format(I18n.T("ui.confidence"), rate * 100, layout.BlindBoxCells - revealedCells, label);
        ConfidenceText.Foreground = brush;
    }

    private async void OnBackClick(object sender, RoutedEventArgs e)
    {
        if (App.CurrentWindow is not { } window) return;
        if (await window.ConfirmLeaveAuctionAsync()) window.NavigateTo("main");
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e) => App.CurrentWindow?.NavigateTo("settings");
}
