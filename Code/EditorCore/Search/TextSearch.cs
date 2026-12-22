// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text.RegularExpressions;

namespace Fluxion.Code.EditorCore.Search;

public sealed record SearchQuery(string Text, bool MatchCase = false, bool WholeWord = false, bool IsPattern = false);

public readonly record struct TextMatch(int Start, int Length)
{
    public int End => Start + Length;
}

/// <summary>Finds and replaces in a text, by words or by a regular expression.</summary>
public sealed class TextSearch
{
    private static readonly TimeSpan LongestSearch = TimeSpan.FromSeconds(1);

    /// <summary>For a search somebody waits in front of.</summary>
    public static readonly TimeSpan ShortSearch = TimeSpan.FromMilliseconds(50);

    private readonly Regex _pattern;
    private readonly bool _isPattern;

    private TextSearch(Regex pattern, bool isPattern) => (_pattern, _isPattern) = (pattern, isPattern);

    /// <summary>Null for nothing to look for, or a pattern that cannot be read, which <paramref name="problem"/> tells of.</summary>
    public static TextSearch? Create(SearchQuery query, out string? problem, TimeSpan? longest = null)
    {
        problem = null;
        if (query.Text.Length == 0) return null;
        var pattern = query.IsPattern ? query.Text : Regex.Escape(query.Text);
        if (query.WholeWord) pattern = $@"(?<!\w)(?:{pattern})(?!\w)";
        var options = RegexOptions.CultureInvariant | RegexOptions.Multiline | (query.MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase);
        try
        {
            return new TextSearch(new Regex(pattern, options, longest ?? LongestSearch), query.IsPattern);
        }
        catch (ArgumentException error)
        {
            problem = error.Message;
            return null;
        }
    }

    public List<TextMatch> FindAll(string text, int most)
    {
        var found = new List<TextMatch>();
        try
        {
            foreach (var match in _pattern.EnumerateMatches(text))
            {
                if (match.Length == 0) continue;
                found.Add(new TextMatch(match.Index, match.Length));
                if (found.Count == most) break;
            }
        }
        catch (RegexMatchTimeoutException)
        {
            // What was found in time still helps.
        }

        return found;
    }

    /// <summary>What a match becomes: a pattern's replacement may name its groups ($1).</summary>
    public string Replacement(string text, TextMatch match, string replacement)
    {
        if (!_isPattern) return replacement;
        var found = _pattern.Match(text, match.Start);
        return found.Success && found.Index == match.Start ? found.Result(replacement) : replacement;
    }

    public string ReplaceAll(string text, string replacement, out int count)
    {
        var replaced = 0;
        var result = _pattern.Replace(text, match =>
        {
            if (match.Length == 0) return match.Value;
            replaced++;
            return _isPattern ? match.Result(replacement) : replacement;
        });
        count = replaced;
        return result;
    }
}
