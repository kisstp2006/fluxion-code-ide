// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.EditorCore.Search;
using Fluxion.Platform;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

/// <summary>The tabs in the order they were used: shown while the key for it is held, and gone to when that is let go.</summary>
public sealed partial class Workbench
{
    /// <summary>The keys that can be held for as long as something is picked.</summary>
    private const Mods HoldingKeys = Mods.Control | Mods.Alt | Mods.Super;
    private long _tabUses;
    /// <summary>What is held while the command of a key runs.</summary>
    private Mods _heldKeys;

    private void StepRecentTab(int by)
    {
        if (_quick is { IsHeld: true })
        {
            MoveQuickSelection(by);
            return;
        }

        var tabs = AllTabs.OrderByDescending(static place => place.Tab.UsedAt).ToArray();
        // Out of the menu nothing is held: then it is a list as any other.
        var items = tabs.Select((place, index) => ItemOf(index, place.Side, place.Tab)).ToArray();
        OpenPick(new QuickPick("quick.recentTabs", query => [.. items.Where(item => NameMatch.HasInOrder(item.Label, query))]) { IsHeld = (_heldKeys & HoldingKeys) != 0 });
        SelectQuickItem(by > 0 ? 1 : tabs.Length - 1);
    }

    private QuickItem ItemOf(int index, EditorSide side, SideTab tab)
    {
        var (icon, color) = tab.File is { } file ? _data.IconOf(file.Name) : (tab.Page!.Icon, null);
        return new QuickItem($"recent-tab:{index}", icon, tab.File?.Name ?? TitleOf(tab.Page!), tab.File is { Document: { IsUntitled: false } document } ? ShownFolderOf(document.Path) : string.Empty,
            () => { if (side.Tabs.Contains(tab)) Show(side, tab); }, tab.File is { Document.IsModified: true } ? Word("tab.unsaved") : string.Empty) { Tint = color is null ? null : _theme.CodeColors[color] };
    }

    private void KeyReleased(Key key)
    {
        if (_quick is { IsHeld: true } && key is Key.LeftControl or Key.RightControl or Key.LeftAlt or Key.RightAlt or Key.LeftSuper or Key.RightSuper) AcceptQuickItem();
    }
}
