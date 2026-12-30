// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Collections.Frozen;
using System.Security;

namespace Fluxion.Code.Workbench.Workspace;

public sealed record WorkspaceLimits
{
    public int MaximumDirectories { get; init; } = 20_000;
    public int MaximumFiles { get; init; } = 200_000;
}

public sealed record WorkspaceFileList(string[] Paths, bool IsTruncated)
{
    public static readonly WorkspaceFileList Empty = new([], false);
}

/// <summary>Folder names that are not looked into: tools fill them, not people.</summary>
public sealed class ExcludedFolders(IEnumerable<string> names)
{
    private readonly FrozenSet<string> _names = names.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    public static ExcludedFolders Parse(string text) =>
        new(text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));

    public bool Contains(string name) => _names.Contains(name);

    /// <summary>Whether a path lies in one of them below the root.</summary>
    public bool Hold(string root, string path) => Path.GetRelativePath(root, path).Split(Path.DirectorySeparatorChar).Any(_names.Contains);
}

public static class WorkspaceFiles
{
    private const int NameStarts = 0, NameContains = 1, PathContains = 2, LettersInOrder = 3, NoMatch = int.MaxValue;

    /// <summary>Every file below a folder, up to the limits. What cannot be read is passed over.</summary>
    public static WorkspaceFileList List(string root, ExcludedFolders excluded, WorkspaceLimits limits, CancellationToken stop)
    {
        var files = new List<string>();
        var folders = new Queue<string>([root]);
        for (var visited = 0; folders.TryDequeue(out var folder); visited++)
        {
            stop.ThrowIfCancellationRequested();
            if (visited == limits.MaximumDirectories) return new WorkspaceFileList([.. files], true);
            try
            {
                foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos())
                {
                    if ((entry.Attributes & FileAttributes.Directory) == 0)
                    {
                        if (files.Count == limits.MaximumFiles) return new WorkspaceFileList([.. files], true);
                        files.Add(entry.FullName);
                    }
                    else if ((entry.Attributes & FileAttributes.ReparsePoint) == 0 && !excluded.Contains(entry.Name)) folders.Enqueue(entry.FullName);
                }
            }
            catch (Exception failed) when (failed is IOException or UnauthorizedAccessException or SecurityException)
            {
                // A folder that vanished or is closed to us does not stop the rest.
            }
        }

        return new WorkspaceFileList([.. files], false);
    }

    /// <summary>The files that fit a query, the closest first: name before path, short before long.</summary>
    public static List<string> Rank(string root, IReadOnlyList<string> files, string query, int most, Predicate<string>? isLeftOut = null)
    {
        var wanted = query.Trim().Replace('/', Path.DirectorySeparatorChar);
        if (wanted.Length == 0) return [];
        var found = new List<(int Rank, int Length, string Path)>();
        foreach (var path in files)
        {
            var rank = RankOf(path.AsSpan(Math.Min(root.Length, path.Length)), wanted);
            if (rank != NoMatch && isLeftOut?.Invoke(path) != true) found.Add((rank, path.Length, path));
        }

        found.Sort(static (left, right) => left.Rank != right.Rank ? left.Rank.CompareTo(right.Rank)
            : left.Length != right.Length ? left.Length.CompareTo(right.Length) : string.CompareOrdinal(left.Path, right.Path));
        return found.Take(most).Select(item => item.Path).ToList();
    }

    private static int RankOf(ReadOnlySpan<char> path, string wanted)
    {
        var name = Path.GetFileName(path);
        if (name.StartsWith(wanted, StringComparison.OrdinalIgnoreCase)) return NameStarts;
        if (name.Contains(wanted, StringComparison.OrdinalIgnoreCase)) return NameContains;
        if (path.Contains(wanted, StringComparison.OrdinalIgnoreCase)) return PathContains;
        return HasInOrder(name, wanted) ? LettersInOrder : NoMatch;
    }

    /// <summary>Whether a text has the letters of another in their order, as "wbi" is in "Workbench.Input".</summary>
    public static bool HasInOrder(ReadOnlySpan<char> text, ReadOnlySpan<char> letters)
    {
        var next = 0;
        foreach (var character in text)
            if (next < letters.Length && char.ToUpperInvariant(character) == char.ToUpperInvariant(letters[next])) next++;
        return next == letters.Length;
    }
}
