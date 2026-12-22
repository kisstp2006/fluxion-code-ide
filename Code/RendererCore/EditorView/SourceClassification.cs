// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Runtime.InteropServices;
using System.Text;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.RendererCore.EditorView;

public readonly record struct SourceClassification(int Start, int Length, string Name);

public sealed unsafe partial class EditorView
{
    private readonly List<InkRange> _syntax = [];
    private readonly List<Command> _coloredCommands = [];
    private readonly List<HitLine> _hitLines = [];

    public void ClearClassifications() => _syntax.Clear();

    public void SetClassifications(IEnumerable<SourceClassification> ranges)
    {
        _syntax.Clear();
        var source = _document.Text.AsSpan();
        var characters = 0;
        var bytes = 0;
        foreach (var range in ranges.OrderBy(range => range.Start))
        {
            var ink = InkFor(range.Name);
            if (ink == 0 || range.Start < characters || range.Length <= 0 || range.Start > source.Length - range.Length)
                continue;
            var end = range.Start + range.Length;
            bytes += Encoding.UTF8.GetByteCount(source[characters..range.Start]);
            var next = bytes + Encoding.UTF8.GetByteCount(source[range.Start..end]);
            _syntax.Add(new InkRange(bytes, next, ink));
            (characters, bytes) = (end, next);
        }
    }

    private ReadOnlySpan<Command> ColorSourceCommands(ReadOnlySpan<Command> commands)
    {
        _hitLines.Clear();
        if (!_ui.BoxOf(SourceFieldId, out var viewport)) return commands;
        var classify = _syntax.Count > 0;
        var id = Ui.Identify(SourceFieldId);
        var firstOffset = 0;
        byte* first = null;
        _coloredCommands.Clear();
        var font = (Fluxion.RendererCore.Fonts.Font)_fontHandle.Target!;
        foreach (ref readonly var command in commands)
        {
            if (command.Kind != CommandKind.Text || command.Id != id)
            {
                if (classify) _coloredCommands.Add(command);
                continue;
            }

            var text = command.As.Text;
            if (first is null)
            {
                firstOffset = _shownBytes.AsSpan().IndexOf(text.Bytes);
                if (firstOffset < 0) return commands;
                first = text.Text;
            }
            if (command.Box.Y >= viewport.Y + viewport.Height || command.Box.Y + command.Box.Height <= viewport.Y) continue;

            var start = firstOffset + (text.Text - first);
            if (start < 0 || start > _shownBytes.Length - text.Bytes.Length ||
                !_shownBytes.AsSpan((int)start, text.Bytes.Length).SequenceEqual(text.Bytes))
            {
                if (classify) _coloredCommands.Add(command);
                continue;
            }

            var lineStart = (int)start;
            var lineEnd = lineStart + text.Bytes.Length;
            _hitLines.Add(new HitLine(command.Box, lineStart, lineEnd, text.FontSize));
            if (!classify) continue;
            var offset = lineStart;
            var x = command.Box.X;
            var scale = font.ScaleFor(text.FontSize);
            for (var index = FirstOverlapping(lineStart); index < _syntax.Count && _syntax[index].Start < lineEnd; index++)
            {
                var span = _syntax[index];
                var begin = Math.Max(offset, span.Start);
                var end = Math.Min(lineEnd, span.End);
                AppendSlice(command, font, scale, lineStart, offset, begin, text.Color, ref x);
                AppendSlice(command, font, scale, lineStart, begin, end, _ui.Ink(span.Ink), ref x);
                offset = end;
            }
            AppendSlice(command, font, scale, lineStart, offset, lineEnd, text.Color, ref x);
        }
        return classify ? CollectionsMarshal.AsSpan(_coloredCommands) : commands;
    }

    public int? OffsetAtPoint(float x, float y)
    {
        var font = (Fluxion.RendererCore.Fonts.Font)_fontHandle.Target!;
        foreach (var line in _hitLines)
        {
            if (x < line.Box.X || x >= line.Box.X + line.Box.Width || y < line.Box.Y || y >= line.Box.Y + line.Box.Height)
                continue;
            var relative = x - line.Box.X;
            var scale = font.ScaleFor(line.FontSize);
            var low = line.Start;
            var high = line.End;
            while (low < high)
            {
                var middle = low + (high - low) / 2;
                while (middle + 1 < line.End && (_shownBytes[middle + 1] & Utf8ContinuationMask) == Utf8ContinuationByte)
                    middle++;
                if (font.Measure(scale, _shownBytes.AsSpan(line.Start, middle + 1 - line.Start)) <= relative)
                    low = middle + 1;
                else
                {
                    if (middle >= high) middle = high - 1;
                    while (middle > low && (_shownBytes[middle] & Utf8ContinuationMask) == Utf8ContinuationByte) middle--;
                    high = middle;
                }
            }
            return Encoding.UTF8.GetCharCount(_shownBytes.AsSpan(0, low));
        }
        return null;
    }

    private const byte Utf8ContinuationMask = 0xC0;
    private const byte Utf8ContinuationByte = 0x80;

    private int FirstOverlapping(int start)
    {
        var low = 0;
        var high = _syntax.Count;
        while (low < high)
        {
            var mid = low + (high - low) / 2;
            if (_syntax[mid].End <= start) low = mid + 1;
            else high = mid;
        }
        return low;
    }

    private void AppendSlice(Command command, Fluxion.RendererCore.Fonts.Font font, float scale, int lineStart,
        int from, int to, Color color, ref float x)
    {
        if (to <= from) return;
        command.As.Text.Text += from - lineStart;
        command.As.Text.Len = (uint)(to - from);
        command.As.Text.Color = color;
        command.Box.X = x;
        command.Box.Width = font.Measure(scale, command.As.Text.Bytes);
        x += command.Box.Width;
        _coloredCommands.Add(command);
    }

    private static byte InkFor(string name) => (byte)(name switch
    {
        "keyword" or "control keyword" or "preprocessor keyword" => Inks.Accent,
        "comment" or "xml doc comment - text" => Inks.DimText,
        "string" or "string - verbatim" or "string - escape character" => Inks.Good,
        "number" or "class name" or "struct name" or "interface name" or "enum name" => Inks.Warning,
        _ => 0,
    });

    private readonly record struct InkRange(int Start, int End, byte Ink);
    private readonly record struct HitLine(Box Box, int Start, int End, ushort FontSize);
}
