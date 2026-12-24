// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text;

namespace Fluxion.Code.EditorCore.Markdown;

/// <summary>Reads Markdown as it is written for repositories: with tables, tasks and bare addresses. Of HTML only the words are taken.</summary>
public sealed partial class MarkdownReader
{
    private const int IndentedCode = 4, HighestHeading = 6, LeastRule = 3, LeastFence = 3, MostDigits = 9;
    /// <summary>What is deeper in quotes and lists is words.</summary>
    private const int MostNested = 16;
    private const string Bullet = "•", CommentStart = "<!--", CommentEnd = "-->";

    /// <summary>A line, or what is left of it within a quote or a list.</summary>
    private readonly record struct Line(string Text, int Number)
    {
        public bool IsBlank => string.IsNullOrWhiteSpace(Text);
        public int Indent => Text.Length - Text.AsSpan().TrimStart(' ').Length;
        public ReadOnlySpan<char> Words => Text.AsSpan().Trim();
        /// <summary>The line without so many spaces, or without as many as it has.</summary>
        public Line Without(int spaces) => this with { Text = Text[Math.Min(spaces, Indent)..] };
    }

    /// <summary>Where a block stands, and what is before the first one of an item.</summary>
    private readonly record struct Place(int Quotes, int Lists, string? Marker = null, bool? IsDone = null)
    {
        public bool IsDeepest => Quotes + Lists >= MostNested;
    }

    private readonly CancellationToken _stop;
    private readonly List<MarkdownBlock> _blocks = [];
    private readonly Dictionary<string, string> _references = new(StringComparer.OrdinalIgnoreCase);

    private MarkdownReader(CancellationToken stop) => _stop = stop;

    public static MarkdownBlock[] Read(string text, CancellationToken stop = default)
    {
        var reader = new MarkdownReader(stop);
        var lines = new List<Line>();
        foreach (var line in text.AsSpan().EnumerateLines()) lines.Add(new Line(line.ToString().Replace("\t", "    ", StringComparison.Ordinal), lines.Count + 1));
        // Facts for a program, before the text.
        if (lines[0].Text == "---" && lines.Count > 1 && !lines[1].IsBlank && lines.FindIndex(1, static line => line.Text is "---" or "...") is > 0 and var end) lines.RemoveRange(0, end + 1);
        reader.TakeReferences(lines);
        reader.ReadBlocks(lines, default);
        return [.. reader._blocks];
    }

    /// <summary>Takes out the lines that only say where a name leads.</summary>
    private void TakeReferences(List<Line> lines)
    {
        var fence = default(Fence);
        for (var index = 0; index < lines.Count; index++)
        {
            var words = lines[index].Words;
            if (fence.Count > 0)
            {
                if (fence.IsClosedBy(words)) fence = default;
                continue;
            }

            if (Fence.TryRead(words, out fence) || words is not ['[', ..] || words.IndexOf("]:", StringComparison.Ordinal) is not (> 1 and var close)) continue;
            var target = words[(close + 2)..].Trim();
            if (target.Length == 0) continue;
            var space = target.IndexOf(' ');
            _references.TryAdd(words[1..close].ToString(), (space < 0 ? target : target[..space]).Trim("<>").ToString());
            lines[index] = lines[index] with { Text = string.Empty };
        }
    }

    private void ReadBlocks(List<Line> lines, Place place)
    {
        var given = _blocks.Count;
        for (var at = 0; at < lines.Count;)
        {
            _stop.ThrowIfCancellationRequested();
            var line = lines[at];
            // Only the first block of an item has its marker.
            var here = _blocks.Count == given ? place : place with { Marker = null, IsDone = null };
            if (line.IsBlank) at++;
            else if (line.Indent >= IndentedCode) at = ReadIndentedCode(lines, at, here);
            else if (Fence.TryRead(line.Words, out var fence)) at = ReadFencedCode(lines, at, fence, here);
            else if (HeadingLevel(line.Words) is > 0 and var level)
            {
                Add(MarkdownKind.Heading, line, here, [RunsOf(line.Words[level..].Trim().TrimEnd('#').TrimEnd().ToString())], level);
                at++;
            }
            else if (IsRule(line.Words))
            {
                Add(MarkdownKind.Rule, line, here, []);
                at++;
            }
            else if (line.Words[0] == '>' && !place.IsDeepest) at = ReadQuote(lines, at, here);
            else if (!place.IsDeepest && ListItem.TryRead(line.Text, out var item)) at = ReadItem(lines, at, item, here);
            else if (line.Words.StartsWith(CommentStart, StringComparison.Ordinal))
            {
                while (at < lines.Count && !lines[at].Text.Contains(CommentEnd, StringComparison.Ordinal)) at++;
                at++;
            }
            else if (at + 1 < lines.Count && ColumnsOf(line, lines[at + 1]) is > 0 and var columns) at = ReadTable(lines, at, columns, here);
            else at = ReadParagraph(lines, at, here);
        }

        // An item with nothing in it is one still.
        if (_blocks.Count == given && place.Marker is not null) Add(MarkdownKind.Paragraph, lines[0], place, [[]]);
    }

    private void Add(MarkdownKind kind, Line line, Place place, MarkdownRun[][] cells, int level = 0, string source = "") => _blocks.Add(new MarkdownBlock(kind, line.Number, cells)
    {
        Level = level, Source = source, Quotes = place.Quotes, Lists = place.Lists, Marker = place.Marker, IsDone = place.IsDone,
    });

    // ---- Code

    /// <summary>The marks around code: so many of a letter, and more of them at its end.</summary>
    private readonly record struct Fence(char Letter, int Count, string Language)
    {
        public static bool TryRead(ReadOnlySpan<char> words, out Fence fence)
        {
            fence = default;
            if (words is not ['`' or '~', ..]) return false;
            var letter = words[0];
            var count = CountOf(words, letter);
            var rest = words[count..].Trim();
            if (count < LeastFence || letter == '`' && rest.Contains('`')) return false;
            var end = rest.IndexOfAny(" ,{");
            fence = new Fence(letter, count, (end < 0 ? rest : rest[..end]).ToString());
            return true;
        }

        public bool IsClosedBy(ReadOnlySpan<char> words) => words.Length >= Count && CountOf(words, Letter) == words.Length;
    }

    private static int CountOf(ReadOnlySpan<char> text, char letter) => text.IndexOfAnyExcept(letter) is >= 0 and var end ? end : text.Length;

    private int ReadFencedCode(List<Line> lines, int at, Fence fence, Place place)
    {
        var (first, indent) = (at + 1, lines[at].Indent);
        for (at = first; at < lines.Count && !fence.IsClosedBy(lines[at].Words); at++) { }
        AddCode(lines, first, at, indent, fence.Language, place, new Line(string.Empty, lines[first - 1].Number + 1));
        return at + 1;
    }

    private int ReadIndentedCode(List<Line> lines, int at, Place place)
    {
        var (first, end) = (at, at + 1);
        for (; at < lines.Count && (lines[at].IsBlank || lines[at].Indent >= IndentedCode); at++)
            if (!lines[at].IsBlank) end = at + 1;
        AddCode(lines, first, end, IndentedCode, string.Empty, place, lines[first]);
        return at;
    }

    private void AddCode(List<Line> lines, int first, int end, int indent, string language, Place place, Line start) =>
        Add(MarkdownKind.Code, start, place, [[new MarkdownRun(string.Join('\n', lines.Take(first..end).Select(line => line.Without(indent).Text)))]], source: language);

    // ---- What has others in it

    private int ReadQuote(List<Line> lines, int at, Place place)
    {
        var within = new List<Line>();
        for (; at < lines.Count && !lines[at].IsBlank; at++)
        {
            var words = lines[at].Text.TrimStart();
            if (words[0] == '>') within.Add(lines[at] with { Text = words is ['>', ' ', ..] ? words[2..] : words[1..] });
            // Words go on without the mark.
            else if (within[^1].IsBlank || StartsBlock(lines[at])) break;
            else within.Add(lines[at]);
        }

        ReadBlocks(within, place with { Quotes = place.Quotes + 1 });
        return at;
    }

    /// <summary>The start of a list's item.</summary>
    /// <param name="Width">How far in its words are, which is where all of its other lines are too.</param>
    private readonly record struct ListItem(string Marker, int Width, bool IsFirst)
    {
        public static bool TryRead(string text, out ListItem item)
        {
            item = default;
            var start = text.Length - text.AsSpan().TrimStart(' ').Length;
            var rest = text.AsSpan(start);
            var digits = rest.IndexOfAnyExceptInRange('0', '9') is >= 0 and var count ? count : rest.Length;
            if (digits > MostDigits || digits >= rest.Length) return false;
            if (digits == 0 ? rest[0] is not ('-' or '+' or '*') : rest[digits] is not ('.' or ')')) return false;
            var after = rest[(digits + 1)..];
            if (after is not ([] or [' ', ..])) return false;
            var spaces = after.Length - after.TrimStart(' ').Length;
            // Words that are further in than that are code in the item.
            if (spaces > IndentedCode || spaces == after.Length) spaces = 1;
            var marker = digits == 0 ? Bullet : rest[..(digits + 1)].ToString();
            item = new ListItem(marker, start + digits + 1 + spaces, digits == 0 || rest[..digits] is "1");
            return true;
        }
    }

    private int ReadItem(List<Line> lines, int at, ListItem item, Place place)
    {
        var first = lines[at] with { Text = lines[at].Text[Math.Min(item.Width, lines[at].Text.Length)..] };
        var isDone = first.Text switch
        {
            ['[', ' ', ']', ' ', ..] => false,
            ['[', 'x' or 'X', ']', ' ', ..] => (bool?)true,
            _ => null,
        };
        var within = new List<Line> { isDone is null ? first : first with { Text = first.Text[4..] } };
        for (at++; at < lines.Count; at++)
        {
            var line = lines[at];
            if (line.IsBlank || line.Indent >= item.Width) within.Add(line.Without(item.Width));
            else if (within[^1].IsBlank || StartsBlock(line)) break;
            else within.Add(line);
        }

        ReadBlocks(within, new Place(place.Quotes, place.Lists + 1, item.Marker, isDone));
        return at;
    }

    // ---- Tables

    /// <summary>How many columns a table has that starts with these two lines, or none where it is no table.</summary>
    private static int ColumnsOf(Line head, Line below)
    {
        if (!below.Words.Contains('-') || below.Words.ContainsAnyExcept("|-: ") || !head.Text.Contains('|') && !below.Text.Contains('|')) return 0;
        var marks = CellsOf(below);
        return marks.TrueForAll(static mark => mark.Trim(':') is { Length: > 0 } dashes && CountOf(dashes, '-') == dashes.Length) && CellsOf(head).Count == marks.Count ? marks.Count : 0;
    }

    private static List<string> CellsOf(Line line)
    {
        var words = line.Words;
        if (words is ['|', ..]) words = words[1..];
        var cells = new List<string>();
        var cell = new StringBuilder();
        for (var at = 0; at < words.Length; at++)
        {
            if (words[at] == '\\' && at + 1 < words.Length && words[at + 1] == '|') cell.Append(words[++at]);
            else if (words[at] != '|') cell.Append(words[at]);
            else EndCell();
        }

        if (words is not [.., '|'] || words is [.., '\\', '|']) EndCell();
        return cells;

        void EndCell()
        {
            cells.Add(cell.ToString().Trim());
            cell.Clear();
        }
    }

    private int ReadTable(List<Line> lines, int at, int columns, Place place)
    {
        AddRow(MarkdownKind.TableHead, lines[at], place);
        for (at += 2; at < lines.Count && !lines[at].IsBlank && !StartsBlock(lines[at]); at++) AddRow(MarkdownKind.TableRow, lines[at], place with { Marker = null, IsDone = null });
        return at;

        void AddRow(MarkdownKind kind, Line line, Place where)
        {
            var cells = CellsOf(line);
            Add(kind, line, where, [.. Enumerable.Range(0, columns).Select(column => RunsOf(column < cells.Count ? cells[column] : string.Empty))]);
        }
    }

    // ---- Words

    /// <summary>The level of a heading, or nought where there is none.</summary>
    private static int HeadingLevel(ReadOnlySpan<char> words) => CountOf(words, '#') is var count and <= HighestHeading && words[count..] is [] or [' ', ..] ? count : 0;

    private static bool IsRule(ReadOnlySpan<char> words)
    {
        if (words is not ['*' or '-' or '_', ..]) return false;
        var count = 0;
        foreach (var letter in words)
            if (letter == words[0]) count++;
            else if (letter != ' ') return false;
        return count >= LeastRule;
    }

    /// <summary>Whether a line ends the words before it.</summary>
    private static bool StartsBlock(Line line) => line.Words[0] == '>' || Fence.TryRead(line.Words, out _) || HeadingLevel(line.Words) > 0 || IsRule(line.Words) || ListItem.TryRead(line.Text, out _);

    private int ReadParagraph(List<Line> lines, int at, Place place)
    {
        var (start, text) = (lines[at], new StringBuilder());
        for (; at < lines.Count && !lines[at].IsBlank; at++)
        {
            var line = lines[at];
            if (text.Length > 0)
            {
                // A line of one of these signs makes a heading of what is above it.
                if (line.Indent < IndentedCode && line.Words[0] is '=' or '-' && CountOf(line.Words, line.Words[0]) == line.Words.Length)
                {
                    Add(MarkdownKind.Heading, start, place, [RunsOf(text.ToString())], line.Words[0] == '=' ? 1 : 2);
                    return at + 1;
                }

                // A number may start a line by chance, but for the first of a list.
                if (StartsBlock(line) && (!ListItem.TryRead(line.Text, out var item) || item.IsFirst)) break;
                text.Append(text[^1] == '\n' ? "" : " ");
            }

            var words = line.Words;
            text.Append(words is [.., '\\'] ? words[..^1] : words);
            if (words is [.., '\\'] || line.Text.EndsWith("  ", StringComparison.Ordinal)) text.Append('\n');
        }

        var runs = RunsOf(text.ToString());
        if (runs is [{ Picture: { } picture, Link: null }]) Add(MarkdownKind.Picture, start, place, [runs], source: picture);
        else if (runs.Length > 0) Add(MarkdownKind.Paragraph, start, place, [runs]);
        return at;
    }
}
