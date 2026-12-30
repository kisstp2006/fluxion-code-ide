// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Collections.Frozen;
using System.Security;
using Fluxion.Code.EditorCore.Search;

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
    private const int NoMatch = int.MaxValue;
    /// <summary>Fewer files are not worth a thread of their own.</summary>
    private const int LeastOfPart = 1024;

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
        var parts = new List<(int Rank, int Length, string Path)>[Math.Clamp(files.Count / LeastOfPart, 1, Environment.ProcessorCount)];
        if (parts.Length == 1) parts[0] = RankPart(0);
        else Parallel.For(0, parts.Length, part => parts[part] = RankPart(part));
        List<(int Rank, int Length, string Path)> all = [.. parts.SelectMany(static part => part)];
        KeepClosest(all);
        return all.ConvertAll(static item => item.Path);

        List<(int, int, string)> RankPart(int part)
        {
            var found = new List<(int, int, string)>();
            var isFull = false;
            var end = (int)((long)files.Count * (part + 1) / parts.Length);
            for (var index = (int)((long)files.Count * part / parts.Length); index < end; index++)
            {
                var path = files[index];
                var rank = RankOf(path.AsSpan(Math.Min(root.Length, path.Length)), wanted);
                if (rank == NoMatch || isFull && Compare((rank, path.Length, path), found[most - 1]) >= 0 || isLeftOut?.Invoke(path) == true) continue;
                found.Add((rank, path.Length, path));
                if (found.Count < most * 2) continue;
                // For one letter nearly all fit: from here on only those count that are closer than the last of the closest.
                KeepClosest(found);
                isFull = true;
            }

            return found;
        }

        void KeepClosest(List<(int Rank, int Length, string Path)> found)
        {
            found.Sort(Compare);
            if (found.Count > most) found.RemoveRange(most, found.Count - most);
        }

        static int Compare((int Rank, int Length, string Path) left, (int Rank, int Length, string Path) right) => left.Rank != right.Rank ? left.Rank.CompareTo(right.Rank)
            : left.Length != right.Length ? left.Length.CompareTo(right.Length) : string.CompareOrdinal(left.Path, right.Path);
    }

    private static int RankOf(ReadOnlySpan<char> path, string wanted) => NameMatch.Of(Path.GetFileName(path), wanted) switch
    {
        < NameRank.InOrder and var rank => (int)rank,
        _ when path.Contains(wanted, StringComparison.OrdinalIgnoreCase) => (int)NameRank.InOrder,
        NameRank.InOrder => (int)NameRank.None,
        _ => NoMatch,
    };
}
