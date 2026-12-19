// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Security;
using System.Text;

namespace Fluxion.Code.Workbench.ProjectExplorer;

public sealed record WorkspaceSearchOptions
{
    public int MaximumResults { get; init; } = 100;
    public int MaximumDirectories { get; init; } = 4_096;
    public int MaximumEntries { get; init; } = 100_000;
    public TimeSpan Debounce { get; init; } = TimeSpan.FromMilliseconds(180);
}

public sealed record WorkspaceSearchBatch(IReadOnlyList<WorkspaceSearchResult> Results, bool IsTruncated);

public sealed class WorkspaceSearchResult(string path)
{
    public string Path { get; } = path;
    public string Name { get; } = System.IO.Path.GetFileName(path);
    public byte[] PathBytes { get; } = Encoding.UTF8.GetBytes(path);
    public byte[] IdBytes { get; } = Encoding.UTF8.GetBytes($"quick-open-result:{path}");
    public byte[] NameBytes { get; } = Encoding.UTF8.GetBytes(System.IO.Path.GetFileName(path));
}

public static class WorkspaceSearch
{
    public static WorkspaceSearchBatch FindFiles(string root, string query, WorkspaceSearchOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.MaximumResults <= 0 || options.MaximumDirectories <= 0 || options.MaximumEntries <= 0)
            throw new ArgumentOutOfRangeException(nameof(options), "Search limits must be positive.");
        if (string.IsNullOrWhiteSpace(query)) return new WorkspaceSearchBatch([], false);

        var matches = new List<WorkspaceSearchResult>(Math.Min(options.MaximumResults, 32));
        var directories = new Stack<string>();
        directories.Push(root);
        var examinedDirectories = 0;
        var examinedEntries = 0;
        var truncated = false;
        while (directories.TryPop(out var directory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (examinedDirectories >= options.MaximumDirectories)
            {
                truncated = true;
                break;
            }
            examinedDirectories++;
            try
            {
                foreach (var path in Directory.EnumerateFileSystemEntries(directory))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (examinedEntries >= options.MaximumEntries)
                    {
                        truncated = true;
                        break;
                    }
                    examinedEntries++;
                    var name = System.IO.Path.GetFileName(path);
                    try
                    {
                        var attributes = File.GetAttributes(path);
                        if ((attributes & FileAttributes.Directory) != 0)
                        {
                            if (!WorkspaceTree.IsExcludedDirectory(name) && (attributes & FileAttributes.ReparsePoint) == 0)
                                directories.Push(path);
                            continue;
                        }

                        if (name.Contains(query, StringComparison.OrdinalIgnoreCase))
                            matches.Add(new WorkspaceSearchResult(path));
                        if (matches.Count == options.MaximumResults)
                        {
                            truncated = true;
                            break;
                        }
                    }
                    catch (Exception failed) when (failed is IOException or UnauthorizedAccessException or SecurityException)
                    {
                        // Keep searching other entries when a file disappears or is inaccessible.
                    }
                }
            }
            catch (Exception failed) when (failed is IOException or UnauthorizedAccessException or SecurityException)
            {
                // Inaccessible folders are skipped without blocking the IDE.
            }

            if (truncated) break;
        }

        matches.Sort(static (left, right) => StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name));
        return new WorkspaceSearchBatch(matches, truncated);
    }
}
