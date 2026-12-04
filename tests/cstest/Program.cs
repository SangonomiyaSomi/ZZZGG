using System;
using System.IO;
using System.Linq;
using DukeApp.Core;
using DukeApp.Services;
using OpenCvSharp;

Console.OutputEncoding = System.Text.Encoding.UTF8;
var root = @"D:\Somi\OneDrive\Documents\Deepseek Harness\Workspace\Vibe Coding\ZZZGG";
Environment.SetEnvironmentVariable("DUKE_ROOT", root);
var mat = Cv2.ImRead(Path.Combine(root, "tests", "shot_settle2.png"));
var pool = Database.LoadItems(Database.Find());
var hues = Database.LoadQualityHues(Database.Find());
var scan = Scanner.ReadBoard(mat, pool, hues, 12)!;
var byKey = pool.GroupBy(p => (p.Quality, p.Width, p.Height)).ToDictionary(g => g.Key, g => g.ToList());
var ok = 0;
foreach (var it in scan.Board.Items.OrderBy(i => i.Row).ThenBy(i => i.Col))
{
    var key = (it.Quality ?? "?", it.SpanCols, it.SpanRows);
    if (!byKey.TryGetValue(key, out var c) || c.Count == 0) { Console.WriteLine($"   c{it.Col} r{it.Row} 无候选"); continue; }
    var b = it.Bbox;
    var list = TemplateMatcher.Explain(mat, new Rect(b.X, b.Y, b.W, b.H), c);
    if (list.Count == 0) continue;
    var top = list[0];
    var second = list.Count > 1 ? list[1].Score : 0;
    var pass = top.Score >= 0.80 && top.Score - second >= 0.15;
    if (pass) ok++;
    Console.WriteLine($"{(pass ? "OK" : "  ")} c{it.Col} r{it.Row} {it.Quality}{it.SpanCols}x{it.SpanRows} n={c.Count} {top.Item.Name}:{top.Score:F3} / {(list.Count > 1 ? list[1].Item.Name : "-")}:{second:F3}");
}
Console.WriteLine($"可判定 {ok}/{scan.Board.Items.Count}");
return 0;
