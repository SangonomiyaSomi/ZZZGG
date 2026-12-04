using System;
using System.Linq;
using DukeApp.Core;

// 结算界面图案匹配验证
Console.WriteLine($"Root: {DukeApp.Services.AppPaths.Root}");
Console.WriteLine($"ImageDir: {DukeApp.Services.AppPaths.ImageDir}");
var dbPath = Database.Find();
Console.WriteLine($"库路径: {dbPath}");
if (dbPath is null) return 1;
var pool = Database.LoadItems(dbPath);
var hues = Database.LoadQualityHues(dbPath);
Console.WriteLine($"藏品池 {pool.Count} 件");

var path = System.IO.Path.Combine(DukeApp.Services.AppPaths.Root, "tests", "shot_settle2.png");
Console.WriteLine($"截图: {path}");
var img = OpenCvSharp.Cv2.ImRead(path);
if (img.Empty())
{
    Console.WriteLine($"读不到 {path}");
    return 1;
}

var scan = Scanner.ReadBoard(img, pool, hues, 12, null);
if (scan is null)
{
    Console.WriteLine("没识别到板面");
    return 1;
}

Console.WriteLine($"Kind={scan.Kind} 件数={scan.Board.Items.Count}");
var g = scan.Board.Grid;
Console.WriteLine($"网格 x0={g.X0:F1} y0={g.Y0:F1} px={g.PitchX:F2} py={g.PitchY:F2} 右={g.X0 + g.PitchX * g.Cols:F0} 下={g.Y0 + g.PitchY * g.Rows:F0}");
Console.WriteLine();
Console.WriteLine("位置   轮廓   品质  识别结果");
foreach (var item in scan.Board.Items.OrderBy(i => i.Row).ThenBy(i => i.Col))
{
    var name = item.ItemName ?? "—";
    var score = item.ItemScore > 0 ? $"{item.ItemScore:F3}" : "";
    Console.WriteLine($"c{item.Col,-2}r{item.Row,-2} {item.SpanCols}x{item.SpanRows}   {item.Quality ?? "?"}     {name} {score}");
}

var named = scan.Board.Items.Count(i => i.ItemId is not null);
Console.WriteLine();
Console.WriteLine($"认出 {named}/{scan.Board.Items.Count} 件");

// 石头那一格到底差在哪
var rock = scan.Board.Items.FirstOrDefault(i => i.Col == 6 && i.Row == 2);
if (rock is not null)
{
    var obs = Scanner.ToObservation(rock);
    var cands = Valuation.ByQualityAndSize(pool, obs);
    Console.WriteLine();
    Console.WriteLine($"c6r2 候选 {cands.Count} 件:");
    var b = rock.Bbox;
    var rect = new OpenCvSharp.Rect(b.X, b.Y, b.W, b.H);
    foreach (var hit in IconMatcher.Explain(img, rect, cands))
        Console.WriteLine($"  {hit.Item.Name,-12} score={hit.Score:F3} iou={hit.Iou:F3} color={hit.ColorDistance:F3}");
    var rec = IconMatcher.Recognize(img, rect, cands);
    Console.WriteLine($"Recognize => {(rec is null ? "null" : $"{rec.Value.Item.Name} {rec.Value.Score:F3}")}");
}

Scanner.RecognizeItems(img, scan.Board, pool);
Console.WriteLine($"手动再跑一遍 RecognizeItems: {scan.Board.Items.Count(i => i.ItemId is not null)} 件");

// 把识别到的块画出来，方便和截图对照
foreach (var item in scan.Board.Items)
{
    var b = item.Bbox;
    OpenCvSharp.Cv2.Rectangle(img, new OpenCvSharp.Rect(b.X, b.Y, b.W, b.H),
        new OpenCvSharp.Scalar(0, 255, 0), 2);
    OpenCvSharp.Cv2.PutText(img, $"{item.Col},{item.Row}", new OpenCvSharp.Point(b.X + 4, b.Y + 20),
        OpenCvSharp.HersheyFonts.HersheySimplex, 0.7, new OpenCvSharp.Scalar(0, 0, 255), 2);
}
var outPath = System.IO.Path.Combine(DukeApp.Services.AppPaths.Root, "tests", "settle_marked.png");
OpenCvSharp.Cv2.ImWrite(outPath, img);
Console.WriteLine($"标注图: {outPath}");

return 0;
