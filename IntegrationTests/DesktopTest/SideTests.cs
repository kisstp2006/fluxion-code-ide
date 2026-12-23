// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Platform;

/// <summary>Editors in rows and columns, and the tabs in each of them.</summary>
internal static class SideTests
{
    public static readonly (string Name, Action<DesktopFixture> Run)[] All =
    [
        ("editors stand in rows and columns, each with its own tabs", desktop =>
        {
            var (first, second) = ($"document:{desktop.FirstPath}", $"document:{desktop.SecondPath}");
            desktop.Run("view.split");
            desktop.Settle();
            desktop.Check(desktop.HasBox(first) && desktop.HasBox($"{first}:2"), "The file has no tab in each side.");
            desktop.Open(desktop.SecondPath);
            desktop.Settle();
            desktop.Check(!desktop.HasBox(second) && desktop.HasBox($"{second}:2"), "The file did not open in the side that is typed in, or not only there.");
            desktop.Run("view.splitDown");
            desktop.Settle();
            var (left, above, below) = (desktop.BoxOf("source"), desktop.BoxOf("source:2"), desktop.BoxOf("source:3"));
            desktop.Check(above.X > left.X + left.Width && below.X == above.X && below.Y > above.Y + above.Height, "The third editor is not below the second.");
            desktop.Check(Math.Abs(left.Width - above.Width) < 2 && Math.Abs(above.Height - below.Height) < 2, "The room is not halved.");

            desktop.Pull("grid-splitter:0", 100, 0);
            desktop.Settle();
            desktop.Check(Math.Abs(desktop.BoxOf("source").Width - left.Width - 100) < 2 && desktop.BoxOf("source:3").X > below.X + 90, "The edge between the editors does not size them.");
            desktop.Run("view.evenSides");
            desktop.Settle();
            desktop.Check(Math.Abs(desktop.BoxOf("source").Width - left.Width) < 2, "The editors do not share the room evenly again.");

            // The last tab takes its side with it, and the one beside it gets the room.
            desktop.Run("file.close");
            desktop.Settle();
            desktop.Check(!desktop.HasBox("source:3") && Math.Abs(desktop.BoxOf("source:2").Height - left.Height) < 2, "The side did not go with its last tab.");
            desktop.Check(desktop.Path == desktop.SecondPath, "It does not go on in the side beside it.");
            desktop.Click(first);
            desktop.Draw();
            desktop.Check(desktop.Path == desktop.FirstPath, "A tab of another side does not go there.");
            desktop.Run("view.joinSides");
            desktop.Settle();
            desktop.Check(desktop.HasBox(first) != desktop.HasBox($"{first}:2") && desktop.HasBox(second) != desktop.HasBox($"{second}:2"), "The tabs of all sides are not in one.");
            desktop.Check(desktop.Path == desktop.FirstPath, "The file that was typed in is not in front.");

            // The menu of a tab is about that tab, and not about the one in front.
            var behind = desktop.HasBox(second) ? second : $"{second}:2";
            desktop.RightClick(behind);
            desktop.Settle();
            desktop.Click("entry:view.splitDown");
            desktop.Settle();
            desktop.Check(desktop.Path == desktop.SecondPath && desktop.HasBox(behind), "Another tab than the one with the menu was split.");
        }),
        ("one editor has all the room until another one is gone to", desktop =>
        {
            desktop.Run("view.split");
            desktop.Settle();
            var half = desktop.BoxOf("source:2").Width;
            desktop.Run("view.enlarge");
            desktop.Settle();
            desktop.Check(!desktop.HasBox("source") && desktop.BoxOf("source:2").Width > half * 1.9f, "The editor is not alone.");
            desktop.Run("view.enlarge");
            desktop.Settle();
            desktop.Check(desktop.HasBox("source") && Math.Abs(desktop.BoxOf("source:2").Width - half) < 2, "The others did not come back.");
            desktop.Run("view.enlarge");
            desktop.Run("view.otherSide");
            desktop.Settle();
            desktop.Check(desktop.HasBox("source") && desktop.HasBox("source:2"), "The other editor is gone to and not shown.");
        }),
    ];
}

/// <summary>What the checks of the sides need of the window.</summary>
internal sealed partial class DesktopFixture
{
    /// <summary>Draws until what was asked for stands where it is to stay.</summary>
    public void Settle()
    {
        for (var frame = 0; frame < 3; frame++) Draw();
    }

    /// <summary>Pulls something so far across and down.</summary>
    public void Pull(string id, float across, float down)
    {
        var (x, y) = CenterOf(id);
        MovePointer((x, y));
        Draw();
        SendMouseButton(KeyAction.Press, x, y);
        Draw();
        MovePointer((x + across / 2, y + down / 2));
        Draw();
        MovePointer((x + across, y + down));
        Draw();
        SendMouseButton(KeyAction.Release, x + across, y + down);
        Draw();
    }
}
