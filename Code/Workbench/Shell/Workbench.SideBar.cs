// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.EditorCore.Languages;
using Fluxion.Code.Workbench.Workspace;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

public sealed partial class Workbench
{
    private const string ExplorerView = "view.explorer", SearchView = "view.search", OutlineView = "view.outline", ChangesView = "view.changes";
    private string _sideView = ExplorerView;
    private bool _sideBarShown = true;
    private float _sideWidth;
    private bool _showsProjects;

    private void ShowSideView(string view, bool toggles = true)
    {
        _sideBarShown = !toggles || !_sideBarShown || _sideView != view;
        _sideView = view;
        if (_sideBarShown && view == SearchView) _editor.Interface.SetFocus(_text[SearchField]);
        if (_sideBarShown && view == OutlineView) RequestOutline();
        if (_sideBarShown && view == ChangesView) RefreshGit();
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
            color: _commands.Find(command)!.IsOn ? ui.Ink(Inks.Text) : null);

    private void DrawSideBar(Ui ui)
    {
        var most = Math.Min(_metrics.SideMaximumWidth, _width - _metrics.ActivityWidth - _metrics.EditorMinimumWidth);
        _sideWidth = Math.Clamp(_sideWidth, _metrics.SideMinimumWidth, Math.Max(_metrics.SideMinimumWidth, most));
        BeginPane(ui, "project-pane", Sizing.Fixed(_sideWidth), Sizing.Grow());
        switch (_sideView)
        {
            case SearchView: DrawSearchView(ui); break;
            case OutlineView: DrawOutline(ui); break;
            case ChangesView: DrawChangesView(ui); break;
            default: DrawExplorer(ui); break;
        }

        ui.Close();
        DrawSplitter(ui, "side-splitter", ref _sideWidth, _metrics.SideMinimumWidth, most, vertical: false, grows: 1);
    }

    private void BeginPane(Ui ui, string id, Sizing width, Sizing height) => ui.Open(new Declaration
    {
        Id = _text.Of(id), Width = width, Height = height, Direction = Direction.TopToBottom, Padding = Padding.All(ui.Sizes.Tight),
        BackgroundColor = ui.Ink(Inks.Panel), CornerRadius = Corners.All(_metrics.PanelRadius),
    });

    private void DrawExplorer(Ui ui)
    {
        BeginHeader(ui, _tree?.Root.Name ?? Word("view.explorer"));
        if (_tree is not null)
        {
            if (_projects.Length > 0 && IconButton(ui, _text["explorer-view"], "project", Word(_showsProjects ? "explorer.files" : "explorer.projects"), _showsProjects))
                _showsProjects = !_showsProjects;
            CommandButton(ui, "explorer", "explorer.newFile");
            CommandButton(ui, "explorer", "explorer.refresh");
            CommandButton(ui, "explorer", "explorer.collapse");
        }

        ui.Close();
        if (_tree is null) DrawEmpty(ui, "folder", "explorer.closed", "welcome.hint");
        else if (_showsProjects && _projects.Length > 0) DrawProjects(ui);
        else if (_tree.Root.Error is { } error) ui.Message(_text[error], Tones.Warning);
        else if (_tree.VisibleNodes.Count == 0 && _tree.Root.IsLoaded) DrawEmpty(ui, "folder", "explorer.empty", "explorer.emptyHint");
        else DrawTree(ui, _tree);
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
                Depth = depth, HasChildren = node.HasChildren, Guides = true, Icon = _icons[icon], IconColor = color,
                Selected = string.Equals(active, node.Path, StringComparison.OrdinalIgnoreCase),
            });
            if (happened == 0) continue;
            if (node.IsDirectory) LaterToggle(node);
            else if ((happened & NodeFlags.Clicked) != 0) LaterOpen(node.Path);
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

    private void DrawProjects(Ui ui)
    {
        ui.VirtualList("evaluated-projects"u8, (uint)_projectRows.Length, _metrics.RowHeight, out var first, out var end);
        for (var index = (int)first; index < end; index++)
        {
            var row = _projectRows[index];
            var id = _text[row.Id];
            var isSelected = row.File is not null && string.Equals(ActiveTab?.Document.Path, row.File, StringComparison.OrdinalIgnoreCase);
            BeginRow(ui, id, isSelected, inset: (ushort)(ui.Sizes.Loose + row.Depth * _metrics.FoldWidth));
            var (icon, color) = row.File is null ? ("project", ui.Ink(Inks.DimText)) : FileIcon(ui, Path.GetFileName(row.File));
            DrawIcon(ui, icon, _metrics.ToolIcon, color);
            Say(ui, row.Label, strong: row.Depth == 0);
            if (row.Detail.Length > 0) Say(ui, row.Detail, Inks.DimText);
            if (EndControl(ui, id) && row.File is { } file) LaterOpen(file);
        }

        ui.VirtualListEnd();
    }

    private void DrawOutline(Ui ui)
    {
        BeginHeader(ui, Word("view.outline"));
        ui.Close();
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
