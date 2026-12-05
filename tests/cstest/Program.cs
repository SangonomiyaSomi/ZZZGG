using System;
using System.IO;
using System.Linq;
using DukeApp.Core;
Console.OutputEncoding = System.Text.Encoding.UTF8;
var root = Environment.GetEnvironmentVariable("DUKE_ROOT")!;
var db = Path.Combine(root, "ZZZGG.accdb");
var pool = Database.LoadItems(db);
var hues = Database.LoadQualityHues(db);
var dir = @"D:\Somi\OneDrive\Pictures\Screenshots";

// 按结算花费判断场次：< 50 万大众，50 万 ~ 400 万新贵，> 400 万富豪
var byTime = Directory.GetFiles(dir, "*.png").OrderBy(File.GetLastWriteTime).ToList();
Console.WriteLine("时间        场次     件   旧估值        新估值        真实价值     旧倍  新倍");
var rows = new System.Collections.Generic.List<(string M, double Old, double New, long Real)>();
foreach (var f in byTime)
{
    using var mat = OpenCvSharp.Cv2.ImRead(f);
    if (mat.Empty()) continue;
    var nums = ValuationReader.ReadSettlementNumbers(mat);
    if (nums.BoxValue is not { } real || real <= 0) continue;
    var cost = nums.WinnerCost ?? 0;
    var mode = cost < 500_000 ? "common" : cost < 4_000_000 ? "newrich" : "rich";
    var scan0 = Scanner.ReadBoard(mat, pool, hues, 8, null);
    if (scan0 is null) continue;
    var oldEst = scan0.Estimates.Sum(e => e.Expected);
    var factor = ValueModel.ModeFactor(mode);
    var scales = ValueModel.Qualities.ToDictionary(q => q, _ => factor);
    var scan1 = Scanner.ReadBoard(mat, pool, hues, 8, scales);
    var newEst = scan1?.Estimates.Sum(e => e.Expected) ?? 0;
    var a = oldEst / real; var b = newEst / real;
    rows.Add((mode, a, b, real));
    Console.WriteLine($"{File.GetLastWriteTime(f):HH:mm:ss}  {mode,-7}  {scan0.Board.Items.Count,2}  {oldEst,12:N0}  {newEst,12:N0}  {real,10:N0}  {a,5:F2}  {b,5:F2}");
}
Console.WriteLine();
foreach (var g in rows.GroupBy(r => r.M))
{
    var olds = g.Select(r => r.Old).OrderBy(x => x).ToList();
    var news = g.Select(r => r.New).OrderBy(x => x).ToList();
    Console.WriteLine($"{g.Key,-7} {g.Count()} 局  旧中位 {olds[olds.Count/2]:F2}x  新中位 {news[news.Count/2]:F2}x");
}
