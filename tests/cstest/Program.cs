using DukeApp.Core;
using OpenCvSharp;

// 调试结算界面识别
var imagePath = args.Length > 0 ? args[0] : @"tests\shot_settle.png";
var dbPath = args.Length > 1 ? args[1] : Database.Find();

using var mat = Cv2.ImRead(imagePath);
if (mat.Empty())
{
    Console.WriteLine($"读不到图: {imagePath}");
    return 2;
}
Console.WriteLine($"截图 {mat.Cols}x{mat.Rows}");

var settleNums = ValuationReader.ReadSettlementNumbers(mat);
Console.WriteLine($"结算数字: 盲盒价值={settleNums.BoxValue} 获拍者花费={settleNums.WinnerCost}");
var boxes = ValuationReader.ReadSettlementNumbers(mat);
Console.WriteLine($"（同一份坐标二次读取）价值={boxes.BoxValue} 花费={boxes.WinnerCost}");

var auctionGrid = BoardLocator.FindGrid(mat, 12, 10, BoardLocator.AuctionRoi);
Console.WriteLine($"局内 ROI 网格: {(auctionGrid is null ? "无" : $"x0={auctionGrid.X0:F1} y0={auctionGrid.Y0:F1} px={auctionGrid.PitchX:F2} py={auctionGrid.PitchY:F2}")}");

var settleGrid = BoardLocator.FindGrid(mat, 12, 10, BoardLocator.SettlementRoi);
Console.WriteLine($"结算 ROI 网格: {(settleGrid is null ? "无" : $"x0={settleGrid.X0:F1} y0={settleGrid.Y0:F1} px={settleGrid.PitchX:F2} py={settleGrid.PitchY:F2}")}");

Console.WriteLine("--- 结算 ROI 诊断 ---");
Console.WriteLine(BoardLocator.Diagnose(mat, BoardLocator.SettlementRoi));

var banner = Scanner.HasFullWidthBanner(mat);
Console.WriteLine($"全宽横幅: {banner}");
var auctionGrid2 = BoardLocator.FindGrid(mat, 12, 10, BoardLocator.AuctionRoi);
if (auctionGrid2 is not null)
{
    var b = TileAnalyzer.Analyze(mat, auctionGrid2, dbPath is null
        ? new Dictionary<string, double>()
        : Database.LoadQualityHues(dbPath));
    Console.WriteLine($"局内直接识别 {b.Items.Count} 块 占格 {b.Items.Sum(i => i.AreaCells)}");

    if (dbPath is not null)
    {
        var pool2 = Database.LoadItems(dbPath);
        var glass = b.Items.FirstOrDefault(i => i.Col == 4 && i.Row == 3);
        if (glass is not null)
        {
            var est = Valuation.EstimateFor(pool2, Scanner.ToObservation(glass));
            var wide = Valuation.ByQualityAndSize(pool2, Scanner.ToObservation(glass));
            Console.WriteLine($"c4r3 {glass.SpanCols}x{glass.SpanRows} {glass.Quality} bbox={glass.Bbox}");
            Console.WriteLine($" 候选 {est.Candidates.Count}: "
                + string.Join(", ", est.Candidates.Select(c => c.Name)));
            var glassRect = new Rect(glass.Bbox.X, glass.Bbox.Y, glass.Bbox.W, glass.Bbox.H);
            var hit = IconMatcher.Recognize(mat, glassRect, est.Candidates);
            Console.WriteLine($" 匹配: {hit?.Name ?? "无"}");
            Console.WriteLine("宽池 " + wide.Count + " 件");
            Console.WriteLine(IconMatcher.Explain(mat, glassRect, wide));
        }
    }
}

var scan2 = dbPath is null ? null : Scanner.ReadBoard(mat, Database.LoadItems(dbPath), Database.LoadQualityHues(dbPath), 8);
if (scan2 is null)
{
    Console.WriteLine("Scanner.ReadBoard: 没识别到");
}
else
{
    var (counts, cells, items) = Scanner.Summarize(scan2.Board);
    foreach (var e in scan2.Estimates.Where(x => x.Only is not null))
        Console.WriteLine($"  已确认: {e.Only!.Name} {e.Only!.Value:N0}");
    Console.WriteLine($"Scanner.ReadBoard: Kind={scan2.Kind} 件数={items} 占格={cells}");
    Console.WriteLine("  品质分布: " + string.Join("  ", counts.OrderBy(k => k.Key).Select(k => $"{k.Key}={k.Value}")));
}

if (dbPath is not null)
{
    var pool = Database.LoadItems(dbPath);
    Console.WriteLine($"--- 名字匹配自测（库内 {pool.Count} 件）---");
    foreach (var sample in new[] { "神秘海螺", "电路核心", "赤焰宁光", "传奇武备·强攻·改-Lv.60", "蓬 台", "没这东西" })
    {
        var hit = ItemMatcher.Find(new[] { sample }, pool);
        Console.WriteLine(hit is null
            ? $"  「{sample}」 -> 无"
            : $"  「{sample}」 -> {hit.Value.Item.Name} ({hit.Value.Item.Quality} {hit.Value.Item.Value:N0}) score={hit.Value.Score:F3}");
    }
}

if (dbPath is not null && settleGrid is not null)
{
    var hues = Database.LoadQualityHues(dbPath);
    var board = TileAnalyzer.Analyze(mat, settleGrid, hues);
    Console.WriteLine($"识别 {board.Items.Count} 块，占格 {board.Items.Sum(i => i.SpanCols * i.SpanRows)}");
    foreach (var item in board.Items.OrderBy(i => i.Row).ThenBy(i => i.Col))
    {
        Console.WriteLine($"  c{item.Col}r{item.Row} {item.SpanCols}x{item.SpanRows} {item.Quality ?? "?"} {(item.OutlineKnown ? "" : "虚线")}");
    }
}
return 0;
