// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Numerics;
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Code.EditorCore.Languages;
using Fluxion.Code.EditorCore.Text;
using static Fluxion.Code.EditorCore.Tests.Expect;

namespace Fluxion.Code.EditorCore.Tests;

/// <summary>What a view of a text is worked out from: its rows, its blocks, its brackets and its colours.</summary>
internal static class ViewTests
{
    public static readonly (string Name, Action Run)[] All =
    [
        ("folds, empty rows and wrapped lines make one list of rows", RowsTogether),
        ("a long line goes on in rows below it, as far in as it starts", Wrapping),
        ("wrapped lines follow edits as if they were wrapped anew", WrapsFollowEdits),
        ("what is drawn between letters takes room, and moves with them", InsetsFollowEdits),
        ("the depth of lines follows edits", DepthsFollowEdits),
        ("the headers of the blocks around a line", HeadersOfBlocks),
        ("bodies fold and declarations stay", FoldBodies),
        ("brackets have a depth, but for those in strings and comments", DepthOfBrackets),
        ("the depth of brackets follows edits, and pairs are found by it", BracketsFollowEdits),
        ("brackets are read a part at a time, and what is read costs no room", BracketsReadOn),
        ("a map of rows shows where the view is, and goes where it is pressed", MapOfRows),
        ("colours are found as each language writes them", FindColors),
        ("a colour is written back as it was written", WriteColors),
        ("line ends that differ from the file's are known until it is saved", OddLineEnds),
        ("the longest line comes from .editorconfig", LongestLines),
    ];

    private static readonly LanguageDefinition CSharp = new()
    {
        Name = "C#", LineComment = "//", BlockCommentStart = "/*", BlockCommentEnd = "*/", Quotes = "\"'", LongQuotes = ["\"\"\""], PlainQuotes = ["@\"", "$@\"", "@$\""], StatementEnd = ";",
        Containers = ["namespace", "class", "struct", "record", "interface", "enum"],
    };

    private static readonly string[] Pieces = ["", "x", "\n", "    ", "a\n    b", "{", "}", "(", ")", "\"", "/*", "*/", "// ", "\n\n\n", "a row of several words, and more", "\t", "é漢字", "#FF8040 "];

    /// <summary>Edits a text at random places, undoing now and then, and looks at it after each.</summary>
    private static void EditAtRandom(EditorBuffer buffer, int steps, Action look)
    {
        var random = new Random(11);
        for (var step = 0; step < steps; step++)
        {
            switch (random.Next(8))
            {
                case 0: buffer.Undo(); break;
                case 1: buffer.Redo(); break;
                default:
                    var start = random.Next(buffer.Length + 1);
                    buffer.Select(start, Math.Min(buffer.Length, start + random.Next(8)));
                    buffer.Insert(Pieces[random.Next(Pieces.Length)]);
                    break;
            }

            // Several edits may come between two frames.
            if (random.Next(3) > 0) look();
        }

        look();
    }

    // ---- Rows

    private static string Shown(RowMap rows) =>
        string.Join(" ", Enumerable.Range(0, rows.RowCount).Select(row => rows.LineAt(row) is { } line ? rows.PartAt(row) is > 0 and var part ? $"{line}.{part}" : $"{line}" : "-"));

    private static LineWraps Wrapped(EditorBuffer buffer, float columns)
    {
        var wraps = new LineWraps(buffer);
        wraps.Wrap(columns, tabWidth: 4, static letter => letter[0] > 0x2E80 ? 2 : 1);
        return wraps;
    }

    private static void RowsTogether()
    {
        var buffer = new EditorBuffer("0\n1 aaaa bbbb cccc\n2\n3 aaaa bbbb\n4\n5 aaaa bbbb");
        var wraps = Wrapped(buffer, 7);
        var rows = new RowMap();
        rows.Build(6, [], [], wraps);
        Equal("0 1 1.1 1.2 2 3 3.1 4 5 5.1", Shown(rows));
        Equal((1, 4, 5, 8), (rows.RowOf(1), rows.RowOf(2), rows.RowOf(3), rows.RowOf(5)));
        Equal((1, 3, 1, 2), (rows.RowsOf(0), rows.RowsOf(1), rows.RowsOf(2), rows.RowsOf(5)));
        Equal((1, 1, 5), (rows.NearestLineAt(2), rows.NearestLineAt(3), rows.NearestLineAt(99)));

        // A wrapped line in a fold is gone, and one that is folded from keeps its rows.
        rows.Build(6, [(1, 2), (4, 5)], [], wraps);
        Equal("0 1 1.1 1.2 3 3.1 4", Shown(rows));
        Equal((1, 6), (rows.RowOf(2), rows.RowOf(5)));
        rows.Build(6, [(0, 3)], [(1, 9), (4, 2), (6, 1)], wraps);
        Equal("0 - - 4 5 5.1 -", Shown(rows));
        Equal((3, 0), (rows.RowOf(4), rows.RowOf(2)));
        rows.Build(1, [], [(0, 1)], null);
        Equal("- 0", Shown(rows));
    }

    private static string[] RowsOf(EditorBuffer buffer, LineWraps wraps, int line) =>
        [.. Enumerable.Range(0, wraps.RowsOf(line)).Select(part => wraps.PartOf(line, part)).Select(part => $"{part.Indent}:{buffer.TextIn(part.Start, part.End - part.Start)}")];

    private static void Wrapping()
    {
        Wraps(10, "short", "0:short");
        Wraps(10, "exactly 10", "0:exactly 10");
        // It breaks after a space, and spaces that find no room hang over.
        Wraps(10, "some words in a row", "0:some words ", "0:in a row");
        Wraps(10, "    if (one) two", "0:    if ", "4:(one) ", "4:two");
        // Without a space, after a mark; without either, anywhere.
        Wraps(10, "alpha.beta.gamma", "0:alpha.", "0:beta.gamma");
        Wraps(10, "abcdefghijklmnopqrstuvwxyz", "0:abcdefghij", "0:klmnopqrst", "0:uvwxyz");
        // A tab reaches its stop, and a wide letter takes two columns.
        Wraps(10, "\tab cdefg", "0:\tab ", "4:cdefg");
        Wraps(10, "漢字漢字漢字漢", "0:漢字漢字漢", "0:字漢");
        // An indentation that leaves too little is not kept.
        Wraps(10, "        abc def", "0:        ", "0:abc def");
        // A letter of several characters stays whole.
        Wraps(5, "abc👍🏽de", "0:abc👍🏽", "0:de");
        Wraps(4, "abc👍🏽de", "0:abc", "0:👍🏽de");

        static void Wraps(float columns, string text, params string[] rows)
        {
            var buffer = new EditorBuffer(text);
            Equal(string.Join("|", rows), string.Join("|", RowsOf(buffer, Wrapped(buffer, columns), 0)));
        }

        var three = new EditorBuffer("some words in a row");
        var wraps = Wrapped(three, 10);
        Equal((0, 0, 1, 1), (wraps.PartAt(0, 0), wraps.PartAt(0, 10), wraps.PartAt(0, 11), wraps.PartAt(0, 19)));
        wraps.Wrap(0, 4, static _ => 1);
        Equal(1, wraps.RowsOf(0));
    }

    private static void WrapsFollowEdits()
    {
        var buffer = new EditorBuffer("one two three four five\n    six seven eight nine ten\n\nlast");
        var wraps = Wrapped(buffer, 12);
        buffer.Changed += wraps.Follow;
        EditAtRandom(buffer, 3000, () =>
        {
            wraps.Update();
            var fresh = Wrapped(buffer, 12);
            for (var line = 0; line < buffer.LineCount; line++) Equal(string.Join("|", RowsOf(buffer, fresh, line)), string.Join("|", RowsOf(buffer, wraps, line)));
        });
    }

    private static void InsetsFollowEdits()
    {
        var source = new ColorReader([new ColorForm { Start = "#" }]);
        var buffer = new EditorBuffer("a #FF0000 b #00FF00\n#0000FF\n");
        var insets = new Insets(buffer, source);
        buffer.Changed += insets.Follow;
        Equal((0, 0), insets.ReadOn(3));
        Equal("2 12", string.Join(" ", insets.All.Select(static inset => inset.Offset)));
        Equal((1, 2), insets.ReadOn(100));
        True(insets.IsRead && insets.ReadOn(100) is null);
        Equal("2 12 20", string.Join(" ", insets.All.Select(static inset => inset.Offset)));
        Equal((1, 2), (insets.FirstFrom(3), insets.FirstFrom(20)));
        EditAtRandom(buffer, 3000, () => Equal(string.Join(" ", Fresh(buffer).All), string.Join(" ", insets.All)));

        // It may be edited while it is still being read.
        var random = new Random(5);
        var part = new Insets(buffer, source);
        buffer.Changed += change => part.Follow(change);
        EditAtRandom(buffer, 3000, () =>
        {
            part.ReadOn(random.Next(30));
            var end = part.IsRead ? int.MaxValue : buffer.LineStart(part.LinesRead);
            Equal(string.Join(" ", Fresh(buffer).All.Where(inset => inset.Offset < end)), string.Join(" ", part.All));
            if (part.IsRead) part = new Insets(buffer, source);
        });

        // A row has less room for letters where something is drawn between them.
        var text = new EditorBuffer("ab #FF0000 cd");
        var wraps = new LineWraps(text);
        wraps.Wrap(13, 4, static _ => 1);
        Equal(1, wraps.RowsOf(0));
        wraps.Insets = new Insets(text, source);
        wraps.Wrap(13, 4, static _ => 1);
        True(wraps.Update() && wraps.RowsOf(0) == 1);
        wraps.Insets.ReadOn(100);
        wraps.Reread(0, 0);
        True(wraps.Update());
        Equal("0:ab #FF0000 |0:cd", string.Join("|", RowsOf(text, wraps, 0)));

        Insets Fresh(EditorBuffer of)
        {
            var made = new Insets(of, source);
            made.ReadOn(int.MaxValue);
            return made;
        }
    }

    // ---- Blocks

    private static void DepthsFollowEdits()
    {
        var buffer = new EditorBuffer("a\n    b\n\n\tc\n  \td\n   ");
        var depths = new LineDepths(buffer, 4);
        buffer.Changed += depths.Follow;
        Equal("0a 4b - 4c 4d -", Shown(depths));
        EditAtRandom(buffer, 3000, () => Equal(Shown(new LineDepths(buffer, 4)), Shown(depths)));

        static string Shown(LineDepths depths) => string.Join(" ", Enumerable.Range(0, depths.Count).Select(line => depths.IsWritten(line) ? $"{depths.DepthOf(line)}{depths.FirstOf(line)}" : "-"));
    }

    private static void HeadersOfBlocks()
    {
        const string Braces = """
            namespace N
            {
                class A
                {
                    void B(int a,
                        int b)
                    {
                        if (a)
            #if DEBUG
                        // said
                            x();
                        } else {
                            y();
                        }

                    }

                    int c;
                }
            }
            """;
        Equal("", Headers(Braces, 0));
        Equal("0", Headers(Braces, 2));
        Equal("0 2 4 7", Headers(Braces, 10));
        Equal("0 2 4 11", Headers(Braces, 12));
        // The brace that ends a block is still in it, and so is an empty line above it.
        Equal("0 2 4", Headers(Braces, 14));
        Equal("0 2 4", Headers(Braces, 15));
        Equal("0 2", Headers(Braces, 16));
        Equal("0 2", Headers(Braces, 17));
        Equal("0", Headers(Braces, 19));
        Equal("0 2", Headers("class A\n{\n    int[] B()\n    {\n        x();\n    }\n}", 4));
        Equal("0", Headers("int[] a = new int[2]\n{\n    1,\n    2,\n};", 3));
        // What only has a bracket has no name to show.
        Equal("0 1", Headers("root:\n  \"items\": [\n    1,\n    {\n      \"a\": 1\n    }\n  ]", 4));
        Equal("0 2", Headers("class A:\n    a = 1\n    def b():\n\n        # said\n        c()", 5));
        Equal("", Headers("a\nb\n\n", 2));

        static string Headers(string text, int line)
        {
            var found = new List<int>();
            BlockHeaders.Read(new LineDepths(new EditorBuffer(text.ReplaceLineEndings("\n")), 4), line, found);
            return string.Join(" ", found);
        }
    }

    private static void FoldBodies()
    {
        const string Text = """
            using System;
            namespace N
            {
                public class A<T>(int a) : B
                {
                    public A() {
                        a();
                    }

                    void C<T>() where T : class
                    {
                        if (a)
                        {
                            b();
                        }
                    }

                    enum D
                    {
                        E,
                    }
                }
            }
            """;
        Equal("5-6 9-15", Bodies(Text, CSharp));
        Equal("1-2", Bodies("// said\nstruct foo *bar(int a) {\n    b;", CSharp));
        // Without words for them, what is outermost stays open.
        Equal("1-2 4-5", Bodies("{\n  \"a\": {\n    \"b\": 1\n  },\n  \"c\": [\n    1\n  ]\n}", null));

        static string Bodies(string text, LanguageDefinition? language) =>
            string.Join(" ", new FoldRegions(new EditorBuffer(text.ReplaceLineEndings("\n")), 4).Bodies(language).Select(static region => $"{region.First}-{region.Last}"));
    }

    // ---- Brackets

    /// <summary>The text with a digit for each bracket that counts: how deep it is, or a cross where it has no other half.</summary>
    private static string Depths(EditorBuffer buffer, BracketDepths brackets)
    {
        var text = buffer.Text.ToCharArray();
        var found = new List<CodeBracket>();
        for (var line = 0; line < buffer.LineCount; line++) brackets.Read(line, found);
        foreach (var bracket in found) text[bracket.Offset] = bracket.Depth < 0 ? 'x' : (char)('0' + Math.Min(bracket.Depth, 9));
        return new string(text);
    }

    private static void DepthOfBrackets()
    {
        Is("a(b[c]) { }", "a0b1c10 0 0");
        Is("a(\n{\n}\n)", "a0\n1\n1\n0");
        Is("f(\"(\", '(', @\"C:\\\", 1) // (\ng(/* (\n( */ 2)", "f0\"(\", '(', @\"C:\\\", 10 // (\ng0/* (\n( */ 20");
        Is("(\"\"\"\n( \"\n\"\"\")(\"\\\"(\")", "0\"\"\"\n( \"\n\"\"\"00\"\\\"(\"0");
        Is("$@\"\n(\"\"(\" + (1)", "$@\"\n(\"\"(\" + 010");
        // One without its other half is passed over: what comes after it is as deep as before.
        Is(") (a) } {", "x 0a0 x 0");

        static void Is(string text, string expected)
        {
            var buffer = new EditorBuffer(text);
            Equal(expected, Depths(buffer, new BracketDepths(buffer, CSharp)));
        }
    }

    private static void BracketsFollowEdits()
    {
        var buffer = new EditorBuffer("a {\n    b(\"c\");\n    /* d\n    */ e[1];\n}\n");
        var brackets = new BracketDepths(buffer, CSharp);
        buffer.Changed += brackets.Follow;
        EditAtRandom(buffer, 4000, () =>
        {
            var fresh = Depths(buffer, new BracketDepths(buffer, CSharp));
            // The end may be looked at before the start.
            brackets.Read(buffer.LineCount - 1, []);
            Equal(fresh, Depths(buffer, brackets));
        });

        // What a comment's mark changes is all below it, though no bracket came or went.
        var said = new EditorBuffer("a\nb(\nc)\n");
        var below = new BracketDepths(said, CSharp);
        said.Changed += below.Follow;
        Equal("a\nb0\nc0\n", Depths(said, below));
        said.Select(1, 1);
        said.Insert("/*");
        Equal("a/*\nb(\nc)\n", Depths(said, below));
        said.Undo();
        Equal("a\nb0\nc0\n", Depths(said, below));

        var marked = new EditorBuffer("a { b(c, [d]\n  \")\") { e } }\nf");
        var pairs = new BracketDepths(marked, CSharp);
        Equal((2, 26), pairs.PairAround(4)!.Value);
        Equal((5, 18), pairs.PairAround(8)!.Value);
        Equal((9, 11), pairs.PairAround(10)!.Value);
        Equal((20, 24), pairs.PairAround(22)!.Value);
        True(pairs.PairAround(0) is null && pairs.PairAround(27) is null && pairs.PairAround(marked.Length) is null);
        // The bracket after the caret goes before the one ahead of it.
        Equal((2, 26), pairs.MatchAt(2)!.Value);
        Equal((26, 2), pairs.MatchAt(27)!.Value);
        Equal((18, 5), pairs.MatchAt(18)!.Value);
        True(pairs.MatchAt(17) is null && pairs.MatchAt(marked.Length) is null);
    }

    // ---- The map

    private static void BracketsReadOn()
    {
        var buffer = new EditorBuffer("(\n[\n{\n}\n]\n)");
        var brackets = new BracketDepths(buffer, CSharp);
        buffer.Changed += brackets.Follow;
        True(brackets.IsReadTo(0) && !brackets.IsReadTo(1));
        True(!brackets.ReadOn(2) && brackets.IsReadTo(2) && !brackets.IsReadTo(3));
        True(brackets.ReadOn(10) && brackets.IsReadTo(5));
        // An edit that leaves what is open as it was has only its own line read again.
        buffer.Select(2, 2);
        buffer.Insert("x");
        True(!brackets.IsReadTo(2) && brackets.ReadOn(1));
        buffer.Insert("{");
        True(!brackets.ReadOn(1) && brackets.ReadOn(10));

        var found = new List<CodeBracket>();
        var before = 0L;
        for (var turn = 0; turn < 2; turn++)
        {
            found.Clear();
            before = GC.GetAllocatedBytesForCurrentThread();
            for (var line = 0; line < buffer.LineCount; line++) brackets.Read(line, found);
        }

        Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Equal(7, found.Count);
    }

    private static void MapOfRows()
    {
        // All of a short text is in it.
        var few = new RowsMap(rows: 50, rowHeight: 2, height: 400, top: 10, rowsInView: 20);
        Equal((0f, 20f, 40f), (few.FirstRow, few.ViewY, few.ViewHeight));
        Equal(25, few.RowAt(50));
        Equal(49, few.RowAt(399));

        // A long one moves along: both ends of it are reached with the view's.
        var start = new RowsMap(10_000, 2, 400, 0, 20);
        Equal((0f, 0f), (start.FirstRow, start.ViewY));
        var end = new RowsMap(10_000, 2, 400, 9_999, 20);
        Equal(360f, end.ViewY);
        True(Math.Abs(end.FirstRow - 9_819) < 0.01f);
        foreach (var top in (float[])[0, 17, 5_000, 9_999])
        {
            var map = new RowsMap(10_000, 2, 400, top, 20);
            True(Math.Abs(map.TopFor(map.ViewY) - top) < 0.1f);
            True(Math.Abs((top - map.FirstRow) * 2 - map.ViewY) < 0.01f);
        }

        Equal((0f, 9_999f), (start.TopFor(-50), start.TopFor(5_000)));
        Equal(0f, new RowsMap(1, 2, 400, 0, 20).TopFor(10));
    }

    // ---- Colours

    private static readonly ColorForm Hex = new() { Start = "#" }, Quoted = new() { Start = "#", After = "\"" }, New = new() { Start = "new Color(", Suffix = "f" },
        Argb = new() { Start = "Color.FromArgb(", Parts = "argb", Most = 255 }, Row = new() { Start = "[", Words = ["color", "tint"] }, Bits = new() { Start = "Color.Hex(0x" };

    private static void FindColors()
    {
        Finds([Hex], "a = #FF8000 #f80 #FF800080 #12345 #GG0000 #FF8000x", (4, 7, 1, 0.5f, 0, 1), (12, 4, 1, 0.53f, 0, 1), (17, 9, 1, 0.5f, 0, 0.5f));
        Finds([Quoted], "\"#FF0000\" // #00FF00", (1, 7, 1, 0, 0, 1));
        Finds([New], "x = new Color(1, 0.5f, .25f) + new Color(a, 1, 1) + new Color(0, 0, 1, 0.5f);", (4, 24, 1, 0.5f, 0.25f, 1), (52, 24, 0, 0, 1, 0.5f));
        // Whole numbers above one are of 255.
        Finds([New], "new Color(255, 0, 0x80)", (0, 23, 1, 0, 0.5f, 1));
        Finds([Bits], "Color.Hex(0xFF8000) Color.Hex(0xF80) Color.Hex(0xFF800080)", (0, 18, 1, 0.5f, 0, 1), (37, 20, 1, 0.5f, 0, 0.5f));
        Finds([Argb], "Color.FromArgb(128, 255, 0, 0) Color.FromArgb(0, 0, 255) Color.FromArgb(300, 0, 0)", (0, 30, 1, 0, 0, 0.5f), (31, 25, 0, 0, 1, 1));
        // Numbers alone could be anything: a word tells that they are a colour.
        Finds([Row], "\"baseColor\": [1, 0, 0], \"size\": 3", (13, 9, 1, 0, 0, 1));
        Finds([Row], "\"position\": [1, 0, 0]\n\"color\": [1, 0]");
        Finds([Row, Hex], "tint [0, 1, 0]\n[1, 1, 1] #000", (5, 9, 0, 1, 0, 1), (25, 4, 0, 0, 0, 1));

        static void Finds(ColorForm[] forms, string text, params (int Start, int Length, float Red, float Green, float Blue, float Alpha)[] expected)
        {
            var reader = new ColorReader(forms);
            var found = new List<Inset>();
            reader.Read(text, 100, found);
            Equal(string.Join(" ", expected.Select(static color => color.Start + 100)), string.Join(" ", found.Select(static inset => inset.Offset)));
            foreach (var color in expected)
            {
                var (length, value, _) = reader.At(text, color.Start)!.Value;
                Equal(color.Length, length);
                True(Vector4.Distance(value, new Vector4(color.Red, color.Green, color.Blue, color.Alpha)) < 0.01f);
            }
        }
    }

    private static void WriteColors()
    {
        var color = new Vector4(1, 0.5f, 0.2f, 0.4f);
        Is(Hex, "#FF0000", color, "#FF8033");
        Is(Hex, "#ff000080", color, "#ff803366");
        // Three digits stay three where that says it all.
        Is(Hex, "#abc", new Vector4(1, 0, 0.2f, 1), "#f03");
        Is(Hex, "#ABC", color, "#FF8033");
        Is(Bits, "Color.Hex(0x00AACC", color, "Color.Hex(0xFF8033");
        Is(Bits, "Color.Hex(0x00AACC", Vector4.One, "Color.Hex(0xFFFFFF");
        Is(New, "new Color(1, 0f,  0.123f)", color, "new Color(1, 0.5f,  0.2f)");
        Is(New, "new Color(255, 0, 0, 255)", color, "new Color(255, 128, 51, 102)");
        Is(New, "new Color(0, 0, 0, 1)", color, "new Color(1, 0.5f, 0.2f, 0.4f)");
        Is(Argb, "Color.FromArgb(255, 1, 2, 3)", color, "Color.FromArgb(102, 255, 128, 51)");
        Is(Row, "[1, 0.333, 0]", color with { X = 1 / 3f }, "[0.333, 0.5, 0.2]");

        static void Is(ColorForm form, string old, Vector4 color, string expected)
        {
            var reader = new ColorReader([form with { Words = [] }]);
            var (length, _, hasAlpha) = reader.At(old, 0)!.Value;
            Equal(old.Length, length);
            var written = reader.Write(old, color);
            Equal(expected, written);
            Equal(hasAlpha, reader.At(written, 0)!.Value.HasAlpha);
        }
    }

    // ---- Files

    private static void OddLineEnds()
    {
        var folder = Directory.CreateTempSubdirectory("fluxion-line-ends-");
        try
        {
            var path = Path.Combine(folder.FullName, "a.txt");
            File.WriteAllText(path, "a\r\nb\nc\r\nd\re\r\n");
            var document = EditorDocument.Open(path);
            Equal("- LF - CR - -", Ends(document));
            document.Buffer.Select(0, 0);
            document.Insert("new\n");
            Equal("- - LF - CR - -", Ends(document));
            // One that is deleted does not come back with another.
            document.Buffer.Select(document.Buffer.LineEnd(2), document.Buffer.LineEnd(2) + 1);
            document.Insert("\n");
            Equal("- - - - CR - -", Ends(document));
            document.Save();
            Equal("- - - - - - -", Ends(document));
            Equal("new\r\na\r\nb\r\nc\r\nd\r\ne\r\n", File.ReadAllText(path));
            // What another program wrote has its own.
            File.WriteAllText(path, "a\r\nb\nc\r\n");
            document.Reload();
            Equal("- LF - -", Ends(document));
            File.WriteAllText(path, "a\nb\n");
            document.Reload();
            Equal("- - -", Ends(document));
            document.Buffer.Select(0, 0);
            document.Insert("c\n");
            document.Save();
            Equal("c\na\nb\n", File.ReadAllText(path));
        }
        finally
        {
            folder.Delete(recursive: true);
        }

        static string Ends(EditorDocument document) => string.Join(" ", Enumerable.Range(0, document.LineCount).Select(line => document.OddLineEndOf(line) ?? "-"));
    }

    private static void LongestLines()
    {
        Equal(100, EditorConfig.LongestLine(new Dictionary<string, string> { ["max_line_length"] = "100" }));
        foreach (var other in (string[])["off", "-1", "0", ""]) True(EditorConfig.LongestLine(new Dictionary<string, string> { ["max_line_length"] = other }) is null);
        True(EditorConfig.LongestLine(new Dictionary<string, string>()) is null);
    }
}
