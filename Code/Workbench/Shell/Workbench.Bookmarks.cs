// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.EditorCore.Text;
using Fluxion.Code.RendererCore.EditorView;
using Fluxion.Code.Tooling.Contracts;
using Fluxion.Code.Workbench.Configuration;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

/// <summary>Lines that are marked to come back to. They are kept with the workspace, and move with their text.</summary>
public sealed partial class Workbench
{
    private const string BookmarksPanel = "bookmarks";
    /// <summary>So far from where a bookmark was its line is looked for.</summary>
    private const int MostLinesAway = 5000;
    /// <summary>In the order of their files, and there of their lines.</summary>
    private readonly List<Bookmark> _bookmarks = [];
    private BookmarkRow[] _bookmarkRows = [];
    /// <summary>Whether they are others than those in the file, or on other lines.</summary>
    private bool _bookmarksChanged;
    private Task _bookmarkWork = Task.CompletedTask;
    private static readonly TimeSpan WriteLimit = TimeSpan.FromSeconds(2);

    private sealed record BookmarkRow(Bookmark Bookmark, string Id, string Where);

    internal IEnumerable<(int Line, string Name)> Bookmarks => _bookmarks.Select(static bookmark => (bookmark.Line, bookmark.Name));

    private bool CanBookmark => IsEditorShown && ActiveTab is { Document: { IsReadOnly: false, IsUntitled: false } };

    private void AddBookmarkCommands()
    {
        _commands.Add("bookmark.toggle", SwitchBookmark, () => CanBookmark);
        _commands.Add("bookmark.name", () => NameBookmark(BookmarkAtCaret), () => CanBookmark);
        _commands.Add("bookmark.next", () => StepBookmark(1), () => _bookmarks.Count > 0);
        _commands.Add("bookmark.previous", () => StepBookmark(-1), () => _bookmarks.Count > 0);
        _commands.Add("bookmark.clear", ClearBookmarks, () => _bookmarks.Count > 0);
    }

    private Bookmark? BookmarkAtCaret => CurrentPlace is { } place ? _bookmarks.Find(bookmark => bookmark.Line == place.Line && IsIn(bookmark, place.Path)) : null;

    private static bool IsIn(Bookmark bookmark, string path) => bookmark.Path.Equals(path, StringComparison.OrdinalIgnoreCase);

    private static int Compare(string path, int line, string otherPath, int otherLine) =>
        StringComparer.OrdinalIgnoreCase.Compare(path, otherPath) is not 0 and var order ? order : line.CompareTo(otherLine);

    private void SwitchBookmark()
    {
        if (BookmarkAtCaret is { } known) _bookmarks.Remove(known);
        else AddBookmark(string.Empty);
        BookmarksChanged();
    }

    private void AddBookmark(string name)
    {
        var place = CurrentPlace!;
        var after = _bookmarks.FindIndex(bookmark => Compare(bookmark.Path, bookmark.Line, place.Path, place.Line) > 0);
        _bookmarks.Insert(after < 0 ? _bookmarks.Count : after, new Bookmark(place.Path, place.Line, name, TextOf(place.Path, place.Line)));
    }

    /// <summary>Asks how a bookmark is called. Without one, the line of the caret gets one with that name.</summary>
    private void NameBookmark(Bookmark? bookmark) => Ask(new Question(Word("dialog.bookmarkTitle"), Word("dialog.bookmarkHint"), [new Answer("dialog.save", () =>
    {
        var name = _dialogName.Trim();
        if (bookmark is null) AddBookmark(name);
        else if (_bookmarks.IndexOf(bookmark) is >= 0 and var index) _bookmarks[index] = bookmark with { Name = name };
        BookmarksChanged();
    }, IsPrimary: true)], static _ => null), bookmark?.Name ?? string.Empty);

    private void ClearBookmarks() => Ask(new Question(Word("dialog.clearBookmarks"), Word("dialog.clearBookmarksHint"), [new Answer("bookmark.clear", () =>
    {
        _bookmarks.Clear();
        BookmarksChanged();
    }, IsDanger: true)]));

    /// <summary>Goes on to the next one, over all files. After the last it starts over.</summary>
    private void StepBookmark(int by)
    {
        var index = by > 0 ? 0 : _bookmarks.Count - 1;
        if (CurrentPlace is { } place)
        {
            var found = by > 0 ? _bookmarks.FindIndex(bookmark => Compare(bookmark.Path, bookmark.Line, place.Path, place.Line) > 0)
                : _bookmarks.FindLastIndex(bookmark => Compare(bookmark.Path, bookmark.Line, place.Path, place.Line) < 0);
            if (found >= 0) index = found;
        }

        GoTo(_bookmarks[index]);
    }

    private void GoTo(Bookmark bookmark)
    {
        if (!File.Exists(bookmark.Path) && TabOf(bookmark.Path) is null) Notify(Tones.Warning, "note.noFile", Path.GetFileName(bookmark.Path));
        else NavigateTo(new SourceLocation(bookmark.Path, bookmark.Line, 1));
    }

    private string TextOf(string path, int line) => LineOf(path, line - 1).Trim();

    // ---- Kept

    private void BookmarksChanged()
    {
        _bookmarksChanged = true;
        ShowBookmarks();
        SaveBookmarks();
    }

    /// <summary>Has the list and the open files show them where they are now.</summary>
    private void ShowBookmarks()
    {
        _bookmarkRows = [.. _bookmarks.Select(static bookmark => new BookmarkRow(bookmark, $"bookmark:{bookmark.Path}:{bookmark.Line}", $"{Path.GetFileName(bookmark.Path)}:{bookmark.Line}"))];
        foreach (var tab in _tabs) ShowBookmarks(tab);
        _redrawRequested = true;
    }

    private void ShowBookmarks(DocumentTab tab) => CodeView.SetBookmarks(tab.Document, [.. _bookmarks.Where(bookmark => IsIn(bookmark, tab.Document.Path)).Select(static bookmark => bookmark.Line - 1)]);

    private void LoadBookmarks()
    {
        if (_data.UserFile(BookmarkFile.Name) is not { } file) return;
        var (workspace, turn) = (_tree!.Root.Path, _workspaceTurn);
        AfterBookmarks(() =>
        {
            var read = BookmarkFile.Read(file, workspace);
            Post(() =>
            {
                if (turn == _workspaceTurn) TakeBookmarks(read);
            });
        });
    }

    private void TakeBookmarks(Bookmark[] read)
    {
        _bookmarks.AddRange(read.Where(bookmark => !_bookmarks.Exists(known => known.Line == bookmark.Line && IsIn(known, bookmark.Path))));
        SortBookmarks();
        foreach (var tab in _tabs) SettleBookmarks(tab);
        ShowBookmarks();
    }

    private void SortBookmarks() => _bookmarks.Sort(static (left, right) => Compare(left.Path, left.Line, right.Path, right.Line));

    private void SaveBookmarks()
    {
        if (!_bookmarksChanged || _tree is not { } tree || _data.UserFile(BookmarkFile.Name) is not { } file) return;
        _bookmarksChanged = false;
        for (var index = 0; index < _bookmarks.Count; index++)
            if (TabOf(_bookmarks[index].Path) is not null) _bookmarks[index] = _bookmarks[index] with { Text = TextOf(_bookmarks[index].Path, _bookmarks[index].Line) };
        var (workspace, bookmarks) = (tree.Root.Path, _bookmarks.ToArray());
        AfterBookmarks(() => BookmarkFile.Write(file, workspace, bookmarks));
    }

    /// <summary>Reads or writes them beside the window, one after the other: what is read is what was written last.</summary>
    private void AfterBookmarks(Action work) => _bookmarkWork = _bookmarkWork.ContinueWith(_ =>
    {
        try { work(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Post(() => Log("note.failed", error.Message)); }
    }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);

    /// <summary>Finds the lines of a file that was opened again by what stood in them.</summary>
    private void SettleBookmarks(DocumentTab tab)
    {
        var path = tab.Document.Path;
        var isMoved = false;
        for (var index = 0; index < _bookmarks.Count; index++)
        {
            var bookmark = _bookmarks[index];
            if (!IsIn(bookmark, path) || LineNear(tab, bookmark) is var line && line == bookmark.Line) continue;
            _bookmarks[index] = bookmark with { Line = line };
            isMoved = true;
        }

        if (isMoved) BookmarksMoved();
        else ShowBookmarks(tab);
    }

    /// <summary>The line that has the text of a bookmark, the nearest one if several do. Without one it stays where it was.</summary>
    private int LineNear(DocumentTab tab, Bookmark bookmark)
    {
        var (path, lines) = (tab.Document.Path, tab.Document.LineCount);
        for (var away = 0; bookmark.Text.Length > 0 && away < Math.Min(lines, MostLinesAway); away++)
        {
            if (bookmark.Line - away >= 1 && TextOf(path, bookmark.Line - away) == bookmark.Text) return bookmark.Line - away;
            if (bookmark.Line + away <= lines && TextOf(path, bookmark.Line + away) == bookmark.Text) return bookmark.Line + away;
        }

        return Math.Min(bookmark.Line, lines);
    }

    /// <summary>Has the bookmarks of a file move with its lines.</summary>
    private void FollowBookmarks(string path, Func<int, int> lineAfter)
    {
        var isMoved = false;
        for (var index = 0; index < _bookmarks.Count; index++)
        {
            var bookmark = _bookmarks[index];
            if (!IsIn(bookmark, path) || lineAfter(bookmark.Line) is var line && line == bookmark.Line) continue;
            _bookmarks[index] = bookmark with { Line = line };
            isMoved = true;
        }

        if (isMoved) BookmarksMoved();
    }

    private void BookmarksMoved()
    {
        SortBookmarks();
        // Two whose lines became one are one.
        for (var index = _bookmarks.Count - 1; index > 0; index--)
            if (_bookmarks[index].Line == _bookmarks[index - 1].Line && IsIn(_bookmarks[index], _bookmarks[index - 1].Path)) _bookmarks.RemoveAt(_bookmarks[index].Name.Length > 0 ? index - 1 : index);
        _bookmarksChanged = true;
        ShowBookmarks();
    }

    // ---- What it looks like

    private void DrawBookmarks(Ui ui)
    {
        if (_bookmarkRows.Length == 0)
        {
            DrawEmpty(ui, "bookmark", "bookmarks.empty", "bookmarks.emptyHint");
            return;
        }

        ui.VirtualList("bookmark-list"u8, (uint)_bookmarkRows.Length, _metrics.RowHeight, out var first, out var end);
        for (var index = (int)first; index < end; index++)
        {
            var row = _bookmarkRows[index];
            var id = _text[row.Id];
            BeginRow(ui, id);
            DrawIcon(ui, "bookmark", Inks.Accent);
            if (row.Bookmark.Name.Length > 0) Say(ui, row.Bookmark.Name);
            SayFitting(ui, row.Bookmark.Text, ui.Ink(Inks.DimText), InterfaceFonts.CodeSlot);
            Say(ui, row.Where, Inks.DimText);
            var isTaken = false;
            if (ui.IsPointerWithin(id))
            {
                var side = _metrics.RowHeight - ui.Sizes.Hair;
                if (IconButton(ui, _text.Id("bookmark-name", row.Id), "rename", Word("bookmark.name"), side: side)) isTaken = LaterName(row.Bookmark);
                if (IconButton(ui, _text.Id("bookmark-remove", row.Id), "delete", Word("bookmark.remove"), side: side)) isTaken = LaterRemove(row.Bookmark);
            }

            if (EndControl(ui, id) && !isTaken) LaterGo(row.Bookmark);
        }

        ui.VirtualListEnd();
    }

    private void LaterGo(Bookmark bookmark) => Later(() => GoTo(bookmark));

    private bool LaterName(Bookmark bookmark)
    {
        Later(() => NameBookmark(bookmark));
        return true;
    }

    private bool LaterRemove(Bookmark bookmark)
    {
        Later(() =>
        {
            _bookmarks.Remove(bookmark);
            BookmarksChanged();
        });
        return true;
    }
}
