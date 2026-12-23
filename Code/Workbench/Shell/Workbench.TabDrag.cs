// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

/// <summary>A tab that is pulled to another place in its row, into another side, or to where it makes a side of its own.</summary>
public sealed partial class Workbench
{
    /// <summary>How near an edge a tab makes a side there, as a part of the editor's size.</summary>
    private const float DropEdge = 0.25f;

    private (EditorSide Side, SideTab Tab, (float X, float Y) From, bool Moves)? _pulledTab;

    /// <summary>Where a tab goes that is let go now.</summary>
    /// <param name="Place">Which one it becomes in the row, or null for the last.</param>
    /// <param name="Edge">Where it makes a side, or null where it goes into this one.</param>
    private readonly record struct TabDrop(EditorSide Side, int? Place, GridEdge? Edge, Box Mark);

    private void PressTab(Ui ui, EditorSide side, SideTab tab)
    {
        var pointer = ui.PointerState();
        if (pointer.State == PointerState.PressedThisFrame && ui.IsPointerOver(tab.Id)) _pulledTab = (side, tab, (pointer.Position.X, pointer.Position.Y), false);
    }

    /// <summary>Where the pulled tab would go now, in whichever window that is.</summary>
    private TabDrop? _drop;

    /// <summary>Shows where the pulled tab would go, and has it go there when it is let go.</summary>
    private void DragTab(Ui ui)
    {
        // The pointer is the window's it was pressed in, wherever it goes.
        if (_pulledTab is { } pulled && pulled.Side.Window == _here) FollowTab(ui, pulled);
        if (_drop is { } drop && drop.Side.Window == _here) ui.DropPreview("tab-drop"u8, drop.Mark, (byte)(drop.Place is null ? DropHow.Into : DropHow.Between));
    }

    private void FollowTab(Ui ui, (EditorSide Side, SideTab Tab, (float X, float Y) From, bool Moves) pulled)
    {
        var pointer = ui.PointerState();
        var (x, y) = (pointer.Position.X, pointer.Position.Y);
        if (!pulled.Moves && Math.Abs(x - pulled.From.X) + Math.Abs(y - pulled.From.Y) > _metrics.DragDistance * _scale) _pulledTab = pulled = pulled with { Moves = true };
        var before = _drop;
        _drop = null;
        if (pulled.Moves)
        {
            var (left, top) = _window.Position;
            var at = (X: left + (int)x, Y: top + (int)y);
            var over = WindowAt(at.X, at.Y);
            // The pages stay in the main window, where their fields are.
            if (over is not null && (pulled.Tab.Page is null || over == _main)) _drop = DropAt(over, at.X - over.Window.Position.X, at.Y - over.Window.Position.Y);
            if (pointer.State == PointerState.ReleasedThisFrame)
            {
                if (_drop is { } drop) LaterDrop(pulled.Side, pulled.Tab, drop);
                else if (over is null && pulled.Tab.Page is null) LaterMoveToWindow(pulled.Side, pulled.Tab, at);
            }
        }

        if (pointer.State is not (PointerState.Pressed or PointerState.PressedThisFrame)) (_pulledTab, _drop) = (null, null);
        if (_drop is { } now && now.Side.Window != _here) now.Side.Window.NeedsFrame = true;
        if (before is { } last && last.Side.Window != _here) last.Side.Window.NeedsFrame = true;
    }

    /// <summary>The window at a point of the desktop. The one at hand is before the others.</summary>
    private EditorWindow? WindowAt(int x, int y)
    {
        if (IsOver(_here)) return _here;
        return _windows.Find(window => window != _here && !window.Window.IsIconified && IsOver(window));

        bool IsOver(EditorWindow window)
        {
            var ((left, top), (width, height)) = (window.Window.Position, window.Window.FramebufferSize);
            return x >= left && x < left + (int)width && y >= top && y < top + (int)height;
        }
    }

    private void LaterDrop(EditorSide from, SideTab tab, TabDrop drop) => Later(() => Drop(from, tab, drop));

    private void LaterMoveToWindow(EditorSide from, SideTab tab, (int X, int Y) at) => Later(() =>
        MoveToWindow(from, tab, (at.X - (int)(_metrics.TabMinimumWidth / 2 * _scale), at.Y - (int)(_metrics.TabHeight / 2 * _scale))));

    private void Drop(EditorSide from, SideTab tab, TabDrop drop)
    {
        // The only tab of a side would leave an empty one to the side it makes.
        if (drop.Edge is not null && drop.Side == from && from.Tabs.Count == 1) return;
        tab.IsPreview = false;
        var to = drop.Edge is { } edge ? AddSide(drop.Side, edge) : drop.Side;
        Show(to, MoveTab(from, tab, to, drop.Place));
    }

    private TabDrop? DropAt(EditorWindow window, float x, float y)
    {
        var ui = window.View.Interface;
        foreach (var side in window.Sides)
        {
            if (window.Enlarged is { } only && only != side) continue;
            if (ui.BoxOf(IdOf(side, "document-tabs"), out var row) && Contains(row, x, y)) return DropInRow(ui, side, row, x);
            if (!ui.BoxOf(IdOf(side, "editor-pane"), out var pane) || !Contains(pane, x, y)) continue;
            var edge = EdgeAt((x - pane.X) / pane.Width, (y - pane.Y) / pane.Height);
            return new TabDrop(side, null, edge, edge switch
            {
                GridEdge.Left => pane with { Width = pane.Width / 2 },
                GridEdge.Right => pane with { X = pane.X + pane.Width / 2, Width = pane.Width / 2 },
                GridEdge.Above => pane with { Height = pane.Height / 2 },
                GridEdge.Below => pane with { Y = pane.Y + pane.Height / 2, Height = pane.Height / 2 },
                _ => pane,
            });
        }

        return null;
    }

    private TabDrop DropInRow(Ui ui, EditorSide side, Box row, float x)
    {
        var (place, at) = (0, row.X);
        foreach (var tab in side.Tabs)
        {
            if (!ui.BoxOf(tab.Id, out var box)) break;
            if (x < box.X + box.Width / 2) break;
            (place, at) = (place + 1, box.X + box.Width);
        }

        var width = _metrics.AccentLine * side.Window.Scale;
        return new TabDrop(side, place, null, row with { X = Math.Clamp(at - width / 2, row.X, row.X + row.Width - width), Width = width });
    }

    /// <summary>The edge that a place is near to, told in parts of the whole, or null in the middle.</summary>
    private static GridEdge? EdgeAt(float across, float down)
    {
        var (sideways, upright) = (Math.Min(across, 1 - across), Math.Min(down, 1 - down));
        if (Math.Min(sideways, upright) >= DropEdge) return null;
        return sideways < upright ? across < 0.5f ? GridEdge.Left : GridEdge.Right : down < 0.5f ? GridEdge.Above : GridEdge.Below;
    }

    private static bool Contains(Box box, float x, float y) => x >= box.X && x < box.X + box.Width && y >= box.Y && y < box.Y + box.Height;
}
