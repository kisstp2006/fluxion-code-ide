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

    /// <summary>Shows where the pulled tab would go, and has it go there when it is let go.</summary>
    private void DragTab(Ui ui)
    {
        if (_pulledTab is not { } pulled) return;
        var pointer = ui.PointerState();
        var (x, y) = (pointer.Position.X, pointer.Position.Y);
        if (!pulled.Moves && Math.Abs(x - pulled.From.X) + Math.Abs(y - pulled.From.Y) > _metrics.DragDistance * _scale) _pulledTab = pulled = pulled with { Moves = true };
        if (pulled.Moves && DropAt(ui, x, y) is { } drop)
        {
            ui.DropPreview("tab-drop"u8, drop.Mark, (byte)(drop.Place is null ? DropHow.Into : DropHow.Between));
            if (pointer.State == PointerState.ReleasedThisFrame) LaterDrop(pulled.Side, pulled.Tab, drop);
        }

        if (pointer.State is not (PointerState.Pressed or PointerState.PressedThisFrame)) _pulledTab = null;
    }

    private void LaterDrop(EditorSide from, SideTab tab, TabDrop drop) => Later(() => Drop(from, tab, drop));

    private void Drop(EditorSide from, SideTab tab, TabDrop drop)
    {
        // The only tab of a side would leave an empty one to the side it makes.
        if (drop.Edge is not null && drop.Side == from && from.Tabs.Count == 1) return;
        tab.IsPreview = false;
        var to = drop.Edge is { } edge ? AddSide(drop.Side, edge) : drop.Side;
        Show(to, MoveTab(from, tab, to, drop.Place));
    }

    private TabDrop? DropAt(Ui ui, float x, float y)
    {
        foreach (var side in _here.Sides)
        {
            if (_here.Enlarged is { } only && only != side) continue;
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

        var width = _metrics.AccentLine * _scale;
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
