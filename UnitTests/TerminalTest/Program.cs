// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Diagnostics;
using System.Text;
using Fluxion.Code.Terminal;

var checks = new (string Name, Action Run)[]
{
    ("text wraps, scrolls into the history and keeps its rows' numbers", Wrapping),
    ("the caret moves, and lines and cells are erased, put in and taken out", Moving),
    ("colours and styles come from the palette and beyond it", Colors),
    ("a program's own screen leaves the usual one as it was", OwnScreen),
    ("wide, joined and cut characters", Characters),
    ("a part of the screen scrolls by itself", ScrolledPart),
    ("questions are answered, and what is unknown is left out", Questions),
    ("another size keeps the text and the caret's line", Sizes),
    ("output cut at any byte makes the same screen", AnyCut),
    ("a shell runs in it, takes what is typed and ends", Shell),
    ("closing one that never ends does not wait for it", NeverEnding),
    ("a shell that is closed as it starts ends too", ClosedAtOnce),
};
foreach (var (name, run) in checks)
{
    run();
    Console.WriteLine($"PASS {name}");
}

Console.WriteLine($"{checks.Length} terminal checks passed.");

static void Wrapping()
{
    var screen = Written(5, 2, "abcdefg\r\nxy\r\nz");
    Equal(2, screen.HistoryCount);
    Equal("abcdefg\nxy\nz", All(screen));
    Equal("fg\nx", screen.TextBetween((1, 0), (2, 1)));
    screen = new TerminalScreen(5, 1, history: 2);
    Write(screen, "1\r\n2\r\n3\r\n4");
    Equal(1L, screen.Dropped);
    Equal("2\n3\n4", All(screen));
    // A row that is just full does not scroll before there is more.
    Equal(0, Written(3, 1, "abc").HistoryCount);
    Equal((2, 7), Written(20, 1, "a C:\\x b").WordAt(0, 4) is var word ? (word.Start, word.End + 1) : default);
}

static void Moving()
{
    Equal("aXc", All(Written(5, 1, "abc\e[2GX")));
    Equal("a", All(Written(5, 1, "abc\e[2G\e[K")));
    Equal("  c", All(Written(5, 1, "abc\e[2G\e[1K")));
    Equal("a  bc", All(Written(5, 1, "abc\e[2G\e[2@")));
    Equal("ad", All(Written(5, 1, "abcd\e[2G\e[2P")));
    Equal("a  d", All(Written(5, 1, "abcd\e[2G\e[2X")));
    Equal("1\n\n2\n3", All(Written(5, 4, "1\r\n2\r\n3\e[2;1H\e[L")));
    var screen = Written(5, 3, "1\r\n2\r\n3\e[1;1H\e[M");
    Equal("2\n3", All(screen));
    Equal(0, screen.HistoryCount);
    Equal((3, 1), At(Written(5, 3, "\e[2;4H")));
    Equal((4, 2), At(Written(5, 3, "\e[99;99H")));
    Equal((1, 0), At(Written(5, 3, "\e[2G\e7\e[3;3H\e8")));
}

static void Colors()
{
    var cells = Written(9, 1, "\e[31ma\e[1;42mb\e[38;5;200mc\e[48;2;1;2;3md\e[0me\e[97mf\e[7mg").RowAt(0).Cells;
    Equal(1, cells[0].Ink.Index);
    Equal(2, cells[1].Ground.Index);
    True((cells[1].Style & CellStyle.Bold) != 0);
    Equal(200, cells[2].Ink.Index);
    Equal(((byte)1, (byte)2, (byte)3), cells[3].Ground.Parts);
    True(cells[4].Ink.IsDefault && cells[4].Ground.IsDefault && cells[4].Style == CellStyle.None);
    Equal(15, cells[5].Ink.Index);
    True((cells[6].Style & CellStyle.Inverse) != 0);
}

static void OwnScreen()
{
    var screen = Written(6, 2, "ab\e[?1049h\e[Hedit\r\n1\r\n2\r\n3");
    True(screen.HasOwnScreen);
    Equal(0, screen.HistoryCount);
    Equal("2\n3", All(screen));
    Write(screen, "\e[?1049lc");
    True(!screen.HasOwnScreen);
    Equal("abc", All(screen));
}

static void Characters()
{
    var screen = Written(6, 1, "日a👍e\u0301");
    Equal((6 - 1, 0), At(screen));
    Equal("日a👍e", All(screen));
    // Half of a wide character is none.
    Equal(" xa", All(Written(6, 1, "日a\e[2Gx")));
    Equal("árvíztűrő", All(Written(12, 1, "árvíztűrő")));
    Equal("┌─┐x", All(Written(6, 1, "\e(0lqk\e(Bx")));
}

static void ScrolledPart()
{
    var screen = Written(5, 4, "1\r\n2\r\n3\r\n4\e[2;3r\e[3;1H\nX");
    Equal("1\n3\nX\n4", All(screen));
    Equal(0, screen.HistoryCount);
    Equal("1\n\n2\n4", All(Written(5, 4, "1\r\n2\r\n3\r\n4\e[2;3r\e[2;1H\eM")));
}

static void Questions()
{
    var answers = new StringBuilder();
    var screen = new TerminalScreen(10, 3) { Answer = text => answers.Append(text) };
    Write(screen, "ab\e[6n\e[5n\e]0;Title\a\e]52;c;c2VjcmV0\a\eP1;2|x\e\\\e[?9999h\e[1;2;3zc");
    Equal("\e[1;3R\e[0n", answers.ToString());
    Equal("Title", screen.Title);
    Equal("abc", All(screen));
}

static void Sizes()
{
    var screen = Written(6, 3, "1\r\n2\r\n3");
    screen.Resize(4, 2);
    Equal(1, screen.HistoryCount);
    Equal("1\n2\n3", All(screen));
    Equal((1, 1), At(screen));
    screen.Resize(8, 5);
    Write(screen, "x");
    Equal("1\n2\n3x", All(screen));
}

static void AnyCut()
{
    var output = Encoding.UTF8.GetBytes("ő\e[31m日本\e[2;3H\e]0;név\a👍\e[Kvége\r\nsor\e[1;1H\e[1Mx");
    var expected = Written(12, 3, Encoding.UTF8.GetString(output));
    for (var cut = 1; cut < output.Length; cut++)
    {
        var screen = new TerminalScreen(12, 3);
        screen.Write(output.AsSpan(0, cut));
        screen.Write(output.AsSpan(cut));
        Equal(All(expected), All(screen));
        Equal(expected.Title, screen.Title);
    }
}

static void Shell()
{
    var ended = new TaskCompletionSource<int>();
    using var session = new TerminalSession("cmd.exe /q /k prompt $g", Path.GetTempPath(), 80, 20, 100, static () => { }, code => ended.TrySetResult(code));
    WaitFor(session, ">");
    session.Send("echo szia & exit 7\r");
    True(ended.Task.Wait(TimeSpan.FromSeconds(20)));
    Equal(7, ended.Task.Result);
    lock (session.Screen.Gate) True(All(session.Screen).Split('\n').Any(line => line.Trim() == "szia"));
}

static void NeverEnding()
{
    var session = new TerminalSession("ping.exe -t 127.0.0.1", Path.GetTempPath(), 80, 20, 100, static () => { }, static _ => { });
    WaitFor(session, "127.0.0.1");
    var clock = Stopwatch.StartNew();
    session.Resize(100, 30);
    session.Dispose();
    True(clock.ElapsedMilliseconds < 200);
}

static void ClosedAtOnce()
{
    const int Shells = 60;
    var folder = Directory.CreateTempSubdirectory("fluxion-code-terminal-test-");
    for (var shell = 0; shell < Shells; shell++)
    {
        var session = new TerminalSession("cmd.exe /q /k prompt $g", folder.FullName, 80, 20, 100, static () => { }, static _ => { });
        // From before it speaks to its console to after.
        Thread.Sleep(shell % 30);
        session.Dispose();
    }

    // A shell that stays holds the folder it runs in.
    for (var clock = Stopwatch.StartNew(); folder.Exists; Thread.Sleep(20), folder.Refresh())
        try { folder.Delete(); }
        catch (IOException) when (clock.Elapsed < TimeSpan.FromSeconds(20)) { }
}

static void WaitFor(TerminalSession session, string text)
{
    for (var clock = Stopwatch.StartNew(); clock.Elapsed < TimeSpan.FromSeconds(20); Thread.Sleep(10))
        lock (session.Screen.Gate)
            if (All(session.Screen).Contains(text, StringComparison.Ordinal)) return;
    throw new InvalidOperationException($"'{text}' was not shown: {All(session.Screen)}");
}

static TerminalScreen Written(int columns, int rows, string output)
{
    var screen = new TerminalScreen(columns, rows);
    Write(screen, output);
    return screen;
}

static void Write(TerminalScreen screen, string output) => screen.Write(Encoding.UTF8.GetBytes(output));

static string All(TerminalScreen screen) =>
    screen.TextBetween((screen.Dropped, 0), (screen.Dropped + screen.HistoryCount + screen.Rows - 1, screen.Columns)).TrimEnd('\n');

static (int, int) At(TerminalScreen screen) => (screen.Column, screen.Row);

static void True(bool value)
{
    if (!value) throw new InvalidOperationException("Expected condition to be true.");
}

static void Equal<T>(T expected, T actual)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new InvalidOperationException($"Expected <{expected}> but received <{actual}>.");
}
