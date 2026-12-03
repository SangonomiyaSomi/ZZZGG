using System;
using System.Collections.Generic;

namespace DukeApp.Core;

/// <summary>板面网格。X0/Y0 为第 0 列/行格子的内容左上角（不含外框）。</summary>
public sealed class Grid
{
    public double X0 { get; init; }
    public double Y0 { get; init; }
    public double PitchX { get; init; }
    public double PitchY { get; init; }
    public int Cols { get; init; } = 12;
    public int Rows { get; init; } = 10;

    public double Pitch => (PitchX + PitchY) / 2.0;

    public (int X1, int Y1, int X2, int Y2) CellBox(int col, int row, double inset = 0.0)
    {
        var x1 = X0 + col * PitchX + inset;
        var y1 = Y0 + row * PitchY + inset;
        var x2 = X0 + (col + 1) * PitchX - inset;
        var y2 = Y0 + (row + 1) * PitchY - inset;
        return ((int)Math.Round(x1), (int)Math.Round(y1), (int)Math.Round(x2), (int)Math.Round(y2));
    }

    public (int X, int Y) CellCenter(int col, int row) => (
        (int)Math.Round(X0 + (col + 0.5) * PitchX),
        (int)Math.Round(Y0 + (row + 0.5) * PitchY));

    public (int Col, int Row) ToCell(double x, double y) => (
        (int)Math.Round((x - X0) / PitchX - 0.5),
        (int)Math.Round((y - Y0) / PitchY - 0.5));
}
