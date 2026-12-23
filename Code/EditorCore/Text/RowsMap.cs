// SPDX-License-Identifier: MIT OR Apache-2.0
namespace Fluxion.Code.EditorCore.Text;

/// <summary>
/// A small picture of all rows, and where the view is in it. One that is longer than its room moves along with the view, so
/// that both ends of the text are at its ends.
/// </summary>
/// <param name="rowHeight">How high a row is in it.</param>
/// <param name="height">Its room.</param>
/// <param name="top">The row the view starts with. The last one may be scrolled up to the top.</param>
public readonly struct RowsMap(int rows, float rowHeight, float height, float top, float rowsInView)
{
    private double MostTop => Math.Max(0, rows - 1);
    /// <summary>How far the view goes in it.</summary>
    private double Way => Math.Max(0, Math.Min(height, (MostTop + rowsInView) * rowHeight) - ViewHeight);

    public float ViewHeight => rowsInView * rowHeight;
    public float ViewY => MostTop > 0 ? (float)(top / MostTop * Way) : 0;
    /// <summary>The row at its top.</summary>
    public float FirstRow => MostTop > 0 ? (float)(top - top / MostTop * Way / rowHeight) : 0;

    public int RowAt(float y) => Math.Clamp((int)MathF.Floor(FirstRow + y / rowHeight), 0, Math.Max(0, rows - 1));

    /// <summary>The row the view starts with where it is so far down.</summary>
    public float TopFor(float viewY) => Way > 0 ? (float)(Math.Clamp(viewY / Way, 0, 1) * MostTop) : 0;
}
