// SPDX-License-Identifier: MIT OR Apache-2.0
namespace Fluxion.Code.EditorCore.Languages;

/// <summary>Colours a text by its language's definition alone: words, strings, numbers and comments.</summary>
public sealed class SourceLexer(LanguageDefinition language)
{
    public const string Keyword = "keyword", Type = "class name", Text = "string", Number = "number", Comment = "comment",
        Name = "property name", Call = "method name", Tag = "xml doc comment - name";

    private readonly HashSet<string> _keywords = new(language.Keywords, StringComparer.Ordinal);
    private readonly HashSet<string> _types = new(language.Types, StringComparer.Ordinal);

    public List<SourceClassification> Read(string text, CancellationToken stop = default)
    {
        var found = new List<SourceClassification>();
        var keywords = _keywords.GetAlternateLookup<ReadOnlySpan<char>>();
        var types = _types.GetAlternateLookup<ReadOnlySpan<char>>();
        for (var at = 0; at < text.Length;)
        {
            if (found.Count % 1024 == 0) stop.ThrowIfCancellationRequested();
            var rest = text.AsSpan(at);
            var character = rest[0];
            if (Starts(rest, language.LineComment)) Add(LineLength(rest), Comment);
            else if (Starts(rest, language.BlockCommentStart)) Add(Until(rest, language.BlockCommentStart!.Length, language.BlockCommentEnd!), Comment);
            else if (MarkAt(rest, language.LongQuotes) is { } quote) Add(Until(rest, quote.Length, quote), Text);
            else if (MarkAt(rest, language.PlainQuotes) is { } plain) Add(Until(rest, plain.Length, plain[^1..]), Text);
            else if (language.Quotes.Contains(character)) AddQuoted(rest, multiline: false);
            else if (language.MultilineQuotes.Contains(character)) AddQuoted(rest, multiline: true);
            else if (char.IsAsciiDigit(character)) Add(Count(rest, static c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.'), Number);
            else if (language.Tags && character == '<') Add(TagLength(rest), Tag);
            else if (char.IsLetter(character) || character is '_' or '@' or '#') AddWord(rest);
            else at++;

            void Add(int length, string name)
            {
                found.Add(new SourceClassification(at, length, name));
                at += length;
            }

            void AddQuoted(ReadOnlySpan<char> run, bool multiline)
            {
                var length = QuotedLength(run, multiline);
                Add(length, language.QuotedNames && run[length..].TrimStart() is [':', ..] ? Name : Text);
            }

            void AddWord(ReadOnlySpan<char> run)
            {
                var length = 1 + Count(run[1..], static c => char.IsLetterOrDigit(c) || c == '_');
                var word = run[..length];
                if (keywords.Contains(word)) Add(length, Keyword);
                else if (types.Contains(word)) Add(length, Type);
                else if (!language.Tags && run[length..] is ['(', ..]) Add(length, Call);
                else at += length;
            }
        }

        return found;
    }

    private static string? MarkAt(ReadOnlySpan<char> text, string[] marks)
    {
        foreach (var mark in marks)
            if (Starts(text, mark)) return mark;
        return null;
    }

    private static bool Starts(ReadOnlySpan<char> text, string? mark) => !string.IsNullOrEmpty(mark) && text.StartsWith(mark, StringComparison.Ordinal);

    private static int LineLength(ReadOnlySpan<char> text) => text.IndexOf('\n') is >= 0 and var end ? end : text.Length;

    private static int Until(ReadOnlySpan<char> text, int from, string end) =>
        text[from..].IndexOf(end, StringComparison.Ordinal) is >= 0 and var at ? from + at + end.Length : text.Length;

    private static int TagLength(ReadOnlySpan<char> text)
    {
        var length = 1;
        if (text[length..] is ['/' or '?' or '!', ..]) length++;
        return length + Count(text[length..], static c => char.IsLetterOrDigit(c) || c is '.' or ':' or '-' or '_');
    }

    private static int QuotedLength(ReadOnlySpan<char> text, bool multiline)
    {
        for (var at = 1; at < text.Length; at++)
        {
            if (text[at] == '\\') at++;
            else if (text[at] == text[0]) return at + 1;
            else if (text[at] == '\n' && !multiline) return at;
        }

        return text.Length;
    }

    private static int Count(ReadOnlySpan<char> text, Func<char, bool> belongs)
    {
        var length = 0;
        while (length < text.Length && belongs(text[length])) length++;
        return length;
    }
}
