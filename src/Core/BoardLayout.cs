using System.Collections.Generic;
using System.Linq;

namespace DukeApp.Core;

/// <summary>一格的性质。</summary>
public enum CellKind
{
    /// <summary>不属于盲盒（尾部真空区）。</summary>
    Void,

    /// <summary>已经被识别出来的藏品。</summary>
    Known,

    /// <summary>还没揭示、但按「密集填充」规则必然存在的藏品。</summary>
    Hidden,
}

/// <summary>
/// 板面的完整状态：哪些格是已识别藏品、哪些格必然有但没揭示、哪些格在盲盒之外。
///
/// 关键规则（来自实测）：
///   把 120 格按行优先排成一维（r0c0, r0c1 … r0c11, r1c0 …），
///   最后一个「有藏品」的格子之后全部是真空，之前的空格则必然是未揭示藏品。
///   盲盒最少 90 格、最多 120 格，藏品密集分布，中间不会挖洞。
/// </summary>
public sealed class BoardLayout
{
    public const int Cols = 12;
    public const int Rows = 10;
    public const int CellCount = Cols * Rows;

    private readonly CellKind[,] _kind = new CellKind[Rows, Cols];
    private readonly PlacedItem?[,] _owner = new PlacedItem?[Rows, Cols];

    public IReadOnlyList<PlacedItem> Items { get; }

    /// <summary>最后一个有藏品的格子的行优先序号；-1 表示整块板都是空。</summary>
    public int LastFilledIndex { get; private set; } = -1;

    /// <summary>属于盲盒的格数 = LastFilledIndex + 1。</summary>
    public int BlindBoxCells => LastFilledIndex + 1;

    /// <summary>已识别藏品占的格数。</summary>
    public int KnownCells { get; private set; }

    /// <summary>隐藏格数（必然有、但没揭示）。</summary>
    public int HiddenCells => System.Math.Max(0, BlindBoxCells - KnownCells);

    private BoardLayout(IReadOnlyList<PlacedItem> items)
    {
        Items = items;
        for (var r = 0; r < Rows; r++)
            for (var c = 0; c < Cols; c++)
            {
                _kind[r, c] = CellKind.Void;
                _owner[r, c] = null;
            }
    }

    /// <summary>
    /// 从识别结果构建。`itemCells` 是 TileAnalyzer 给出的格子矩阵（1=藏品，2=灰块）。
    /// </summary>
    public static BoardLayout Build(BoardResult board)
    {
        var layout = new BoardLayout(board.Items);
        var occupied = new bool[Rows, Cols];

        // 1. 已识别藏品：按 bbox 铺到格子矩阵上
        foreach (var item in board.Items)
        {
            for (var r = item.Row; r < item.Row + item.SpanRows && r < Rows; r++)
                for (var c = item.Col; c < item.Col + item.SpanCols && c < Cols; c++)
                {
                    if (r < 0 || c < 0) continue;
                    occupied[r, c] = true;
                    layout._owner[r, c] = item;
                    layout._kind[r, c] = CellKind.Known;
                }
        }

        // 2. 灰块没有 PlacedItem，但 Cells 矩阵里标了 2，同样算「有藏品」
        for (var r = 0; r < Rows; r++)
            for (var c = 0; c < Cols; c++)
                if (!occupied[r, c] && board.Cells[r, c] != 0)
                    occupied[r, c] = true;

        // 3. 找最后一个有藏品的格（行优先）
        for (var i = CellCount - 1; i >= 0; i--)
        {
            var r = i / Cols;
            var c = i % Cols;
            if (!occupied[r, c]) continue;
            layout.LastFilledIndex = i;
            break;
        }

        // 4. 分类
        for (var i = 0; i < CellCount; i++)
        {
            var r = i / Cols;
            var c = i % Cols;
            if (occupied[r, c])
            {
                layout._kind[r, c] = CellKind.Known;
                layout.KnownCells++;
            }
            else
            {
                layout._kind[r, c] = i < layout.LastFilledIndex ? CellKind.Hidden : CellKind.Void;
            }
        }

        return layout;
    }

    public CellKind Kind(int row, int col) => _kind[row, col];

    public PlacedItem? Owner(int row, int col) => _owner[row, col];

    public bool IsFree(int row, int col) =>
        row >= 0 && row < Rows && col >= 0 && col < Cols && _kind[row, col] == CellKind.Void
        || row >= 0 && row < Rows && col >= 0 && col < Cols && _kind[row, col] == CellKind.Hidden;

    /// <summary>该格是否可以被一个锚点出发的块占用（不是已识别藏品）。</summary>
    public bool CanOccupy(int row, int col) =>
        row >= 0 && row < Rows && col >= 0 && col < Cols && _kind[row, col] != CellKind.Known;

    /// <summary>隐藏区域的锚点（每个连通块的左上角）。</summary>
    public List<(int Row, int Col, int Size)> HiddenAnchors()
    {
        var seen = new bool[Rows, Cols];
        var result = new List<(int, int, int)>();
        for (var r = 0; r < Rows; r++)
            for (var c = 0; c < Cols; c++)
            {
                if (_kind[r, c] != CellKind.Hidden || seen[r, c]) continue;
                var cells = new List<(int, int)>();
                var queue = new Queue<(int, int)>();
                queue.Enqueue((r, c));
                seen[r, c] = true;
                while (queue.Count > 0)
                {
                    var (cr, cc) = queue.Dequeue();
                    cells.Add((cr, cc));
                    foreach (var (dr, dc) in new[] { (-1, 0), (1, 0), (0, -1), (0, 1) })
                    {
                        var nr = cr + dr;
                        var nc = cc + dc;
                        if (nr < 0 || nr >= Rows || nc < 0 || nc >= Cols) continue;
                        if (seen[nr, nc] || _kind[nr, nc] != CellKind.Hidden) continue;
                        seen[nr, nc] = true;
                        queue.Enqueue((nr, nc));
                    }
                }
                // 锚点 = 区域内行优先序号最小的那一格（不能分头取最小行和最小列，
                // 那会把 (0,5) 起头的区域错误地报告成 (0,0)）
                var first = cells.OrderBy(x => x.Item1 * Cols + x.Item2).First();
                var top = first.Item1;
                var left = first.Item2;
                result.Add((top, left, cells.Count));
            }
        return result;
    }

    /// <summary>把一个块标记为已占用（供求解器试排用）。</summary>
    public void MarkOccupied(int row, int col, int w, int h, PlacedItem? owner, CellKind kind)
    {
        for (var r = row; r < row + h; r++)
            for (var c = col; c < col + w; c++)
            {
                if (r < 0 || r >= Rows || c < 0 || c >= Cols) continue;
                _kind[r, c] = kind;
                _owner[r, c] = owner;
            }
    }
}
