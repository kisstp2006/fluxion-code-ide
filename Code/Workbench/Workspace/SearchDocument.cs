// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Globalization;
using System.Text;
using Fluxion.Code.Tooling.Contracts;

namespace Fluxion.Code.Workbench.Workspace;

/// <summary>What a search found as a text to keep and to edit: each match with the lines around it. Edited lines can be written back to where they are from.</summary>
public sealed class SearchDocument
{
    /// <summary>Longer lines are cut, and can then not be written back.</summary>
    private const int LongestLine = 1000;
    private const int NumberWidth = 5;
    private const string MatchMark = ": ", OtherMark = "  ", CutMark = "…";
    /// <summary>How many letters stand before the text of a line.</summary>
    public const int TextColumn = NumberWidth + 2;
    private readonly Dictionary<string, string> _pathOfTitle = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Path, int Line), string> _lines = [];

    private SearchDocument() { }

    public string Text { get; private set; } = string.Empty;

    /// <param name="heading">What stands above the results.</param>
    /// <param name="textOf">The text of a file, or null where it cannot be read any more.</param>
    /// <param name="around">How many lines are shown before and after each match.</param>
    public static SearchDocument Make(string root, FileMatches[] files, string heading, Func<string, string?> textOf, int around)
    {
        var made = new SearchDocument();
        var text = new StringBuilder(heading).Append('\n');
        foreach (var file in files)
        {
            if (textOf(file.Path)?.Split('\n') is not { } lines) continue;
            var title = file.Path.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? Path.GetRelativePath(root, file.Path) : file.Path;
            made._pathOfTitle[title] = file.Path;
            text.Append('\n');
            text.Append(title).Append('\n');
            var matched = file.Lines.Select(static match => match.Line).ToHashSet();
            var last = 0;
            foreach (var line in matched.Order().Where(line => line <= lines.Length))
            {
                var from = Math.Max(last + 1, line - around);
                // Lines that are left out leave a gap.
                if (last > 0 && from > last + 1) text.Append('\n');
                for (last = Math.Min(lines.Length, line + around); from <= last; from++) made.Add(text, file.Path, from, lines[from - 1], matched.Contains(from));
            }
        }

        made.Text = text.ToString();
        return made;
    }

    private void Add(StringBuilder text, string path, int number, string line, bool isMatch)
    {
        var isCut = line.Length > LongestLine;
        if (!isCut) _lines[(path, number)] = line;
        text.Append(Shown(number)).Append(isMatch ? MatchMark : OtherMark).Append(line, 0, Math.Min(line.Length, LongestLine)).Append(isCut ? CutMark : string.Empty).Append('\n');
    }

    /// <summary>What in a text is not from the files: the heading, their titles and the numbers of their lines.</summary>
    public IEnumerable<(int Start, int Length, bool IsTitle)> Additions(string text)
    {
        var (start, isInFile) = (0, false);
        foreach (var line in text.Split('\n'))
        {
            if (_pathOfTitle.ContainsKey(line))
            {
                isInFile = true;
                yield return (start, line.Length, true);
            }
            else if (!isInFile) yield return (start, line.Length, false);
            else if (NumberOf(line, out var end) is not null) yield return (start, Math.Min(end, NumberWidth), false);
            start += line.Length + 1;
        }
    }

    /// <summary>The changes that the edited lines ask for, and the files whose lines are others by now. Those are left as they are.</summary>
    /// <remarks>A line without a number goes in below the one before it. A line that was taken away stays in its file.</remarks>
    /// <param name="textOf">The text of a file as it is now.</param>
    public (FileChange[] Changes, string[] Changed) Read(string edited, Func<string, string?> textOf)
    {
        var (changes, changed) = (new List<FileChange>(), new List<string>());
        foreach (var file in LinesOf(edited).Where(line => _lines[(line.Path, line.Number)] != line.Text).GroupBy(static line => line.Path))
        {
            var text = textOf(file.Key);
            var starts = text is null ? [] : StartsOf(text);
            var edits = new List<CodeEdit>();
            foreach (var (path, number, line) in file.OrderBy(static line => line.Number))
            {
                var known = _lines[(path, number)];
                if (number > starts.Count || !IsAt(text!, starts[number - 1], known)) break;
                edits.Add(new CodeEdit(starts[number - 1], known.Length, line));
            }

            if (edits.Count == file.Count()) changes.Add(new FileChange(file.Key, FileChange.Fingerprint(text!), [.. edits]));
            else changed.Add(file.Key);
        }

        return ([.. changes], [.. changed]);
    }

    /// <summary>Takes the edited lines as those of the files from now on.</summary>
    /// <param name="kept">The files that were not written.</param>
    /// <param name="mayRenumber">Whether the numbers can still be changed. If not, and they would have to, nothing is taken: the next time the files are others.</param>
    /// <returns>The text with the numbers that the lines have now: those that were put in have moved the ones below.</returns>
    public string Accept(string edited, IReadOnlyCollection<string> kept, bool mayRenumber = true)
    {
        var lines = new Dictionary<(string, int), string>();
        var text = new StringBuilder(edited.Length);
        string? path = null;
        var (number, moved, isOpen) = (0, 0, false);
        foreach (var line in edited.Split('\n'))
        {
            if (text.Length > 0) text.Append('\n');
            if (_pathOfTitle.TryGetValue(line, out var titled)) (path, moved, isOpen) = (titled, 0, false);
            else if (path is not null && !kept.Contains(path))
            {
                if (NumberOf(line, out var start) is { } own && _lines.ContainsKey((path, own)))
                {
                    (number, isOpen) = (own + moved, true);
                    lines[(path, number)] = line[start..];
                    text.Append(Shown(number)).Append(line, Math.Min(line.Length, start - MatchMark.Length), line.Length - Math.Min(line.Length, start - MatchMark.Length));
                    continue;
                }

                isOpen &= line.Length > 0;
                if (isOpen)
                {
                    moved++;
                    lines[(path, ++number)] = line;
                    text.Append(Shown(number)).Append(OtherMark).Append(line);
                    continue;
                }
            }

            text.Append(line);
        }

        var renumbered = text.ToString();
        if (!mayRenumber && renumbered != edited) return edited;
        foreach (var known in _lines.Keys.Where(known => !kept.Contains(known.Path)).ToArray()) _lines.Remove(known);
        foreach (var (place, line) in lines) _lines[place] = line;
        return renumbered;
    }

    private static string Shown(int number) => number.ToString(CultureInfo.InvariantCulture).PadLeft(NumberWidth);

    /// <summary>The file and the line that a line of the text is from.</summary>
    public (string Path, int Line)? PlaceAt(string edited, int line)
    {
        (string Path, int Line)? place = null;
        var (index, path) = (0, (string?)null);
        foreach (var span in edited.AsSpan().EnumerateLines())
        {
            if (_pathOfTitle.TryGetValue(span.ToString(), out var titled)) (path, place) = (titled, (titled, 1));
            else if (path is not null && NumberOf(span, out _) is { } number) place = (path, number);
            if (index++ == line) return place;
        }

        return null;
    }

    private IEnumerable<(string Path, int Number, string Text)> LinesOf(string edited)
    {
        string? path = null;
        (string Path, int Number, string Text)? open = null;
        foreach (var line in edited.Split('\n'))
        {
            var isTitle = _pathOfTitle.TryGetValue(line, out var titled);
            var start = 0;
            var number = path is null || isTitle ? null : NumberOf(line, out start);
            if (open is { } more && number is null && !isTitle && line.Length > 0)
            {
                open = more with { Text = $"{more.Text}\n{line}" };
                continue;
            }

            if (open is { } done) yield return done;
            open = null;
            if (isTitle) path = titled;
            if (number is { } own && _lines.ContainsKey((path!, own))) open = (path!, own, line[start..]);
        }

        if (open is { } last) yield return last;
    }

    /// <summary>The number that a line starts with, and where its text starts.</summary>
    private static int? NumberOf(ReadOnlySpan<char> line, out int start)
    {
        var digits = line.IndexOfAnyExcept(' ');
        start = digits < 0 ? 0 : digits;
        while (start < line.Length && char.IsAsciiDigit(line[start])) start++;
        if (digits < 0 || start < NumberWidth || !int.TryParse(line[digits..start], CultureInfo.InvariantCulture, out var number)) return null;
        // An editor may have taken away the spaces at the line's end.
        var rest = line[start..];
        if (!rest.StartsWith(MatchMark) && !rest.StartsWith(OtherMark) && !(rest.Length < MatchMark.Length && MatchMark.AsSpan().StartsWith(rest)) && !rest.IsWhiteSpace()) return null;
        start = Math.Min(line.Length, start + MatchMark.Length);
        return number;
    }

    private static List<int> StartsOf(string text)
    {
        var starts = new List<int> { 0 };
        for (var at = 0; (at = text.IndexOf('\n', at)) >= 0;) starts.Add(++at);
        return starts;
    }

    private static bool IsAt(string text, int start, string line) =>
        text.AsSpan(start).StartsWith(line, StringComparison.Ordinal) && (start + line.Length == text.Length || text[start + line.Length] == '\n');
}
