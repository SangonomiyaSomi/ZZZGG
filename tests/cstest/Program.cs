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

var scan2 = dbPath is null ? null : Scanner.ReadBoard(mat, Database.LoadItems(dbPath), Database.LoadQualityHues(dbPath), 8);
if (scan2 is null)
{
    Console.WriteLine("Scanner.ReadBoard: 没识别到");
}
else
{
    var (counts, cells, items) = Scanner.Summarize(scan2.Board);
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
