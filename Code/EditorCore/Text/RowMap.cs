// SPDX-License-Identifier: MIT OR Apache-2.0
namespace Fluxion.Code.EditorCore.Text;

/// <summary>Which row shows which line: folded lines have none, and there may be rows without a line.</summary>
public sealed class RowMap
{
    /// <summary>Lines, or empty rows, one below the other.</summary>
    private readonly record struct Run(int Row, int Line, int Count, bool IsEmpty);

    private readonly List<Run> _runs = [];

    public int RowCount { get; private set; }

    /// <param name="folds">Each folds what is below its first line. They may be in any order, and in each other.</param>
    /// <param name="emptyRows">How many rows are kept empty above a line, by line. The line after the last one stands for the end.</param>
    public void Build(int lineCount, IEnumerable<(int First, int Last)> folds, IEnumerable<(int Line, int Count)> emptyRows)
    {
        _runs.Clear();
        RowCount = 0;
        var line = 0;
        foreach (var (first, last) in folds.OrderBy(static fold => fold.First))
        {
            if (first < line) continue;
            AddLines(ref line, Math.Min(first + 1, lineCount));
            line = Math.Min(last + 1, lineCount);
        }

        foreach (var (before, count) in emptyRows)
        {
            AddLines(ref line, Math.Min(before, lineCount));
            Add(line, count, isEmpty: true);
        }

        AddLines(ref line, lineCount);
    }

    private void AddLines(ref int line, int until)
    {
        if (until <= line) return;
        Add(line, until - line, isEmpty: false);
        line = until;
    }

    private void Add(int line, int count, bool isEmpty)
    {
        _runs.Add(new Run(RowCount, line, count, isEmpty));
        RowCount += count;
    }

    /// <summary>The row of a line. One that is folded away has the row of the line it is folded into.</summary>
    public int RowOf(int line)
    {
        var index = Last(line, static (run, line) => run.Line <= line);
        // Of a line and the empty rows above it, the line comes last.
        while (index > 0 && _runs[index].IsEmpty) index--;
        var run = _runs[index];
        return run.IsEmpty ? run.Row : run.Row + Math.Min(line - run.Line, run.Count - 1);
    }

    public bool IsShown(int line) => LineAt(RowOf(line)) == line;

    /// <summary>The line in a row, or null where the row is empty.</summary>
    public int? LineAt(int row)
    {
        var run = _runs[Last(row, static (run, row) => run.Row <= row)];
        return run.IsEmpty || row >= run.Row + run.Count ? null : run.Line + row - run.Row;
    }

    /// <summary>The line in a row, or the nearest one above an empty row; the first where there is none above.</summary>
    public int NearestLineAt(int row)
    {
        for (var index = Last(Math.Clamp(row, 0, RowCount - 1), static (run, row) => run.Row <= row); index >= 0; index--)
            if (!_runs[index].IsEmpty) return _runs[index].Line + Math.Min(Math.Max(0, row - _runs[index].Row), _runs[index].Count - 1);
        return 0;
    }

    private int Last(int value, Func<Run, int, bool> isBefore)
    {
        var (low, high) = (0, _runs.Count);
        while (low < high)
        {
            var middle = low + (high - low) / 2;
            if (isBefore(_runs[middle], value)) low = middle + 1;
            else high = middle;
        }

        return Math.Max(0, low - 1);
    }
}
