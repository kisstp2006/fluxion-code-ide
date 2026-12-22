// SPDX-License-Identifier: MIT OR Apache-2.0
namespace Fluxion.Code.EditorCore.Text;

/// <summary>What is copied from a text: pieces of it, which become a line each.</summary>
public static class CopiedText
{
    /// <summary>The selection, each of several selections, or the caret's whole line without one.</summary>
    /// <param name="trims">Leaves out the indentation all of the lines have.</param>
    public static IReadOnlyList<(int Start, int End)> Pieces(EditorBuffer buffer, bool trims)
    {
        (int Start, int End)[] selected = [.. buffer.OtherCarets.Append(buffer.MainCaret).Where(static caret => !caret.IsEmpty)
            .OrderBy(static caret => caret.Start).Select(static caret => (caret.Start, caret.End))];
        if (selected.Length == 1 && trims) return WithoutIndentation(buffer, selected[0].Start, selected[0].End);
        if (selected.Length > 0) return selected;

        var line = buffer.LineAt(buffer.Caret);
        var (start, end) = (buffer.LineStart(line), buffer.LineEnd(line));
        // A piece of nothing after it is its line break.
        return [.. trims ? WithoutIndentation(buffer, start, end) : [(start, end)], (end, end)];
    }

    public static string Join(EditorBuffer buffer, IReadOnlyList<(int Start, int End)> pieces) =>
        string.Join('\n', pieces.Select(piece => buffer.TextIn(piece.Start, piece.End - piece.Start)));

    private static IReadOnlyList<(int Start, int End)> WithoutIndentation(EditorBuffer buffer, int start, int end)
    {
        var (first, last) = (buffer.LineAt(start), buffer.LineAt(end));
        // The first line counts with all it is indented by, also where the selection starts after that.
        var (common, model) = (-1, 0);
        for (var line = first; line <= last && common != 0; line++)
        {
            var from = buffer.LineStart(line);
            var indentation = IndentationEnd(line) - from;
            if (from + indentation == EndOf(line)) continue;
            if (common < 0) (common, model) = (indentation, from);
            else
            {
                var same = 0;
                while (same < Math.Min(common, indentation) && buffer[model + same] == buffer[from + same]) same++;
                common = same;
            }
        }

        if (common <= 0) return [(start, end)];
        var pieces = new (int Start, int End)[last - first + 1];
        for (var line = first; line <= last; line++)
            pieces[line - first] = (Math.Max(start, Math.Min(buffer.LineStart(line) + common, IndentationEnd(line))), EndOf(line));
        return pieces;

        int EndOf(int line) => line == last ? end : buffer.LineEnd(line);

        int IndentationEnd(int line)
        {
            var (at, stop) = (buffer.LineStart(line), EndOf(line));
            while (at < stop && buffer[at] is ' ' or '\t') at++;
            return at;
        }
    }
}
