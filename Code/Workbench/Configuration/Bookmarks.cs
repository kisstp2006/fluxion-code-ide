// SPDX-License-Identifier: MIT OR Apache-2.0
namespace Fluxion.Code.Workbench.Configuration;

/// <summary>A line to come back to.</summary>
/// <param name="Line">Counted from 1.</param>
/// <param name="Name">What it is called, or nothing.</param>
/// <param name="Text">What stands in the line: it is known by that after another program changed the file.</param>
public sealed record Bookmark(string Path, int Line, string Name, string Text);

public sealed record WorkspaceBookmarks(string Workspace, Bookmark[] Bookmarks);

/// <summary>The bookmarks of every workspace, in a file of the person's.</summary>
internal static class BookmarkFile
{
    public const string Name = "bookmarks.json";
    private const int MostWorkspaces = 100;
    private static readonly Lock Gate = new();

    public static Bookmark[] Read(string path, string workspace)
    {
        lock (Gate) return ReadAll(path).Find(saved => IsOf(saved, workspace))?.Bookmarks ?? [];
    }

    public static void Write(string path, string workspace, Bookmark[] bookmarks)
    {
        lock (Gate)
        {
            var all = ReadAll(path);
            all.RemoveAll(saved => IsOf(saved, workspace));
            if (bookmarks.Length > 0) all.Insert(0, new WorkspaceBookmarks(workspace, bookmarks));
            UserFile.Write(path, [.. all.Take(MostWorkspaces)], DataJson.Default.WorkspaceBookmarksArray);
        }
    }

    private static List<WorkspaceBookmarks> ReadAll(string path)
    {
        if (!File.Exists(path)) return [];
        // One that was written by hand and lacks a part is as good as none.
        try { return [.. WorkbenchData.Read(path, DataJson.Default.WorkspaceBookmarksArray).Where(static saved => saved is { Workspace: not null, Bookmarks: not null })]; }
        catch (DataException) { return []; }
    }

    private static bool IsOf(WorkspaceBookmarks saved, string workspace) => saved.Workspace.Equals(workspace, StringComparison.OrdinalIgnoreCase);
}
