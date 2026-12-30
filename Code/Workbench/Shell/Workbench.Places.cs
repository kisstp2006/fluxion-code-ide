// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.EditorCore.Search;
using Fluxion.Code.EditorCore.Text;
using Fluxion.Code.Tooling.Contracts;
using Fluxion.Code.Workbench.Workspace;

namespace Fluxion.Code.Workbench.Shell;

/// <summary>Going to places, back to those that were left, and to the ones where something was written. All of them move with the text.</summary>
public sealed partial class Workbench
{
    private const int MostPlaces = 50;
    /// <summary>Places no more lines apart than this are one.</summary>
    private const int PlaceLines = 8;
    private const int LinesAroundPlace = 1;
    private readonly List<SourceLocation> _placesBack = [];
    private readonly List<SourceLocation> _placesForward = [];
    /// <summary>Those that were left or written at, the latest last.</summary>
    private readonly List<RecentPlace> _recentPlaces = [];
    /// <summary>The lines of files that are not open, while places are picked from.</summary>
    private Dictionary<string, string[]> _placeLines = [];
    private (SourceLocation Location, int Length)? _navigation;

    private readonly record struct RecentPlace(string Path, int Line, int Column, bool IsEdited);

    private SourceLocation? CurrentPlace => ActiveTab is { } tab ? PlaceIn(tab, tab.Document.Buffer.Caret) : null;

    private static SourceLocation? PlaceIn(DocumentTab tab, int offset)
    {
        if (tab is not { Document: { IsReadOnly: false, IsUntitled: false } document }) return null;
        var (line, column) = document.PositionAt(offset);
        return new SourceLocation(document.Path, line, column);
    }

    private void RememberPlace(SourceLocation? left = null)
    {
        if ((left ?? CurrentPlace) is not { } place) return;
        _placesForward.Clear();
        Push(_placesBack, place);
        NotePlace(new RecentPlace(place.Path, place.Line, place.Column, IsEdited: false));
    }

    private static void Push<T>(List<T> places, T place)
    {
        if (places.Count == MostPlaces) places.RemoveAt(0);
        places.Add(place);
    }

    private void NotePlace(RecentPlace place)
    {
        for (var index = _recentPlaces.Count - 1; index >= 0; index--)
        {
            var known = _recentPlaces[index];
            if (Math.Abs(known.Line - place.Line) > PlaceLines || !known.Path.Equals(place.Path, StringComparison.OrdinalIgnoreCase)) continue;
            place = place with { IsEdited = place.IsEdited || known.IsEdited };
            _recentPlaces.RemoveAt(index);
        }

        Push(_recentPlaces, place);
    }

    private void StepPlace(List<SourceLocation> from, List<SourceLocation> to)
    {
        if (from.Count == 0) return;
        if (CurrentPlace is { } place) Push(to, place);
        var target = from[^1];
        from.RemoveAt(from.Count - 1);
        GoTo(target, 0);
    }

    private void NavigateTo(SourceLocation location, int length = 0)
    {
        if (!File.Exists(location.Path) && TabOf(location.Path) is null) return;
        RememberPlace();
        GoTo(location, length);
    }

    private void GoTo(SourceLocation location, int length)
    {
        _navigation = (location, length);
        if (TabOf(location.Path) is { } open) Activate(open);
        else RequestDocumentOpen(location.Path);
    }

    private void CompleteNavigation()
    {
        if (_navigation is not { } wanted || !wanted.Location.Path.Equals(ActiveTab?.Document.Path, StringComparison.OrdinalIgnoreCase)) return;
        _navigation = null;
        _editor.GoTo(wanted.Location.Line, wanted.Location.Column);
        if (wanted.Length == 0) return;
        var start = _editor.Document.Buffer.Caret;
        _editor.Code.Show(start, Math.Min(start + wanted.Length, _editor.Document.Buffer.Length));
    }

    /// <summary>Notes where a file was changed, and has what is kept about its lines move with them.</summary>
    private void TextChanged(DocumentTab tab, TextChange change)
    {
        var (path, buffer) = (tab.Document.Path, tab.Document.Buffer);
        if (buffer.LineCount != tab.KnownLines)
        {
            Follow(_placesBack);
            Follow(_placesForward);
            for (var index = 0; index < _recentPlaces.Count; index++)
                if (_recentPlaces[index] is var place && place.Path.Equals(path, StringComparison.OrdinalIgnoreCase)) _recentPlaces[index] = place with { Line = LineAfter(place.Line) };
            FollowBookmarks(path, LineAfter);
            tab.KnownLines = buffer.LineCount;
        }

        if (tab == ActiveTab && PlaceIn(tab, change.Start) is { } written) NotePlace(new RecentPlace(path, written.Line, written.Column, IsEdited: true));

        void Follow(List<SourceLocation> places)
        {
            for (var index = 0; index < places.Count; index++)
                if (places[index].Path.Equals(path, StringComparison.OrdinalIgnoreCase)) places[index] = places[index] with { Line = LineAfter(places[index].Line) };
        }

        int LineAfter(int line) => LineAnchor.Follow(buffer, change, tab.KnownLines, line - 1) + 1;
    }

    /// <summary>A file or folder has another name now: what is kept of it goes along.</summary>
    private void MovePlaces(string from, string to)
    {
        for (var index = 0; index < _recentPlaces.Count; index++) _recentPlaces[index] = _recentPlaces[index] with { Path = Moved(_recentPlaces[index].Path) };
        foreach (var places in (List<SourceLocation>[])[_placesBack, _placesForward])
            for (var index = 0; index < places.Count; index++) places[index] = places[index] with { Path = Moved(places[index].Path) };
        if (!_bookmarks.Exists(bookmark => IsWithin(bookmark.Path, from))) return;
        for (var index = 0; index < _bookmarks.Count; index++) _bookmarks[index] = _bookmarks[index] with { Path = Moved(_bookmarks[index].Path) };
        _bookmarks.Sort(static (left, right) => Compare(left.Path, left.Line, right.Path, right.Line));
        BookmarksChanged();

        string Moved(string path) => IsWithin(path, from) ? to + path[from.Length..] : path;
    }

    // ---- Picking from them

    private void PickRecentPlace()
    {
        if (CurrentPlace is { } current) NotePlace(new RecentPlace(current.Path, current.Line, current.Column, IsEdited: false));
        _placeLines = [];
        OpenPick(new QuickPick("quick.recentPlaces", FindPlaces) { Lines = LinesAroundPlace * 2 + 1 });
        string[] closed = [.. _recentPlaces.Select(static place => place.Path).Distinct(StringComparer.OrdinalIgnoreCase).Where(path => TabOf(path) is null)];
        if (closed.Length == 0) return;
        var limits = _options.SearchLimits;
        InBackground(() => closed.Select(path => (Path: path, Text: WorkspaceTextSearch.ReadText(path, limits))).Where(static file => file.Text is not null)
            .ToDictionary(static file => file.Path, static file => file.Text!.Split('\n'), StringComparer.OrdinalIgnoreCase), read =>
        {
            _placeLines = read;
            RefreshQuickItems();
        }, stop: _workspaceStop.Token);
    }

    private List<QuickItem> FindPlaces(string query)
    {
        var items = new List<QuickItem>();
        // The last one is where the caret is.
        for (var index = _recentPlaces.Count - 2; index >= 0; index--)
        {
            var place = _recentPlaces[index];
            var name = Path.GetFileName(place.Path);
            var lines = new string[LinesAroundPlace * 2 + 1];
            for (var line = 0; line < lines.Length; line++) lines[line] = LineOf(place.Path, place.Line - 1 - LinesAroundPlace + line);
            Outdent(lines);
            if (query.Length > 0 && NameMatch.Of(name, query) >= NameRank.InOrder && !Array.Exists(lines, line => line.Contains(query, StringComparison.CurrentCultureIgnoreCase))) continue;
            items.Add(new QuickItem($"place:{place.Path}:{place.Line}", _data.IconOf(name).Icon, $"{name}:{place.Line}", ShownFolderOf(place.Path),
                () => NavigateTo(new SourceLocation(place.Path, place.Line, place.Column)), place.IsEdited ? Word("quick.edited") : string.Empty) { Lines = lines, LineMeant = LinesAroundPlace });
        }

        return items;
    }

    private string LineOf(string path, int line)
    {
        if (line < 0) return string.Empty;
        if (TabOf(path) is not { Document.Buffer: var buffer }) return _placeLines.GetValueOrDefault(path)?.ElementAtOrDefault(line) ?? string.Empty;
        return line >= buffer.LineCount ? string.Empty : buffer.TextIn(buffer.LineStart(line), Math.Min(LongestShownLine, buffer.LineEnd(line) - buffer.LineStart(line)));
    }

    private const int LongestShownLine = 200;

    /// <summary>Takes away the spaces that all of the lines start with.</summary>
    private static void Outdent(string[] lines)
    {
        var least = lines.Where(static line => !string.IsNullOrWhiteSpace(line)).Select(static line => line.Length - line.AsSpan().TrimStart().Length).DefaultIfEmpty().Min();
        for (var index = 0; index < lines.Length; index++) lines[index] = lines[index].Length > least ? lines[index][least..] : string.Empty;
    }
}
