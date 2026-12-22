// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.Tooling.Contracts;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Formatting;
using Microsoft.CodeAnalysis.Text;

namespace Fluxion.Code.Tooling.Host.Language;

/// <summary>What is different between two states of the solution, told as edits of its files.</summary>
internal static class Changes
{
    public static async Task<FileChange[]> BetweenAsync(Solution before, Solution after, CancellationToken stop)
    {
        var added = new List<FileChange>();
        var changed = new Dictionary<string, (SourceText Before, List<TextChange> Edits)>(StringComparer.OrdinalIgnoreCase);
        foreach (var project in after.GetChanges(before).GetProjectChanges())
        {
            if (project.GetRemovedDocuments().Any()) throw new NotSupportedException("This change removes a file, which is not supported.");
            foreach (var id in project.GetAddedDocuments())
            {
                var document = after.GetDocument(id)!;
                var path = PathOf(document);
                if (added.Exists(file => file.Path.Equals(path, StringComparison.OrdinalIgnoreCase))) continue;
                added.Add(new FileChange(path, null, [new CodeEdit(0, 0, Plain((await document.GetTextAsync(stop).ConfigureAwait(false)).ToString()))]));
            }

            foreach (var id in project.GetChangedDocuments())
            {
                var (old, fresh) = (before.GetDocument(id)!, after.GetDocument(id)!);
                if (old.FilePath is not { } path || old.FilePath != fresh.FilePath || old.Name != fresh.Name)
                    throw new NotSupportedException("This change renames a file, which is not supported.");
                if (!changed.TryGetValue(path, out var known)) changed[path] = known = (await old.GetTextAsync(stop).ConfigureAwait(false), []);
                // A file of several projects is changed in each of them, mostly the same way.
                foreach (var edit in await fresh.GetTextChangesAsync(old, stop).ConfigureAwait(false))
                    if (!known.Edits.Exists(other => other.Span.IntersectsWith(edit.Span))) known.Edits.Add(edit);
            }
        }

        return [.. changed.Where(file => file.Value.Edits.Count > 0).Select(file => ChangeOf(file.Key, file.Value.Before, file.Value.Edits)), .. added];
    }

    /// <summary>Lays out the selected part of a file, or all of it where nothing is selected.</summary>
    public static async Task<FileChange[]> FormatAsync(Document document, int start, int length, CancellationToken stop)
    {
        var formatted = length > 0
            ? await Formatter.FormatAsync(document, new TextSpan(start, length), cancellationToken: stop).ConfigureAwait(false)
            : await Formatter.FormatAsync(document, cancellationToken: stop).ConfigureAwait(false);
        return await BetweenAsync(document.Project.Solution, formatted.Project.Solution, stop).ConfigureAwait(false);
    }

    /// <summary>The editor counts a line break as one character, whatever the file on disk has.</summary>
    private static FileChange ChangeOf(string path, SourceText before, List<TextChange> edits)
    {
        var text = before.ToString();
        var made = new List<CodeEdit>(edits.Count);
        var (at, returns) = (0, 0);
        foreach (var edit in edits.OrderBy(edit => edit.Span.Start))
        {
            var start = PlainOffset(edit.Span.Start);
            made.Add(new CodeEdit(start, PlainOffset(edit.Span.End) - start, Plain(edit.NewText ?? string.Empty)));
        }

        return new FileChange(path, FileChange.Fingerprint(Plain(text)), [.. made]);

        int PlainOffset(int offset)
        {
            for (; at < offset; at++)
                if (text[at] == '\r' && at + 1 < text.Length && text[at + 1] == '\n') returns++;
            return offset - returns;
        }
    }

    private static string Plain(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    private static string PathOf(Document document) => document.FilePath ??
        Path.Combine([Path.GetDirectoryName(document.Project.FilePath)!, .. document.Folders, Path.HasExtension(document.Name) ? document.Name : document.Name + ".cs"]);
}
