// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Numerics;
using Fluxion.Code.Workbench.Configuration;
using Fluxion.Code.Workbench.Workspace;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

public sealed partial class Workbench
{
    private const string MainMenu = "menu", ProjectMenu = "project";
    private string? _menu;
    private MenuLayout _menuPart;
    private readonly Dictionary<string, string> _menuTitles;
    private (string Name, Vector2 At, string? Path, (EditorSide Side, SideTab Tab)? Tab)? _contextMenu;
    private string? _branch;

    private void DrawToolbar(Ui ui)
    {
        ui.Open(new Declaration
        {
            Width = Sizing.Grow(), Height = Sizing.Fixed(_metrics.ToolbarHeight), Padding = Padding.Xy(ui.Sizes.Normal, 0), Gap = ui.Sizes.Normal,
            AlignY = AlignY.CenterY,
        });
        if (_menu == MainMenu) DrawMenuBar(ui);
        else DrawGroup(ui, _layout.Toolbar.Left, AlignX.Left);
        foreach (var part in _layout.Toolbar.Center) DrawToolbarPart(ui, part);
        DrawGroup(ui, _layout.Toolbar.Right, AlignX.Right);
        ui.Close();
    }

    private void DrawGroup(Ui ui, string[] parts, int align)
    {
        ui.Open(new Declaration
        {
            Width = Sizing.Grow(), Height = Sizing.Grow(), Gap = ui.Sizes.Tight, AlignX = (byte)align, AlignY = AlignY.CenterY,
        });
        foreach (var part in parts) DrawToolbarPart(ui, part);
        ui.Close();
    }

    /// <summary>The menus side by side, in place of the toolbar's left part while one is open.</summary>
    private void DrawMenuBar(Ui ui)
    {
        ui.Open(new Declaration { Id = Str.Of(_text["menu-bar"]), Width = Sizing.Grow(), Height = Sizing.Grow(), Gap = ui.Sizes.Hair, AlignY = AlignY.CenterY });
        DrawToolbarPart(ui, MainMenu);
        foreach (var part in _layout.MenuBar)
        {
            var id = _text.Id("menu", part.Id);
            // The pointer goes along the bar and each menu opens under it.
            if (ui.IsPointerOver(id) && _menuPart != part) LaterShowMenu(part);
            BeginControl(ui, id, Sizing.Fit(), _metrics.ToolButton, _menuPart == part, inset: ui.Sizes.Loose);
            Say(ui, Word(_menuTitles[part.Id]));
            EndControl(ui, id);
        }

        ui.Close();
    }

    private void LaterShowMenu(MenuLayout part) => Later(() => _menuPart = part);

    private void DrawToolbarPart(Ui ui, string part)
    {
        var isWide = _width >= _metrics.WideToolbar;
        switch (part)
        {
            case "divider": ui.BarDivider(); break;
            case MainMenu:
                if (IconButton(ui, _text.Id("tool", MainMenu), "menu", Word("toolbar.menu"), _menu == MainMenu)) ToggleMenu(MainMenu);
                break;
            case ProjectMenu:
                if (TextButton(ui, ProjectMenu, null, _tree is null ? Word("app.title") : _workspaceName, Word("file.openSolution"), strong: true, opens: true, on: _menu == ProjectMenu))
                    ToggleMenu(ProjectMenu);
                break;
            // Its place goes to the branch while there is nothing to close.
            case CloseWorkspaceCommand when _tree is null: break;
            case "branch" when isWide && _branch is not null: DrawBranch(ui); break;
            // Where there is little room, the open menus have it.
            case "search" when _menu != MainMenu || _width >= _metrics.MenuBarToolbar: DrawSearchBox(ui); break;
            case "target" when isWide && _projects.Length > 0:
                if (TextButton(ui, part, "project", StartupProject?.Name ?? Word("toolbar.noTarget"), Word("build.startup"), opens: true)) Later(PickStartupProject);
                break;
            case "configuration" when _width >= _metrics.NarrowToolbar && _workspaceProject is not null:
                if (TextButton(ui, part, null, _configurationText.Of(Configuration, _locale, static (_, configuration) => TextOf(configuration)), Word("build.configuration"), opens: true)) Later(PickConfiguration);
                break;
            default:
                if (_commands.Find(part) is not null) CommandButton(ui, "tool", part, color: TintOf(ui, part));
                break;
        }
    }

    private bool TextButton(Ui ui, string name, string? icon, string text, string tip, bool strong = false, bool opens = false, bool on = false)
    {
        var id = _text.Id("tool", name);
        BeginControl(ui, id, Sizing.Fit(), _metrics.ToolButton, on, inset: ui.Sizes.Normal);
        if (icon is not null) DrawIcon(ui, icon);
        Say(ui, text, strong: strong);
        if (opens) DrawIcon(ui, "chevronDown", ui.Sizes.SmallestSize, ui.Ink(Inks.DimText));
        return EndControl(ui, id, tip: tip);
    }

    private void DrawBranch(Ui ui)
    {
        var id = _text.Id("tool", "branch");
        BeginControl(ui, id, Sizing.Fit(), _metrics.ToolButton, inset: ui.Sizes.Tight);
        DrawIcon(ui, "branch", ui.Sizes.SmallSize, ui.Ink(Inks.DimText));
        Say(ui, _branch!, Inks.DimText);
        if (EndControl(ui, id, tip: TipOf(ChangesView))) LaterRun(ChangesView);
    }

    private void DrawSearchBox(Ui ui)
    {
        var id = _text.Id("tool", "search");
        var width = Math.Min(_metrics.SearchWidth, _width / 3);
        BeginControl(ui, id, Sizing.Fixed(width), _metrics.ToolButton, look: Look.Well, inset: ui.Sizes.Loose, align: AlignX.Left);
        DrawIcon(ui, "search", ui.Sizes.SmallSize, ui.Ink(Inks.DimText));
        SayFitting(ui, Word("toolbar.search"), ui.Ink(Inks.DimText));
        Say(ui, KeysOf("go.file"), Inks.DisabledText, size: ui.Sizes.SmallerSize);
        if (EndControl(ui, id)) Later(() => OpenQuickPick(string.Empty));
    }

    private Color? TintOf(Ui ui, string command) => _layout.Tints.GetValueOrDefault(command) switch
    {
        "good" => ui.Ink(Inks.Good),
        "warning" => ui.Ink(Inks.Warning),
        "bad" => ui.Ink(Inks.Bad),
        "accent" => ui.Ink(Inks.Accent),
        _ => null,
    };

    private void ToggleMenu(string menu)
    {
        _menu = _menu == menu ? null : menu;
        _menuPart = _layout.MenuBar[0];
    }

    /// <param name="tab">The tab it is opened on, if it is on one.</param>
    private void OpenContextMenu(string name, string? path, (EditorSide Side, SideTab Tab)? tab = null)
    {
        _menu = null;
        _contextMenu = (name, _editor.Interface.PointerState().Position, path, tab);
        _redrawRequested = true;
    }

    /// <summary>What a command works on: the file a context menu was opened on, else the one being edited.</summary>
    private string? TargetPath => _contextMenu?.Path ?? ActiveTab?.Document.Path;

    /// <summary>The tab a command works on: the one its menu was opened on, else the one in front.</summary>
    private (EditorSide Side, SideTab Tab)? TargetTab => _contextMenu is { } menu ? menu.Tab : _typed.Side.Front is { } front ? (_typed.Side, front) : null;

    private void DrawMenus(Ui ui)
    {
        if (_menu is { } menu) DrawMenu(ui, menu);
        if (_contextMenu is not { } context) return;

        var id = _text["context-menu"];
        if (IsDismissed(ui, id, null)) Later(() => _contextMenu = null);
        ui.ContextMenu(id, context.At.X, context.At.Y, _metrics.MenuWidth);
        DrawEntries(ui, id, _layout.ContextMenus[context.Name]);
        ui.Close();
    }

    private void DrawMenu(Ui ui, string menu)
    {
        var id = _text["main-menu"];
        var button = menu == MainMenu ? _text.Id("menu", _menuPart.Id) : _text.Id("tool", menu);
        if (IsDismissed(ui, id, menu == MainMenu ? _text["menu-bar"] : button)) Later(() => _menu = null);
        ui.Popup(id, new PopupOptions { To = Str.Of(button), FromLeft = true, Width = Sizing.Fixed(_metrics.MenuWidth), ZIndex = Layer.Menu });
        if (menu == ProjectMenu)
        {
            DrawEntries(ui, id, _layout.ContextMenus["workspace"]);
            if (_session.RecentWorkspaces.Length > 0) ui.Separator();
            foreach (var path in _session.RecentWorkspaces)
                if (ui.Entry(_text.Id("recent", path), _text[WorkspaceTree.NameOf(path)], new EntryOptions { Icon = _icons[IconOfWorkspace(path)], Keys = _text.Of(ShortFolderOf(path)) }))
                    LaterOpenWorkspace(path);
        }
        else DrawEntries(ui, id, _menuPart.Items);

        ui.Close();
    }

    private void DrawEntries(Ui ui, byte[] place, string[] items)
    {
        foreach (var item in items)
        {
            if (item == WorkbenchLayout.Separator)
            {
                ui.Separator();
                continue;
            }

            var command = _commands.Find(item)!;
            var icon = _layout.Icons.TryGetValue(item, out var name) ? _icons[name] : (ushort)0;
            if (!ui.Entry(_text.Id("entry", item), _text[Word(item)], new EntryOptions
                {
                    Keys = _text.Of(KeysOf(item)), Icon = icon, IconRoom = true, Disabled = !command.IsEnabled, Danger = _layout.Tints.GetValueOrDefault(item) == "bad",
                })) continue;
            LaterRunFromMenu(item);
        }
    }

    private void LaterRunFromMenu(string command) => Later(() =>
    {
        _menu = null;
        _commands.TryRun(command);
        _contextMenu = null;
    });

    /// <summary>Whether a press went elsewhere. The button that opened it closes it by itself.</summary>
    private static bool IsDismissed(Ui ui, byte[] popup, byte[]? opener) => ui.PointerState().State == PointerState.PressedThisFrame &&
        !ui.IsPointerWithin(popup) && (opener is null || !ui.IsPointerWithin(opener));

    private static string ShortFolderOf(string path) => WorkspaceTree.NameOf(Path.GetDirectoryName(path) ?? path);
}
