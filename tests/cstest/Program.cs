using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DukeApp.Core;

Console.OutputEncoding = System.Text.Encoding.UTF8;
var root = Environment.GetEnvironmentVariable("DUKE_ROOT")!;
var db = Path.Combine(root, "ZZZGG.accdb");
var pool = Database.LoadItems(db);
var hues = Database.LoadQualityHues(db);
var outDir = Path.Combine(root, "data", "exports");
Directory.CreateDirectory(outDir);

// 造两份“导出文件”：局内用 shot_auction，结算用 shot_settle2
var auction = Scanner.ReadBoard(OpenCvSharp.Cv2.ImRead(Path.Combine(root, "tests", "shot_auction.png")), pool, hues, 8, null)!;
var settle = Scanner.ReadBoard(OpenCvSharp.Cv2.ImRead(Path.Combine(root, "tests", "shot_settle2.png")), pool, hues, 8, null)!;

var cells = auction.Board.Items.Select(i => new
{
    col = i.Col, row = i.Row, spanCols = i.SpanCols, spanRows = i.SpanRows,
    quality = i.Quality, type = i.Type, outlineKnown = i.OutlineKnown, itemId = i.ItemId,
});
var items = settle.Board.Items.Select(i => new
{
    col = i.Col, row = i.Row, quality = i.Quality, itemId = i.ItemId, itemName = i.ItemName,
});

for (var k = 0; k < 2; k++)
{
    var payload = new
    {
        exportedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
        kind = "Settlement",
        items,
        boxValue = 339400,
        winnerCost = 250000,
        auction = new
        {
            capturedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            mode = "common",
            cells,
            table = Array.Empty<object>(),
        },
    };
    File.WriteAllText(Path.Combine(outDir, $"test-import-{k}.json"),
        JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
}

Console.WriteLine($"生成 2 个测试文件，局内 {cells.Count()} 格、结算 {items.Count()} 件");
var report = ImportPipeline.Run(new[] { Path.Combine(outDir, "test-import-0.json"), Path.Combine(outDir, "test-import-1.json") }, pool, db);
Console.WriteLine($"导入: 文件 {report.Files} 对局 {report.Rounds} 观测 {report.Observations} 概率行 {report.ProbabilityRows}");
foreach (var f in report.Factors) Console.WriteLine($"  系数 {f.Key} = {f.Value:F3}");
foreach (var m in report.Modes) Console.WriteLine($"  {m.Key} {m.Value} 局");
Console.WriteLine($"跳过 {report.Skipped.Count} 个");

// 复查表是否真被改了
using var conn = new System.Data.OleDb.OleDbConnection($"Provider=Microsoft.ACE.OLEDB.12.0;Data Source={db};");
conn.Open();
using var cmd = conn.CreateCommand();
cmd.CommandText = "SELECT AuctionId, KnownAll, KnownQuality FROM Probability1 WHERE AuctionId = 4151013";
using var reader = cmd.ExecuteReader();
while (reader.Read()) Console.WriteLine($"玄武岩 Probability1 KnownAll={reader.GetValue(1)} KnownQuality={reader.GetValue(2)}");
