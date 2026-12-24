// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text;
using Fluxion.Code.EditorCore.Languages;
using Fluxion.Code.Workbench.Shell;

/// <summary>A Markdown text ready to be drawn, and where its lines are in it.</summary>
internal static class MarkdownPages
{
    private static readonly LanguageDefinition CSharp = new() { Name = "C#", LineComment = "//", Keywords = ["int"] };

    public static void AreCut()
    {
        var page = Read("One **two three**\n\n```cs\nint a;\n\n  // b c\n```\n\n| a | long one |\n|--|--|\n| `x y` |  |");
        Equal("One |two |three", Words(page, 0));
        // Each line of code has a row, with the colors of its language.
        Equal("int=keyword| |a;", Words(page, 1, withColor: true));
        Equal("", Words(page, 2));
        Equal("  |// =comment|b =comment|c=comment", Words(page, 3, withColor: true));
        Equal((true, false, 4), (page.Rows[1].IsFirst, page.Rows[1].IsLast, page.Rows[1].Line));
        Equal((false, true, 6), (page.Rows[3].IsFirst, page.Rows[3].IsLast, page.Rows[3].Line));
        Equal("a/long one", Words(page, 4));
        Equal("x |y/", Words(page, 5));
        Equal(true, page.Rows[4].Shares![0] < page.Rows[4].Shares![1] && Math.Abs(page.Rows[4].Shares!.Sum() - 1) < 0.001f);
        Equal((true, false, false, true), (page.Rows[4].IsFirst, page.Rows[4].IsLast, page.Rows[5].IsFirst, page.Rows[5].IsLast));
        // Plain words are one text, which wraps by itself.
        Equal("Just some words", Words(Read("Just some\nwords"), 0));
        Equal("a|⏎|b", Words(Read("a  \nb"), 0).Replace("\n", "⏎"));
    }

    public static void HaveLines()
    {
        var page = Read("# A\n\nb\nb\n\nc");
        float[] heights = [40, 20, 60];
        for (var row = 0; row < heights.Length; row++) page.Measure(row, heights[row]);
        page.Settle();
        Equal((0f, 40f, 60f, 120f), (page.TopOf(0), page.TopOf(1), page.TopOf(2), page.Height));
        // The heading has two lines with the empty one, and the text three.
        Equal((0f, 20f, 40f, 50f, 60f, 90f), (page.PlaceOf(0), page.PlaceOf(1), page.PlaceOf(2), page.PlaceOf(3.5), page.PlaceOf(5), page.PlaceOf(5.5)));
        foreach (var line in (double[])[0, 0.5, 2, 4.25, 5, 5.75]) Equal(line, Math.Round(page.LineAt(page.PlaceOf(line)), 3));
        Equal((0, 0, 1, 2, 2), (page.RowAt(-5), page.RowAt(39), page.RowAt(40), page.RowAt(60), page.RowAt(900)));
        Equal((0f, 0d), (Read(string.Empty).PlaceOf(3), Read(string.Empty).LineAt(10)));
        Equal(120f, page.PlaceOf(100));
    }

    /// <summary>What stayed keeps its height, so that nothing jumps while something is typed.</summary>
    public static void KeepHeights()
    {
        var before = Read("a\n\nb\n\nc\n\nd");
        for (var row = 0; row < 4; row++) before.Measure(row, 100 + row);
        before.Settle();
        var after = Read("a\n\nb b\n\nnew\n\nc\n\nd");
        after.TakeHeights(before);
        Equal("True False False True True", string.Join(' ', Enumerable.Range(0, 5).Select(after.IsMeasured)));
        Equal((100f, 103f), (after.TopOf(1), after.Height - after.TopOf(4)));
    }

    public static void HavePlaces()
    {
        var page = Read("# One\n\n## What's *new*, in 2.0?\n\n## One");
        Equal((3, 1, 5, 0), (page.LineOf("whats-new-in-20"), page.LineOf("one"), page.LineOf("one-1"), page.LineOf("none")));
    }

    private static MarkdownPage Read(string text) => MarkdownPage.Read(text, static name => name == "cs" ? CSharp : null, static name => name);

    private static string Words(MarkdownPage page, int row, bool withColor = false) => string.Join('/', Enumerable.Range(page.Rows[row].FirstCell, page.Rows[row].CellCount).Select(cell =>
        string.Join('|', page.PiecesOf(cell).ToArray().Select(piece => Encoding.UTF8.GetString(page.TextOf(piece)) + (withColor && piece.Color is { } color ? $"={color}" : "")))));

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new InvalidOperationException($"Expected '{expected}', got '{actual}'.");
    }
}
