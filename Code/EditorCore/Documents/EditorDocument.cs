// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Security.Cryptography;
using System.Text;
using Fluxion.Code.EditorCore.Commands;
using Fluxion.Code.EditorCore.Text;

namespace Fluxion.Code.EditorCore.Documents;

public sealed class EditorDocument
{
    private static long _versionClock;
    private readonly Encoding _encoding;
    private readonly bool _hasByteOrderMark;
    private readonly string _lineEnding;
    private readonly EditorBuffer _buffer;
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
        var normalized = NormalizeLineEndings(text);
        _buffer = new EditorBuffer(normalized);
        _encoding = encoding;
        _hasByteOrderMark = hasByteOrderMark;
        _buffer.Select(0, 0);
        _buffer.Changed += _ => UpdateRevision();
        _savedState = _buffer.State;
        _diskHash = diskHash;
        IsReadOnly = readOnly;
        UpdateRevision();
    }

    public string Path { get; private set; }
    public string Text => _buffer.Text;
    public EditorBuffer Buffer => _buffer;
    public bool IsReadOnly { get; }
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
        return new EditorDocument(fullPath, text, encoding, preambleLength != 0, SHA256.HashData(bytes));
    }

    /// <summary>The text of a file's contents as a document of it would have it.</summary>
    public static string ReadText(byte[] contents)
    {
        var (encoding, preambleLength) = DetectEncoding(contents);
        return NormalizeLineEndings(encoding.GetString(contents, preambleLength, contents.Length - preambleLength));
    }

    /// <summary>A new text without a file, until it is saved as one.</summary>
    public static EditorDocument CreateUntitled(string name) => new(name, string.Empty, new UTF8Encoding(false, true), false, []) { IsUntitled = true };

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
        var text = fresh.Text;
        if (!string.Equals(text, Text, StringComparison.Ordinal))
            _buffer.Replace(0, _buffer.Length, text, Math.Min(_buffer.Anchor, text.Length), Math.Min(_buffer.Caret, text.Length));
        lock (_saveGate) _diskHash = fresh._diskHash;
        Interlocked.Exchange(ref _savedState, _buffer.State);
    }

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

    /// <summary>Does what needs no view, at each caret. Moving by rows is the view's.</summary>
    public bool Perform(EditorCommand command, bool extendSelection, EditingRules rules)
    {
        switch (command)
        {
            case EditorCommand.SelectNextOccurrence: return Occurrences.SelectNext(_buffer);
            case EditorCommand.SelectAllOccurrences: return Occurrences.SelectAll(_buffer);
            case EditorCommand.SelectAll or EditorCommand.Undo or EditorCommand.Redo: return PerformOnce(command, extendSelection, rules);
            // Lines that pass each other would take each other's carets.
            case EditorCommand.MoveLinesUp or EditorCommand.MoveLinesDown:
                _buffer.KeepMainCaret();
                return PerformOnce(command, extendSelection, rules);
            default:
                return _buffer.AtEachCaret(_ => PerformOnce(command, extendSelection, rules),
                    wholeLines: command is EditorCommand.DuplicateLines or EditorCommand.DeleteLines or EditorCommand.ToggleComment or EditorCommand.Unindent);
        }
    }

    private bool PerformOnce(EditorCommand command, bool extendSelection, EditingRules rules)
    {
        switch (command)
        {
            case EditorCommand.Left: _buffer.MoveLeft(extendSelection); return true;
            case EditorCommand.Right: _buffer.MoveRight(extendSelection); return true;
            case EditorCommand.WordLeft: _buffer.MoveTo(_buffer.WordBoundary(_buffer.Caret, forward: false), extendSelection); return true;
            case EditorCommand.WordRight: _buffer.MoveTo(_buffer.WordBoundary(_buffer.Caret, forward: true), extendSelection); return true;
            case EditorCommand.LineStart: _buffer.MoveHome(extendSelection); return true;
            case EditorCommand.LineEnd: _buffer.MoveEnd(extendSelection); return true;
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
            EditorCommand.DeleteWordLeft => _buffer.DeleteWord(forward: false),
            EditorCommand.DeleteWordRight => _buffer.DeleteWord(forward: true),
            EditorCommand.NewLine => rules.KeepIndentation ? LineEditing.NewLine(_buffer, rules.IndentationWidth) : _buffer.Insert("\n"),
            EditorCommand.Indent => HoldsLines ? LineEditing.Indent(_buffer, rules.IndentationWidth) : Indent(rules.IndentationWidth),
            EditorCommand.Unindent => LineEditing.Unindent(_buffer, rules.IndentationWidth),
            EditorCommand.DuplicateLines => LineEditing.Duplicate(_buffer),
            EditorCommand.DeleteLines => LineEditing.Delete(_buffer),
            EditorCommand.MoveLinesUp => LineEditing.Move(_buffer, down: false),
            EditorCommand.MoveLinesDown => LineEditing.Move(_buffer, down: true),
            EditorCommand.ToggleComment => rules.LineComment is { } comment && LineEditing.ToggleComment(_buffer, comment),
            EditorCommand.Undo => _buffer.Undo(),
            EditorCommand.Redo => _buffer.Redo(),
            _ => false,
        };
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
                File.Move(temporaryPath, path, overwrite: true);
                (Path, IsUntitled) = (path, false);
                _diskHash = newHash;
                _committedSave = sequence;
                Interlocked.Exchange(ref _savedState, state);
            }
        }
        finally
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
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

    private static string NormalizeLineEndings(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
}
