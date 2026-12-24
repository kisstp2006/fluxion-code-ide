// SPDX-License-Identifier: MIT OR Apache-2.0

/// <summary>The second side bar, and the panel at each edge.</summary>
internal static class BarTests
{
    public static readonly (string Name, Action<DesktopFixture> Run)[] All =
    [
        ("a view stands at the other end of the window, and moves between the side bars", desktop =>
        {
            desktop.Check(desktop.HasBox("project-pane") && !desktop.HasBox("second-pane"), "The second side bar is there unasked.");
            desktop.Click("activity:view.outline");
            desktop.Settle();
            desktop.Check(desktop.HasBox("project-pane") && desktop.BoxOf("second-pane").X > desktop.BoxOf("source").X + desktop.BoxOf("source").Width, "The outline is not right of the code, with the explorer left of it.");
            var width = desktop.BoxOf("second-pane").Width;
            desktop.Pull("second-splitter", -60, 0);
            desktop.Settle();
            desktop.Check(desktop.BoxOf("second-pane").Width > width + 40, "The second side bar does not grow to the left.");

            desktop.RightClick("activity:view.explorer");
            desktop.Settle();
            desktop.Click("entry:view.moveView");
            desktop.Settle();
            desktop.Check(desktop.HasBox(desktop.SecondPath) && desktop.BoxOf(desktop.SecondPath).X > desktop.BoxOf("source").X, "The explorer did not move to the right.");
            desktop.Check(desktop.BoxOf("project-pane").X < desktop.BoxOf("source").X && desktop.HasBox("search-text"), "The first side bar does not show what it still has.");
            // The menu of the tree is there wherever the tree is.
            desktop.RightClick(desktop.SecondPath);
            desktop.Settle();
            desktop.Check(desktop.HasBox("entry:explorer.rename"), "The files have no menu in the second side bar.");
            desktop.Run("view.secondSideBar");
            desktop.Settle();
            desktop.Check(!desktop.HasBox("second-pane"), "The second side bar does not go away.");

            var session = desktop.SaveSession();
            desktop.Run("view.sideBar");
            desktop.Run("view.secondSideBar");
            desktop.Restore(session with { SecondBarShown = true });
            desktop.Settle();
            desktop.Check(desktop.HasBox("search-text") && desktop.BoxOf(desktop.SecondPath).X > desktop.BoxOf("source").X, "The side bars did not come back as they were.");
        }),
        // The window closes with the check. A shell that stayed would hold the folder, which is removed then.
        ("a terminal that is still starting goes with its window", desktop => desktop.Run("view.terminal")),
        ("the panel stands below, left or right of the code", desktop =>
        {
            var below = desktop.BoxOf("bottom-pane");
            desktop.Check(below.Y > desktop.BoxOf("source").Y && below.Width > below.Height, "The panel is not below at first.");
            desktop.RightClick("panel:problems");
            desktop.Settle();
            desktop.Click("entry:view.panelRight");
            desktop.Settle();
            var (right, code) = (desktop.BoxOf("bottom-pane"), desktop.BoxOf("source"));
            desktop.Check(right.X >= code.X + code.Width && right.Height > below.Height * 2, "The panel is not right of the code.");
            desktop.Pull("panel-splitter", -50, 0);
            desktop.Settle();
            desktop.Check(desktop.BoxOf("bottom-pane").Width > right.Width + 30, "The panel does not grow to the left.");

            desktop.Run("view.panelLeft");
            desktop.Settle();
            var left = desktop.BoxOf("bottom-pane");
            desktop.Check(left.X > desktop.BoxOf("project-pane").X && left.X + left.Width <= desktop.BoxOf("source").X, "The panel is not between the explorer and the code.");
            foreach (var panel in (string[])["output", "references", "terminal", "problems"])
            {
                desktop.Click($"panel:{panel}");
                desktop.Settle();
                desktop.Check(desktop.HasBox("bottom-pane"), $"The panel '{panel}' is not shown at the side.");
            }

            var session = desktop.SaveSession();
            desktop.Run("view.panelBelow");
            desktop.Settle();
            desktop.Check(Math.Abs(desktop.BoxOf("bottom-pane").Height - below.Height) < 1, "The panel is not as high as before.");
            desktop.Restore(session);
            desktop.Settle();
            var back = desktop.BoxOf("bottom-pane");
            desktop.Check(Math.Abs(back.Width - left.Width) < 1 && back.X < desktop.BoxOf("source").X, $"The panel was {left.Width} wide at {left.X} and is {back.Width} wide at {back.X}, with the code at {desktop.BoxOf("source").X}.");
        }),
    ];
}
