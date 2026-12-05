using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DukeApp.Core;

Console.OutputEncoding = System.Text.Encoding.UTF8;
var root = Environment.GetEnvironmentVariable("DUKE_ROOT")!;
var pool = Database.LoadItems(Path.Combine(root, "ZZZGG.accdb"));
var dir = Path.Combine(root, "build", "release", "ZZZGG-1.1.0", "data", "exports");
var rounds = new List<RoundObservation>();
foreach (var f in Directory.GetFiles(dir, "*.json").OrderBy(x => x))
{
    using var doc = JsonDocument.Parse(File.ReadAllText(f));
    var rootEl = doc.RootElement;
    string Prop(string name) => name;
    JsonElement? Get(JsonElement el, string name)
    {
        if (el.TryGetProperty(name, out var v)) return v;
        var pascal = char.ToUpperInvariant(name[0]) + name[1..];
        return el.TryGetProperty(pascal, out var p) ? p : null;
    }
    var auction = Get(rootEl, "auction");
    if (auction is not { ValueKind: JsonValueKind.Object } a) continue;
    var mode = Get(a, "mode")?.GetString() ?? "";
    var table = Get(a, "table");
    var counts = new Dictionary<string, int>();
    if (table is { ValueKind: JsonValueKind.Array } t)
    {
        foreach (var row in t.EnumerateArray())
        {
            var key = Get(row, "key")?.GetString() ?? "";
            if (key is not ("C" or "B" or "A" or "S" or "Z")) continue;
            var items = Get(row, "items")?.GetInt32() ?? 0;
            if (items > 0) counts[key] = items;
        }
    }
    var box = Get(rootEl, "boxValue");
    if (box is not { ValueKind: JsonValueKind.Number } bv) continue;
    if (counts.Count == 0) continue;
    rounds.Add(new RoundObservation
    {
        Mode = mode,
        Counts = counts,
        TotalValue = bv.GetDouble(),
        At = File.GetLastWriteTime(f),
    });
    Console.WriteLine($"{Path.GetFileName(f)} {mode} 件={string.Join("/", counts.Select(kv => kv.Key + kv.Value))} 价值={bv.GetDouble():N0}");
}
Console.WriteLine();
Console.WriteLine("池子均价：");
var prior = ValueModel.Prior(pool);
foreach (var kv in prior) Console.WriteLine($"  {kv.Key} {kv.Value:N0}");

var common = rounds.Where(r => r.Mode == "common").ToList();
var newrich = rounds.Where(r => r.Mode == "newrich").ToList();
var rich = rounds.Where(r => r.Mode == "rich").ToList();
Console.WriteLine($"\n局数 common={common.Count} newrich={newrich.Count} rich={rich.Count}");

foreach (var (id, list) in new[] { ("common", common), ("newrich", newrich), ("rich", rich) })
{
    if (list.Count == 0) continue;
    var solved = ValueModel.Solve(pool, list, id, 30.0);
    Console.WriteLine($"\n[{id}] 反解有效单价 / 池子均价倍数：");
    foreach (var q in ValueModel.Qualities)
    {
        var ratio = prior[q] > 0 ? solved[q] / prior[q] : 0;
        Console.WriteLine($"  {q} 学到 {solved[q]:N0}  均价 {prior[q]:N0}  倍数 {ratio:F2}");
    }
}
