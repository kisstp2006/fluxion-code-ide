// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Diagnostics;
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Code.EditorCore.Languages;
using Fluxion.Code.Workbench.Configuration;
using Fluxion.Platform;
using Fluxion.RendererCore.UI;
using Event = Fluxion.Platform.Event;

/// <summary>How the code is shown: wrapped, in small, by its blocks, brackets and colours, and alone in the window.</summary>
internal static class ViewTests
{
    private static readonly string LongLine = string.Concat(Enumerable.Repeat("word ", 80));
    private static readonly string Blocks = $"class A\n{{\n    void B()\n    {{\n{string.Concat(Enumerable.Range(0, 200).Select(static line => $"        C({line});\n"))}    }}\n}}\n";

    public static readonly (string Name, Action<DesktopFixture> Run)[] All =
    [
        ("a long line goes on in the next row, and the caret with it", desktop =>
        {
            desktop.Rewrite($"    {LongLine}\nend");
            desktop.Check(desktop.PointOf(1, 300).Y == desktop.PointOf(1, 1).Y, "The line was wrapped unasked.");
            desktop.GoTo(1, 1);
            desktop.Run("view.wordWrap");
            desktop.Draw();
            var (first, later) = (desktop.PointOf(1, 5), desktop.PointOf(1, 300));
            desktop.Check(later.Y > first.Y && later.X < desktop.RightEdge && desktop.PointOf(2, 1).Y > later.Y, "The line does not go on in the next row.");
            desktop.Check(desktop.PointOf(1, 300) is var at && Enumerable.Range(6, 398).Select(column => desktop.PointOf(1, column).X).Min() == first.X && at.X > first.X, "The next rows are not as far in as the line.");

            desktop.Key(Key.Down);
            desktop.Check(desktop.Position.Line == 1 && desktop.Position.Column > 5, "Down does not go to the line's next row.");
            var second = desktop.PointOf(1, desktop.Position.Column).Y;
            desktop.Key(Key.End);
            var end = desktop.Position.Column;
            desktop.Check(end < 404 && desktop.PointOf(1, end).Y == second && desktop.PointOf(1, end + 1).Y > second, "End does not go to the row's end.");
            desktop.Key(Key.End);
            desktop.Check(desktop.Position == (1, 405), "End from a row's end does not go to the line's.");
            desktop.Key(Key.Home);
            desktop.Check(desktop.Position.Column > end, "Home does not go to the row's start.");
            desktop.Key(Key.Home);
            desktop.Check(desktop.Position == (1, 1), "Home from a row's start does not go to the line's.");

            desktop.ClickText(1, 300);
            desktop.Check(desktop.Position == (1, 300), "A click in a later row goes elsewhere.");
            desktop.Settings.Set("editor.wordWrap", "column");
            desktop.Settings.Set("editor.wrapColumn", 40);
            desktop.Draw();
            desktop.Draw();
            desktop.Check(desktop.PointOf(1, 39).Y == desktop.PointOf(1, 1).Y && desktop.PointOf(1, 45).Y > desktop.PointOf(1, 1).Y, "The line is not wrapped at its column.");
            desktop.Run("view.wordWrap");
            desktop.Draw();
            desktop.Check(desktop.PointOf(1, 300).Y == desktop.PointOf(1, 1).Y, "The wrapping was not switched off.");
        }),
        ("the first line in view stays there when the wrapping changes", desktop =>
        {
            desktop.Rewrite(string.Concat(Enumerable.Range(1, 200).Select(static line => $"line {line} {LongLine}\n")));
            desktop.GoTo(1, 1);
            desktop.Draw();
            desktop.Scroll(-30);
            desktop.Draw();
            var line = desktop.FirstLine;
            desktop.Check(line > 60, "It was not scrolled.");
            desktop.Run("view.wordWrap");
            desktop.Draw();
            desktop.Check(desktop.FirstLine == line, $"Line {line} was first, and is {desktop.FirstLine} now.");
            desktop.Settings.Set("editor.lineNumbers", false);
            desktop.Settings.Set("editor.codeMap", false);
            desktop.Draw();
            desktop.Draw();
            desktop.Check(desktop.FirstLine == line, "It is another one in a wider window.");
        }),
        ("headers of blocks stay at the top, and lead to their lines", desktop =>
        {
            desktop.Rewrite(Blocks);
            desktop.GoTo(1, 1);
            desktop.Draw();
            desktop.Check(desktop.HeaderCount == 0, "A header stays though nothing is above.");
            desktop.Scroll(-20);
            desktop.Draw();
            desktop.Check(desktop.HeaderCount == 2, $"{desktop.HeaderCount} headers are at the top, and line {desktop.FirstLine} is below them.");
            desktop.GoTo(100, 1);
            desktop.Draw();
            for (var press = 0; press < 30; press++)
            {
                desktop.Key(Key.Up);
                desktop.Draw();
                desktop.Check(desktop.CaretIsUncovered, "The caret is under the headers.");
            }

            desktop.ClickHeader(1);
            desktop.Draw();
            desktop.Check(desktop.Position == (3, 5) && desktop.CaretIsUncovered, "The header does not lead to its line.");
            desktop.Run("view.headers");
            desktop.Scroll(-20);
            desktop.Draw();
            desktop.Check(desktop.HeaderCount == 0, "The headers were not switched off.");
        }),
        ("brackets have the colour of their depth, and those around the caret a line", desktop =>
        {
            desktop.Settings.Set("editor.fontSize", 30);
            desktop.Rewrite("class A\n{\n    void B()\n    {\n        C(1);\n    }\n}\n)");
            desktop.GoTo(5, 9);
            desktop.Draw();
            string[] names = ["depth.1", "depth.2", "depth.3", "depth.none", "bracketLine"];
            var on = names.Select(desktop.PixelsOf).ToArray();
            desktop.Settings.Set("editor.bracketColors", false);
            desktop.Settings.Set("editor.bracketLine", false);
            desktop.Draw();
            foreach (var (name, dots) in names.Zip(on))
                desktop.Check(dots - desktop.PixelsOf(name) > 5, $"Nothing had the colour {name}.");
        }),
        ("spaces show in the selection, always or never, and so do other line ends", desktop =>
        {
            File.WriteAllText(desktop.SecondPath, "a b\tc\r\nd e\nf\r\n");
            desktop.Open(desktop.SecondPath);
            desktop.Settings.Set("editor.fontSize", 30);
            desktop.Settings.Set("editor.whitespace", "never");
            desktop.GoTo(1, 1);
            desktop.Draw();
            // The edges of letters have shades of their own.
            var none = desktop.PixelsOf("whitespace");
            desktop.Settings.Set("editor.whitespace", "selection");
            desktop.Draw();
            desktop.Check(desktop.PixelsOf("whitespace") == none, "Spaces show though nothing is selected.");
            desktop.GoTo(1, 2);
            desktop.Key(Key.Right, Mods.Shift);
            desktop.Draw();
            var one = desktop.PixelsOf("whitespace") - none;
            desktop.Check(one > 0, "The selected space does not show.");
            desktop.Run("view.whitespace");
            desktop.Draw();
            var all = desktop.PixelsOf("whitespace") - none;
            desktop.Check(all > one * 3, "Not all spaces, tabs and other line ends show.");
            desktop.Key(Key.S, Mods.Control);
            desktop.Insert("x");
            desktop.Key(Key.S, Mods.Control);
            desktop.WaitFor(() => !desktop.IsModified, "The file was not saved.");
            desktop.Draw();
            desktop.Check(desktop.PixelsOf("whitespace") - none < all, "A line end is still another one after the file was saved.");
            desktop.Settings.Set("editor.whitespace", "never");
            desktop.Draw();
            desktop.GoTo(1, 1);
            desktop.Draw();
            desktop.Check(desktop.PixelsOf("whitespace") - none is > -10 and < 10, "Spaces show though they never should.");
        }),
        ("rulers stand at their columns and at the file's longest line", desktop =>
        {
            // Other things in the code have its colour too.
            var none = desktop.PixelsOf("ruler");
            desktop.Settings.Set("editor.rulers", "10, x, 20");
            desktop.Draw();
            var each = (desktop.PixelsOf("ruler") - none) / 2;
            desktop.Check(each > 100, "There are not two rulers.");
            File.WriteAllText(Path.Combine(desktop.WorkspacePath, ".editorconfig"), "root = true\n[*.cs]\nmax_line_length = 30\n");
            File.WriteAllText(desktop.SecondPath, "class C { }");
            desktop.Open(desktop.SecondPath);
            desktop.Draw();
            desktop.Check(desktop.PixelsOf("ruler") - none > each * 2.8f, "The file's own ruler is missing.");
            desktop.Settings.Set("editor.fileRuler", false);
            desktop.Settings.Set("editor.rulers", string.Empty);
            desktop.Draw();
            desktop.Check(desktop.PixelsOf("ruler") - none < each / 2, "A ruler stayed.");
        }),
        ("the map shows the file, goes where it is pressed and paints only what changed", desktop =>
        {
            desktop.Rewrite(string.Concat(Enumerable.Range(1, 2000).Select(static line => $"class Name{line} {{ }}\n")));
            desktop.GoTo(1, 1);
            desktop.Turn(TimeSpan.FromSeconds(1));
            desktop.Check(desktop.MapIsDrawn, "The map is empty.");
            var painted = desktop.MapRowsPainted;
            desktop.Draw();
            desktop.Insert("x");
            desktop.Turn(TimeSpan.FromSeconds(1));
            desktop.Check(desktop.MapRowsPainted - painted is > 0 and <= 3, $"{desktop.MapRowsPainted - painted} rows were painted for a letter.");

            var keywords = desktop.KeywordPixels();
            desktop.PointAtMap(0.6f);
            desktop.Draw();
            desktop.Check(desktop.KeywordPixels() > keywords + 100, "The lines under the pointer are not shown.");
            desktop.PressMap(0.6f, 0.6f);
            desktop.Draw();
            var middle = desktop.FirstLine;
            desktop.Check(middle > 50, "The map does not lead anywhere.");
            desktop.PressMap(0.6f, 1.2f);
            desktop.Draw();
            desktop.Check(desktop.FirstLine > middle, "The view in the map cannot be pulled.");
            desktop.Run("view.codeMap");
            desktop.Draw();
            desktop.Check(!desktop.HasMap, "The map was not switched off.");
        }),
        ("the middle button scrolls while the pointer is away from where it was pressed", desktop =>
        {
            desktop.Rewrite(Blocks);
            desktop.GoTo(1, 1);
            desktop.Draw();
            desktop.PressMiddle(200);
            desktop.Turn(TimeSpan.FromMilliseconds(400));
            var held = desktop.FirstLine;
            desktop.Check(held > 3, "The text does not move.");
            desktop.ReleaseMiddle();
            desktop.Draw();
            var released = desktop.FirstLine;
            desktop.Turn(TimeSpan.FromMilliseconds(200));
            desktop.Check(desktop.FirstLine == released, "It goes on after the button went up.");

            desktop.PressMiddle(0);
            desktop.ReleaseMiddle();
            desktop.MoveFromMiddle(-200);
            desktop.Turn(TimeSpan.FromMilliseconds(400));
            desktop.Check(desktop.FirstLine < released, "A click does not have it go on.");
            var caret = desktop.Position;
            desktop.ClickText(desktop.FirstLine + 6, 3);
            released = desktop.FirstLine;
            desktop.Turn(TimeSpan.FromMilliseconds(200));
            desktop.Check(desktop.FirstLine == released && desktop.Position == caret, "The next click does not end it, or does more.");
        }),
        ("the wheel is faster with Alt", desktop =>
        {
            desktop.Rewrite(Blocks);
            desktop.GoTo(1, 1);
            desktop.Draw();
            desktop.TurnWheel("source", down: 1);
            desktop.Check(desktop.FirstLine == 3, "The wheel is not as fast as it was.");
            desktop.TurnWheel("source", down: 1, mods: Mods.Alt);
            desktop.Check(desktop.FirstLine == 18, $"The first line is {desktop.FirstLine}.");
        }),
        ("zen mode leaves only the code, in the middle, until Escape", desktop =>
        {
            var before = desktop.PlaceOf("source");
            desktop.Key(Key.K, Mods.Control);
            desktop.Key(Key.Z);
            // Windows tells the letter of a key after the key.
            desktop.Type('z');
            desktop.Draw();
            desktop.Draw();
            foreach (var part in (string[])["activity:app.settings", "project-pane", "panel:problems", $"document:{desktop.FirstPath}"])
                desktop.Check(!desktop.HasBox(part), $"{part} is still there.");
            desktop.Check(desktop.PlaceOf("source") is var (left, top) && left > 100 && top < before.Y && Math.Abs(left - desktop.RoomAfter("source")) < 40, "The code is not in the middle.");
            desktop.Type('x');
            desktop.Check(desktop.Text == "x" + DesktopFixture.InitialText, $"It is {desktop.Text} after a letter was typed.");
            desktop.Key(Key.Escape);
            desktop.Draw();
            desktop.Draw();
            desktop.Check(desktop.HasBox("activity:app.settings") && desktop.PlaceOf("source") == before, "The window did not come back.");
        }),
        ("what is only read has more air", desktop =>
        {
            var usual = desktop.LineDistance;
            desktop.ShowGenerated("class A\n{\n}\n");
            var airy = desktop.LineDistance;
            desktop.Check(airy > usual, "The lines are as near to each other as in other files.");
            desktop.Settings.Set("editor.readerMode", false);
            desktop.Draw();
            desktop.Check(desktop.LineDistance == usual, "The mode was not switched off.");
        }),
        ("only declarations are left when all is folded to them", desktop =>
        {
            desktop.Rewrite(Blocks + "class D\n{\n    int E()\n    {\n        return 1;\n    }\n}\n");
            desktop.Run("code.foldDefinitions");
            desktop.Draw();
            desktop.Check(desktop.RowCount == 9, $"{desktop.RowCount} rows are left.");
            desktop.Run("code.unfoldAll");
            desktop.Check(desktop.RowCount > 200, "They cannot be opened again.");
        }),
        ("a long file gets its colours and brackets bit by bit", desktop =>
        {
            // More than a few frames read, and less than the blinking caret would take to bring as many.
            const int Lines = 100_000;
            var limit = TimeSpan.FromSeconds(3);
            desktop.Settings.Set("editor.fontSize", 30);
            desktop.Settings.Set("editor.bracketColors", false);
            desktop.Settings.Set("editor.bracketLine", false);
            File.WriteAllText(desktop.SecondPath, string.Concat(Enumerable.Range(0, Lines).Select(static line => $"C({line}, (1), \"a text\");\n")) + "D((\"#336699\"));");
            desktop.Open(desktop.SecondPath);
            desktop.GoTo(Lines + 1, 1);
            desktop.WaitFor(() => desktop.PixelsOf(Ui.Hex(0x336699)) > 20, "The last colour does not show.", limit);
            var before = desktop.PixelsOf("depth.2");
            desktop.Settings.Set("editor.bracketColors", true);
            desktop.WaitFor(() => desktop.PixelsOf("depth.2") > before, "The last brackets have no colour.");
        }),
        ("a colour in the code has its square, and is picked there", desktop =>
        {
            const string Before = "var a = \"#336699\";";
            desktop.Rewrite(Before);
            desktop.Draw();
            desktop.Draw();
            desktop.Check(desktop.PixelsOf(Ui.Hex(0x336699)) > 20, "The colour does not show.");
            var (before, after) = (desktop.PointOf(1, 10).X, desktop.PointOf(1, 11).X);
            desktop.Check(after - before > desktop.PointOf(1, 9).X - desktop.PointOf(1, 8).X, "The square has no room.");
            desktop.PressColor(1, 10);
            desktop.WaitFor(() => desktop.HasBox("color-picker-square"), "The colour cannot be picked.");
            desktop.Drag("color-picker-square", "color-picker-hue");
            desktop.Draw();
            desktop.Check(desktop.Text != Before && desktop.Text.StartsWith("var a = \"#", StringComparison.Ordinal) && desktop.Text.Length == Before.Length, $"It was written as {desktop.Text}.");
            desktop.Key(Key.Escape);
            desktop.Draw();
            desktop.Draw();
            desktop.Check(!desktop.HasBox("color-picker-square"), "The picker stayed.");
            desktop.Key(Key.Z, Mods.Control);
            desktop.Check(desktop.Text == Before, "One step does not take it back.");
            desktop.Settings.Set("editor.colors", false);
            desktop.Draw();
            desktop.Check(desktop.PixelsOf(Ui.Hex(0x336699)) == 0, "The square stayed.");
        }),
        ("the window has the accent of its theme, and another one at once", desktop =>
        {
            const string Red = "#FF0000";
            var theme = WorkbenchData.Load().Themes["Dark"];
            desktop.Settings.Set("appearance.theme", theme.Id);
            Expect(theme);
            desktop.Settings.Set("appearance.accent", Red);
            Expect(theme.With(new ThemeChoices { Accent = Ui.Hex(0xFF0000) }));
            desktop.Settings.Set("appearance.accent", string.Empty);
            Expect(theme);

            void Expect(Theme wanted)
            {
                desktop.Draw();
                Same("The accent", wanted.Accent, desktop.Ink(Inks.Accent));
                Same("The ground", wanted.Ground, desktop.Ink(Inks.Window));
                var (red, green, blue) = desktop.ColorIn($"document:{desktop.FirstPath}", 0.5f, 0.02f);
                Same("The line on the open tab", wanted.Accent, new Color(red / 255f, green / 255f, blue / 255f, 1));
            }

            void Same(string what, Color wanted, Color seen) => desktop.Check(
                MathF.Abs(wanted.R - seen.R) < 0.01f && MathF.Abs(wanted.G - seen.G) < 0.01f && MathF.Abs(wanted.B - seen.B) < 0.01f, $"{what} is {Theme.HexOf(seen)}, not {Theme.HexOf(wanted)}.");
        }),
    ];
}

/// <summary>What the checks of the view need of the window.</summary>
internal sealed partial class DesktopFixture
{
    private static readonly Theme Dark = WorkbenchData.Load().Themes["Dark"];
    private (float X, float Y) _middle;

    public Settings Settings => workbench.Settings;
    public int HeaderCount => editor.Code.HeaderCount;
    public int RowCount => editor.Code.RowCount;
    public float RightEdge => BoxOf("source") is var box ? box.X + box.Width : 0;
    public float LineDistance => PointOf(2, 1).Y - PointOf(1, 1).Y is > 0 and var distance ? distance : editor.Code.CaretBox.Height;
    public bool HasMap => editor.Code.MapBox is not null;
    public long MapRowsPainted => editor.Code.MapRowsPainted;

    /// <summary>How much room is right of something in the window.</summary>
    public float RoomAfter(string id) => BoxOf(id) is var box ? graphics.Width - box.X - box.Width : 0;

    /// <summary>Whether there is anything in the map at its top.</summary>
    public bool MapIsDrawn
    {
        get
        {
            var box = editor.Code.MapBox!.Value;
            var pixels = graphics.ReadPixels();
            var shades = new HashSet<byte>();
            for (var y = (int)box.Y + 4; y < box.Y + 40; y++)
                for (var x = (int)box.X + 8; x < box.X + 40; x++) shades.Add(pixels[(y * (int)graphics.Width + x) * RgbaBytesPerPixel]);
            return shades.Max() - shades.Min() > SeenDifference;
        }
    }

    /// <summary>Gives the open file another text.</summary>
    public void Rewrite(string text)
    {
        Key(Fluxion.Platform.Key.A, Mods.Control);
        Insert(text);
        Draw();
    }

    public int PixelsOf(string code) => PixelsOf(Dark.CodeColors[code]);

    public void ShowGenerated(string text)
    {
        editor.Code.Document = EditorDocument.OpenGenerated("Read.cs", text);
        Refresh();
        Draw();
    }

    public void ClickHeader(int index)
    {
        var box = BoxOf("source");
        var (x, y) = (PointOf(1, 1).X + 40, box.Y + (index + 0.5f) * LineDistance);
        SendMouseButton(KeyAction.Press, x, y);
        SendMouseButton(KeyAction.Release, x, y);
    }

    private (float X, float Y) MapPoint(float down) => editor.Code.MapBox is { } box ? (box.X + box.Width / 2, box.Y + box.Height * down) : throw new InvalidOperationException("There is no map.");

    public void PointAtMap(float down)
    {
        MovePointer(MapPoint(down));
        Draw();
        Refresh();
    }

    public void PressMap(float from, float to)
    {
        var (start, end) = (MapPoint(from), MapPoint(to));
        SendMouseButton(KeyAction.Press, start.X, start.Y);
        Draw();
        if (from != to) MovePointer(end);
        SendMouseButton(KeyAction.Release, end.X, end.Y);
    }

    /// <summary>Presses the middle button in the code, and pulls it down.</summary>
    public void PressMiddle(float by)
    {
        var box = BoxOf("source");
        _middle = (box.X + box.Width / 2, box.Y + box.Height / 2);
        MovePointer(_middle);
        Draw();
        SendMouseButton(KeyAction.Press, _middle.X, _middle.Y, MouseButton.Middle);
        if (by != 0) MoveFromMiddle(by);
    }

    public void MoveFromMiddle(float by) => MovePointer((_middle.X, _middle.Y + by));

    public void ReleaseMiddle() => SendMouseButton(KeyAction.Release, _middle.X, _middle.Y, MouseButton.Middle);

    /// <summary>Presses the square of a colour that starts in a column.</summary>
    public void PressColor(int line, int column)
    {
        var (x, y) = TextPoint(line, column);
        MovePointer((x + 3, y + 8));
        Draw();
        SendMouseButton(KeyAction.Press, x + 3, y + 8);
        SendMouseButton(KeyAction.Release, x + 3, y + 8);
        Draw();
    }

    public Box BoxOf(string id)
    {
        Check(editor.Interface.BoxOf(System.Text.Encoding.UTF8.GetBytes(id), out var box), $"Missing UI element '{id}'.");
        return box;
    }
}
