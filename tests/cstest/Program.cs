using System;
using System.Collections.Generic;
using System.Linq;
using DukeApp.Core;

// 验证 ValueModel：池子均价 ≠ 真实被抽到的有效单价（模拟爆率偏向便宜货），
// 看岭回归能否从「品质件数 + 总价值」把有效单价学回来。
var poolPrices = new Dictionary<string, (double Cheap, double Pricey)>
{
    ["C"] = (500, 8_000),
    ["B"] = (2_000, 30_000),
    ["A"] = (20_000, 400_000),
    ["S"] = (80_000, 1_400_000),
    ["Z"] = (300_000, 4_000_000),
};

// 真实抽取时 80% 是便宜那档 → 有效单价远低于池子均价
var truth = new Dictionary<string, double>();
var pool = new List<Item>();
foreach (var (quality, (cheap, pricey)) in poolPrices)
{
    truth[quality] = cheap * 0.8 + pricey * 0.2;
    for (var i = 0; i < 10; i++) pool.Add(NewItem(pool.Count + 1, quality, cheap));
    for (var i = 0; i < 10; i++) pool.Add(NewItem(pool.Count + 1, quality, pricey));
}

static Item NewItem(int id, string quality, double value) => new()
{
    AuctionId = id,
    Name = quality + id,
    Quality = quality,
    Width = 2,
    Height = 2,
    Value = value,
};

var prior = ValueModel.Prior(pool);

Console.WriteLine("品质    池子均价(先验)        真实有效单价");
foreach (var q in ValueModel.Qualities)
    Console.WriteLine($"{q,4} {prior[q],14:N0} {truth[q],18:N0}");

var rng = new Random(11);
var rounds = new List<RoundObservation>();

Console.WriteLine();
Console.WriteLine($"样本数         C          B          A          S          Z");

foreach (var count in new[] { 1, 3, 6, 12, 30 })
{
    while (rounds.Count < count)
    {
        var counts = new Dictionary<string, int>();
        var total = 0.0;
        foreach (var quality in ValueModel.Qualities)
        {
            var n = quality switch
            {
                "C" => rng.Next(2, 14),
                "B" => rng.Next(1, 8),
                "A" => rng.Next(1, 5),
                "S" => rng.Next(1, 4),
                _ => rng.Next(0, 3),
            };
            counts[quality] = n;
            total += n * truth[quality];
        }

        // 加 3% 的观测噪声，模拟识别误差
        total *= 1 + (rng.NextDouble() - 0.5) * 0.06;
        rounds.Add(new RoundObservation { Counts = counts, TotalValue = total });
    }

    var solved = ValueModel.Solve(pool, rounds, priorStrength: 10);
    var line = string.Join(" ", ValueModel.Qualities.Select(q => $"{solved[q],10:N0}"));
    Console.WriteLine($"{count,6} {line}");
}

Console.WriteLine();
Console.WriteLine("（真实值：" + string.Join(" ", ValueModel.Qualities.Select(q => $"{truth[q],10:N0}")) + "）");

// ---- 分场隔离验证 ----
Console.WriteLine();
Console.WriteLine("=== 分场隔离 ===");
var mixed = new List<RoundObservation>();
// common 场：同样的件数，但每件真实价值只有 rich 场的四分之一
foreach (var round in rounds)
{
    mixed.Add(new RoundObservation
    {
        Mode = "rich",
        Counts = round.Counts,
        TotalValue = round.TotalValue,
    });
    mixed.Add(new RoundObservation
    {
        Mode = "common",
        Counts = round.Counts,
        TotalValue = round.TotalValue * 0.25,
    });
}

var priorNow = ValueModel.Prior(pool);
var richSolved = ValueModel.Solve(pool, mixed, "rich", priorStrength: 10);
var commonSolved = ValueModel.Solve(pool, mixed, "common", priorStrength: 10);
var none = ValueModel.Solve(pool, mixed, "newrich", priorStrength: 10);

Console.WriteLine("品质        先验        rich 场        common 场     newrich(无数据)");
foreach (var q in ValueModel.Qualities)
{
    Console.WriteLine($"{q,4} {priorNow[q],12:N0} {richSolved[q],14:N0} {commonSolved[q],14:N0} {none[q],16:N0}");
}

Console.WriteLine();
Console.WriteLine("rich/common 的比（应接近 4，说明两套互不污染）：");
foreach (var q in ValueModel.Qualities)
    Console.WriteLine($"{q,4}  {(commonSolved[q] > 0 ? richSolved[q] / commonSolved[q] : 0),8:F2}  （真值 4.00）");
