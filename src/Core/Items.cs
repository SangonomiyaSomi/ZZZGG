using System.Collections.Generic;

namespace DukeApp.Core;

/// <summary>tbCollection 的一行。</summary>
public sealed class Item
{
    public int AuctionId { get; init; }
    public string Name { get; init; } = "";
    public string? Variant { get; init; }
    public string Quality { get; init; } = "";
    public string Category { get; init; } = "";
    public int Width { get; init; }
    public int Height { get; init; }
    public double Value { get; init; }
    public double DropRate { get; init; }
    public string ImageFile { get; init; } = "";

    /// <summary>
    /// Probability1/2/3 的条件概率：场次 → 7 列（KnownOutline…KnownAll），已按类归一。
    /// 老库没有概率表时为 null。
    /// </summary>
    public Dictionary<string, double[]>? ConditionProbabilities { get; set; }

    public int Area => Width * Height;
    public string DisplayName => string.IsNullOrEmpty(Variant) ? Name : $"{Name}·{Variant}";
}

/// <summary>板面上看到的一件藏品，未知维度为 null。</summary>
public sealed class Observation
{
    public string? Quality { get; init; }
    public int? Width { get; init; }
    public int? Height { get; init; }
    public string? Category { get; init; }
    public string Note { get; init; } = "";
}

/// <summary>板面上的一个块（彩色或灰色）。</summary>
public sealed class PlacedItem
{
    public int Col { get; set; }
    public int Row { get; set; }
    public int SpanCols { get; set; }
    public int SpanRows { get; set; }
    public string? Quality { get; set; }
    /// <summary>备选品质：按四角底色推出来的，主品质候选池为空时用来重试。</summary>
    public string? AltQuality { get; set; }
    public double? Hue { get; set; }
    public bool OutlineKnown { get; set; } = true;
    public (int X, int Y, int W, int H) Bbox { get; set; }
    public string? Type { get; set; }
    public double TypeScore { get; set; } = double.MaxValue;

    /// <summary>结算界面里通过图案匹配认出来的具体藏品（局内通常为空）。</summary>
    public int? ItemId { get; set; }
    public string? ItemName { get; set; }
    public double ItemScore { get; set; }

    public int AreaCells => SpanCols * SpanRows;
}

public sealed class BoardResult
{
    public required Grid Grid { get; init; }
    public List<PlacedItem> Items { get; } = new();
    /// <summary>12×10：0 空格 / 1 藏品 / 2 灰块。</summary>
    public int[,] Cells { get; init; } = new int[10, 12];
}
