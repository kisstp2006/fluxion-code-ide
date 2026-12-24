// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text;
using Fluxion.Code.EditorCore.Languages;
using Fluxion.Code.EditorCore.Markdown;

namespace Fluxion.Code.Workbench.Shell;

/// <summary>A Markdown text ready to be drawn: its words as bytes that never move, so that a frame makes none, and how high its rows are, so that only those in view are drawn.</summary>
public sealed class MarkdownPage
{
    /// <summary>How high a row may be until it was drawn once.</summary>
    private const float LineGuess = 22, LettersGuess = 80;
    /// <summary>What a column of a table has beside its letters, and the most letters it counts with: it wraps then.</summary>
    private const int ColumnEdges = 5, MostColumn = 40;

    /// <summary>A word with the spaces after it, or a whole text where all of it looks the same.</summary>
    /// <param name="Link">Which of the links it leads to, or -1.</param>
    /// <param name="Color">A theme's name for its color, where it is code.</param>
    public readonly record struct Piece(int Start, int Length, MarkdownStyle Style, int Link, string? Color, bool Wraps, bool IsBreak);

    /// <summary>What is drawn at once: a block, a row of a table or a line of code.</summary>
    /// <param name="Line">Where it starts in the text, from one.</param>
    /// <param name="Shares">How a table's columns share its width.</param>
    /// <param name="Stamp">The same for rows that look the same.</param>
    public readonly record struct Row(MarkdownBlock Block, int Line, int FirstCell, int CellCount, bool IsFirst, bool IsLast, float[]? Shares, int Stamp);

    private readonly byte[] _bytes;
    private readonly Piece[] _pieces;
    private readonly (int First, int Count)[] _cells;
    private readonly int _lineCount;
    private readonly float[] _heights;
    private readonly bool[] _measured;
    /// <summary>Where each row starts, and the last one ends.</summary>
    private readonly float[] _tops;

    private MarkdownPage(Builder made, int lineCount)
    {
        _bytes = GC.AllocateUninitializedArray<byte>((int)made.Bytes.Length, pinned: true);
        made.Bytes.GetBuffer().AsSpan(0, _bytes.Length).CopyTo(_bytes);
        (_pieces, _cells, Rows, Links, _lineCount) = ([.. made.Pieces], [.. made.Cells], [.. made.Rows], [.. made.Links], lineCount);
        (_heights, _measured, _tops) = (new float[Rows.Length], new bool[Rows.Length], new float[Rows.Length + 1]);
        for (var row = 0; row < Rows.Length; row++) _heights[row] = GuessOf(Rows[row].Block);
        Settle();

        static float GuessOf(MarkdownBlock block) => block.Kind == MarkdownKind.Code ? LineGuess : LineGuess * (1 + block.Cells.Sum(static cell => cell.Sum(static run => run.Text.Length)) / LettersGuess);
    }

    public Row[] Rows { get; }
    public string[] Links { get; }
    public float Height => _tops[^1];

    /// <param name="languageOf">The language that code names.</param>
    /// <param name="colorOf">The theme's name for the color of a classification.</param>
    public static MarkdownPage Read(string text, Func<string, LanguageDefinition?> languageOf, Func<string, string?> colorOf, CancellationToken stop = default)
    {
        var made = new Builder(languageOf, colorOf, stop);
        made.Add(MarkdownReader.Read(text, stop));
        return new MarkdownPage(made, text.AsSpan().Count('\n') + 1);
    }

    public ReadOnlySpan<byte> TextOf(in Piece piece) => _bytes.AsSpan(piece.Start, piece.Length);
    public ReadOnlySpan<Piece> PiecesOf(int cell) => _pieces.AsSpan(_cells[cell].First, _cells[cell].Count);

    // ---- Where things are

    public bool IsMeasured(int row) => _measured[row];

    /// <summary>Tells how high a row was drawn. All others move once it is settled.</summary>
    /// <returns>Whether that is news.</returns>
    public bool Measure(int row, float height)
    {
        var isNew = !_measured[row] || Math.Abs(_heights[row] - height) > 0.5f;
        (_heights[row], _measured[row]) = (height, true);
        return isNew;
    }

    public void Settle()
    {
        for (var row = 0; row < _heights.Length; row++) _tops[row + 1] = _tops[row] + _heights[row];
    }

    /// <summary>Takes the heights of the rows that were there before, from the start and from the end.</summary>
    public void TakeHeights(MarkdownPage before)
    {
        var most = Math.Min(Rows.Length, before.Rows.Length);
        var same = 0;
        for (; same < most && Rows[same].Stamp == before.Rows[same].Stamp; same++) Take(same, same);
        for (var last = 1; last <= most - same && Rows[^last].Stamp == before.Rows[^last].Stamp; last++) Take(Rows.Length - last, before.Rows.Length - last);
        Settle();

        void Take(int to, int from) => (_heights[to], _measured[to]) = (before._heights[from], before._measured[from]);
    }

    public float TopOf(int row) => _tops[row];

    /// <summary>The row at a place, or the nearest one.</summary>
    public int RowAt(float place)
    {
        var found = Array.BinarySearch(_tops, 0, Rows.Length, place);
        return Math.Max(0, found >= 0 ? found : ~found - 1);
    }

    /// <summary>Where a line of the text is.</summary>
    /// <param name="line">From nought. What is after the point is how much of it is over.</param>
    public float PlaceOf(double line)
    {
        if (Rows.Length == 0) return 0;
        var (low, high) = (0, Rows.Length);
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (Rows[middle].Line - 1 <= line) low = middle + 1;
            else high = middle;
        }

        if (low == 0) return 0;
        var (from, to) = LinesOf(low - 1);
        return _tops[low - 1] + _heights[low - 1] * (float)Math.Clamp((line - from) / (to - from), 0, 1);
    }

    /// <summary>The line at a place, the other way round.</summary>
    public double LineAt(float place)
    {
        if (Rows.Length == 0) return 0;
        var row = RowAt(place);
        var (from, to) = LinesOf(row);
        return _heights[row] > 0 ? from + (to - from) * Math.Clamp((place - _tops[row]) / (double)_heights[row], 0, 1) : from;
    }

    private (int From, int To) LinesOf(int row)
    {
        var from = Rows[row].Line - 1;
        return (from, Math.Max(from + 1, row + 1 < Rows.Length ? Rows[row + 1].Line - 1 : _lineCount));
    }

    /// <summary>The line of a heading by the name that links have for it, or nought.</summary>
    public int LineOf(string name)
    {
        var taken = new Dictionary<string, int>();
        foreach (var row in Rows)
        {
            if (row.Block.Kind != MarkdownKind.Heading) continue;
            var words = string.Concat(row.Block.Cells[0].Select(static run => run.Text)).ToLowerInvariant();
            var plain = string.Concat(words.Where(static letter => char.IsLetterOrDigit(letter) || letter is ' ' or '-' or '_')).Replace(' ', '-');
            var count = taken[plain] = taken.GetValueOrDefault(plain, -1) + 1;
            if ((count == 0 ? plain : $"{plain}-{count}").Equals(name, StringComparison.OrdinalIgnoreCase)) return row.Line;
        }

        return 0;
    }

    // ---- How it is made

    private sealed class Builder(Func<string, LanguageDefinition?> languageOf, Func<string, string?> colorOf, CancellationToken stop)
    {
        private readonly Dictionary<LanguageDefinition, SourceLexer> _lexers = [];
        private readonly Dictionary<string, int> _links = [];

        public MemoryStream Bytes { get; } = new();
        public List<Piece> Pieces { get; } = [];
        public List<(int First, int Count)> Cells { get; } = [];
        public List<Row> Rows { get; } = [];
        public IEnumerable<string> Links => _links.OrderBy(static link => link.Value).Select(static link => link.Key);

        public void Add(MarkdownBlock[] blocks)
        {
            for (var index = 0; index < blocks.Length; index++)
            {
                stop.ThrowIfCancellationRequested();
                var block = blocks[index];
                if (block.Kind == MarkdownKind.Code) AddCode(block);
                else if (block.Kind == MarkdownKind.TableHead)
                {
                    var end = index + 1;
                    while (end < blocks.Length && blocks[end].Kind == MarkdownKind.TableRow) end++;
                    var shares = SharesOf(blocks.AsSpan(index..end));
                    for (var first = index; index < end; index++) AddBlock(blocks[index], shares, index == first, index == end - 1);
                    index--;
                }
                else AddBlock(block, null, true, true);
            }
        }

        private static float[] SharesOf(ReadOnlySpan<MarkdownBlock> table)
        {
            var most = new float[table[0].Cells.Length];
            foreach (var row in table)
                for (var column = 0; column < most.Length; column++) most[column] = Math.Max(most[column], row.Cells[column].Sum(static run => run.Text.Length));
            for (var column = 0; column < most.Length; column++) most[column] = Math.Min(most[column], MostColumn) + ColumnEdges;
            var all = most.Sum();
            return [.. most.Select(letters => letters / all)];
        }

        private void AddBlock(MarkdownBlock block, float[]? shares, bool isFirst, bool isLast)
        {
            var first = Cells.Count;
            var stamp = new HashCode();
            stamp.Add((block.Kind, block.Level, block.Lists, block.Quotes, block.Marker, block.IsDone, block.Source));
            stamp.Add((isFirst, isLast));
            foreach (var share in shares ?? []) stamp.Add(share);
            foreach (var cell in block.Cells)
            {
                foreach (var run in cell) stamp.Add(run);
                var start = Pieces.Count;
                if (cell is [{ Style: MarkdownStyle.Plain, Link: null } whole] && !whole.Text.Contains('\n')) AddPiece(whole.Text, default, -1, null, wraps: true);
                else
                    foreach (var run in cell) AddWords(run.Text, run.Style, run.Link is { } link ? NumberOf(link) : -1, run.Style.HasFlag(MarkdownStyle.Code) ? colorOf(SourceLexer.Text) : null);
                Cells.Add((start, Pieces.Count - start));
            }

            Rows.Add(new Row(block, block.Line, first, block.Cells.Length, isFirst, isLast, shares, stamp.ToHashCode()));
        }

        private void AddCode(MarkdownBlock block)
        {
            var text = block.Cells[0][0].Text;
            var colors = languageOf(block.Source) is { } language ? LexerOf(language).Read(text, stop) : [];
            var (line, start, next) = (0, 0, 0);
            while (start <= text.Length)
            {
                var end = text.IndexOf('\n', start) is >= 0 and var found ? found : text.Length;
                var stamp = new HashCode();
                stamp.Add((block.Kind, block.Lists, block.Quotes, start == 0, end == text.Length));
                stamp.Add(string.GetHashCode(text.AsSpan(start, end - start)));
                var first = Pieces.Count;
                for (var at = start; at < end;)
                {
                    while (next < colors.Count && colors[next].Start + colors[next].Length <= at) next++;
                    var isPlain = next == colors.Count || colors[next].Start > at;
                    var until = next == colors.Count ? end : Math.Min(end, isPlain ? colors[next].Start : colors[next].Start + colors[next].Length);
                    AddWords(text[at..until], MarkdownStyle.Code, -1, isPlain ? null : colorOf(colors[next].Name));
                    at = until;
                }

                Cells.Add((first, Pieces.Count - first));
                Rows.Add(new Row(block, block.Line + line++, Cells.Count - 1, 1, start == 0, end == text.Length, null, stamp.ToHashCode()));
                start = end + 1;
            }
        }

        private SourceLexer LexerOf(LanguageDefinition language) => _lexers.TryGetValue(language, out var known) ? known : _lexers[language] = new SourceLexer(language);
        private int NumberOf(string link) => _links.TryGetValue(link, out var known) ? known : _links[link] = _links.Count;

        /// <summary>Cuts a text where a row may end: after its spaces.</summary>
        private void AddWords(string text, MarkdownStyle style, int link, string? color)
        {
            for (var at = 0; at < text.Length;)
            {
                var start = at;
                if (text[at] == '\n') at++;
                else
                {
                    while (at < text.Length && text[at] is not (' ' or '\n')) at++;
                    while (at < text.Length && text[at] == ' ') at++;
                }

                AddPiece(text[start..at], style, link, color);
            }
        }

        private void AddPiece(string text, MarkdownStyle style, int link, string? color, bool wraps = false)
        {
            var start = (int)Bytes.Length;
            Bytes.Write(Encoding.UTF8.GetBytes(text));
            Pieces.Add(new Piece(start, (int)Bytes.Length - start, style, link, color, wraps, text == "\n"));
        }
    }
}
