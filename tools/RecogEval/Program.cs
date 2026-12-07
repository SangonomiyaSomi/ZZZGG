using System.Globalization;
using System.Data.OleDb;
using System.Text;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using DukeApp.Core;
using OpenCvSharp;

namespace RecogEval;

internal static class Program
{
    private static string _root = "";

    /// <summary>评测产物一律写到 tests\eval\，不要污染 data\（那里放运行时数据）。</summary>
    private static string EvalPath(string name)
    {
        var dir = Path.Combine(_root, "tests", "eval");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, name);
    }

    private static int Main(string[] args)
    {
        _root = FindRoot();
        if (args.Contains("--masked")) return MaskedMain();
        if (args.Contains("--questions")) return QuestionsMain();
        if (args.Contains("--blocks")) return BlocksMain(args);
        if (args.Contains("--replay")) return ReplayMain();
        if (args.Contains("--trace")) return TraceMain(args);
        Environment.SetEnvironmentVariable("DUKE_ROOT", _root);
        if (args.Contains("--blindbox")) return BlindBoxMain();
        if (args.Contains("--learn-test")) return LearnTest();
        if (args.Contains("--reset-test")) return ResetTest();
        if (args.Contains("--expected")) return ExpectedMain();

        var dbPath = Path.Combine(_root, "ZZZGG.accdb");
        if (!File.Exists(dbPath))
        {
            Console.Error.WriteLine("找不到数据库: " + dbPath);
            return 2;
        }

        Console.WriteLine("root = " + _root);
        var pool = Database.LoadItems(dbPath);
        Console.WriteLine($"pool = {pool.Count} items");

        var history = args.Length > 0 ? args[0] : Path.Combine(_root, "data", "history");
        var csvPath = EvalPath("baseline.csv");
        var rows = new List<EvalRow>();
        var samples = 0;

        foreach (var json in Directory.GetFiles(history, "settle-*.json").OrderBy(f => f))
        {
            var stem = Path.GetFileNameWithoutExtension(json);
            var png = Path.ChangeExtension(json, ".png");
            if (!File.Exists(png))
            {
                Console.WriteLine($"skip(no png) {stem}");
                continue;
            }

            using var doc = JsonDocument.Parse(File.ReadAllText(json, Encoding.UTF8));
            using var mat = Cv2.ImRead(png, ImreadModes.Color);
            if (mat.Empty())
            {
                Console.WriteLine($"skip(bad png) {stem}");
                continue;
            }

            var (grid, items) = ReadBoard(doc);
            samples++;

            // 1) 用历史 bbox/品质重放当前算法，验证是否与归档一致
            var replay = new BoardResult { Grid = grid };
            foreach (var it in items) replay.Items.Add(Clone(it));
            Scanner.RecognizeItems(mat, replay, pool);

            // 2) 逐块对照 correctedName
            for (var i = 0; i < items.Count; i++)
            {
                var orig = items[i];
                var rep = replay.Items[i];
                var gt = orig.CorrectedName;
                var gtIsFake = gt is not null && gt.Contains("[不存在]");
                if (gtIsFake) continue;
                if (string.IsNullOrWhiteSpace(gt)) continue;

                var quality = orig.CorrectedQuality ?? orig.Quality;
                var obs = new Observation
                {
                    Quality = quality,
                    Width = orig.OutlineKnown ? orig.SpanCols : null,
                    Height = orig.OutlineKnown ? orig.SpanRows : null,
                };
                var cands = Valuation.ByQualityAndSize(pool, obs);
                var scores = new List<(Item Item, double Score)>();
                if (cands.Count > 0)
                {
                    scores = TemplateMatcher.Explain(mat, new Rect(orig.Bbox.X, orig.Bbox.Y, orig.Bbox.W, orig.Bbox.H), cands);
                }

                rows.Add(new EvalRow
                {
                    Stem = stem,
                    Col = orig.Col,
                    Row = orig.Row,
                    Span = $"{orig.SpanCols}x{orig.SpanRows}",
                    Quality = orig.Quality,
                    CorrectedQuality = orig.CorrectedQuality,
                    Gt = gt,
                    Auto = rep.ItemName,
                    AutoId = rep.ItemId,
                    AutoScore = rep.ItemScore,
                    JsonScore = orig.ItemScore,
                    PoolCount = cands.Count,
                    PatchOk = scores.Count > 0,
                    Top1 = scores.Count > 0 ? scores[0].Item.Name : "",
                    Top1Score = scores.Count > 0 ? scores[0].Score : 0,
                    Top2 = scores.Count > 1 ? scores[1].Item.Name : "",
                    Top2Score = scores.Count > 1 ? scores[1].Score : 0,
                    Top3 = scores.Count > 2 ? scores[2].Item.Name : "",
                    Top3Score = scores.Count > 2 ? scores[2].Score : 0,
                    JsonAuto = orig.ItemName,
                    Verdict = Verdict(rep.ItemName, gt),
                });
            }
        }

        // 输出 CSV
        var sb = new StringBuilder();
        sb.AppendLine("stem,col,row,span,quality,correctedQuality,gt,auto,autoId,autoScore,jsonScore,poolCount,patchOk,top1,top1Score,top2,top2Score,top3,top3Score,verdict");
        foreach (var r in rows)
        {
            sb.AppendLine(string.Join(',', new[]
            {
                Esc(r.Stem), r.Col.ToString(), r.Row.ToString(), r.Span, r.Quality ?? "?",
                r.CorrectedQuality ?? "", Esc(r.Gt), Esc(r.Auto), r.AutoId?.ToString() ?? "",
                F(r.AutoScore), F(r.JsonScore), r.PoolCount.ToString(), r.PatchOk ? "1" : "0",
                Esc(r.Top1), F(r.Top1Score), Esc(r.Top2), F(r.Top2Score), Esc(r.Top3), F(r.Top3Score), r.Verdict,
            }));
        }
        File.WriteAllText(csvPath, sb.ToString(), new UTF8Encoding(false));
        Console.WriteLine($"samples = {samples}, gt blocks = {rows.Count}, csv = {csvPath}");

        // 汇总
        Console.WriteLine();
        Console.WriteLine("== verdict ==");
        foreach (var g in rows.GroupBy(r => r.Verdict).OrderByDescending(g => g.Count()))
            Console.WriteLine($"{g.Key,-10} {g.Count(),4}  ({g.Count() * 100.0 / Math.Max(1, rows.Count):F1}%)");

        Console.WriteLine();
        Console.WriteLine("== 空名(score=0) 分布 ==");
        foreach (var g in rows.Where(r => r.Verdict == "empty").GroupBy(r => r.Gt).OrderByDescending(g => g.Count()).Take(30))
            Console.WriteLine($"{g.Count(),4}  {g.Key}");

        Console.WriteLine();
        Console.WriteLine("== 空名原因: pool空 vs patch失败 ==");
        var empty = rows.Where(r => r.Verdict == "empty").ToList();
        Console.WriteLine($"pool=0: {empty.Count(r => r.PoolCount == 0)}  patch-fail: {empty.Count(r => r.PoolCount > 0 && !r.PatchOk)}  scored: {empty.Count(r => r.PatchOk)}");

        Console.WriteLine();
        Console.WriteLine("== hint 错误分布（问号但名字不对）==");
        foreach (var g in rows.Where(r => r.Verdict == "badhint").GroupBy(r => $"{r.Gt} <- {r.Auto}").OrderByDescending(g => g.Count()).Take(30))
            Console.WriteLine($"{g.Count(),4}  {g.Key}");

        Console.WriteLine();
        Console.WriteLine("== id错误（自动认出但名字不对）==");
        foreach (var r in rows.Where(r => r.Verdict == "badid").Take(40))
            Console.WriteLine($"{r.Stem} {r.Col},{r.Row} {r.Span} q={r.Quality} gt={r.Gt} auto={r.Auto}({r.AutoScore:F3}) top1={r.Top1}({r.Top1Score:F3})");

        Console.WriteLine();
        Console.WriteLine("== 问号但 top1 本身是对的（可救）==");
        var savable = rows.Where(r => r.Verdict == "badhint" || r.Verdict == "empty")
            .Where(r => r.Top1.Length > 0 && NameMatches(r.Top1, r.Gt)).ToList();
        Console.WriteLine($"gt 块 {rows.Count} 中，top1 正确但未采纳: {savable.Count}");
        foreach (var g in savable.GroupBy(r => r.Gt).OrderByDescending(g => g.Count()).Take(20))
            Console.WriteLine($"{g.Count(),4}  {g.Key}  (示例 score={g.First().Top1Score:F3})");

        // baseline 一致性检查：历史归档的 itemName 与重放是否一致
        var mismatch = rows.Count(r => !string.Equals(r.Auto, r.JsonAuto, StringComparison.Ordinal));
        Console.WriteLine();
        Console.WriteLine($"== replay 与归档 itemName 不一致: {mismatch} / {rows.Count} ==");
        return 0;
    }

    private static int MaskedMain()
    {
        Environment.SetEnvironmentVariable("DUKE_ROOT", _root);
        var pool = Database.LoadItems(Path.Combine(_root, "ZZZGG.accdb"));
        Console.WriteLine($"pool = {pool.Count}");
        var history = Path.Combine(_root, "data", "history");
        var outCsv = EvalPath("masked.csv");
        var sb = new StringBuilder();
        sb.AppendLine("stem,col,row,span,quality,gt,pool,m1,m1score,m1ccorr,m2,m2score,m3,m3score,hit");
        int total = 0, hit = 0, hintHit = 0, wrongHit = 0, nothingHit = 0;
        foreach (var json in Directory.GetFiles(history, "settle-*.json").OrderBy(f => f))
        {
            var stem = Path.GetFileNameWithoutExtension(json);
            var png = Path.ChangeExtension(json, ".png");
            if (!File.Exists(png)) continue;
            using var doc = JsonDocument.Parse(File.ReadAllText(json, Encoding.UTF8));
            using var mat = Cv2.ImRead(png, ImreadModes.Color);
            if (mat.Empty()) continue;
            var (_, items) = ReadBoard(doc);
            foreach (var s in items)
            {
                if (string.IsNullOrWhiteSpace(s.CorrectedName) || s.CorrectedName.Contains("[不存在]")) continue;
                var obs = new Observation
                {
                    Quality = s.CorrectedQuality ?? s.Quality,
                    Width = s.OutlineKnown ? s.SpanCols : null,
                    Height = s.OutlineKnown ? s.SpanRows : null,
                };
                var cands = Valuation.ByQualityAndSize(pool, obs);
                var cellRect = new Rect(s.Bbox.X, s.Bbox.Y, s.Bbox.W, s.Bbox.H);
                var scores = DukeApp.Core.MaskedMatcher.Rank(mat, cellRect, cands);
                var decision = DukeApp.Core.MaskedMatcher.Match(mat, cellRect, cands);
                total++;
                var ok = decision.Item is { } got && NameMatchesAny(got, s.CorrectedName);
                var hintOk = !ok && decision.Hint is { } h && NameMatches(h.TrimEnd('?'), s.CorrectedName);
                var wrongName = !ok && decision.Item is not null;
                if (ok) hit++;
                else if (hintOk) hintHit++;
                else if (wrongName) wrongHit++;
                else nothingHit++;
                string N(int i) => scores.Count > i ? Esc(scores[i].Item.Name) : "";
                string S(int i) => scores.Count > i ? F(scores[i].Score.Sim) : "";
                string C(int i) => scores.Count > i ? F(scores[i].Score.Ccorr) : "";
                var gtRank = scores.FindIndex(x => NameMatchesAny(x.Item, s.CorrectedName));
                var gtInfo = gtRank >= 0
                    ? $"gtRank={gtRank}({F(scores[gtRank].Score.Sim)} k={scores[gtRank].Score.Scale:F2} loc={scores[gtRank].Score.Loc.X},{scores[gtRank].Score.Loc.Y} ncc={F(scores[gtRank].Score.Ncc)})"
                    : "gtRank=-";
                var verdict = ok ? "HIT" : hintOk ? "HINT" : wrongName ? "WRONG" : "NONE";
                sb.AppendLine(string.Join(',', new[]
                {
                    Esc(stem), s.Col.ToString(), s.Row.ToString(), $"{s.SpanCols}x{s.SpanRows}",
                    s.Quality ?? "?", Esc(s.CorrectedName), cands.Count.ToString(),
                    N(0), S(0), C(0), N(1), S(1), N(2), S(2), ok ? "1" : "0",
                }));
                Console.WriteLine($"{stem} {s.Col},{s.Row} {s.SpanCols}x{s.SpanRows} q={s.Quality} b={scores[0].Score.Blend:F3} gt={s.CorrectedName} cand={cands.Count} -> {N(0)}({S(0)},k={F(scores[0].Score.Scale)},cc={C(0)}) | {N(1)}({S(1)}) | {N(2)}({S(2)}) {gtInfo} {verdict} got={decision.Item?.Name ?? "-"}/{decision.Hint ?? "-"}");
            }
        }
        File.WriteAllText(outCsv, sb.ToString(), new UTF8Encoding(false));
        Console.WriteLine($"\nhit={hit} hint={hintHit} wrong={wrongHit} none={nothingHit} / {total}, csv = {outCsv}");
        return 0;
    }

    /// <summary>全量回放：对每局历史截图跑产品的 Scanner.ReadBoard，对比归档分块与识别结果。</summary>
    private static int ReplayMain()
    {
        var db = Path.Combine(_root, "ZZZGG.accdb");
        var pool = DukeApp.Core.Database.LoadItems(db);
        var hues = DukeApp.Core.Database.LoadQualityHues(db);
        var rows = new List<string> { "stem,arch,replay,empty,named,gtOk,gtBad" };
        int archSum = 0, replaySum = 0, emptySum = 0, gtOk = 0, gtBad = 0;
        foreach (var json in Directory.GetFiles(Path.Combine(_root, "data", "history"), "settle-*.json").OrderBy(f => f))
        {
            var stem = Path.GetFileNameWithoutExtension(json);
            var png = Path.ChangeExtension(json, ".png");
            if (!File.Exists(png)) continue;
            var gtNames = new List<string>();
            int arch = 0;
            using (var doc = JsonDocument.Parse(File.ReadAllText(json, Encoding.UTF8)))
            {
                if (doc.RootElement.TryGetProperty("items", out var itemsArr))
                    foreach (var it in itemsArr.EnumerateArray())
                    {
                        arch++;
                        if (it.TryGetProperty("correctedName", out var cn) && cn.ValueKind == JsonValueKind.String)
                        {
                            var s = cn.GetString();
                            if (!string.IsNullOrWhiteSpace(s) && !s.Contains("不存在")) gtNames.Add(s);
                        }
                    }
            }
            using var bgr = Cv2.ImRead(png, ImreadModes.Color);
            var scan = DukeApp.Core.Scanner.ReadBoard(bgr, pool, hues);
            if (scan is null)
            {
                Console.WriteLine($"{stem} NO-BOARD arch={arch}");
                rows.Add($"{stem},{arch},0,0,0,0,0");
                continue;
            }
            var board = scan.Board;
            var empty = board.Items.Count(i => string.IsNullOrEmpty(i.ItemName));
            var named = board.Items.Count - empty;
            int ok = 0, bad = 0;
            foreach (var gt in gtNames)
            {
                if (board.Items.Any(i => i.ItemName is not null && NameMatches(i.ItemName, gt))) ok++;
                else { bad++; Console.WriteLine($"    MISS {stem}: gt={gt} | got=[{string.Join(" | ", board.Items.Select(i => i.ItemName ?? "-"))}]"); }
            }
            archSum += arch; replaySum += board.Items.Count; emptySum += empty; gtOk += ok; gtBad += bad;
            rows.Add($"{stem},{arch},{board.Items.Count},{empty},{named},{ok},{bad}");
            Console.WriteLine($"{stem} arch={arch,-3} replay={board.Items.Count,-3} empty={empty,-3} named={named,-3} gtOk={ok} gtBad={bad}");
        }
        File.WriteAllLines(EvalPath("replay.csv"), rows);
        Console.WriteLine($"TOTAL arch={archSum} replay={replaySum} empty={emptySum} gtOk={gtOk} gtBad={gtBad}");
        return 0;
    }

    /// <summary>直接跑产品的 TileAnalyzer.Analyze，打印真实分块（Span/品质/轮廓/类型）。</summary>
    private static int BlocksMain(string[] args)
    {
        var stem = args.Length > 1 ? args[1] : "settle-20261207-025254";
        var json = Path.Combine(_root, "data", "history", stem + ".json");
        var png = Path.Combine(_root, "data", "history", stem + ".png");
        using var doc = JsonDocument.Parse(File.ReadAllText(json, Encoding.UTF8));
        var (grid, _) = ReadBoard(doc);
        using var bgr = Cv2.ImRead(png, ImreadModes.Color);
        var hues = DukeApp.Core.Database.LoadQualityHues(Path.Combine(_root, "ZZZGG.accdb"));
        var pool = DukeApp.Core.Database.LoadItems(Path.Combine(_root, "ZZZGG.accdb"));
        // 走完整的 ReadBoard：补漏格 + 匹配的顺序也一并验证，和产品里跑的完全一致。
        var scan = DukeApp.Core.Scanner.ReadBoard(bgr, pool, hues);
        if (scan is null) { Console.WriteLine($"{stem} NO-BOARD"); return 1; }
        var board = scan.Board;
        var seen = new bool[10, 12];
        foreach (var it in board.Items)
            for (var r = it.Row; r < it.Row + it.SpanRows; r++)
                for (var c = it.Col; c < it.Col + it.SpanCols; c++)
                    if (r >= 0 && r < 10 && c >= 0 && c < 12) seen[r, c] = true;
        var holes = new List<string>();
        for (var r = 0; r < 10; r++)
            for (var c = 0; c < 12; c++)
                if (!seen[r, c]) holes.Add($"{c},{r}");
        Console.WriteLine("uncovered=" + string.Join(" ", holes));
        Console.WriteLine($"{stem} grid=({grid.X0},{grid.Y0}) pitch=({grid.PitchX},{grid.PitchY}) items={board.Items.Count}");
        foreach (var it in board.Items.OrderBy(i => i.Row).ThenBy(i => i.Col))
            Console.WriteLine($"  ({it.Col},{it.Row}) {it.SpanCols}x{it.SpanRows} q={it.Quality ?? "-"} hue={it.Hue:F0} outline={it.OutlineKnown} score={it.ItemScore:F3} name={it.ItemName ?? "-"} type={it.Type ?? "-"}");
        return 0;
    }

    /// <summary>只看历史归档里「打问号 / 空名」的块，统计新算法能否给出名字。</summary>
    /// <summary>在数据库副本上验证「结算学习 → 条件概率表」的写回：类内归一、Dirichlet 更新。</summary>
    private static int LearnTest()
    {
        var db = Path.Combine(_root, "ZZZGG.accdb");
        if (!File.Exists(db))
        {
            Console.Error.WriteLine("找不到数据库: " + db);
            return 2;
        }

        var copy = Path.Combine(Path.GetTempPath(), "zzzgg-learn-test.accdb");
        File.Copy(db, copy, true);
        var pool = Database.LoadItems(copy);

        var cls = pool.Where(i => i.Quality == "S" && i.Width == 2 && i.Height == 2).ToList();
        if (cls.Count < 2)
        {
            Console.WriteLine("找不到用于测试的类");
            return 1;
        }

        string Rates(IEnumerable<Item> items) =>
            string.Join("  ", items.Select(i =>
                $"{i.DisplayName}={(i.ConditionProbabilities?["rich"]?[ConditionTable.OutlineQuality] ?? 0):F4}"));

        Console.WriteLine("类 = S 2x2，列 KnownOutlineQuality");
        Console.WriteLine("前: " + Rates(cls));

        var wide = pool.Where(i => i.Width == 2 && i.Height == 2).ToList();
        var wid = wide.Select(i => i.ConditionProbabilities?["rich"]?[ConditionTable.Outline] ?? 0).ToList();
        Console.WriteLine($"2x2 类 KnownOutline 列（不含品质）：n={wid.Count} " +
                          $"min={wid.Min():F5} max={wid.Max():F5} 比值={(wid.Max() / Math.Max(wid.Min(), 1e-9)):F1}");

        var hits = new List<ConditionTable.Hit>();
        for (var n = 0; n < 3; n++)
            hits.Add(new ConditionTable.Hit("rich", cls[0].AuctionId, ConditionTable.OutlineQuality));
        Console.WriteLine($"写回行数 = {ConditionTable.Apply(copy, pool, hits)}");

        var after = Database.LoadItems(copy);
        var cls2 = after.Where(i => i.Quality == "S" && i.Width == 2 && i.Height == 2).ToList();
        Console.WriteLine("后: " + Rates(cls2));
        Console.WriteLine($"类内和 = {cls2.Sum(i => i.ConditionProbabilities?["rich"]?[ConditionTable.OutlineQuality] ?? 0):F6}");

        var obs = new Observation { Quality = "S", Width = 2, Height = 2 };
        var beforeEst = Valuation.EstimateFor(cls, obs, null, "rich");
        var afterEst = Valuation.EstimateFor(cls2, obs, null, "rich");
        Console.WriteLine($"估值: 学习前 Uniform={beforeEst.Uniform} 期望={beforeEst.Expected:N0} / " +
                          $"学习后 Uniform={afterEst.Uniform} 期望={afterEst.Expected:N0}");

        var bad = 0;
        for (var cond = 0; cond < ConditionTable.Columns.Length; cond++)
        {
            foreach (var g in after.GroupBy(i => ClassKey(i, cond)))
            {
                var sum = g.Sum(i => i.ConditionProbabilities?["rich"]?[cond] ?? 0);
                if (Math.Abs(sum - 1) > 1e-4)
                {
                    bad++;
                    if (bad <= 5)
                        Console.WriteLine($"  偏差: cond={cond} 类大小={g.Count()} sum={sum:F6}");
                }
            }
        }
        Console.WriteLine(bad == 0 ? "所有类 7 列归一 OK" : $"有 {bad} 个类归一异常");
        return bad == 0 ? 0 : 1;
    }

    private static string ClassKey(Item item, int cond) => cond switch
    {
        ConditionTable.Outline => $"{item.Width}x{item.Height}",
        ConditionTable.Quality => item.Quality,
        ConditionTable.Type => item.Category,
        ConditionTable.OutlineQuality => $"{item.Width}x{item.Height}|{item.Quality}",
        ConditionTable.OutlineType => $"{item.Width}x{item.Height}|{item.Category}",
        ConditionTable.QualityType => $"{item.Quality}|{item.Category}",
        _ => $"{item.Width}x{item.Height}|{item.Quality}|{item.Category}",
    };

    /// <summary>打印 tbBlindBox 的场次模型并做一次「基准价 → 分位」自检。</summary>
    private static int BlindBoxMain()    {
        Console.WriteLine("root = " + _root);
        Console.WriteLine("db   = " + (Database.Find() ?? "(未找到)"));

        foreach (var pair in BlindBoxModels.All.OrderBy(p => p.Key))
        {
            var m = pair.Value;
            Console.WriteLine(
                $"{m.ModeId,-8} K={m.K:0.00} σ={m.LogSigma:0.00} N={m.SampleCount,-3} " +
                $"中位={m.MedianBox:N0}  P10=×{BlindBoxModels.LowerFactor(m.ModeId):0.00}  " +
                $"P90=×{BlindBoxModels.UpperFactor(m.ModeId):0.00}");
        }

        foreach (var pair in BlindBoxModels.All.OrderBy(p => p.Key))
        {
            var m = pair.Value;
            var median = 1_000_000 * m.K;
            Console.WriteLine(
                $"{m.ModeId,-8} 基准 1,000,000 → P10 {median * BlindBoxModels.LowerFactor(m.ModeId):N0}" +
                $"  P50 {median:N0}  P90 {median * BlindBoxModels.UpperFactor(m.ModeId):N0}");
        }

        return 0;
    }

    private static int QuestionsMain()
    {
        Environment.SetEnvironmentVariable("DUKE_ROOT", _root);
        var pool = Database.LoadItems(Path.Combine(_root, "ZZZGG.accdb"));
        var history = Path.Combine(_root, "data", "history");
        var sb = new StringBuilder();
        sb.AppendLine("stem,col,row,span,quality,history,result,got,score,hint");
        int total = 0, named = 0, hinted = 0, none = 0, noPool = 0;
        foreach (var json in Directory.GetFiles(history, "settle-*.json").OrderBy(f => f))
        {
            var stem = Path.GetFileNameWithoutExtension(json);
            var png = Path.ChangeExtension(json, ".png");
            if (!File.Exists(png)) continue;
            using var doc = JsonDocument.Parse(File.ReadAllText(json, Encoding.UTF8));
            using var mat = Cv2.ImRead(png, ImreadModes.Color);
            if (mat.Empty()) continue;
            var (_, items) = ReadBoard(doc);
            foreach (var s in items)
            {
                var old = s.ItemName ?? "";
                var isQuestion = old.Length == 0 || old.EndsWith("?");
                if (!isQuestion) continue;
                if (s.Quality is null || !s.OutlineKnown) continue;

                var obs = new Observation { Quality = s.Quality, Width = s.SpanCols, Height = s.SpanRows };
                var cands = Valuation.ByQualityAndSize(pool.ToList(), obs);
                if (cands.Count == 0)
                {
                    cands = Valuation.FilterCandidates(pool.ToList(), obs);
                    if (cands.Count > 60) cands = cands.Take(60).ToList();
                }
                total++;
                if (cands.Count == 0) { noPool++; continue; }
                var rect = new Rect(s.Bbox.X, s.Bbox.Y, s.Bbox.W, s.Bbox.H);
                var d = DukeApp.Core.MaskedMatcher.Match(mat, rect, cands);
                var result = d.Item is not null ? "named" : d.Hint is not null ? "hinted" : "none";
                if (d.Item is not null) named++;
                else if (d.Hint is not null) hinted++;
                else none++;
                sb.AppendLine(string.Join(',', new[]
                {
                    Esc(stem), s.Col.ToString(), s.Row.ToString(), $"{s.SpanCols}x{s.SpanRows}",
                    s.Quality ?? "?", Esc(old), result, Esc(d.Item?.Name ?? "-"), F(d.Score), Esc(d.Hint ?? "-"),
                }));
                Console.WriteLine($"{stem} {s.Col},{s.Row} {s.SpanCols}x{s.SpanRows} q={s.Quality} old={old} -> {result} {d.Item?.Name ?? d.Hint ?? "-"} ({d.Score:F3}) cand={cands.Count}");
            }
        }
        File.WriteAllText(EvalPath("questions.csv"), sb.ToString(), new UTF8Encoding(false));
        Console.WriteLine($"\nquestions total={total} named={named} hinted={hinted} none={none} noPool={noPool}");
        return 0;
    }

    private static int TraceMain(string[] args)
    {
        Environment.SetEnvironmentVariable("DUKE_ROOT", _root);
        var pool = Database.LoadItems(Path.Combine(_root, "ZZZGG.accdb"));
        var stem = args[1];
        var col = int.Parse(args[2]);
        var row = int.Parse(args[3]);
        var json = Path.Combine(_root, "data", "history", stem + ".json");
        var png = Path.Combine(_root, "data", "history", stem + ".png");
        using var doc = JsonDocument.Parse(File.ReadAllText(json, Encoding.UTF8));
        using var mat = Cv2.ImRead(png, ImreadModes.Color);
        var (_, items) = ReadBoard(doc);
        var s = items.First(i => i.Col == col && i.Row == row);
        var obs = new Observation
        {
            Quality = s.CorrectedQuality ?? s.Quality,
            Width = s.OutlineKnown ? s.SpanCols : null,
            Height = s.OutlineKnown ? s.SpanRows : null,
        };
        var cands = Valuation.ByQualityAndSize(pool, obs);
        Console.WriteLine($"gt={s.CorrectedName} q={obs.Quality} {s.SpanCols}x{s.SpanRows} bbox={s.Bbox} cand={cands.Count}");
        var rect = new Rect(s.Bbox.X, s.Bbox.Y, s.Bbox.W, s.Bbox.H);
        using (var cm = new Mat(mat, rect).Clone()) Console.WriteLine("anchor=" + (MaskedEval.ForegroundBox(cm)?.ToString() ?? "null"));
        var rows = cands.Select(c => (c, DukeApp.Core.MaskedMatcher.TraceOne(mat, rect, c)))
            .OrderByDescending(t => t.Item2.Blend).ToList();
        foreach (var (c, m) in rows.Take(12))
            Console.WriteLine($"{(NameMatchesAny(c, s.CorrectedName) ? "*" : " ")} {c.DisplayName,-26} sim={m.Sim:F4} blend={m.Blend:F4} ncc={m.Ncc:F4} hist={m.Hist:F4} cc={m.Ccorr:F4} k={m.Scale:F2} loc={m.Loc.X},{m.Loc.Y}");
        return 0;
    }

    private static (Grid Grid, List<SampleItem> Items) ReadBoard(JsonDocument doc)
    {
        var g = doc.RootElement.GetProperty("grid");
        var grid = new Grid
        {
            X0 = g.GetProperty("x0").GetDouble(),
            Y0 = g.GetProperty("y0").GetDouble(),
            PitchX = g.GetProperty("pitchX").GetDouble(),
            PitchY = g.GetProperty("pitchY").GetDouble(),
            Cols = g.GetProperty("cols").GetInt32(),
            Rows = g.GetProperty("rows").GetInt32(),
        };
        var items = new List<SampleItem>();
        foreach (var e in doc.RootElement.GetProperty("items").EnumerateArray())
        {
            var b = e.GetProperty("bbox");
            items.Add(new SampleItem
            {
                Col = e.GetProperty("col").GetInt32(),
                Row = e.GetProperty("row").GetInt32(),
                SpanCols = e.GetProperty("spanCols").GetInt32(),
                SpanRows = e.GetProperty("spanRows").GetInt32(),
                Quality = Str(e, "quality"),
                Type = Str(e, "type"),
                OutlineKnown = e.GetProperty("outlineKnown").GetBoolean(),
                Bbox = (b.GetProperty("x").GetInt32(), b.GetProperty("y").GetInt32(), b.GetProperty("w").GetInt32(), b.GetProperty("h").GetInt32()),
                ItemId = e.TryGetProperty("itemId", out var id) && id.ValueKind == JsonValueKind.Number ? id.GetInt32() : null,
                ItemName = Str(e, "itemName"),
                ItemScore = e.TryGetProperty("score", out var sc) && sc.ValueKind == JsonValueKind.Number ? sc.GetDouble() : 0,
                CorrectedName = Str(e, "correctedName"),
                CorrectedQuality = Str(e, "correctedQuality"),
            });
        }
        return (grid, items);
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static PlacedItem Clone(SampleItem s) => new()
    {
        Col = s.Col, Row = s.Row, SpanCols = s.SpanCols, SpanRows = s.SpanRows,
        Quality = s.Quality, Type = s.Type, OutlineKnown = s.OutlineKnown, Bbox = s.Bbox,
        ItemId = s.ItemId, ItemName = s.ItemName, ItemScore = s.ItemScore,
    };

    /// <summary>去掉不可见字符、统一分隔符、去掉 -Lv.NN 后缀。</summary>
    private static string Norm(string name)
    {
        var n = name.Trim().TrimEnd('?');
        n = Regex.Replace(n, "[\u200B-\u200D\uFEFF]", "");
        n = n.Replace('·', '-');
        // correctedName 是人写的备注：可能是「名字，还有 X 也是」「【和上一局一样】蒲草」，
        // 也可能有笔误（丹砂衔翔 实际是数据库里的 丹砂衔翎）。
        n = n.Replace("丹砂衔翔", "丹砂衔翎");
        var prefix = n.IndexOf('】');
        if (n.StartsWith('【') && prefix > 0) n = n[(prefix + 1)..];
        var cut = n.IndexOfAny(new[] { '，', ',' });
        if (cut > 0) n = n[..cut];
        n = Regex.Replace(n, @"-Lv\.\d+$", "");
        n = n.Replace(" ", "");
        return n.ToLowerInvariant();
    }

    private static string StripGrade(string n) =>
        n.Replace("基础", "").Replace("进阶", "").Replace("特化", "").Replace("高阶", "").Replace("传奇", "");

    private static bool NameMatches(string? auto, string gt)
    {
        if (string.IsNullOrWhiteSpace(auto)) return false;
        var a = Norm(auto);
        var b = Norm(gt);
        if (a == b) return true;
        return StripGrade(a) == StripGrade(b) && StripGrade(b).Length > 0;
    }

    private static bool NameMatchesAny(Item item, string gt) =>
        NameMatches(item.Name, gt) || NameMatches(item.DisplayName, gt);

    private static string Verdict(string? auto, string gt)
    {
        if (string.IsNullOrWhiteSpace(auto)) return "empty";
        if (auto.EndsWith('?'))
        {
            var hint = auto[..^1];
            return NameMatches(hint, gt) ? "hintok" : "badhint";
        }
        return NameMatches(auto, gt) ? "okid" : "badid";
    }

    private static string F(double v) => v.ToString("0.0000", CultureInfo.InvariantCulture);

    private static string Esc(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        return s.Contains(',') || s.Contains('"') ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    }

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "ZZZGG.accdb"))) return dir.FullName;
        return Directory.GetCurrentDirectory();
    }

    private sealed class SampleItem
    {
        public int Col { get; init; }
        public int Row { get; init; }
        public int SpanCols { get; init; }
        public int SpanRows { get; init; }
        public string? Quality { get; init; }
        public string? Type { get; init; }
        public bool OutlineKnown { get; init; }
        public (int X, int Y, int W, int H) Bbox { get; init; }
        public int? ItemId { get; init; }
        public string? ItemName { get; init; }
        public double ItemScore { get; init; }
        public string? CorrectedName { get; init; }
        public string? CorrectedQuality { get; init; }
    }

    private sealed class EvalRow
    {
        public string Stem = "";
        public int Col, Row;
        public string Span = "";
        public string? Quality;
        public string? CorrectedQuality;
        public string Gt = "";
        public string? Auto;
        public string? JsonAuto;
        public int? AutoId;
        public double AutoScore;
        public double JsonScore;
        public int PoolCount;
        public bool PatchOk;
        public string Top1 = "";
        public double Top1Score;
        public string Top2 = "";
        public double Top2Score;
        public string Top3 = "";
        public double Top3Score;
        public string Verdict = "";
    }

    /// <summary>
    /// 回放全部历史局：用「每格候选池期望（不乘任何场次系数）」算出整箱期望，
    /// 与结算的 boxValue 对比，给每个场次拟合一个整箱校准系数。
    /// </summary>
    private static int ExpectedMain()
    {
        var dbPath = Path.Combine(_root, "ZZZGG.accdb");
        var pool = Database.LoadItems(dbPath);
        var hues = Database.LoadQualityHues(dbPath);
        Console.WriteLine($"pool = {pool.Count}");

        var rows = new List<(string Stem, string Mode, double Exp, double Box, int Items)>();
        foreach (var json in Directory.GetFiles(Path.Combine(_root, "data", "history"), "settle-*.json").OrderBy(f => f))
        {
            var png = Path.ChangeExtension(json, ".png");
            if (!File.Exists(png)) continue;
            string? mode;
            double box;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(json));
                var rootEl = doc.RootElement;
                mode = rootEl.TryGetProperty("mode", out var m) ? m.GetString() : null;
                box = rootEl.TryGetProperty("boxValue", out var b) && b.ValueKind == JsonValueKind.Number ? b.GetDouble() : 0;
            }
            catch
            {
                continue;
            }
            if (string.IsNullOrEmpty(mode) || box <= 0) continue;

            using var bgr = Cv2.ImRead(png, ImreadModes.Color);
            if (bgr.Empty()) continue;
            var scan = Scanner.ReadBoard(bgr, pool, hues);
            if (scan is null || scan.Board.Items.Count == 0) continue;

            var exp = scan.Estimates.Sum(e => e.Expected);
            rows.Add((Path.GetFileNameWithoutExtension(json), mode, exp, box, scan.Board.Items.Count));
        }

        var outPath = EvalPath("expected.csv");
        using (var w = new StreamWriter(outPath, false, new UTF8Encoding(true)))
        {
            w.WriteLine("stem,mode,expected,box,ratio,items");
            foreach (var r in rows)
                w.WriteLine($"{r.Stem},{r.Mode},{r.Exp:F0},{r.Box:F0},{(r.Box > 0 ? r.Exp / r.Box : 0):F3},{r.Items}");
        }

        Console.WriteLine($"cases = {rows.Count}");
        foreach (var grp in rows.GroupBy(r => r.Mode))
        {
            var ratios = grp.Select(r => r.Exp / r.Box).OrderBy(x => x).ToList();
            var median = ratios[ratios.Count / 2];
            Console.WriteLine($"{grp.Key,-8} n={ratios.Count,3}  ratio median={median:F3}  mean={ratios.Average():F3}  factor={1.0 / median:F3}");
        }
        Console.WriteLine("csv = " + outPath);
        return 0;
    }

    /// <summary>
    /// 验证「将概率重置为初始值」：先把三张概率表人为打脏（×0.9），
    /// 调 ConditionTable.ResetToInitial，再和 ProbabilityInitial1/2/3 逐行逐列比对。
    /// </summary>
    private static int ResetTest()
    {
        var dbPath = Path.Combine(_root, "ZZZGG.accdb");
        if (!File.Exists(dbPath))
        {
            Console.Error.WriteLine("找不到数据库: " + dbPath);
            return 2;
        }

        var pool = Database.LoadItems(dbPath);
        Console.WriteLine($"pool = {pool.Count}");
        if (pool.Count == 0) return 2;

        var tables = new[] { "Probability1", "Probability2", "Probability3" };
        var initials = new[] { "ProbabilityInitial1", "ProbabilityInitial2", "ProbabilityInitial3" };
        var sets = string.Join(", ", ConditionTable.Columns.Select(c => $"{c}={c}*0.9"));
        var connStr = $@"Provider=Microsoft.ACE.OLEDB.12.0;Data Source={dbPath};Mode=ReadWrite;";

        using (var conn = new OleDbConnection(connStr))
        {
            conn.Open();
            foreach (var table in tables)
            {
                using var cmd = new OleDbCommand($"UPDATE {table} SET {sets}", conn);
                Console.WriteLine($"dirty {table}: {cmd.ExecuteNonQuery()} rows");
            }
        }

        var (maxBefore, rowsBefore) = CompareTables(connStr, tables, initials);
        Console.WriteLine($"dirty vs initial      : maxdiff={maxBefore:F6}  rowwise-diff={rowsBefore}");

        var restored = ConditionTable.ResetToInitial(dbPath, pool);
        Console.WriteLine($"ResetToInitial        : {restored} rows written");

        var (maxAfter, rowsAfter) = CompareTables(connStr, tables, initials);
        Console.WriteLine($"after reset vs initial: maxdiff={maxAfter:E3}  rowwise-diff={rowsAfter}");

        var ok = maxAfter < 1e-9 && rowsAfter == 0 && maxBefore > 1e-3;
        Console.WriteLine(ok ? "RESET OK" : "RESET FAILED");
        return ok ? 0 : 1;
    }

    private static (double Max, int Rows) CompareTables(string connStr, string[] tables, string[] initials)
    {
        var max = 0.0;
        var rows = 0;
        using var conn = new OleDbConnection(connStr);
        conn.Open();
        for (var i = 0; i < tables.Length; i++)
        {
            var main = ReadAllRows(conn, tables[i]);
            var init = ReadAllRows(conn, initials[i]);
            if (main.Count != init.Count) rows += Math.Abs(main.Count - init.Count);
            foreach (var kv in init)
            {
                if (!main.TryGetValue(kv.Key, out var m))
                {
                    rows++;
                    continue;
                }
                for (var c = 0; c < ConditionTable.Columns.Length; c++)
                    max = Math.Max(max, Math.Abs(m[c] - kv.Value[c]));
            }
        }
        return (max, rows);
    }

    private static Dictionary<int, double[]> ReadAllRows(OleDbConnection conn, string table)
    {
        var cols = ConditionTable.Columns;
        var sql = $"SELECT AuctionId,{string.Join(",", cols)} FROM {table}";
        var map = new Dictionary<int, double[]>();
        using var cmd = new OleDbCommand(sql, conn);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var id = Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture);
            var arr = new double[cols.Length];
            for (var c = 0; c < cols.Length; c++)
                arr[c] = reader.IsDBNull(c + 1)
                    ? 0
                    : Convert.ToDouble(reader.GetValue(c + 1), CultureInfo.InvariantCulture);
            map[id] = arr;
        }
        return map;
    }
}
