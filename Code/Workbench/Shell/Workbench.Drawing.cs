// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.Tooling.Contracts;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

/// <summary>The few shapes that every part of the shell is made of.</summary>
public sealed partial class Workbench
{
    private const float Lit = 0.6f;
    private (byte[] Id, float Size, float At)? _dragged;

    private string Word(string id) => _locale[id];

    private void Say(Ui ui, string text, int ink = Inks.Text, bool strong = false, ushort size = 0, ushort font = 0) =>
        Say(ui, text, ui.Ink((byte)ink), strong, size, font);

    private void Say(Ui ui, string text, Color color, bool strong = false, ushort size = 0, ushort font = 0) => ui.Text(_text[text], new TextStyle
    {
        Color = color, FontSize = size > 0 ? size : ui.Sizes.SmallSize, Font = strong ? ui.Sizes.StrongFont : font, Wrap = WrapMode.None,
    });

    private void SayWrapped(Ui ui, string text, int ink = Inks.DimText, ushort font = 0) => ui.Text(_text[text], new TextStyle
    {
        Color = ui.Ink((byte)ink), FontSize = ui.Sizes.SmallSize, Font = font, Wrap = WrapMode.Words,
    });

    /// <summary>Words that give way: what does not fit is cut off.</summary>
    private void SayFitting(Ui ui, string text, Color color, ushort font = 0, bool strong = false)
    {
        ui.Open(new Declaration { Width = Sizing.Grow(), Clip = new Clip { Horizontal = true, NoDragScroll = true } });
        Say(ui, text, color, font: font, strong: strong);
        ui.Close();
    }

    /// <summary>The picture of a name, or none. One that is missing is told once: it is no reason to end the program.</summary>
    private ushort IconOf(string name)
    {
        if (_icons.TryGetValue(name, out var slot)) return slot;
        _missingIcons.Add(name);
        _icons[name] = 0;
        Log("note.noIcon", name);
        return 0;
    }

    private void DrawIcon(Ui ui, string name, float size, Color color) => ui.Icon(IconOf(name), size, color);
    private void DrawIcon(Ui ui, string name, int ink = Inks.DimText) => ui.Icon(IconOf(name), _metrics.ToolIcon, ui.Ink((byte)ink));

    private readonly Dictionary<int, string> _numberTexts = [];

    private string NumberText(int number) => _numberTexts.TryGetValue(number, out var text) ? text : _numberTexts[number] = number.ToString();

    // A closure is made where its variables are, hit or not: these keep them out of the loops that draw.
    private void LaterRun(string command) => Later(() => _commands.TryRun(command));
    private void LaterOpen(string path) => Later(() => RequestDocumentOpen(path));
    private void LaterOpenClicked(string path, int happened) => Later(() => OpenClicked(path, happened));
    private void LaterOpenWorkspace(string path) => Later(() => { _menu = null; RequestOpen(path); });
    private void LaterGo(SourceLocation location) => Later(() => NavigateTo(location));

    private static void Fill(Ui ui) => ui.Empty(new Declaration { Width = Sizing.Grow() });

    private static void Space(Ui ui, float width) => ui.Empty(new Declaration { Width = Sizing.Fixed(width) });

    /// <summary>A quiet control that shows its ground under the pointer. Close it with <see cref="EndControl"/>.</summary>
    private byte BeginControl(Ui ui, byte[] id, Sizing width, float height, bool on = false, bool enabled = true, int look = Look.Ghost,
        ushort inset = 0, int align = AlignX.CenterX)
    {
        if (_drawsTitle) _here.TitleControls.Add(id);
        var state = Ui.StateOf(enabled, ui.IsPointerOver(id), ui.IsElementPressed(id), on, false);
        ui.Open(ui.Dress(new Declaration
        {
            Id = Str.Of(id), Width = width, Height = Sizing.Fixed(height), Padding = Padding.Xy(inset, 0), Gap = ui.Sizes.Normal,
            AlignX = (byte)align, AlignY = AlignY.CenterY, PreserveFocus = true,
        }, (byte)look, state));
        return state;
    }

    /// <summary>Whether it was clicked. A tip shows while the pointer rests on it.</summary>
    private bool EndControl(Ui ui, byte[] id, bool enabled = true, string? tip = null)
    {
        if (tip is not null && _menu is null && _dialog is null && _quick is null && ui.IsPointerOver(id)) ui.Tooltip(_text[tip]);
        var hit = enabled && ui.JustReleased();
        ui.Close();
        return hit;
    }

    private bool IconButton(Ui ui, byte[] id, string icon, string tip, bool on = false, bool enabled = true, float side = 0, float iconSize = 0, Color? color = null)
    {
        side = side > 0 ? side : ButtonHeight;
        var state = BeginControl(ui, id, Sizing.Fixed(side), side, on, enabled);
        DrawIcon(ui, icon, iconSize > 0 ? iconSize : _metrics.ToolIcon, enabled && color is { } own ? own : ui.LookText(Look.Ghost, state));
        return EndControl(ui, id, enabled, tip);
    }

    /// <summary>A command as an icon, with its name and keys as the tip.</summary>
    private void CommandButton(Ui ui, string place, string command, float side = 0, float iconSize = 0, Color? color = null, bool showsState = false)
    {
        var found = _commands.Find(command)!;
        if (IconButton(ui, _text.Id(place, command), _layout.Icons[command], TipOf(command), showsState && found.IsOn, found.IsEnabled, side, iconSize, color))
            LaterRun(command);
    }

    private readonly Dictionary<string, string> _tips = [];

    private string TipOf(string command)
    {
        if (_tips.TryGetValue(command, out var known)) return known;
        var keys = KeysOf(command);
        return _tips[command] = keys.Length == 0 ? Word(command) : $"{Word(command)}  ({keys})";
    }

    private readonly Dictionary<string, string> _keyTexts = [];

    private string KeysOf(string command)
    {
        if (_keyTexts.TryGetValue(command, out var known)) return known;
        return _keyTexts[command] = _keymap.ShortcutOf(command)?.Describe(_locale) ?? string.Empty;
    }

    /// <summary>Words were made in the last language or with the last keys.</summary>
    private void ForgetLabels()
    {
        _tips.Clear();
        _keyTexts.Clear();
        _positionLabel.Forget();
        _waitingLabel.Forget();
        _indentationLabel.Forget();
        _problemsLabel.Forget();
        _sdkText.Forget();
        _versionLabel.Forget();
        _searchSummary.Forget();
        _foundLabel.Forget();
        _findCount.Forget();
        _callCount.Forget();
        foreach (var page in Pages) RenewFields(page);
    }

    /// <summary>A line of a list. Close it with <see cref="EndControl"/>.</summary>
    private void BeginRow(Ui ui, byte[] id, bool selected = false, float height = 0, ushort inset = 0)
    {
        var state = Ui.StateOf(true, ui.IsPointerOver(id), false, selected, false);
        ui.Open(ui.Dress(new Declaration
        {
            Id = Str.Of(id), Width = Sizing.Grow(), Height = Sizing.Fixed(height > 0 ? height : _metrics.RowHeight),
            Padding = new Padding { Left = inset > 0 ? inset : ui.Sizes.Loose, Right = ui.Sizes.Loose }, Gap = ui.Sizes.Normal, AlignY = AlignY.CenterY,
            Clip = new Clip { Horizontal = true, NoDragScroll = true }, PreserveFocus = true,
        }, Look.Row, state));
    }

    /// <summary>The strip above a pane: its name, and room for its buttons. Close it.</summary>
    private void BeginHeader(Ui ui, string title)
    {
        ui.Open(new Declaration
        {
            Width = Sizing.Grow(), Height = Sizing.Fixed(_metrics.HeaderHeight), Padding = new Padding { Left = ui.Sizes.Wide, Right = ui.Sizes.Tight },
            Gap = ui.Sizes.Hair, AlignY = AlignY.CenterY,
        });
        SayFitting(ui, title, ui.Ink(Inks.Text), strong: true);
    }

    private void DrawEmpty(Ui ui, string icon, string title, string hint) => ui.EmptyState(IconOf(icon), _text[Word(title)], _text[Word(hint)]);

    /// <summary>The gap between two panes, which sizes them. A size grows with <paramref name="grows"/>: 1 along the axis, -1 against it.</summary>
    private void DrawSplitter(Ui ui, string id, ref float size, float least, float most, bool vertical, int grows)
    {
        Pull(ui, _text[id], ref size, vertical, grows);
        size = Math.Clamp(size, least, Math.Max(least, most));
        DrawSplitterLine(ui, _text[id], vertical);
    }

    /// <summary>Has a size follow the pointer while its splitter is held.</summary>
    /// <returns>Whether it is.</returns>
    private bool Pull(Ui ui, byte[] splitter, ref float size, bool vertical, int grows)
    {
        var pointer = ui.PointerState();
        var along = (vertical ? pointer.Position.Y : pointer.Position.X) / _scale;
        if (pointer.State == PointerState.PressedThisFrame && ui.IsPointerOver(splitter)) _dragged = (splitter, size, along);
        if (_dragged is not { } drag || drag.Id != splitter) return false;
        size = drag.Size + (along - drag.At) * grows;
        if (pointer.State is not (PointerState.Pressed or PointerState.PressedThisFrame)) _dragged = null;
        return true;
    }

    private void DrawSplitterLine(Ui ui, byte[] id, bool vertical)
    {
        var lit = _dragged?.Id == id || ui.IsPointerOver(id);
        var thickness = Sizing.Fixed(_metrics.Gap);
        ui.Empty(new Declaration
        {
            Id = Str.Of(id), Width = vertical ? Sizing.Grow() : thickness, Height = vertical ? thickness : Sizing.Grow(),
            BackgroundColor = lit ? ui.Ink(Inks.Accent) with { A = Lit } : default, CornerRadius = Corners.All(_metrics.Gap / 2f),
            Cursor = (byte)(vertical ? Cursor.ResizeNs : Cursor.ResizeEw), Capture = true, PreserveFocus = true,
        });
    }
}
