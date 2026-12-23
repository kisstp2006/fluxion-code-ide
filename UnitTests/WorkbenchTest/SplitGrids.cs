// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.Workbench.Configuration;
using Fluxion.Code.Workbench.Shell;

/// <summary>How the room for editors is divided, and what becomes of it when one comes or goes.</summary>
internal static class SplitGrids
{
    public static void AreDivided()
    {
        var grid = new SplitGrid<string>("a");
        Equal("a", Text(grid));
        grid.Split("a", GridEdge.Right, "b");
        Equal("[a 0.5 | b 0.5]", Text(grid));
        // What goes the same way as those around it stands among them, and halves the one it came from.
        grid.Split("b", GridEdge.Left, "c");
        Equal("[a 0.5 | c 0.25 | b 0.25]", Text(grid));
        grid.Split("c", GridEdge.Below, "d");
        Equal("[a 0.5 | {c 0.5 / d 0.5} 0.25 | b 0.25]", Text(grid));
        grid.Split("a", GridEdge.Above, "e");
        Equal("[{e 0.5 / a 0.5} 0.5 | {c 0.5 / d 0.5} 0.25 | b 0.25]", Text(grid));
        Equal("e,a,c,d,b", string.Join(',', grid.Items));
    }

    public static void AreJoined()
    {
        var grid = new SplitGrid<string>("a");
        grid.Split("a", GridEdge.Right, "b");
        grid.Split("b", GridEdge.Below, "c");
        grid.Split("c", GridEdge.Right, "d");
        Equal("[a 0.5 | {b 0.5 / [c 0.5 | d 0.5] 0.5} 0.5]", Text(grid));
        // One that is alone in its row or column takes that one's place, and rows in a row become one.
        grid.Remove("b");
        Equal("[a 0.5 | c 0.25 | d 0.25]", Text(grid));
        // The room of one that goes is shared by the others as they are.
        grid.Remove("a");
        Equal("[c 0.5 | d 0.5]", Text(grid));
        grid.Remove("d");
        Equal("c", Text(grid));
        grid.Remove("c");
        Equal("c", Text(grid));
    }

    public static void AreSized()
    {
        var grid = new SplitGrid<string>("a");
        grid.Split("a", GridEdge.Right, "b");
        grid.Split("b", GridEdge.Right, "c");
        grid.Root.Move(0, 0.3f, least: 0.1f);
        Equal("[a 0.3 | b 0.45 | c 0.25]", Text(grid));
        grid.Root.Move(0, 0.9f, least: 0.1f);
        Equal("[a 0.65 | b 0.1 | c 0.25]", Text(grid));
        grid.Root.Move(1, 0, least: 0.1f);
        Equal("[a 0.65 | b 0.1 | c 0.25]", Text(grid));
        grid.Even();
        Equal("[a 0.33 | b 0.33 | c 0.33]", Text(grid));
    }

    public static void AreKept()
    {
        var grid = new SplitGrid<string>("a");
        grid.Split("a", GridEdge.Right, "b");
        grid.Split("b", GridEdge.Below, "c");
        var kept = grid.Keep(static name => new SavedSide { Active = name });
        Equal(Text(grid), Text(SplitGrid<string>.Of(kept, static side => side.Active!)!));
        // What somebody wrote into the file by hand is put right.
        var bad = new SavedSplit { Parts = [new SavedSplit { Share = float.NaN, Side = new SavedSide { Active = "x" } }, new SavedSplit { Parts = [] }, new SavedSplit { Share = -3, Side = new SavedSide { Active = "y" } }] };
        Equal("[x 0.5 | y 0.5]", Text(SplitGrid<string>.Of(bad, static side => side.Active!)!));
    }

    private static string Text(SplitGrid<string> grid) => Text(grid.Root);

    private static string Text(SplitGrid<string>.Node node) => node.Item ?? string.Format(node.IsColumn ? "{{{0}}}" : "[{0}]",
        string.Join(node.IsColumn ? " / " : " | ", node.Parts.Select(static part => FormattableString.Invariant($"{Text(part)} {part.Share:0.##}"))));

    private static void Equal(string expected, string actual)
    {
        if (expected != actual) throw new InvalidOperationException($"Expected {expected}, got {actual}.");
    }
}
