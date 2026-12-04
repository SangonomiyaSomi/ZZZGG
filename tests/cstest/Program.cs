using System;
using System.Collections.Generic;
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
var scan = Scanner.ReadBoard(mat, pool, hues, 12);
if (scan is null) { Console.WriteLine("没识别到"); return 1; }
Console.WriteLine($"件数={scan.Board.Items.Count}");
var byKey = pool.GroupBy(p => (p.Quality, p.Width, p.Height)).ToDictionary(g => g.Key, g => g.ToList());
foreach (var item in scan.Board.Items.OrderBy(i => i.Row).ThenBy(i => i.Col))
{
    var key = (item.Quality ?? "?", item.SpanCols, item.SpanRows);
    if (!byKey.TryGetValue(key, out var cands) || cands.Count == 0) { Console.WriteLine($"c{item.Col} r{item.Row} 无候选"); continue; }
    var b = item.Bbox;
    var list = TemplateMatcher.Explain(mat, new Rect(b.X, b.Y, b.W, b.H), cands);
    var top = string.Join("  ", list.Take(2).Select(x => $"{x.Item.Name}:{x.Score:F3}"));
    Console.WriteLine($"c{item.Col} r{item.Row} {item.Quality}{item.SpanCols}x{item.SpanRows} n={cands.Count}  {top}");
}
return 0;
