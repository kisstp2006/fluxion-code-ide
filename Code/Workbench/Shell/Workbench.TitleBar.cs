// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.Workbench.Configuration;
using Fluxion.Platform;
using Fluxion.RendererCore.UI;
using Event = Fluxion.Platform.Event;

namespace Fluxion.Code.Workbench.Shell;

/// <summary>The title of each window, which the program draws itself: the system moves the window by what is free of it.</summary>
public sealed partial class Workbench
{
    private const string MinimizeCommand = "window.minimize", MaximizeCommand = "window.maximize", CloseCommand = "window.close";
    private const string RunCommand = "build.run", StopCommand = "build.stop";

    /// <summary>Whether what is drawn now is in a title, where the buttons are lower and the system has to know of them.</summary>
    private bool _drawsTitle;

    private float ButtonHeight => _drawsTitle ? _metrics.TitleButton : _metrics.ToolButton;

    private void AddTitleCommands()
    {
        _commands.Add(MinimizeCommand, () => _window.Iconify());
        _commands.Add(MaximizeCommand, () => { if (_window.IsMaximized) _window.Restore(); else _window.Maximize(); }, isOn: () => _window.IsMaximized);
        _commands.Add(CloseCommand, () => RequestClose(_here));
    }

    private void RequestClose(EditorWindow window)
    {
        if (window == _main) RequestExit();
        else CloseTabs([.. window.Sides.SelectMany(static side => side.Tabs, static (side, tab) => (side, tab))]);
    }

    /// <summary>Has the system and a window's title answer each other.</summary>
    private void ConnectFrame(EditorWindow window)
    {
        window.Frame.PartAt = (x, y) => PartOf(window, x, y);
        // Outside the window nothing is under the pointer.
        window.Frame.PointerMoved = at =>
        {
            if (at is not null || !_leftButtonDown) Handle(new Event { Kind = EventKind.Cursor, Window = window.Window.Id, Cursor = new CursorData { X = at?.X ?? -1, Y = at?.Y ?? -1 } });
        };
        window.Frame.SizeChanged = () =>
        {
            var (width, height) = window.Window.FramebufferSize;
            if (width == 0 || height == 0) return;
            window.Graphics.Resize(width, height);
            DrawInBetween();
        };
    }

    private WindowPart PartOf(EditorWindow window, int x, int y)
    {
        // What is open over the window is closed by a press anywhere beside it.
        if (y >= _metrics.TitleHeight * window.Scale || window == _typed && (_menu ?? _contextMenu?.Name) is not null || _quick is not null) return WindowPart.Content;
        foreach (var control in window.TitleControls)
            if (window.View.Interface.BoxOf(control, out var box) && x >= box.X && x < box.X + box.Width && y >= box.Y && y < box.Y + box.Height)
                return control == _text.Id("window", MaximizeCommand) ? WindowPart.MaximizeButton : WindowPart.Content;
        return WindowPart.Title;
    }

    private void DrawTitleBar(Ui ui, TitleBarLayout parts)
    {
        _drawsTitle = true;
        _here.TitleControls.Clear();
        ui.Open(new Declaration
        {
            Width = Sizing.Grow(), Height = Sizing.Fixed(_metrics.TitleHeight), Padding = new Padding { Left = ui.Sizes.Loose }, Gap = ui.Sizes.Loose, AlignY = AlignY.CenterY,
        });
        DrawGroup(ui, parts.Left, AlignX.Left);
        foreach (var part in parts.Center) DrawToolbarPart(ui, part);
        DrawGroup(ui, parts.Right, AlignX.Right, _layout.WindowButtons);
        ui.Close();
        _drawsTitle = false;
    }

    private void DrawWindowButton(Ui ui, string command)
    {
        var id = _text.Id("window", command);
        _here.TitleControls.Add(id);
        var isOver = ui.IsPointerOver(id);
        var look = (byte)(isOver && command == CloseCommand ? Look.Danger : Look.Ghost);
        var state = Ui.StateOf(true, isOver, ui.IsElementPressed(id), false, false);
        ui.Open(ui.Dress(new Declaration
        {
            Id = Str.Of(id), Width = Sizing.Fixed(_metrics.WindowButton), Height = Sizing.Grow(), AlignX = AlignX.CenterX, AlignY = AlignY.CenterY, PreserveFocus = true,
        }, look, state) with { CornerRadius = default });
        DrawIcon(ui, command == MaximizeCommand && _window.IsMaximized ? "restore" : _layout.Icons[command], ui.Sizes.SmallSize, ui.LookText(look, state));
        if (EndControl(ui, id)) LaterRun(command);
    }

    /// <summary>The menus side by side, or where there is no room for them a button that brings them.</summary>
    private void DrawMenuBar(Ui ui)
    {
        var (isOpen, hasRoom) = (_menu == MainMenu, HasRoomForMenus);
        ui.Open(new Declaration { Id = Str.Of(_text["menu-bar"]), Height = Sizing.Grow(), Gap = ui.Sizes.Hair, AlignY = AlignY.CenterY });
        if (!hasRoom && IconButton(ui, _text.Id("tool", MainMenu), "menu", Word("toolbar.menu"), isOpen, side: ButtonHeight)) ToggleMenu(MainMenu);
        if (hasRoom || isOpen)
            foreach (var part in _layout.MenuBar)
            {
                var id = _text.Id("menu", part.Id);
                // The pointer goes along the bar and each menu opens under it.
                if (isOpen && _menuPart != part && ui.IsPointerOver(id)) LaterShowMenu(part);
                BeginControl(ui, id, Sizing.Fit(), ButtonHeight, isOpen && _menuPart == part, inset: ui.Sizes.Normal);
                Say(ui, Word(_menuTitles[part.Id]));
                if (EndControl(ui, id)) LaterSwitchMenu(part);
            }

        ui.Close();
    }

    private bool HasRoomForMenus => _width >= _metrics.MenuBarWidth;

    private void LaterShowMenu(MenuLayout part) => Later(() => _menuPart = part);
    private void LaterSwitchMenu(MenuLayout part) => Later(() => (_menu, _menuPart) = (_menu == MainMenu && _menuPart == part ? null : MainMenu, part));

    /// <summary>Starts the program, and while something runs or is built it stops that.</summary>
    private void DrawRunButton(Ui ui)
    {
        var command = _commands.Find(StopCommand)!.IsEnabled ? StopCommand : RunCommand;
        var (id, isEnabled) = (_text.Id("tool", command), _commands.Find(command)!.IsEnabled);
        var state = BeginControl(ui, id, Sizing.Fit(), ButtonHeight, enabled: isEnabled, look: Look.Primary, inset: ui.Sizes.Loose);
        var color = ui.LookText(Look.Primary, state);
        DrawIcon(ui, _layout.Icons[command], ui.Sizes.SmallSize, color);
        Say(ui, Word(command), color, strong: true);
        if (EndControl(ui, id, isEnabled, TipOf(command))) LaterRun(command);
    }
}
