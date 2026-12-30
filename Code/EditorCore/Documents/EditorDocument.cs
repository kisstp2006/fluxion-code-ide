// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Fluxion.Code.EditorCore.Commands;
using Fluxion.Code.EditorCore.Languages;
using Fluxion.Code.EditorCore.Text;

namespace Fluxion.Code.EditorCore.Documents;

public sealed class EditorDocument
{
    private static readonly TimeSpan LongestHeldFile = TimeSpan.FromSeconds(1), HeldFilePause = TimeSpan.FromMilliseconds(20);
    private static long _versionClock;
    private readonly Encoding _encoding;
    private readonly bool _hasByteOrderMark;
    private volatile string _lineEnding;
    /// <summary>The line breaks that were not as the file's others when it was read, in order.</summary>
    private readonly List<(int Offset, string Name)> _oddLineEnds = [];
    private volatile bool _hasOddLineEnds;
    private readonly EditorBuffer _buffer;
    private readonly SelectionGrowth _growth;
    private readonly WordCompletion _words;
    private CodeStructure? _structure;
    private (LanguageDefinition? Language, int Width) _structureOf;
    private readonly object _saveGate = new();
    private long _savedState;
    private byte[] _diskHash;
    private long _revision;
    private long _saveSequence;
    private long _committedSave;

    private EditorDocument(string path, string text, Encoding encoding, bool hasByteOrderMark, byte[] diskHash, bool readOnly = false)
    {
        Path = path;
        _lineEnding = DetectLineEnding(text);
        ReadOddLineEnds(text);
        var normalized = NormalizeLineEndings(text);
        _buffer = new EditorBuffer(normalized);
        _growth = new SelectionGrowth(_buffer);
        _words = new WordCompletion(_buffer);
        _encoding = encoding;
        _hasByteOrderMark = hasByteOrderMark;
        _buffer.Select(0, 0);
        _buffer.Changed += change =>
        {
            _structure = null;
            if (_hasOddLineEnds) FollowOddLineEnds(change);
            UpdateRevision();
        };
        _savedState = _buffer.State;
        _diskHash = diskHash;
        IsReadOnly = readOnly;
        UpdateRevision();
    }

    public string Path { get; private set; }
    public string Text => _buffer.Text;
    public EditorBuffer Buffer => _buffer;
    public bool IsReadOnly { get; }
    public FileStyle Style { get; set; }
    public bool IsUntitled { get; private set; }
    public int LineCount => _buffer.LineCount;
    public long Revision => Interlocked.Read(ref _revision);
    public bool IsModified => _buffer.State != Interlocked.Read(ref _savedState);

    public static EditorDocument Open(string path)
    {
        var fullPath = System.IO.Path.GetFullPath(path);
        var bytes = File.ReadAllBytes(fullPath);
        var (encoding, preambleLength) = DetectEncoding(bytes);
        var text = encoding.GetString(bytes, preambleLength, bytes.Length - preambleLength);
        return new EditorDocument(fullPath, text, encoding, preambleLength != 0, SHA256.HashData(bytes)) { Style = FileStyle.Read(fullPath, text) };
    }

    /// <summary>The text of a file's contents as a document of it would have it.</summary>
    public static string ReadText(byte[] contents)
    {
        var (encoding, preambleLength) = DetectEncoding(contents);
        return NormalizeLineEndings(encoding.GetString(contents, preambleLength, contents.Length - preambleLength));
    }

    /// <summary>A new text without a file, until it is saved as one.</summary>
    public static EditorDocument CreateUntitled(string name, string text = "") => new(name, text, new UTF8Encoding(false, true), false, []) { IsUntitled = true };

    public static EditorDocument OpenGenerated(string path, string text) =>
        new(path, text, Encoding.UTF8, false, [], readOnly: true);

    public bool ReplaceText(string text)
    {
        if (IsReadOnly) return false;
        var normalized = NormalizeLineEndings(text);
        return _buffer.SynchronizeText(normalized);
    }

    /// <summary>Puts text where the selection is, as typed or as one paste.</summary>
    public bool Insert(string text, bool typed = false)
    {
        if (IsReadOnly) return false;
        text = NormalizeLineEndings(text);
        // As many lines as there are carets go to one each.
        if (_buffer.HasSeveralCarets && !typed && text.TrimEnd('\n').Split('\n') is var lines && lines.Length == _buffer.OtherCarets.Count + 1)
            return _buffer.AtEachCaret(index => _buffer.Insert(lines[^(index + 1)]));
        return _buffer.AtEachCaret(_ => _buffer.Insert(text, typed), typed: typed && text.Length == 1 && char.IsLetterOrDigit(text[0]));
    }

    /// <summary>Types a character as a person does: a bracket brings its other half.</summary>
    public bool Type(string text, EditingRules rules) => rules.ClosePairs && text.Length == 1 && TypedPairs.IsOne(text[0])
        ? !IsReadOnly && _buffer.AtEachCaret(_ => TypedPairs.Type(_buffer, text[0]) || _buffer.Insert(text, typed: true)) : Insert(text, typed: true);

    public string EncodingName => _encoding.WebName.ToUpperInvariant() + (_hasByteOrderMark ? " BOM" : string.Empty);
    public string LineEndingName => _lineEnding == "\n" ? "LF" : "CRLF";

    /// <summary>Whether the file on disk is no longer the one last read or saved.</summary>
    public bool HasChangedOnDisk()
    {
        if (IsReadOnly || IsUntitled || !File.Exists(Path)) return false;
        try
        {
            lock (_saveGate) return !HashFile(Path).AsSpan().SequenceEqual(_diskHash);
        }
        catch (IOException)
        {
            // Another program is still writing it: that ends with one more change.
            return false;
        }
    }

    /// <summary>Takes the text on disk as an edit that can be undone.</summary>
    public void Reload() => TakeOver(Open(Path));

    /// <summary>Takes the text of the same file, read again elsewhere, as an edit that can be undone.</summary>
    public void TakeOver(EditorDocument fresh)
    {
        _buffer.Rewrite(fresh.Text);
        _lineEnding = fresh._lineEnding;
        _oddLineEnds.Clear();
        _oddLineEnds.AddRange(fresh._oddLineEnds);
        _hasOddLineEnds = fresh._hasOddLineEnds;
        lock (_saveGate) _diskHash = fresh._diskHash;
        Interlocked.Exchange(ref _savedState, _buffer.State);
    }

    /// <summary>Has the text as it is now count as saved, where it is kept somewhere else than in its file.</summary>
    public void MarkSaved() => Interlocked.Exchange(ref _savedState, _buffer.State);

    /// <summary>Lets the next save go over what another program wrote.</summary>
    public void KeepOverDisk()
    {
        var hash = HashFile(Path);
        lock (_saveGate) _diskHash = hash;
    }

    public bool Replace(int start, int length, string text)
    {
        if (IsReadOnly || start < 0 || length < 0 || start > _buffer.Length - length) return false;
        var normalized = NormalizeLineEndings(text);
        return _buffer.Replace(start, length, normalized, start + normalized.Length, start + normalized.Length);
    }

    /// <summary>Replaces several ranges as one step to undo.</summary>
    public bool ReplaceAll(IEnumerable<(int Start, int Length, string Text)> edits, int caret)
    {
        if (IsReadOnly) return false;
        _buffer.ReplaceAll(edits, caret);
        return true;
    }

    /// <summary>Does several things as one step to undo.</summary>
    public bool Together(Func<bool> action)
    {
        _words.Forget();
        var done = _buffer.Together(action);
        _words.Forget();
        return done;
    }

    /// <summary>Does what needs no view, at each caret. Moving by rows is the view's.</summary>
    public bool Perform(EditorCommand command, bool extendSelection, EditingRules rules)
    {
        switch (command)
        {
            case EditorCommand.SelectNextOccurrence: return Occurrences.SelectNext(_buffer);
            case EditorCommand.SelectAllOccurrences: return Occurrences.SelectAll(_buffer);
            case EditorCommand.GrowSelection: return _growth.Grow(StructureFor(rules));
            case EditorCommand.ShrinkSelection: return _growth.Shrink();
            case EditorCommand.CompleteWord: return !IsReadOnly && _words.Next();
            case EditorCommand.SelectAll or EditorCommand.Undo or EditorCommand.Redo: return PerformOnce(command, extendSelection, rules);
            case EditorCommand.MoveLinesUp or EditorCommand.MoveLinesDown: return !IsReadOnly && LineEditing.Move(_buffer, down: command == EditorCommand.MoveLinesDown);
            default:
                return _buffer.AtEachCaret(_ => PerformOnce(command, extendSelection, rules),
                    wholeLines: command is EditorCommand.DuplicateLines or EditorCommand.DeleteLines or EditorCommand.ToggleComment or EditorCommand.Unindent or EditorCommand.JoinLines);
        }
    }

    private bool PerformOnce(EditorCommand command, bool extendSelection, EditingRules rules)
    {
        switch (command)
        {
            case EditorCommand.Left: _buffer.MoveLeft(extendSelection); return true;
            case EditorCommand.Right: _buffer.MoveRight(extendSelection); return true;
            case EditorCommand.WordLeft: _buffer.MoveTo(_buffer.WordBoundary(_buffer.Caret, forward: false, rules.StopsInNames), extendSelection); return true;
            case EditorCommand.WordRight: _buffer.MoveTo(_buffer.WordBoundary(_buffer.Caret, forward: true, rules.StopsInNames), extendSelection); return true;
            case EditorCommand.LineStart: _buffer.MoveHome(extendSelection); return true;
            case EditorCommand.LineEnd: _buffer.MoveEnd(extendSelection); return true;
            case EditorCommand.BlockStart or EditorCommand.BlockEnd:
                if (StructureFor(rules).BlockAround(_buffer.Caret) is not var (start, end) || (command == EditorCommand.BlockStart ? start : end) is var side && side == _buffer.Caret) return false;
                _buffer.MoveTo(side, extendSelection);
                return true;
            case EditorCommand.TextStart: _buffer.MoveTo(0, extendSelection); return true;
            case EditorCommand.TextEnd: _buffer.MoveTo(_buffer.Length, extendSelection); return true;
            case EditorCommand.MatchingBracket:
                if (TypedPairs.FindMatch(_buffer, _buffer.Caret) is not { } pair) return false;
                _buffer.MoveTo(pair.Match, extendSelection);
                return true;
            case EditorCommand.SelectAll: _buffer.SelectAll(); return true;
        }

        if (IsReadOnly) return false;
        return command switch
        {
            EditorCommand.Backspace => rules.ClosePairs && TypedPairs.Backspace(_buffer) || _buffer.Backspace(),
            EditorCommand.Delete => _buffer.Delete(),
            EditorCommand.DeleteWordLeft => _buffer.DeleteWord(forward: false, rules.StopsInNames),
            EditorCommand.DeleteWordRight => _buffer.DeleteWord(forward: true, rules.StopsInNames),
            EditorCommand.NewLine => LineEditing.NewLine(_buffer, rules),
            EditorCommand.LineAbove => LineEditing.NewLineAbove(_buffer, rules),
            EditorCommand.LineBelow => LineEditing.NewLineBelow(_buffer, rules),
            EditorCommand.JoinLines => LineEditing.Join(_buffer, rules),
            EditorCommand.SwapWords => WordEditing.SwapWords(_buffer),
            EditorCommand.DeleteSpaces => WordEditing.DeleteSpaces(_buffer),
            EditorCommand.UpperCase => WordEditing.Rewrite(_buffer, static text => text.ToUpperInvariant()),
            EditorCommand.LowerCase => WordEditing.Rewrite(_buffer, static text => text.ToLowerInvariant()),
            EditorCommand.CamelCase => WordEditing.Rewrite(_buffer, static text => NameParts.Restyle(text, NameStyle.Camel)),
            EditorCommand.PascalCase => WordEditing.Rewrite(_buffer, static text => NameParts.Restyle(text, NameStyle.Pascal)),
            EditorCommand.SnakeCase => WordEditing.Rewrite(_buffer, static text => NameParts.Restyle(text, NameStyle.Snake)),
            EditorCommand.Indent => HoldsLines ? LineEditing.Indent(_buffer, rules) : rules.UsesTabs ? _buffer.Insert(rules.OneStep) : Indent(rules.IndentationWidth),
            EditorCommand.Unindent => LineEditing.Unindent(_buffer, rules.IndentationWidth),
            EditorCommand.DuplicateLines => LineEditing.Duplicate(_buffer),
            EditorCommand.DeleteLines => LineEditing.Delete(_buffer),
            EditorCommand.ToggleComment => rules.Language?.LineComment is { } comment && LineEditing.ToggleComment(_buffer, comment),
            EditorCommand.Undo => _buffer.Undo(),
            EditorCommand.Redo => _buffer.Redo(),
            _ => false,
        };
    }

    /// <summary>The structure of the text as it is, made when it is first asked for.</summary>
    private CodeStructure StructureFor(EditingRules rules)
    {
        var wanted = (rules.Language, rules.IndentationWidth);
        if (_structure is null || _structureOf != wanted) (_structure, _structureOf) = (new CodeStructure(_buffer, rules.Language, rules.IndentationWidth), wanted);
        return _structure;
    }

    private bool HoldsLines => _buffer.LineAt(_buffer.Anchor) != _buffer.LineAt(_buffer.Caret);

    private bool Indent(int width)
    {
        var start = Math.Min(_buffer.Anchor, _buffer.Caret);
        var column = 0;
        for (var at = _buffer.LineStart(_buffer.LineAt(start)); at < start; at = _buffer.NextTextElement(at)) column++;
        return _buffer.Insert(new string(' ', EditorIndentation.SpacesToNextStop(column, width)));
    }

    private void UpdateRevision() => Interlocked.Exchange(ref _revision, Interlocked.Increment(ref _versionClock));

    public (int Line, int Column) PositionAt(int offset)
    {
        offset = Math.Clamp(offset, 0, _buffer.Length);
        var line = _buffer.LineAt(offset);
        var column = offset - _buffer.LineStart(line);
        for (var index = _buffer.LineStart(line); index < offset; index++)
        {
            if (char.IsLowSurrogate(_buffer[index])) column--;
        }

        return (line + 1, column + 1);
    }

    public int OffsetAt(int line, int column)
    {
        var index = Math.Clamp(line - 1, 0, _buffer.LineCount - 1);
        var start = _buffer.LineStart(index);
        var end = _buffer.LineEnd(index);
        return start + Math.Clamp(column - 1, 0, end - start);
    }

    public void Save()
    {
        SaveSnapshot(Text, _buffer.State, Interlocked.Increment(ref _saveSequence), CancellationToken.None);
    }

    public Task SaveAsync(CancellationToken cancellationToken = default) => SaveAsAsync(null, cancellationToken);

    /// <summary>Saves to another file, over what is there, which is the document's from then on. Null is its own.</summary>
    public Task SaveAsAsync(string? path, CancellationToken cancellationToken = default)
    {
        var snapshot = Text;
        var state = _buffer.State;
        var sequence = Interlocked.Increment(ref _saveSequence);
        return Task.Run(() => SaveSnapshot(snapshot, state, sequence, cancellationToken, path), cancellationToken);
    }

    private void SaveSnapshot(string snapshot, long state, long sequence, CancellationToken cancellationToken, string? newPath = null)
    {
        if (IsReadOnly) throw new InvalidOperationException("Generated source is read-only.");
        cancellationToken.ThrowIfCancellationRequested();
        var path = newPath ?? Path;
        var directory = System.IO.Path.GetDirectoryName(path)!;
        var fileName = System.IO.Path.GetFileName(path);
        var temporaryPath = System.IO.Path.Combine(directory, $".{fileName}.{Guid.NewGuid():N}.tmp");
        var text = _lineEnding == "\n" ? snapshot : snapshot.Replace("\n", _lineEnding, StringComparison.Ordinal);
        var contents = _encoding.GetBytes(text);

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                if (_hasByteOrderMark) stream.Write(_encoding.GetPreamble());
                stream.Write(contents);
                stream.Flush(flushToDisk: true);
            }

            lock (_saveGate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (sequence <= _committedSave) return;
                var newHash = HashFile(temporaryPath);
                if (newPath is null && !HashFile(path).AsSpan().SequenceEqual(_diskHash))
                    throw new IOException("The file changed on disk. Save was stopped to preserve both versions.");
                MoveOver(temporaryPath, path);
                (Path, IsUntitled) = (path, false);
                _diskHash = newHash;
                _committedSave = sequence;
                Interlocked.Exchange(ref _savedState, state);
                _hasOddLineEnds = false;
            }
        }
        finally
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
    }

    /// <summary>Another program, such as a virus scanner, may hold the file for a moment: that is waited for.</summary>
    private static void MoveOver(string from, string to)
    {
        for (var waited = Stopwatch.StartNew(); ; Thread.Sleep(HeldFilePause))
            try
            {
                File.Move(from, to, overwrite: true);
                return;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException && waited.Elapsed < LongestHeldFile) { }
    }

    private static byte[] HashFile(string path)
    {
        using var stream = File.OpenRead(path);
        return SHA256.HashData(stream);
    }

    private static (Encoding Encoding, int PreambleLength) DetectEncoding(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith(Encoding.UTF8.Preamble)) return (new UTF8Encoding(true, true), Encoding.UTF8.Preamble.Length);
        if (bytes.StartsWith(Encoding.Unicode.Preamble)) return (new UnicodeEncoding(false, true, true), Encoding.Unicode.Preamble.Length);
        if (bytes.StartsWith(Encoding.BigEndianUnicode.Preamble))
            return (new UnicodeEncoding(true, true, true), Encoding.BigEndianUnicode.Preamble.Length);
        return (new UTF8Encoding(false, true), 0);
    }

    private static string DetectLineEnding(string text)
    {
        var carriageReturnPairs = 0;
        var lineFeeds = 0;
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] != '\n') continue;
            if (index > 0 && text[index - 1] == '\r') carriageReturnPairs++;
            else lineFeeds++;
        }

        return carriageReturnPairs > lineFeeds ? "\r\n" : "\n";
    }

    /// <summary>What a line ends with where that is not as the file's others, or null. Saving makes them all the same.</summary>
    public string? OddLineEndOf(int line)
    {
        if (!_hasOddLineEnds) return null;
        var end = _buffer.LineEnd(line);
        var index = FirstOddLineEndFrom(end);
        return index < _oddLineEnds.Count && _oddLineEnds[index].Offset == end ? _oddLineEnds[index].Name : null;
    }

    private void ReadOddLineEnds(string text)
    {
        var offset = 0;
        for (var at = 0; text.AsSpan(at).IndexOfAny('\r', '\n') is >= 0 and var next; offset++)
        {
            at += next;
            offset += next;
            var isPair = text[at] == '\r' && at + 1 < text.Length && text[at + 1] == '\n';
            var ending = isPair ? "\r\n" : text[at] == '\r' ? "\r" : "\n";
            if (ending != _lineEnding) _oddLineEnds.Add((offset, isPair ? "CRLF" : ending == "\r" ? "CR" : "LF"));
            at += ending.Length;
        }

        _hasOddLineEnds = _oddLineEnds.Count > 0;
    }

    private void FollowOddLineEnds(TextChange change)
    {
        var first = FirstOddLineEndFrom(change.Start);
        _oddLineEnds.RemoveRange(first, FirstOddLineEndFrom(change.Start + change.Removed) - first);
        foreach (ref var end in CollectionsMarshal.AsSpan(_oddLineEnds)[first..]) end.Offset += change.Inserted - change.Removed;
    }

    private int FirstOddLineEndFrom(int offset)
    {
        var (low, high) = (0, _oddLineEnds.Count);
        while (low < high)
        {
            var middle = low + (high - low) / 2;
            if (_oddLineEnds[middle].Offset < offset) low = middle + 1;
            else high = middle;
        }

        return low;
    }

    private static string NormalizeLineEndings(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
}
