// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Collections.Concurrent;
using System.Security;
using System.Text;
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Code.EditorCore.Search;
using Fluxion.Code.Tooling.Contracts;

namespace Fluxion.Code.Workbench.Workspace;

public sealed record TextSearchLimits
{
    public int MaximumMatches { get; init; } = 2_000;
    public long MaximumFileBytes { get; init; } = 4 << 20;
    public int MaximumPreview { get; init; } = 200;
}

public sealed record LineMatch(int Line, int Column, int Length, string Preview);
public sealed record FileMatches(string Path, LineMatch[] Lines);
public sealed record TextSearchResult(FileMatches[] Files, int Count, bool IsTruncated);

/// <summary>Finds a text in every file of a workspace, several files at once.</summary>
public static class WorkspaceTextSearch
{
    /// <param name="unsaved">Texts of open documents, which are searched in place of their files.</param>
    public static TextSearchResult Find(IReadOnlyList<string> files, TextSearch search, IReadOnlyDictionary<string, string> unsaved,
        TextSearchLimits limits, CancellationToken stop)
    {
        var found = new FileMatches?[files.Count];
        var count = 0;
        var options = new ParallelOptions { CancellationToken = stop, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) };
        Parallel.For(0, files.Count, options, (index, loop) =>
        {
            if (Volatile.Read(ref count) >= limits.MaximumMatches) loop.Stop();
            else if (ReadText(files[index], unsaved, limits) is { } text && search.FindAll(text, limits.MaximumMatches) is { Count: > 0 } matches)
            {
                Interlocked.Add(ref count, matches.Count);
                found[index] = new FileMatches(files[index], LinesOf(text, matches, limits));
            }
        });

        var ordered = found.OfType<FileMatches>().OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase).ToArray();
        return new TextSearchResult(ordered, count, count >= limits.MaximumMatches);
    }

    /// <summary>The edits that replace every match, and the files that have matches but are not text that could be written back as it was.</summary>
    /// <param name="open">Texts of open documents, or null for those that cannot be edited.</param>
    public static (FileChange[] Changes, string[] Unread) Replace(IReadOnlyList<string> files, TextSearch search, string replacement, IReadOnlyDictionary<string, string?> open,
        TextSearchLimits limits, CancellationToken stop)
    {
        var changes = new FileChange?[files.Count];
        var unread = new ConcurrentBag<string>();
        var nothing = new Dictionary<string, string>();
        Parallel.For(0, files.Count, new ParallelOptions { CancellationToken = stop, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, index =>
        {
            var path = files[index];
            var isOpen = open.TryGetValue(path, out var text);
            if (!isOpen) text = ReadText(path, nothing, limits);
            if (text is null || search.FindAll(text, 1).Count == 0) return;
            if (!isOpen)
            {
                // Found quickly, and read again as the editor would: only then are the offsets the ones the edits are made at.
                try { text = EditorDocument.ReadText(File.ReadAllBytes(path)); }
                catch (Exception failed) when (failed is IOException or UnauthorizedAccessException or DecoderFallbackException)
                {
                    unread.Add(path);
                    return;
                }
            }

            var edits = search.FindAll(text, int.MaxValue).Select(match => new CodeEdit(match.Start, match.Length, search.Replacement(text, match, replacement)))
                .Where(edit => !text.AsSpan(edit.Start, edit.Length).SequenceEqual(edit.Text)).ToArray();
            if (edits.Length > 0) changes[index] = new FileChange(path, FileChange.Fingerprint(text), edits);
        });
        return ([.. changes.OfType<FileChange>()], [.. unread]);
    }

    private static string? ReadText(string path, IReadOnlyDictionary<string, string> unsaved, TextSearchLimits limits) =>
        unsaved.TryGetValue(path, out var open) ? open : ReadText(path, limits);

    /// <summary>The text of a file with single line breaks, or null where it is none, or too much.</summary>
    public static string? ReadText(string path, TextSearchLimits limits)
    {
        try
        {
            if (new FileInfo(path).Length > limits.MaximumFileBytes) return null;
            // The editor counts lines and columns with single line breaks.
            var text = File.ReadAllText(path);
            return text.Contains('\0') ? null : text.Replace("\r\n", "\n", StringComparison.Ordinal);
        }
        catch (Exception failed) when (failed is IOException or UnauthorizedAccessException or SecurityException)
        {
            return null;
        }
    }

    private static LineMatch[] LinesOf(string text, List<TextMatch> matches, TextSearchLimits limits)
    {
        var lines = new LineMatch[matches.Count];
        var line = 1;
        var lineStart = 0;
        for (var index = 0; index < lines.Length; index++)
        {
            var match = matches[index];
            for (int at; (at = text.AsSpan(lineStart, match.Start - lineStart).IndexOf('\n')) >= 0; line++) lineStart += at + 1;
            var end = text.IndexOf('\n', match.Start) is >= 0 and var found ? found : text.Length;
            var preview = text.AsSpan(lineStart, end - lineStart).Trim();
            lines[index] = new LineMatch(line, match.Start - lineStart + 1, match.Length, preview[..Math.Min(preview.Length, limits.MaximumPreview)].ToString());
        }

        return lines;
    }
}
