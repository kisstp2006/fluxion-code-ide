// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text;
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Code.Workbench.Configuration;

namespace Fluxion.Code.Workbench.Shell;

/// <summary>What was open when the program was last closed, and comes back with it.</summary>
public sealed partial class Workbench
{
    internal void RestoreLayout(SavedLayout session)
    {
        _redrawRequested = true;
        RestoreSideBars(session);
        _showsFiles = session.ExplorerShowsFiles;
        _panel = session.PanelView is { } panel && _layout.Panels.Contains(panel) ? panel : ProblemsPanel;
        (_panelShown, _panelEdge) = (session.PanelShown, session.PanelEdge);
        (_panelHeight, _panelWidth) = (session.PanelHeight ?? _metrics.PanelHeight, session.PanelWidth ?? _metrics.PanelWidth);
    }

    /// <summary>Opens the files of a session, each where it was. They are read in the background, and the window is there meanwhile.</summary>
    internal void RestoreFiles(Session session)
    {
        if (_tree is null || !_tree.Root.Path.Equals(session.Workspace, StringComparison.OrdinalIgnoreCase) || !_settings.IsOn("files.restoreSession")) return;
        var turn = _workspaceTurn;
        var paths = session.Windows.SelectMany(static window => window.Grid.Sides).SelectMany(static side => side.Files).Select(static file => file.Path)
            .Distinct(StringComparer.OrdinalIgnoreCase).Where(path => TabOf(path) is null).ToArray();
        InBackground(() => paths.Select(TryOpen).OfType<EditorDocument>().ToArray(), opened =>
        {
            if (turn != _workspaceTurn) return;
            foreach (var document in opened)
            {
                if (TabOf(document.Path) is not null) continue;
                _tabs.Add(MakeFile(document));
                SettleBookmarks(_tabs[^1]);
            }

            Restore(session);
        });

        static EditorDocument? TryOpen(string path)
        {
            try { return File.Exists(path) ? EditorDocument.Open(path) : null; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or DecoderFallbackException) { return null; }
        }
    }

    private void Restore(Session session)
    {
        // Who opened something meanwhile goes on with that.
        var isInUse = _typed.Side.Front is not null;
        for (var index = 0; index < session.Windows.Length; index++)
        {
            var saved = session.Windows[index];
            if (index > 0 && !saved.Grid.Sides.Any(side => side.Files.Any(file => TabOf(file.Path) is not null))) continue;
            if ((index == 0 ? _main : OpenWindow(saved.Bounds ?? new SavedBounds(0, 0, _metrics.WindowWidth, _metrics.WindowHeight, false))) is not { } window) continue;
            var places = RestoreSides(window, saved.Grid);
            var active = places.ElementAtOrDefault(saved.ActiveSide);
            foreach (var side in window.Sides.Where(static side => side.Tabs.Count == 0).ToArray()) RemoveSide(side);
            if (active is { Tabs.Count: > 0 } && window != _typed) (window.Side, window.View.Code) = (active, active.Code);
            if (index == session.ActiveWindow && active is { Tabs.Count: > 0 } && !isInUse) GoTo(active);
        }

        FrontChanged();
    }

    /// <summary>Divides a window as it was, and gives each side its files.</summary>
    /// <returns>The sides in the order they were saved in.</returns>
    private List<EditorSide> RestoreSides(EditorWindow window, SavedSplit saved)
    {
        var places = new List<EditorSide>();
        if (window.Sides.Count > 1) places.AddRange(window.Sides);
        else
        {
            var first = window.Side;
            window.Sides.Clear();
            // The side that is there already is the first one.
            if (SplitGrid<EditorSide>.Of(saved, _ =>
                {
                    var side = window.Sides.Count == 0 ? first : MakeSide(window);
                    window.Sides.Add(side);
                    return side;
                }) is { } grid) window.Grid = grid;
            window.ListSides();
            places.AddRange(window.Sides);
        }

        foreach (var (side, held) in places.Zip(saved.Sides))
        {
            foreach (var file in held.Files)
            {
                if (TabOf(file.Path) is not { } known || side.Tabs.Exists(tab => tab.File == known)) continue;
                side.Add(new SideTab(side, known) { IsPinned = file.IsPinned, IsPreview = file.IsPreview, Rendered = file.IsRendered && known.Language is { HasPreview: true } ? new MarkdownView() : null }, side.Tabs.Count);
                side.Code.Place(known.Document, known.Document.OffsetAt(file.Line, file.Column));
            }

            if (side.Front is null && side.Tabs.Count > 0) SetFront(side, side.Tabs.Find(tab => tab.File!.Document.Path.Equals(held.Active, StringComparison.OrdinalIgnoreCase)) ?? side.Tabs[0]);
        }

        return places;
    }

    internal void SaveSession()
    {
        foreach (var window in _windows) KeepBounds(window);
        SaveBookmarks();
        try
        {
            SessionNow().Save(_data);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Log("note.failed", error.Message);
        }
    }

    /// <summary>What the next start is to have.</summary>
    private Session SessionNow()
    {
        return _session with
        {
            Workspace = _tree?.Root.Path, Project = _workspaceProject, ExplorerShowsFiles = _showsFiles,
            SideView = _firstBar.View, SideBarShown = _firstBar.IsShown, SideWidth = _firstBar.Width,
            SecondViews = [.. SideViews.Where(_secondViews.Contains)], SecondView = _secondBar.View, SecondBarShown = _secondBar.IsShown, SecondWidth = _secondBar.Width,
            PanelView = _panel, PanelShown = _panelShown, PanelEdge = _panelEdge, PanelHeight = _panelHeight, PanelWidth = _panelWidth,
            Windows = [.. _windows.Select(window => new SavedWindow { Bounds = window.Bounds, ActiveSide = window.Sides.IndexOf(window.Side), Grid = window.Grid.Keep(Keep) })],
            ActiveWindow = _windows.IndexOf(_typed),
        };

        static SavedSide Keep(EditorSide side) => new()
        {
            Active = side.FileTab?.File!.Document.Path,
            Files = [.. side.Tabs.Where(static tab => tab.File is { Document: { IsReadOnly: false, IsUntitled: false } }).Select(tab =>
            {
                var document = tab.File!.Document;
                var (line, column) = document.PositionAt(side.Code.CaretIn(document));
                return new OpenFile(document.Path, line, column) { IsPinned = tab.IsPinned, IsPreview = tab.IsPreview, IsRendered = tab.Rendered is not null };
            })],
        };
    }
}
