// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.EditorCore.Languages;
using Fluxion.Code.Tooling.Client;
using Fluxion.Code.Workbench.Configuration;
using Fluxion.Code.Workbench.Workspace;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

public sealed partial class Workbench
{
    private const string ExplorerView = "view.explorer", SearchView = "view.search", OutlineView = "view.outline", ChangesView = "view.changes";
    private const string SideViewMenu = "sideView";
    private static readonly string[] SideViews = [ExplorerView, SearchView, ChangesView, OutlineView];
    private readonly SideBar _firstBar = new(isSecond: false), _secondBar = new(isSecond: true);
    /// <summary>The views that are in the second side bar. All others are in the first one.</summary>
    private readonly HashSet<string> _secondViews = [];

    /// <summary>A side bar shows one of its views: the first beside the buttons for them, the second at the other end of the window.</summary>
    private sealed class SideBar(bool isSecond)
    {
        public bool IsSecond => isSecond;
        public string Pane { get; } = isSecond ? "second-pane" : "project-pane";
        public string Splitter { get; } = isSecond ? "second-splitter" : "side-splitter";
        /// <summary>The view in it, or null where all are in the other one.</summary>
        public string? View { get; set; }
        public bool IsShown { get; set; }
        public float Width { get; set; }
    }

    private SideBar BarOf(string view) => _secondViews.Contains(view) ? _secondBar : _firstBar;
    private bool IsViewShown(string view) => BarOf(view) is { IsShown: true } bar && bar.View == view;

    /// <summary>What a command moves: the view its menu was opened on, else the one in the first side bar.</summary>
    private string? TargetView => _contextMenu is { Name: SideViewMenu } menu ? menu.Path : _firstBar.View;

    private void AddSideBarCommands()
    {
        foreach (var view in SideViews) _commands.Add(view, () => ShowSideView(view), isOn: () => IsViewShown(view));
        _commands.Add("view.sideBar", () => ShowBar(_firstBar), () => _firstBar.View is not null, () => _firstBar.IsShown);
        _commands.Add("view.secondSideBar", () => ShowBar(_secondBar), () => _secondBar.View is not null, () => _secondBar.IsShown);
        _commands.Add("view.moveView", () => MoveView(TargetView!), () => TargetView is not null);
    }

    private void ShowBar(SideBar bar)
    {
        GoToMain();
        bar.IsShown = LeaveZen() || !bar.IsShown;
        if (bar.IsShown) RenewView(bar.View!);
    }

    private void ShowSideView(string view, bool toggles = true)
    {
        GoToMain();
        var bar = BarOf(view);
        bar.IsShown = LeaveZen() || !toggles || !bar.IsShown || bar.View != view;
        bar.View = view;
        if (!bar.IsShown) return;
        if (view == SearchView) _editor.Interface.SetFocus(_text[SearchField]);
        RenewView(view);
    }

    private void RenewView(string view)
    {
        if (view == OutlineView) RequestOutline();
        if (view == ChangesView) RefreshGit();
    }

    /// <summary>Has a view in the other side bar from now on, and shows it there.</summary>
    private void MoveView(string view)
    {
        var from = BarOf(view);
        if (!_secondViews.Remove(view)) _secondViews.Add(view);
        if (from.View == view) from.View = FirstOf(from);
        if (from.View is null) from.IsShown = false;
        else if (from.IsShown) RenewView(from.View);
        ShowSideView(view, toggles: false);
    }

    private string? FirstOf(SideBar bar) => Array.Find(SideViews, view => BarOf(view) == bar);

    private void RestoreSideBars(SavedLayout session)
    {
        _secondViews.Clear();
        _secondViews.UnionWith(session.SecondViews ?? _layout.SecondSideBar);
        Restore(_firstBar, session.SideView, session.SideBarShown, session.SideWidth);
        Restore(_secondBar, session.SecondView, session.SecondBarShown, session.SecondWidth);

        void Restore(SideBar bar, string? view, bool isShown, float? width)
        {
            bar.View = SideViews.Contains(view) && BarOf(view!) == bar ? view : FirstOf(bar);
            (bar.IsShown, bar.Width) = (isShown && bar.View is not null, width ?? _metrics.SideWidth);
        }
    }

    private void DrawActivityBar(Ui ui)
    {
        ui.Open(new Declaration
        {
            Width = Sizing.Fixed(_metrics.ActivityWidth), Height = Sizing.Grow(), Direction = Direction.TopToBottom, AlignX = AlignX.CenterX,
            Gap = ui.Sizes.Tight,
        });
        foreach (var command in _layout.ActivityBar.Top) DrawActivity(ui, command);
        ui.Empty(new Declaration { Height = Sizing.Grow() });
        foreach (var command in _layout.ActivityBar.Bottom) DrawActivity(ui, command);
        ui.Close();
    }

    private void DrawActivity(Ui ui, string command) =>
        CommandButton(ui, "activity", command, _metrics.ActivityButton, _metrics.ActivityIcon, showsState: true,
            color: _commands.Find(command)!.IsOn ? ui.Ink(Inks.Accent) : null);

    private void DrawSideBar(Ui ui, SideBar bar)
    {
        var other = bar.IsSecond ? _firstBar : _secondBar;
        var most = Math.Min(_metrics.SideMaximumWidth, _width - _metrics.ActivityWidth - _metrics.EditorMinimumWidth - (other.IsShown ? other.Width : 0));
        var width = bar.Width = Math.Clamp(bar.Width, _metrics.SideMinimumWidth, Math.Max(_metrics.SideMinimumWidth, most));
        if (bar.IsSecond) DrawSplitter(ui, bar.Splitter, ref width, _metrics.SideMinimumWidth, most, vertical: false, grows: -1);
        BeginPane(ui, bar.Pane, Sizing.Fixed(width), Sizing.Grow());
        switch (bar.View)
        {
            case SearchView: DrawSearchView(ui); break;
            case OutlineView: DrawOutline(ui); break;
            case ChangesView: DrawChangesView(ui); break;
            default: DrawExplorer(ui); break;
        }

        ui.Close();
        ui.Close();
        if (!bar.IsSecond) DrawSplitter(ui, bar.Splitter, ref width, _metrics.SideMinimumWidth, most, vertical: false, grows: 1);
        bar.Width = width;
    }

    /// <summary>Begins the row above a view: its tab, and room for its buttons.</summary>
    private void BeginViewHeader(Ui ui, string view)
    {
        BeginTabRow(ui);
        BeginTab(ui, _text.Id("view-tab", view), isShown: true, isActive: true);
        DrawIcon(ui, _layout.Icons[view], Inks.DimText);
        Say(ui, Word(view), Inks.Text);
        ui.Close();
        ui.Empty(new Declaration { Width = Sizing.Grow() });
    }

    /// <summary>Ends the row above a view and begins its card. The second side bar has no button beside it, so it is put away with one here.</summary>
    private void EndViewHeader(Ui ui, string view)
    {
        if (BarOf(view).IsSecond && IconButton(ui, _text["second-hide"], "close", Word("side.hide"))) Later(() => _secondBar.IsShown = false);
        ui.Close();
        BeginCard(ui, joinsTab: true, padding: ui.Sizes.Normal);
    }

    /// <summary>The place of a row of tabs with a card below it. Close it after the card.</summary>
    private void BeginPane(Ui ui, string id, Sizing width, Sizing height) =>
        ui.Open(new Declaration { Id = _text.Of(id), Width = width, Height = height, Direction = Direction.TopToBottom });

    private void DrawExplorer(Ui ui)
    {
        BeginViewHeader(ui, ExplorerView);
        if (_tree is not null)
        {
            if (_workspaceProject is not null) CommandButton(ui, "explorer", "explorer.solution", showsState: true);
            CommandButton(ui, "explorer", "explorer.filter");
            CommandButton(ui, "explorer", "explorer.newFile");
            CommandButton(ui, "explorer", "explorer.refresh");
            CommandButton(ui, "explorer", "explorer.collapse");
        }

        EndViewHeader(ui, ExplorerView);
        DrawFilter(ui);
        if (_tree is null) DrawEmpty(ui, "folder", "explorer.closed", "welcome.hint");
        else if (IsFiltered && (ShowsSolution ? _foundNodes?.Count : _foundFiles?.Count) == 0) DrawEmpty(ui, "search", "search.none", "explorer.filterNone");
        else if (ShowsSolution)
        {
            if (ShownNodes is { } nodes) DrawSolution(ui, nodes);
            else DrawEmpty(ui, "solution", "explorer.loading", "explorer.loadingHint");
        }
        else if (_tree.Root.Error is { } error) ui.Message(_text[error], Tones.Warning);
        else if (_tree.VisibleNodes.Count == 0 && _tree.Root.IsLoaded) DrawEmpty(ui, "folder", "explorer.empty", "explorer.emptyHint");
        else DrawTree(ui, ShownFiles!);
    }

    private void DrawTree(Ui ui, WorkspaceTree tree)
    {
        var active = ActiveTab?.Document.Path;
        ui.VirtualList("workspace-tree-list"u8, (uint)tree.VisibleNodes.Count, ui.Sizes.TreeRow, out var first, out var end);
        for (var index = (int)first; index < end; index++)
        {
            var (node, depth) = tree.VisibleNodes[index];
            var expanded = node.IsExpanded;
            var (icon, color) = node.IsDirectory ? (expanded ? "folderOpen" : "folder", ui.Ink(Inks.DimText)) : FileIcon(ui, node.Name);
            var happened = ui.TreeNode(node.IdBytes, node.NameBytes, ref expanded, new TreeOptions
            {
                Depth = depth, HasChildren = node.HasChildren, Guides = true, Icon = IconOf(icon), IconColor = color,
                Selected = string.Equals(active, node.Path, StringComparison.OrdinalIgnoreCase),
            });
            if (happened == 0) continue;
            // A file that others are under opens by its name, and them by its arrow.
            if (node.IsDirectory || (happened & NodeFlags.Clicked) == 0) LaterToggle(node);
            // One click reads it, two open it as what it is.
            else if ((happened & NodeFlags.Double) != 0 && ProjectTarget.IsSupported(node.Path)) LaterOpenWorkspace(node.Path);
            else LaterOpenClicked(node.Path, happened);
        }

        ui.VirtualListEnd();
    }

    private void LaterToggle(WorkspaceNode node) => Later(() => ToggleFolder(node));

    private (string Icon, Color Color) FileIcon(Ui ui, string name)
    {
        var language = _data.LanguageOf(name);
        var color = language?.IconColor is { } known ? _theme.CodeColors[known] : ui.Ink(Inks.DimText);
        return (language?.Icon ?? "file", color);
    }

    private void DrawOutline(Ui ui)
    {
        BeginViewHeader(ui, OutlineView);
        EndViewHeader(ui, OutlineView);
        if (_outline.Length == 0)
        {
            DrawEmpty(ui, "outline", "outline.empty", "outline.emptyHint");
            return;
        }

        ui.VirtualList("outline-list"u8, (uint)_outline.Length, _metrics.RowHeight, out var first, out var end);
        for (var index = (int)first; index < end; index++)
        {
            var symbol = _outline[index];
            var id = _text.Row("outline", index);
            BeginRow(ui, id);
            Say(ui, symbol.Kind, SymbolColor(symbol.Kind), size: ui.Sizes.SmallerSize);
            SayFitting(ui, symbol.Name, ui.Ink(Inks.Text));
            if (EndControl(ui, id)) LaterGo(symbol.Location);
        }

        ui.VirtualListEnd();
    }

    private Color SymbolColor(string kind) => _theme.CodeColors[_data.Syntax.GetValueOrDefault(kind) ?? _data.Syntax["Type"]];
}
