// SPDX-License-Identifier: MIT OR Apache-2.0
namespace Fluxion.Code.EditorCore.Text;

/// <summary>Which row shows which line: folded lines have none, long ones may have several, and there may be rows without a line.</summary>
public sealed class RowMap
{
    private enum RunKind : byte { Lines, Empty, Wrapped }

    /// <summary>Lines one below the other, rows without a line, or the rows of one line.</summary>
    private readonly record struct Run(int Row, int Line, int Count, RunKind Kind);

    private readonly List<Run> _runs = [];

    public int RowCount { get; private set; }

    /// <param name="folds">Each folds what is below its first line. They may be in any order, and in each other.</param>
    /// <param name="emptyRows">How many rows are kept empty above a line, by line. The line after the last one stands for the end.</param>
    /// <param name="wraps">The lines that go on in rows below them, if any do.</param>
    public void Build(int lineCount, IEnumerable<(int First, int Last)> folds, IEnumerable<(int Line, int Count)> emptyRows, LineWraps? wraps)
    {
        _runs.Clear();
        RowCount = 0;
        var (line, wrapped, wrappedCount) = (0, 0, wraps?.Count ?? 0);
        using var empty = emptyRows.GetEnumerator();
        var hasEmpty = empty.MoveNext();
        foreach (var (first, last) in folds.OrderBy(static fold => fold.First))
        {
            if (first < line) continue;
            AddLines(Math.Min(first + 1, lineCount));
            line = Math.Min(last + 1, lineCount);
        }

        AddLines(lineCount);
        for (; hasEmpty; hasEmpty = empty.MoveNext())
            if (empty.Current.Line >= lineCount) Add(lineCount, empty.Current.Count, RunKind.Empty);

        void AddLines(int until)
        {
            while (line < until)
            {
                while (hasEmpty && empty.Current.Line < line) hasEmpty = empty.MoveNext();
                for (; hasEmpty && empty.Current.Line == line; hasEmpty = empty.MoveNext()) Add(line, empty.Current.Count, RunKind.Empty);
                while (wrapped < wrappedCount && wraps![wrapped].Line < line) wrapped++;
                if (wrapped < wrappedCount && wraps![wrapped].Line == line)
                {
                    Add(line++, wraps[wrapped].Rows, RunKind.Wrapped);
                    continue;
                }

                var end = until;
                if (hasEmpty) end = Math.Min(end, empty.Current.Line);
                if (wrapped < wrappedCount) end = Math.Min(end, wraps![wrapped].Line);
                Add(line, end - line, RunKind.Lines);
                line = end;
            }
        }
    }

    private void Add(int line, int count, RunKind kind)
    {
        _runs.Add(new Run(RowCount, line, count, kind));
        RowCount += count;
    }

    /// <summary>The first row of a line. One that is folded away has the row of the line it is folded into.</summary>
    public int RowOf(int line)
    {
        var run = RunOf(line);
        return run.Kind == RunKind.Lines ? run.Row + Math.Min(line - run.Line, run.Count - 1) : run.Row;
    }

    /// <summary>How many rows a line has, or the line it is folded into.</summary>
    public int RowsOf(int line) => RunOf(line) is { Kind: RunKind.Wrapped } run ? run.Count : 1;

    private Run RunOf(int line)
    {
        var index = Last(line, static (run, line) => run.Line <= line);
        // Of a line and the empty rows above it, the line comes last.
        while (index > 0 && _runs[index].Kind == RunKind.Empty) index--;
        return _runs[index];
    }

    public bool IsShown(int line) => LineAt(RowOf(line)) == line;

    /// <summary>The line in a row, or null where the row is empty.</summary>
    public int? LineAt(int row)
    {
        var run = RunAt(row);
        return run.Kind == RunKind.Empty || row >= run.Row + run.Count ? null : run.Kind == RunKind.Wrapped ? run.Line : run.Line + row - run.Row;
    }

    /// <summary>Which of its line's rows a row is, from nought.</summary>
    public int PartAt(int row) => RunAt(row) is { Kind: RunKind.Wrapped } run ? Math.Clamp(row - run.Row, 0, run.Count - 1) : 0;

    /// <summary>The line in a row, or the nearest one above an empty row; the first where there is none above.</summary>
    public int NearestLineAt(int row)
    {
        for (var index = Last(Math.Clamp(row, 0, RowCount - 1), static (run, row) => run.Row <= row); index >= 0; index--)
            if (_runs[index] is { Kind: not RunKind.Empty } run)
                return run.Kind == RunKind.Wrapped ? run.Line : run.Line + Math.Min(Math.Max(0, row - run.Row), run.Count - 1);
        return 0;
    }

    private Run RunAt(int row) => _runs[Last(row, static (run, row) => run.Row <= row)];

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
