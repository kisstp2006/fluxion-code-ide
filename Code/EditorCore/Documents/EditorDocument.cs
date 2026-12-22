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

    public static EditorDocument OpenGenerated(string path, string text) =>
        new(path, text, Encoding.UTF8, false, [], readOnly: true);

    public bool ReplaceText(string text)
    {
        if (IsReadOnly) return false;
        var normalized = NormalizeLineEndings(text);
        return _buffer.SynchronizeText(normalized);
    }

    /// <summary>Puts text where the selection is, as typed or as one paste.</summary>
    public bool Insert(string text, bool typed = false) => !IsReadOnly && _buffer.Insert(NormalizeLineEndings(text), typed);

    public bool Replace(int start, int length, string text)
    {
        if (IsReadOnly || start < 0 || length < 0 || start > _buffer.Length - length) return false;
        var normalized = NormalizeLineEndings(text);
        return _buffer.Replace(start, length, normalized, start + normalized.Length, start + normalized.Length);
    }

    /// <summary>Does what needs no view. Moving by rows is the view's.</summary>
    public bool Perform(EditorCommand command, bool extendSelection, int indentationWidth)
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
            case EditorCommand.SelectAll: _buffer.SelectAll(); return true;
        }

        if (IsReadOnly) return false;
        return command switch
        {
            EditorCommand.Backspace => _buffer.Backspace(),
            EditorCommand.Delete => _buffer.Delete(),
            EditorCommand.DeleteWordLeft => _buffer.DeleteWord(forward: false),
            EditorCommand.DeleteWordRight => _buffer.DeleteWord(forward: true),
            EditorCommand.NewLine => _buffer.Insert("\n"),
            EditorCommand.Indent => Indent(indentationWidth),
            EditorCommand.Unindent => Unindent(indentationWidth),
            EditorCommand.Undo => _buffer.Undo(),
            EditorCommand.Redo => _buffer.Redo(),
            _ => false,
        };
    }

    private bool Indent(int width)
    {
        var start = Math.Min(_buffer.Anchor, _buffer.Caret);
        var column = 0;
        for (var at = _buffer.LineStart(_buffer.LineAt(start)); at < start; at = _buffer.NextTextElement(at)) column++;
        return _buffer.Insert(new string(' ', EditorIndentation.SpacesToNextStop(column, width)));
    }

    private bool Unindent(int width)
    {
        var line = _buffer.LineAt(_buffer.Caret);
        var start = _buffer.LineStart(line);
        Span<char> leading = stackalloc char[Math.Min(width, _buffer.LineEnd(line) - start)];
        _buffer.CopyTo(start, leading);
        var removed = EditorIndentation.LeadingCharactersToRemove(leading, width);
        return _buffer.Replace(start, removed, string.Empty, After(_buffer.Anchor), After(_buffer.Caret));

        int After(int offset) => offset <= start ? offset : Math.Max(start, offset - removed);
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

    public Task SaveAsync(CancellationToken cancellationToken = default)
    {
        var snapshot = Text;
        var state = _buffer.State;
        var sequence = Interlocked.Increment(ref _saveSequence);
        return Task.Run(() => SaveSnapshot(snapshot, state, sequence, cancellationToken), cancellationToken);
    }

    private void SaveSnapshot(string snapshot, long state, long sequence, CancellationToken cancellationToken)
    {
        if (IsReadOnly) throw new InvalidOperationException("Generated source is read-only.");
        cancellationToken.ThrowIfCancellationRequested();
        var directory = System.IO.Path.GetDirectoryName(Path)!;
        var fileName = System.IO.Path.GetFileName(Path);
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
                if (!HashFile(Path).AsSpan().SequenceEqual(_diskHash))
                    throw new IOException("The file changed on disk. Save was stopped to preserve both versions.");
                File.Move(temporaryPath, Path, overwrite: true);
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
