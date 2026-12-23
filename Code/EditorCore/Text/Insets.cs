// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Buffers;
using System.Runtime.InteropServices;

namespace Fluxion.Code.EditorCore.Text;

/// <summary>Something drawn before a letter that is not in the text: the caret steps over it with the letter.</summary>
/// <param name="Columns">The room it takes, in letters.</param>
/// <param name="Value">What it shows, as its source and the view agree on.</param>
public readonly record struct Inset(int Offset, float Columns, uint Value);

/// <summary>Finds what is drawn between the letters of lines.</summary>
public interface IInsetSource
{
    /// <param name="text">Whole lines.</param>
    /// <param name="offset">Where they start in the document.</param>
    void Read(ReadOnlySpan<char> text, int offset, List<Inset> into);
}

/// <summary>
/// What is drawn between the letters of a document, in order. The text is read a part at a time, and after an edit only the
/// lines it was in are read again.
/// </summary>
public sealed class Insets
{
    private readonly EditorBuffer _buffer;
    private readonly IInsetSource _source;
    private readonly List<Inset> _all = [];
    private readonly List<Inset> _found = [];
    private int _lineCount;

    public Insets(EditorBuffer buffer, IInsetSource source) => (_buffer, _source, _lineCount) = (buffer, source, buffer.LineCount);

    /// <summary>How many lines were read, from the first on.</summary>
    public int LinesRead { get; private set; }

    public bool IsRead => LinesRead == _buffer.LineCount;

    public IReadOnlyList<Inset> All => _all;
    public int Count => _all.Count;
    public Inset this[int index] => _all[index];

    /// <summary>The first one at a place or after it.</summary>
    public int FirstFrom(int offset)
    {
        var (low, high) = (0, _all.Count);
        while (low < high)
        {
            var middle = low + (high - low) / 2;
            if (_all[middle].Offset < offset) low = middle + 1;
            else high = middle;
        }

        return low;
    }

    /// <summary>Reads on, so that a long text is not read all at once.</summary>
    /// <param name="letters">After so many it ends with the line.</param>
    /// <returns>The lines that were read, or null where nothing is in them.</returns>
    public (int First, int Last)? ReadOn(int letters)
    {
        if (IsRead) return null;
        var first = LinesRead;
        var start = _buffer.LineStart(first);
        var last = _buffer.LineAt(start + Math.Min(letters, _buffer.Length - start));
        var count = _all.Count;
        Read(start, _buffer.LineEnd(last), _all);
        LinesRead = last + 1;
        return _all.Count > count ? (first, last) : null;
    }

    private void Read(int start, int end, List<Inset> into)
    {
        var lines = ArrayPool<char>.Shared.Rent(Math.Max(1, end - start));
        _buffer.CopyTo(start, lines.AsSpan(0, end - start));
        _source.Read(lines.AsSpan(0, end - start), start, into);
        ArrayPool<char>.Shared.Return(lines);
    }

    public void Follow(TextChange change)
    {
        var newLines = _buffer.LineCount - _lineCount;
        _lineCount = _buffer.LineCount;
        // What is not read yet is read as it is then.
        if (_buffer.LineAt(change.Start) >= LinesRead) return;
        LinesRead = Math.Max(LinesRead + newLines, _buffer.LineAt(change.Start + change.Inserted) + 1);

        var difference = change.Inserted - change.Removed;
        var start = _buffer.LineStart(_buffer.LineAt(change.Start));
        var end = _buffer.LineEnd(_buffer.LineAt(change.Start + change.Inserted));
        var first = FirstFrom(start);
        _all.RemoveRange(first, FirstFrom(end - difference + 1) - first);
        foreach (ref var inset in CollectionsMarshal.AsSpan(_all)[first..]) inset = inset with { Offset = inset.Offset + difference };

        _found.Clear();
        Read(start, end, _found);
        _all.InsertRange(first, _found);
    }
}
