// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Security.Cryptography;
using System.Text;
using Fluxion.Code.EditorCore.Text;

namespace Fluxion.Code.EditorCore.Documents;

public sealed class EditorDocument
{
    private static long _versionClock;
    private readonly TextLines _lines;
    private readonly Encoding _encoding;
    private readonly bool _hasByteOrderMark;
    private readonly string _lineEnding;
    private readonly EditorBuffer _buffer;
    private readonly object _saveGate = new();
    private string _savedText;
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
        _lines = new TextLines(normalized);
        _savedText = normalized;
        _diskHash = diskHash;
        IsReadOnly = readOnly;
        UpdateRevision();
    }

    public string Path { get; private set; }
    public string Text => _buffer.Text;
    public EditorBuffer Buffer => _buffer;
    public bool IsReadOnly { get; }
    public int LineCount => _lines.Count;
    public long Revision => Interlocked.Read(ref _revision);
    public bool IsModified => !string.Equals(Text, Volatile.Read(ref _savedText), StringComparison.Ordinal);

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
        if (string.Equals(Text, normalized, StringComparison.Ordinal)) return false;

        var previous = Text;
        _lines.Update(previous, normalized);
        _buffer.SynchronizeText(normalized);
        UpdateRevision();
        return true;
    }

    public bool ApplyViewEdit(string text, int anchor, int caret, bool typed)
    {
        if (IsReadOnly) return false;
        var previous = Text;
        var normalized = NormalizeLineEndings(text);
        if (normalized.Length != text.Length)
        {
            anchor = NormalizeOffset(text, anchor);
            caret = NormalizeOffset(text, caret);
        }
        return _buffer.ApplyViewEdit(normalized, anchor, caret, typed) && RecordChange(previous);
    }

    public bool Undo() => StepHistory(undo: true);

    public bool Redo() => StepHistory(undo: false);

    private bool StepHistory(bool undo)
    {
        var previous = Text;
        return (undo ? _buffer.Undo() : _buffer.Redo()) && RecordChange(previous);
    }

    private bool RecordChange(string previous)
    {
        _lines.Update(previous, Text);
        UpdateRevision();
        return true;
    }

    private void UpdateRevision() => Interlocked.Exchange(ref _revision, Interlocked.Increment(ref _versionClock));

    public (int Line, int Column) PositionAt(int offset)
    {
        offset = Math.Clamp(offset, 0, Text.Length);
        var line = _lines.LineAt(offset);
        var column = offset - _lines.StartOf(line);
        for (var index = _lines.StartOf(line); index < offset; index++)
        {
            if (char.IsLowSurrogate(Text[index])) column--;
        }

        return (line + 1, column + 1);
    }

    public int OffsetAt(int line, int column)
    {
        var index = Math.Clamp(line - 1, 0, _lines.Count - 1);
        var start = _lines.StartOf(index);
        var end = index + 1 < _lines.Count ? _lines.StartOf(index + 1) - 1 : Text.Length;
        return start + Math.Clamp(column - 1, 0, end - start);
    }

    public void Save()
    {
        SaveSnapshot(Text, Interlocked.Increment(ref _saveSequence), CancellationToken.None);
    }

    public Task SaveAsync(CancellationToken cancellationToken = default)
    {
        var snapshot = Text;
        var sequence = Interlocked.Increment(ref _saveSequence);
        return Task.Run(() => SaveSnapshot(snapshot, sequence, cancellationToken), cancellationToken);
    }

    private void SaveSnapshot(string snapshot, long sequence, CancellationToken cancellationToken)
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
                Volatile.Write(ref _savedText, snapshot);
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

    private static int NormalizeOffset(string text, int offset)
    {
        offset = Math.Clamp(offset, 0, text.Length);
        var normalized = offset;
        for (var index = 1; index < offset; index++)
            if (text[index] == '\n' && text[index - 1] == '\r') normalized--;
        return normalized;
    }

    private sealed class TextLines
    {
        private readonly List<int> _starts = [0];

        public TextLines(string text) => AddLineStarts(text, 0, text.Length, _starts);

        public int Count => _starts.Count;

        public int StartOf(int line) => _starts[line];

        public int LineAt(int offset)
        {
            var low = 0;
            var high = _starts.Count;
            while (low < high)
            {
                var middle = low + (high - low) / 2;
                if (_starts[middle] <= offset) low = middle + 1;
                else high = middle;
            }

            return Math.Max(0, low - 1);
        }

        public void Update(string previous, string current)
        {
            var commonPrefix = CommonPrefixLength(previous, current);
            var commonSuffix = CommonSuffixLength(previous, current, commonPrefix);
            var oldChangedEnd = previous.Length - commonSuffix;
            var newLengthDifference = current.Length - previous.Length;
            var firstChangedLine = LineAt(commonPrefix);
            var firstUnchangedLine = FirstLineStartAfter(oldChangedEnd);
            var scanStart = _starts[firstChangedLine];
            var oldBoundary = firstUnchangedLine < _starts.Count ? _starts[firstUnchangedLine] : previous.Length;
            var newBoundary = Math.Clamp(oldBoundary + newLengthDifference, scanStart, current.Length);
            var replacement = new List<int>();

            AddLineStarts(current, scanStart, newBoundary, replacement);
            if (firstUnchangedLine < _starts.Count && replacement.Count > 0 && replacement[^1] == newBoundary)
                replacement.RemoveAt(replacement.Count - 1);

            var removeStart = firstChangedLine + 1;
            var removeCount = firstUnchangedLine - removeStart;
            if (removeCount > 0) _starts.RemoveRange(removeStart, removeCount);
            if (replacement.Count > 0) _starts.InsertRange(removeStart, replacement);

            var shiftedSuffixStart = removeStart + replacement.Count;
            for (var index = shiftedSuffixStart; index < _starts.Count; index++)
                _starts[index] += newLengthDifference;
        }

        private int FirstLineStartAfter(int offset)
        {
            var low = 0;
            var high = _starts.Count;
            while (low < high)
            {
                var middle = low + (high - low) / 2;
                if (_starts[middle] <= offset) low = middle + 1;
                else high = middle;
            }

            return low;
        }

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

        private static void AddLineStarts(string text, int start, int end, List<int> destination)
        {
            for (var index = start; index < end; index++)
            {
                if (text[index] == '\n') destination.Add(index + 1);
            }
        }
    }
}
