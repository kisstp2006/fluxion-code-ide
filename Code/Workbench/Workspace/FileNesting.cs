// SPDX-License-Identifier: MIT OR Apache-2.0
namespace Fluxion.Code.Workbench.Workspace;

/// <summary>Which files go under which in the trees, by the ends of their names.</summary>
public sealed class FileNesting
{
    private const string AnyPart = ".*", AnyFile = "*";
    /// <summary>How many files can be under each other. Two that say so of one another end there.</summary>
    public const int MostDeep = 8;
    private readonly (string End, string Over)[] _rules;

    private FileNesting((string End, string Over)[] rules) => _rules = rules;

    /// <summary>
    /// Reads rules such as ".xaml.cs = .xaml, .*.cs = .cs": what ends with the first goes under the same name with the second.
    /// A star stands for any parts of a name, and alone for any file: with ".uid = *" the file "hero.png.uid" goes under "hero.png".
    /// What is no rule is passed over.
    /// </summary>
    public static FileNesting Parse(string text) => new([.. text.Split(',').Select(static rule => rule.Split('=', StringSplitOptions.TrimEntries))
        .Where(static rule => rule is [{ Length: > 0 }, { Length: > 0 }]).Select(static rule => (rule[0], rule[1]))]);

    /// <summary>The file that another one goes under, or null where it stands by itself.</summary>
    /// <param name="path">Its name, or a path.</param>
    /// <param name="exists">Whether there is such a file.</param>
    public string? OwnerOf(string path, Func<string, bool> exists)
    {
        foreach (var (end, over) in _rules)
        {
            var hasAnyPart = end.StartsWith(AnyPart, StringComparison.Ordinal);
            var rest = hasAnyPart ? end[AnyPart.Length..] : end;
            if (!path.EndsWith(rest, StringComparison.OrdinalIgnoreCase)) continue;
            var stem = path[..^rest.Length];
            if (over == AnyFile)
            {
                if (stem.Length > 0 && exists(stem)) return stem;
                continue;
            }

            if (!hasAnyPart)
            {
                if (stem + over is var owner && owner != path && exists(owner)) return owner;
                continue;
            }

            // The nearest one first: a part of a part belongs to that.
            var name = path.LastIndexOf(Path.DirectorySeparatorChar) + 1;
            for (int dot; (dot = stem.LastIndexOf('.')) > name;)
            {
                stem = stem[..dot];
                if (exists(stem + over)) return stem + over;
            }
        }

        return null;
    }

    /// <summary>The endings of the files that belong to a file whatever it is, and go where it goes.</summary>
    public IEnumerable<string> CompanionsOf(string path, Func<string, bool> exists) =>
        _rules.Where(rule => rule.Over == AnyFile && exists(path + rule.End)).Select(static rule => rule.End);

    /// <summary>Whether a file only belongs to another one, by its name.</summary>
    public bool IsCompanion(string path) => Array.Exists(_rules, rule => rule.Over == AnyFile && path.EndsWith(rule.End, StringComparison.OrdinalIgnoreCase));
}

/// <summary>What a person looks for by a part of its name. Of several words each has to be in it.</summary>
public sealed class NameFilter(string query)
{
    private readonly string[] _words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    public bool Fits(string name) => Array.TrueForAll(_words, word => name.Contains(word, StringComparison.OrdinalIgnoreCase));
}
