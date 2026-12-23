// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Code.Tooling.Contracts;

namespace Fluxion.Code.Workbench.Workspace;

/// <summary>A file of a change of several, with its text on both sides of it.</summary>
/// <param name="Before">The text it had, or null for one that was made.</param>
/// <param name="Document">The open document it was changed in, or null for a file that was closed.</param>
public sealed record ChangedFile(string Path, string? Before, string After, EditorDocument? Document = null, long StateBefore = 0, long StateAfter = 0);

/// <summary>What was changed in several files together, and is undone together.</summary>
public sealed class ChangeSet(ChangedFile[] files)
{
    public ChangedFile[] Files { get; } = files;
    public bool IsUndone { get; set; }
    /// <summary>What follows when it was undone or done again.</summary>
    public Action? Stepped { get; set; }

    /// <summary>Whether undoing, or doing again, the last thing in a document is doing so to all of this.</summary>
    public bool IsNextIn(EditorDocument document, bool undo) => IsUndone != undo &&
        Array.Exists(Files, file => file.Document == document && document.Buffer.State == (undo ? file.StateAfter : file.StateBefore));
}

/// <summary>Edits of files that are not open.</summary>
public static class ClosedFiles
{
    /// <summary>A file's text with single line breaks, as the edits count it.</summary>
    public static EditorDocument Read(FileChange change)
    {
        var document = EditorDocument.Open(change.Path);
        return FileChange.Fingerprint(document.Text) == change.Before ? document : throw new IOException($"{Path.GetFileName(change.Path)} is another one now.");
    }

    public static void Make(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var file = new StreamWriter(new FileStream(path, FileMode.CreateNew));
        file.Write(text.ReplaceLineEndings());
    }

    /// <summary>Makes new files, or none where one of them is there already.</summary>
    public static void MakeAll(FileChange[] files)
    {
        if (Array.Find(files, static file => Path.Exists(file.Path)) is { } taken) throw new IOException($"{taken.Path} is there already.");
        foreach (var file in files) Make(file.Path, file.Edits[0].Text);
    }

    /// <summary>Gives a file another text if it still has the one that is expected. Returns whether it had.</summary>
    public static bool Exchange(string path, string expected, string text)
    {
        if (!File.Exists(path)) return false;
        var document = EditorDocument.Open(path);
        if (document.Text != expected) return false;
        document.ReplaceAll([(0, expected.Length, text)], 0);
        document.Save();
        return true;
    }

    public static string Apply(string text, CodeEdit[] edits)
    {
        var made = new System.Text.StringBuilder(text.Length);
        var from = 0;
        foreach (var edit in edits.OrderBy(edit => edit.Start).ThenBy(edit => edit.Length))
        {
            made.Append(text, from, edit.Start - from).Append(edit.Text);
            from = edit.Start + edit.Length;
        }

        return made.Append(text, from, text.Length - from).ToString();
    }

    /// <summary>Where an offset is once the edits are made.</summary>
    public static int OffsetAfter(CodeEdit[] edits, int offset)
    {
        var moved = 0;
        foreach (var edit in edits)
        {
            if (edit.Start + edit.Length <= offset) moved += edit.Text.Length - edit.Length;
            else if (edit.Start < offset) moved -= offset - edit.Start - Math.Min(offset - edit.Start, edit.Text.Length);
        }

        return offset + moved;
    }
}
