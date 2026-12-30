// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Globalization;
using System.Text;

namespace Fluxion.Code.EditorCore.Text;

/// <summary>One replacement: where it starts, how many characters went and how many came.</summary>
public readonly record struct TextChange(int Start, int Removed, int Inserted);

/// <summary>Mutable text with UTF-16 offsets and a bounded edit history.</summary>
public sealed class EditorBuffer
{
    private const int EstimatedEditOverheadBytes = 64;
    private readonly EditorBufferOptions _options;
    private readonly List<Edit> _undo = [];
    private readonly Stack<Edit> _redo = new();
    private readonly LineIndex _lines;
    private char[] _storage;
    private int _gapStart;
    private int _gapEnd;
    private string? _snapshot;
    private int _anchor;
    private int _caret;
    private long _historyBytes;
    private DateTimeOffset _lastTypingAt;
    private long _state;
    private long _baseState;
    private long _lastState;
    private int _longestLine = -1;
    private readonly List<CaretRange> _others = [];
    /// <summary>The carets that are done, while something is done at each: what is done above them moves them.</summary>
    private List<CaretRange>? _finished;
    /// <summary>And those whose turn is still to come: a word that is deleted may reach over them.</summary>
    private ArraySegment<CaretRange> _waiting;
    private bool _joinsNext;
    private (long State, int Carets, DateTimeOffset At) _typedAtEach;

    public EditorBuffer(string text = "", EditorBufferOptions? options = null)
    {
        _options = options ?? EditorBufferOptions.Default;
        Validate(_options);
        _storage = new char[checked(text.Length + _options.InitialGapCapacity)];
        _gapStart = text.Length;
        _gapEnd = _storage.Length;
        text.AsSpan().CopyTo(_storage);
        _lines = new LineIndex(text);
        _snapshot = text;
        _anchor = _caret = text.Length;
    }

    public int Length => _storage.Length - (_gapEnd - _gapStart);
    public int Caret => _caret;
    public int Anchor => _anchor;
    public bool HasSelection => _anchor != _caret;
    public bool CanUndo => _undo.Count != 0;
    public bool CanRedo => _redo.Count != 0;
    public long HistoryBytes => _historyBytes;
    public string Text => _snapshot ??= Materialize();

    /// <summary>Names the text as the history knows it: undoing back to a state gives its number again.</summary>
    public long State => _state;
    public int LineCount => _lines.Count;
    public int LongestLine => _longestLine < 0 ? _longestLine = _lines.LongestLine(Length) : _longestLine;
    public char this[int offset] => GetCharAt(offset);

    public event Action<TextChange>? Changed;

    public int LineAt(int offset) => _lines.LineAt(Math.Clamp(offset, 0, Length));
    public int LineStart(int line) => _lines.StartOf(line);
    public int LineEnd(int line) => line + 1 < _lines.Count ? _lines.StartOf(line + 1) - 1 : Length;
    public void CopyTo(int start, Span<char> destination) => CopyRange(start, destination);
    public string TextIn(int start, int length) => GetRange(start, length);
    /// <summary>What is selected. Several selections are a line each.</summary>
    public string SelectedText => _others.Count == 0 ? TextOf(MainCaret)
        : string.Join('\n', _others.Append(MainCaret).Where(static caret => !caret.IsEmpty).OrderBy(static caret => caret.Start).Select(TextOf));

    public CaretRange MainCaret => new(_anchor, _caret);

    /// <summary>The carets beside the main one, in order. Whatever is not done at each of them leaves only the main one.</summary>
    public IReadOnlyList<CaretRange> OtherCarets => _others;
    public bool HasSeveralCarets => _others.Count > 0;

    private string TextOf(CaretRange caret) => GetRange(caret.Start, caret.End - caret.Start);

    public void SetText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var previousLength = Length;
        _storage = new char[checked(text.Length + _options.InitialGapCapacity)];
        text.AsSpan().CopyTo(_storage);
        _gapStart = text.Length;
        _gapEnd = _storage.Length;
        _lines.Reset(text);
        _longestLine = -1;
        _snapshot = text;
        _anchor = _caret = text.Length;
        _others.Clear();
        ClearHistory();
        Changed?.Invoke(new TextChange(0, previousLength, text.Length));
    }

    /// <summary>Has the text be another one, as an edit that can be undone. Only what differs is replaced, so that carets and marks stay with the rest.</summary>
    public void Rewrite(string text)
    {
        var current = Text;
        if (string.Equals(current, text, StringComparison.Ordinal)) return;
        var prefix = CommonPrefixLength(current, text);
        var suffix = CommonSuffixLength(current, text, prefix);
        Replace(prefix, current.Length - prefix - suffix, text.Substring(prefix, text.Length - prefix - suffix), Moved(_anchor), Moved(_caret));

        int Moved(int offset) => offset <= prefix ? offset : offset >= current.Length - suffix ? offset + text.Length - current.Length : Math.Min(offset, text.Length - suffix);
    }

    /// <summary>Reconciles text supplied by an external view without duplicating its undo history.</summary>
    public bool SynchronizeText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var current = Text;
        if (string.Equals(current, text, StringComparison.Ordinal)) return false;

        var prefix = CommonPrefixLength(current, text);
        var suffix = CommonSuffixLength(current, text, prefix);
        var removedLength = current.Length - prefix - suffix;
        var inserted = text.Substring(prefix, text.Length - prefix - suffix);
        ReplaceRange(prefix, removedLength, inserted);
        _snapshot = text;
        _anchor = _caret = Math.Clamp(_caret, 0, Length);
        _others.Clear();
        ClearHistory();
        return true;
    }

    /// <summary>Puts carets, and makes one of those that touch each other.</summary>
    public void SetCarets(CaretRange main, IEnumerable<CaretRange> others)
    {
        PlaceCarets(main, others);
        BreakTypingGroup();
    }

    private void PlaceCarets(CaretRange main, IEnumerable<CaretRange> others)
    {
        main = Clamped(main);
        var ordered = others.Select(Clamped).Where(caret => caret != main).Append(main).OrderBy(static caret => caret.Start).ThenBy(static caret => caret.End).ToArray();
        _others.Clear();
        var merged = ordered[0];
        var isMain = merged == main;
        foreach (var caret in ordered.AsSpan(1))
        {
            // An empty one at the edge of another is that one's.
            if (caret.Start < merged.End || caret.Start == merged.End && (caret.IsEmpty || merged.IsEmpty))
            {
                var isBackward = merged.IsEmpty ? caret.Caret < caret.Anchor : merged.Caret < merged.Anchor;
                var end = Math.Max(merged.End, caret.End);
                merged = isBackward ? new CaretRange(end, merged.Start) : new CaretRange(merged.Start, end);
                isMain |= caret == main;
                continue;
            }

            Put();
            (merged, isMain) = (caret, caret == main);
        }

        Put();

        void Put()
        {
            if (isMain) (_anchor, _caret) = (merged.Anchor, merged.Caret);
            else _others.Add(merged);
        }

        CaretRange Clamped(CaretRange caret) => new(ClampTextElementBoundary(caret.Anchor), ClampTextElementBoundary(caret.Caret));
    }

    public void KeepMainCaret() => _others.Clear();

    /// <summary>Does something at each caret, as if it were the only one, from the last to the first. All of it is one step to undo.</summary>
    /// <param name="wholeLines">Whether it is done to lines: then once for carets that share one.</param>
    /// <param name="typed">Whether it goes on a word being typed, which is undone as one.</param>
    public bool AtEachCaret(Func<int, bool> step, bool wholeLines = false, bool typed = false)
    {
        if (_others.Count == 0) return step(0);
        var main = MainCaret;
        var others = _others.ToArray();
        var carets = others.Append(main).OrderByDescending(static caret => caret.Start).ToArray();
        var mainIndex = Array.IndexOf(carets, main);
        var finished = _finished = new List<CaretRange>(carets.Length);
        var skipped = new bool[carets.Length];
        for (var index = 1; wholeLines && index < carets.Length; index++) skipped[index] = LineAt(carets[index].End) >= LineAt(carets[index - 1].Start);

        var stateBefore = _state;
        var goesOn = typed && _typedAtEach.State == _state && _typedAtEach.Carets == carets.Length && DateTimeOffset.UtcNow - _typedAtEach.At <= _options.TypingCoalesceInterval;
        var made = false;
        _others.Clear();
        BreakTypingGroup();
        for (var index = 0; index < carets.Length; index++)
        {
            (_anchor, _caret) = (carets[index].Anchor, carets[index].Caret);
            _waiting = new ArraySegment<CaretRange>(carets, index + 1, carets.Length - index - 1);
            _joinsNext = goesOn || _state != stateBefore;
            // Those that share its lines go where its change takes them.
            var next = index + 1;
            while (next < carets.Length && skipped[next]) finished.Add(carets[next++]);
            var count = _undo.Count;
            var state = _state;
            made |= step(index);
            if (_state != state && state == stateBefore && count < _undo.Count) _undo[count].CaretsBefore = (main, others);
            finished.Insert(index, MainCaret);
            index = next - 1;
        }

        _joinsNext = false;
        _finished = null;
        _waiting = default;
        var done = finished[mainIndex];
        finished.RemoveAt(mainIndex);
        PlaceCarets(done, finished);
        if (_state != stateBefore && _undo.Count > 0) _undo[^1].CaretsAfter = (MainCaret, _others.ToArray());
        _typedAtEach = typed ? (_state, carets.Length, DateTimeOffset.UtcNow) : default;
        return made;
    }

    /// <summary>Makes all edits of an action one step to undo, which brings back the carets there were.</summary>
    public bool Together(Func<bool> action)
    {
        var carets = (MainCaret, _others.ToArray());
        var last = _lastState;
        BreakTypingGroup();
        var done = action();
        BreakTypingGroup();
        var first = _undo.Count;
        while (first > 0 && _undo[first - 1].State > last) first--;
        if (first == _undo.Count) return done;
        foreach (var edit in _undo.Skip(first + 1)) edit.JoinsPrevious = true;
        _undo[first].CaretsBefore = carets;
        _undo[^1].CaretsAfter = (MainCaret, _others.ToArray());
        return done;
    }

    public void Select(int anchor, int caret)
    {
        _others.Clear();
        _anchor = ClampTextElementBoundary(anchor);
        _caret = ClampTextElementBoundary(caret);
        BreakTypingGroup();
    }

    public void SelectAll()
    {
        _others.Clear();
        _anchor = 0;
        _caret = Length;
        BreakTypingGroup();
    }

    public bool Insert(string text, bool typed = false)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length == 0 && !HasSelection) return false;

        var beforeAnchor = _anchor;
        var beforeCaret = _caret;
        var start = Math.Min(_anchor, _caret);
        var removed = GetRange(start, Math.Abs(_caret - _anchor));
        ReplaceRange(start, removed.Length, text);
        _anchor = _caret = start + text.Length;
        RecordEdit(start, removed, text, beforeAnchor, beforeCaret, typed);
        return true;
    }

    public bool Backspace()
    {
        if (HasSelection) return Insert(string.Empty);
        if (_caret == 0) return false;
        var start = PreviousTextElement(_caret);
        return Replace(start, _caret - start, string.Empty, false);
    }

    public bool Delete()
    {
        if (HasSelection) return Insert(string.Empty);
        if (_caret == Length) return false;
        return Replace(_caret, NextTextElement(_caret) - _caret, string.Empty, false);
    }

    public bool DeleteWord(bool forward, bool stopsInNames = false)
    {
        if (HasSelection) return Insert(string.Empty);
        var to = WordBoundary(_caret, forward, stopsInNames);
        return to != _caret && Replace(Math.Min(to, _caret), Math.Abs(to - _caret), string.Empty, false);
    }

    /// <summary>Replaces a range as one step to undo, and leaves the selection where it is told.</summary>
    public bool Replace(int start, int length, string text, int anchor, int caret)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(start, Length - length);
        if (length == 0 && text.Length == 0) return false;
        BreakTypingGroup();
        return Replace(start, length, text, false, anchor, caret);
    }

    /// <summary>Replaces several ranges, none of which overlap, as one step to undo. What is put in where another starts goes before it. Their offsets are those of the text as it is.</summary>
    public void ReplaceAll(IEnumerable<(int Start, int Length, string Text)> edits, int caret)
    {
        // From the end, so that no edit moves the ones still to come.
        var ordered = edits.Where(edit => edit.Length > 0 || edit.Text.Length > 0).OrderByDescending(edit => edit.Start).ThenByDescending(edit => edit.Length).ToArray();
        foreach (var (start, length, _) in ordered) ArgumentOutOfRangeException.ThrowIfGreaterThan(start, Length - length);
        for (var index = 0; index < ordered.Length; index++)
        {
            var (start, length, text) = ordered[index];
            var count = _undo.Count;
            if (Replace(start, length, text, start, start) && index > 0 && _undo.Count > 0 && _undo.Count >= count) _undo[^1].JoinsPrevious = true;
        }

        if (ordered.Length == 0) return;
        Select(caret, caret);
        if (_undo.Count > 0) (_undo[^1].AfterAnchor, _undo[^1].AfterCaret) = (_anchor, _caret);
    }

    /// <summary>The far side of the word, or the run of marks, next to an offset.</summary>
    /// <param name="stopsInNames">Whether a part of a name is a word of its own.</param>
    public int WordBoundary(int offset, bool forward, bool stopsInNames = false)
    {
        var at = Math.Clamp(offset, 0, Length);
        var from = at;
        if (forward)
        {
            if (at < Length && GetCharAt(at) == '\n') return at + 1;
            var kind = at < Length ? KindOf(GetCharAt(at)) : CharacterKind.Space;
            while (at < Length && KindOf(GetCharAt(at)) == kind && GetCharAt(at) != '\n' && !(stopsInNames && at > from && IsPart(at))) at++;
            while (at < Length && KindOf(GetCharAt(at)) == CharacterKind.Space && GetCharAt(at) != '\n') at++;
        }
        else
        {
            if (at > 0 && GetCharAt(at - 1) == '\n') return at - 1;
            while (at > 0 && KindOf(GetCharAt(at - 1)) == CharacterKind.Space && GetCharAt(at - 1) != '\n') at--;
            var kind = at > 0 ? KindOf(GetCharAt(at - 1)) : CharacterKind.Space;
            var end = at;
            while (at > 0 && KindOf(GetCharAt(at - 1)) == kind && GetCharAt(at - 1) != '\n' && !(stopsInNames && at < end && IsPart(at))) at--;
        }

        return ClampTextElementBoundary(at);

        bool IsPart(int start) => start > 0 && NameParts.Starts(GetCharAt(start - 1), GetCharAt(start), start + 1 < Length ? GetCharAt(start + 1) : '\0');
    }

    public (int Start, int End) WordAt(int offset)
    {
        offset = Math.Clamp(offset, 0, Length);
        var line = _lines.LineAt(offset);
        var (first, last) = (LineStart(line), LineEnd(line));
        if (first == last) return (offset, offset);
        var kind = KindOf(GetCharAt(Math.Min(offset, last - 1)));
        if (offset > first && kind != CharacterKind.Word && KindOf(GetCharAt(offset - 1)) == CharacterKind.Word) kind = CharacterKind.Word;
        var (start, end) = (offset, offset);
        while (start > first && KindOf(GetCharAt(start - 1)) == kind) start--;
        while (end < last && KindOf(GetCharAt(end)) == kind) end++;
        return (start, end);
    }

    public void MoveLeft(bool extendSelection = false)
    {
        MoveTo(HasSelection && !extendSelection ? Math.Min(_anchor, _caret) : PreviousTextElement(_caret), extendSelection);
    }

    public void MoveRight(bool extendSelection = false)
    {
        MoveTo(HasSelection && !extendSelection ? Math.Max(_anchor, _caret) : NextTextElement(_caret), extendSelection);
    }

    public void MoveHome(bool extendSelection = false) => MoveTo(LineStart(_lines.LineAt(_caret)), extendSelection);

    public void MoveEnd(bool extendSelection = false) => MoveTo(LineEnd(_lines.LineAt(_caret)), extendSelection);

    public bool Undo()
    {
        if (_undo.Count == 0) return false;
        while (UndoOne().JoinsPrevious && _undo.Count > 0) { }
        BreakTypingGroup();
        return true;
    }

    private Edit UndoOne()
    {
        var index = _undo.Count - 1;
        var edit = _undo[index];
        _undo.RemoveAt(index);
        _state = index > 0 ? _undo[index - 1].State : _baseState;
        ReplaceRange(edit.Start, edit.Inserted.Length, edit.Removed);
        ShowCarets(edit.CaretsBefore, edit.BeforeAnchor, edit.BeforeCaret);
        _redo.Push(edit);
        return edit;
    }

    public bool Redo()
    {
        if (_redo.Count == 0) return false;
        do RedoOne();
        while (_redo.TryPeek(out var next) && next.JoinsPrevious);
        BreakTypingGroup();
        return true;
    }

    private void RedoOne()
    {
        var edit = _redo.Pop();
        _state = edit.State;
        ReplaceRange(edit.Start, edit.Removed.Length, edit.Inserted.ToString());
        ShowCarets(edit.CaretsAfter, edit.AfterAnchor, edit.AfterCaret);
        _undo.Add(edit);
    }

    private void ShowCarets((CaretRange Main, CaretRange[] Others)? all, int anchor, int caret)
    {
        _others.Clear();
        if (all is { } carets) _others.AddRange(carets.Others);
        (_anchor, _caret) = all is { } known ? (known.Main.Anchor, known.Main.Caret) : (anchor, caret);
    }

    public void MoveTo(int offset, bool extendSelection = false)
    {
        _others.Clear();
        _caret = ClampTextElementBoundary(offset);
        if (!extendSelection) _anchor = _caret;
        BreakTypingGroup();
    }

    private int ClampTextElementBoundary(int offset)
    {
        offset = Math.Clamp(offset, 0, Length);
        if (offset > 0 && offset < Length && char.IsLowSurrogate(GetCharAt(offset)) && char.IsHighSurrogate(GetCharAt(offset - 1)))
            return offset - 1;
        return offset;
    }

    public int PreviousTextElement(int offset)
    {
        if (offset <= 0) return 0;
        var index = PreviousScalarStart(offset);
        while (index < offset && IsExtendingAt(index))
        {
            offset = index;
            if (offset == 0) return 0;
            index = PreviousScalarStart(offset);
        }

        while (index > 0 && GetRuneAt(PreviousScalarStart(index)).Value == 0x200D)
        {
            var joiner = PreviousScalarStart(index);
            index = PreviousScalarStart(joiner);
            while (index > 0 && IsExtendingAt(index)) index = PreviousScalarStart(index);
        }

        if (IsRegionalIndicator(GetRuneAt(index)))
        {
            var regionalCount = 1;
            var preceding = index;
            while (preceding > 0)
            {
                preceding = PreviousScalarStart(preceding);
                if (!IsRegionalIndicator(GetRuneAt(preceding))) break;
                regionalCount++;
            }

            if (regionalCount % 2 == 0) index = PreviousScalarStart(index);
        }

        return index;
    }

    private int PreviousScalarStart(int offset)
    {
        var start = offset - 1;
        if (start > 0 && char.IsLowSurrogate(GetCharAt(start)) && char.IsHighSurrogate(GetCharAt(start - 1))) start--;
        return start;
    }

    private bool IsExtendingAt(int start)
    {
        var character = GetRuneAt(start);
        var category = Rune.GetUnicodeCategory(character);
        return category is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark ||
            character.Value is >= 0x1F3FB and <= 0x1F3FF || character.Value is >= 0xFE00 and <= 0xFE0F ||
            character.Value is >= 0xE0100 and <= 0xE01EF || character.Value is >= 0xE0020 and <= 0xE007F;
    }

    public int NextTextElement(int offset)
    {
        if (offset >= Length) return Length;
        var first = GetRuneAt(offset);
        var next = NextScalarEnd(offset);
        if (IsRegionalIndicator(first) && next < Length && IsRegionalIndicator(GetRuneAt(next)))
            next = NextScalarEnd(next);

        while (next < Length && IsExtendingAt(next)) next = NextScalarEnd(next);
        while (next < Length && GetRuneAt(next).Value == 0x200D)
        {
            next = NextScalarEnd(next);
            if (next == Length) break;
            next = NextScalarEnd(next);
            while (next < Length && IsExtendingAt(next)) next = NextScalarEnd(next);
        }

        return next;
    }

    private void ReplaceRange(int start, int removeLength, string inserted)
    {
        MoveGap(start);
        _gapEnd += removeLength;
        EnsureGap(inserted.Length);
        inserted.AsSpan().CopyTo(_storage.AsSpan(_gapStart));
        _gapStart += inserted.Length;
        _snapshot = null;
        _lines.Replace(start, removeLength, inserted);
        _longestLine = -1;
        var change = new TextChange(start, removeLength, inserted.Length);
        for (var index = 0; index < _finished?.Count; index++) _finished[index] = _finished[index].After(change);
        for (var index = 0; index < _waiting.Count; index++) _waiting[index] = _waiting[index].After(change, staysBefore: true);
        Changed?.Invoke(change);
    }

    private bool Replace(int start, int removeLength, string inserted, bool typed) =>
        Replace(start, removeLength, inserted, typed, start + inserted.Length, start + inserted.Length);

    private bool Replace(int start, int removeLength, string inserted, bool typed, int anchor, int caret)
    {
        var beforeAnchor = _anchor;
        var beforeCaret = _caret;
        var removed = GetRange(start, removeLength);
        ReplaceRange(start, removeLength, inserted);
        _anchor = ClampTextElementBoundary(anchor);
        _caret = ClampTextElementBoundary(caret);
        RecordEdit(start, removed, inserted, beforeAnchor, beforeCaret, typed);
        return true;
    }

    private void MoveGap(int position)
    {
        if (position < _gapStart)
        {
            var count = _gapStart - position;
            Array.Copy(_storage, position, _storage, _gapEnd - count, count);
            _gapStart = position;
            _gapEnd -= count;
        }
        else if (position > _gapStart)
        {
            var count = position - _gapStart;
            Array.Copy(_storage, _gapEnd, _storage, _gapStart, count);
            _gapStart += count;
            _gapEnd += count;
        }
    }

    private string GetRange(int start, int length) => string.Create(length, (Buffer: this, Start: start),
        static (destination, state) => state.Buffer.CopyRange(state.Start, destination));

    private void CopyRange(int start, Span<char> destination)
    {
        if (destination.Length == 0) return;
        var end = start + destination.Length;
        if (start < _gapStart)
        {
            var prefixLength = Math.Min(end, _gapStart) - start;
            _storage.AsSpan(start, prefixLength).CopyTo(destination);
            destination = destination[prefixLength..];
            start += prefixLength;
        }

        if (destination.Length > 0)
        {
            var gapLength = _gapEnd - _gapStart;
            _storage.AsSpan(start + gapLength, destination.Length).CopyTo(destination);
        }
    }

    private char GetCharAt(int index)
    {
        var gapLength = _gapEnd - _gapStart;
        return _storage[index < _gapStart ? index : index + gapLength];
    }

    private Rune GetRuneAt(int index)
    {
        var current = GetCharAt(index);
        if (char.IsHighSurrogate(current) && index + 1 < Length && char.IsLowSurrogate(GetCharAt(index + 1)))
            return new Rune(current, GetCharAt(index + 1));
        return char.IsSurrogate(current) ? Rune.ReplacementChar : new Rune(current);
    }

    private int NextScalarEnd(int start) => start + (char.IsHighSurrogate(GetCharAt(start)) && start + 1 < Length &&
        char.IsLowSurrogate(GetCharAt(start + 1)) ? 2 : 1);

    private bool IsRegionalIndicator(Rune rune) => rune.Value is >= 0x1F1E6 and <= 0x1F1FF;

    private void EnsureGap(int required)
    {
        var gapLength = _gapEnd - _gapStart;
        if (gapLength >= required) return;
        var proportionalGrowth = checked((int)Math.Ceiling(Length * _options.GapGrowthRatio));
        var growth = Math.Max(required - gapLength, Math.Max(_options.InitialGapCapacity, proportionalGrowth));
        var expanded = new char[checked(_storage.Length + growth)];
        var suffixLength = _storage.Length - _gapEnd;
        Array.Copy(_storage, 0, expanded, 0, _gapStart);
        var newGapEnd = expanded.Length - suffixLength;
        Array.Copy(_storage, _gapEnd, expanded, newGapEnd, suffixLength);
        _storage = expanded;
        _gapEnd = newGapEnd;
    }

    private string Materialize()
    {
        return string.Create(Length, this, static (destination, buffer) =>
        {
            buffer._storage.AsSpan(0, buffer._gapStart).CopyTo(destination);
            buffer._storage.AsSpan(buffer._gapEnd).CopyTo(destination[buffer._gapStart..]);
        });
    }

    private void RecordEdit(int start, string removed, string inserted, int beforeAnchor, int beforeCaret, bool typed)
    {
        var now = DateTimeOffset.UtcNow;
        ClearRedo();
        _others.Clear();
        _state = ++_lastState;
        var canCoalesce = typed && _finished is null && removed.Length == 0 && inserted.Length == 1 && IsIdentifierPart(inserted[0]) &&
            _undo.Count > 0 && _undo[^1].Removed.Length == 0 && _undo[^1].Start + _undo[^1].Inserted.Length == start &&
            _undo[^1].Inserted.Length > 0 && IsIdentifierPart(_undo[^1].Inserted[^1]) &&
            now - _lastTypingAt <= _options.TypingCoalesceInterval;

        if (canCoalesce)
        {
            var previousSize = _undo[^1].EstimatedBytes;
            _undo[^1].Inserted.Append(inserted);
            _undo[^1].AfterAnchor = _anchor;
            _undo[^1].AfterCaret = _caret;
            _undo[^1].State = _state;
            _historyBytes += _undo[^1].EstimatedBytes - previousSize;
            _lastTypingAt = now;
            TrimHistory();
            _redo.Clear();
            return;
        }

        var edit = new Edit(start, removed, inserted, beforeAnchor, beforeCaret, _anchor, _caret) { State = _state, JoinsPrevious = _joinsNext };
        _joinsNext |= _finished is not null;
        AddToUndo(edit);
        _lastTypingAt = now;
    }

    private void AddToUndo(Edit edit)
    {
        _undo.Add(edit);
        _historyBytes += edit.EstimatedBytes;
        TrimHistory();
    }

    private void TrimHistory()
    {
        while (_undo.Count + _redo.Count > _options.MaximumHistoryEntries || _historyBytes > _options.MaximumHistoryBytes)
        {
            if (_undo.Count == 0) break;
            _historyBytes -= _undo[0].EstimatedBytes;
            _baseState = _undo[0].State;
            _undo.RemoveAt(0);
        }

        if (_undo.Count == 0) _historyBytes = 0;
    }

    private void ClearHistory()
    {
        _undo.Clear();
        _redo.Clear();
        _state = _baseState = ++_lastState;
        _historyBytes = 0;
        BreakTypingGroup();
    }

    private void BreakTypingGroup() => (_lastTypingAt, _typedAtEach) = (DateTimeOffset.MinValue, default);

    private void ClearRedo()
    {
        foreach (var edit in _redo) _historyBytes -= edit.EstimatedBytes;
        _redo.Clear();
    }

    private enum CharacterKind { Space, Word, Mark }

    private static CharacterKind KindOf(char character) =>
        char.IsWhiteSpace(character) ? CharacterKind.Space :
        IsIdentifierPart(character) || char.IsSurrogate(character) || char.GetUnicodeCategory(character) is UnicodeCategory.NonSpacingMark ? CharacterKind.Word :
        CharacterKind.Mark;

    private static bool IsIdentifierPart(char character) => NameParts.IsNameLetter(character);

    private static int CommonPrefixLength(string left, string right)
    {
        var length = Math.Min(left.Length, right.Length);
        var index = 0;
        while (index < length && left[index] == right[index]) index++;
        return index;
    }

    private static int CommonSuffixLength(string left, string right, int commonPrefix)
    {
        var length = Math.Min(left.Length, right.Length) - commonPrefix;
        var index = 0;
        while (index < length && left[left.Length - index - 1] == right[right.Length - index - 1]) index++;
        return index;
    }

    private static void Validate(EditorBufferOptions options)
    {
        if (options.InitialGapCapacity <= 0) throw new ArgumentOutOfRangeException(nameof(options.InitialGapCapacity));
        if (!double.IsFinite(options.GapGrowthRatio) || options.GapGrowthRatio <= 0 || options.GapGrowthRatio > 1)
            throw new ArgumentOutOfRangeException(nameof(options.GapGrowthRatio));
        if (options.MaximumHistoryEntries < 0) throw new ArgumentOutOfRangeException(nameof(options.MaximumHistoryEntries));
        if (options.MaximumHistoryBytes < 0) throw new ArgumentOutOfRangeException(nameof(options.MaximumHistoryBytes));
        if (options.TypingCoalesceInterval < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(options.TypingCoalesceInterval));
    }

    private sealed class Edit(int start, string removed, string inserted, int beforeAnchor, int beforeCaret, int afterAnchor, int afterCaret)
    {
        public int Start { get; } = start;
        public long State { get; set; }
        /// <summary>Whether it is undone and done again together with the one before it.</summary>
        public bool JoinsPrevious { get; set; }
        /// <summary>All carets around it, where there were several.</summary>
        public (CaretRange Main, CaretRange[] Others)? CaretsBefore { get; set; }
        public (CaretRange Main, CaretRange[] Others)? CaretsAfter { get; set; }
        public string Removed { get; } = removed;
        public System.Text.StringBuilder Inserted { get; } = new(inserted);
        public int BeforeAnchor { get; } = beforeAnchor;
        public int BeforeCaret { get; } = beforeCaret;
        public int AfterAnchor { get; set; } = afterAnchor;
        public int AfterCaret { get; set; } = afterCaret;
        public long EstimatedBytes => EstimatedEditOverheadBytes + (long)(Removed.Length + Inserted.Capacity) * sizeof(char);
    }
}
