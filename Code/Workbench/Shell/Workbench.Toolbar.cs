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
        DrawGroup(ui, _layout.Toolbar.Left, AlignX.Left);
        DrawGroup(ui, _layout.Toolbar.Right, AlignX.Right);
        ui.Close();
    }

    /// <param name="buttons">Those of the window, where it ends with them.</param>
    private void DrawGroup(Ui ui, string[] parts, int align, string[]? buttons = null)
    {
        ui.Open(new Declaration
        {
            Width = Sizing.Grow(), Height = Sizing.Grow(), Gap = ui.Sizes.Tight, AlignX = (byte)align, AlignY = AlignY.CenterY,
        });
        foreach (var part in parts) DrawToolbarPart(ui, part);
        if (buttons is not null)
        {
            ui.Open(new Declaration { Height = Sizing.Grow() });
            foreach (var button in buttons) DrawWindowButton(ui, button);
            ui.Close();
        }

        ui.Close();
    }

    private void DrawToolbarPart(Ui ui, string part)
    {
        var isWide = _width >= _metrics.WideToolbar;
        switch (part)
        {
            case "divider": ui.BarDivider(); break;
            case "logo": DrawLogo(ui, "title-picture", ui.Sizes.TitleSize); break;
            case MainMenu: DrawMenuBar(ui); break;
            // Where there is little room, the open menus have it.
            case "run" or "search" or "title" when _menu == MainMenu && !HasRoomForMenus: break;
            case "run":
                if (_workspaceProject is not null) DrawRunButton(ui);
                break;
            case "title": Say(ui, _here.Heading, Inks.DimText); break;
            case ProjectMenu:
                if (TextButton(ui, ProjectMenu, null, _tree is null ? Word("app.title") : _workspaceName, Word("file.openSolution"), strong: true, opens: true, on: _menu == ProjectMenu))
                    ToggleMenu(ProjectMenu);
                break;
            // Its place goes to the branch while there is nothing to close.
            case CloseWorkspaceCommand when _tree is null: break;
            case "branch" when isWide && _branch is not null: DrawBranch(ui); break;
            case "search": DrawSearchBox(ui); break;
            case "target" when isWide && _projects.Length > 0:
                if (TextButton(ui, part, "project", StartName ?? Word("toolbar.noTarget"), Word("build.startup"), opens: true)) Later(PickStartupProject);
                break;
            case "configuration" when _width >= _metrics.NarrowToolbar && _workspaceProject is not null:
                if (TextButton(ui, part, null, _configurationText.Of(Configuration, _locale, static (_, configuration) => TextOf(configuration)), Word("build.configuration"), opens: true)) Later(PickConfiguration);
                break;
            default:
                if (_commands.Find(part) is { IsShown: true }) CommandButton(ui, "tool", part, color: TintOf(ui, part));
                break;
        }
    }

    private bool TextButton(Ui ui, string name, string? icon, string text, string tip, bool strong = false, bool opens = false, bool on = false)
    {
        var id = _text.Id("tool", name);
        BeginControl(ui, id, Sizing.Fit(), ButtonHeight, on, inset: ui.Sizes.Normal);
        if (icon is not null) DrawIcon(ui, icon);
        Say(ui, text, strong: strong);
        if (opens) DrawIcon(ui, "chevronDown", ui.Sizes.SmallestSize, ui.Ink(Inks.DimText));
        return EndControl(ui, id, tip: tip);
    }

    private void DrawBranch(Ui ui)
    {
        var id = _text.Id("tool", "branch");
        BeginControl(ui, id, Sizing.Fit(), ButtonHeight, inset: ui.Sizes.Tight);
        DrawIcon(ui, "branch", ui.Sizes.SmallSize, ui.Ink(Inks.DimText));
        Say(ui, _branch!, Inks.DimText);
        if (EndControl(ui, id, tip: TipOf(ChangesView))) LaterRun(ChangesView);
    }

    private void DrawSearchBox(Ui ui)
    {
        var id = _text.Id("tool", "search");
        var width = Math.Min(_metrics.SearchWidth, _width * _metrics.SearchShare);
        BeginControl(ui, id, Sizing.Fixed(width), ButtonHeight, look: Look.Tile, inset: ui.Sizes.Loose, align: AlignX.Left);
        DrawIcon(ui, "search", ui.Sizes.SmallSize, ui.Ink(Inks.DimText));
        SayFitting(ui, Word("toolbar.search"), ui.Ink(Inks.DimText));
        Say(ui, KeysOf("go.everywhere"), Inks.DisabledText, size: ui.Sizes.SmallerSize);
        if (EndControl(ui, id)) Later(() => OpenQuickPick(EveryKind));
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
                if (ui.Entry(_text.Id("recent", path), _text[WorkspaceTree.NameOf(path)], new EntryOptions { Icon = IconOf(IconOfWorkspace(path)), Keys = _text.Of(ShortFolderOf(path)) }))
                    LaterOpenWorkspace(path);
        }
        else DrawEntries(ui, id, _menuPart.Items);

        ui.Close();
    }

    private void DrawEntries(Ui ui, byte[] place, string[] items)
    {
        // A line only stands between entries, whichever of them there are.
        var (hasEntry, needsLine) = (false, false);
        foreach (var item in items)
        {
            if (item == WorkbenchLayout.Separator)
            {
                needsLine = hasEntry;
                continue;
            }

            var command = _commands.Find(item)!;
            if (!command.IsShown) continue;
            if (needsLine) ui.Separator();
            (hasEntry, needsLine) = (true, false);
            var icon = _layout.Icons.TryGetValue(item, out var name) ? IconOf(name) : (ushort)0;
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
