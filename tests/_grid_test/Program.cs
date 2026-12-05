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
var files = Directory.GetFiles(dir, "*.png").OrderBy(f => f).ToArray();
Console.WriteLine($"截图 {files.Length} 张");
double sumEst = 0, sumReal = 0; int n = 0;
foreach (var f in files)
{
    var mat = OpenCvSharp.Cv2.ImRead(f);
    if (mat.Empty()) { Console.WriteLine($"{Path.GetFileName(f)} 读不出"); continue; }
    var scan = Scanner.ReadBoard(mat, pool, hues, 8, null);
    if (scan is null) { Console.WriteLine($"{Path.GetFileName(f)} 识别不到板面 ({mat.Cols}x{mat.Rows})"); continue; }
    double est = 0, real = 0; int known = 0;
    foreach (var item in scan.Board.Items)
    {
        if (item.ItemId is not { } id) continue;
        var actual = pool.FirstOrDefault(p => p.AuctionId == id);
        if (actual is null) continue;
        known++;
        real += actual.Value;
        est += scan.Estimates[scan.Board.Items.IndexOf(item)].Expected;
    }
    if (known == 0) { Console.WriteLine($"{Path.GetFileName(f)} 一件都没认出"); continue; }
    Console.WriteLine($"{Path.GetFileName(f)} 认出 {known}/{scan.Board.Items.Count} 估值 {est:N0} 真实 {real:N0} 倍率 {real / est:F2}");
    sumEst += est; sumReal += real; n++;
}
if (n > 0) Console.WriteLine($"合计 {n} 张：估值 {sumEst:N0} 真实 {sumReal:N0} 倍率 {sumReal / sumEst:F2}");
