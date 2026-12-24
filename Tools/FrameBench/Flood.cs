// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Diagnostics;
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Code.RendererCore.EditorView;
using Fluxion.Code.Workbench.Configuration;
using Fluxion.Code.Workbench.Shell;
using Fluxion.Core.Graphics;
using Fluxion.Platform;
using Event = Fluxion.Platform.Event;

/// <summary>How long the window is held while a program in the terminal writes without a stop, and how soon Ctrl+C ends that.</summary>
internal static class Flood
{
    private const string Shell = "cmd.exe /q /k prompt $g";
    private static readonly TimeSpan RunFor = TimeSpan.FromSeconds(10), Longest = TimeSpan.FromSeconds(20);

    public static void Measure()
    {
        var folder = Directory.CreateTempSubdirectory("fluxion-code-flood-bench-");
        try { Run(folder.FullName); }
        finally
        {
            // The shell stood in it, and ends a moment after the window.
            Thread.Sleep(500);
            folder.Delete(recursive: true);
        }
    }

    private static void Run(string folder)
    {
        File.WriteAllText(Path.Combine(folder, "settings.json"), $$"""{ "terminal.shell": "{{Shell}}" }""");
        var text = Path.Combine(folder, "lines.txt");
        File.WriteAllLines(text, Enumerable.Range(0, 20_000).Select(static line => $"\e[3{line % 8}m{line} \e[1mthe quick brown fox\e[0m jumps over the lazy dog"));
        using var context = Context.Create();
        var window = context.CreateWindow(new WindowOptions { Title = "Fluxion Code Flood Bench", Width = 1440, Height = 900, Visible = false });
        var (width, height) = window.FramebufferSize;
        using var graphics = GraphicsDevice.ForWindow((nint)window.NativeHandle, width, height, capture: true);
        var data = WorkbenchData.Load(userDirectory: folder);
        using var fonts = InterfaceFonts.Load(data.Fonts.Text, data.Fonts.Strong, data.Fonts.Code, data.Fonts.Slanted, data.IconFontFile);
        using var editor = new EditorView(graphics, fonts, EditorDocument.Open(text));
        using var workbench = new Workbench(context, window, graphics, editor, data, new WorkbenchOptions { WorkspaceRoot = folder });
        workbench.DrawPendingFrame();
        Press(Key.GraveAccent, Mods.Control);
        WaitForPrompt();

        foreach (var letter in "for /l %i in (0,0,1) do @type lines.txt")
            workbench.Handle(new Event { Kind = EventKind.Char, Window = window.Id, Character = new CharData { Codepoint = letter } });
        var screen = editor.Terminal.Session!.Screen;
        Press(Key.Enter);
        var clock = Stopwatch.StartNew();
        var holds = new List<double>();
        while (clock.Elapsed < RunFor)
        {
            var startedAt = Stopwatch.GetTimestamp();
            workbench.DrawPendingFrame();
            holds.Add(Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);
            Thread.Sleep(1);
        }

        var rows = Rows();
        clock.Restart();
        Press(Key.C, Mods.Control);
        WaitForPrompt();
        holds.Sort();
        Console.WriteLine($"{rows / RunFor.TotalSeconds:0} rows a second; window held p50 {At(0.5):0.0} ms  p95 {At(0.95):0.0} ms  p99 {At(0.99):0.0} ms  longest {holds[^1]:0.0} ms in {holds.Count} turns; Ctrl+C took {clock.ElapsedMilliseconds} ms");

        double At(double share) => holds[(int)Math.Ceiling(holds.Count * share) - 1];

        long Rows()
        {
            lock (screen.Gate) return screen.Dropped + screen.HistoryCount;
        }

        void Press(Key key, Mods mods = default) => workbench.Handle(new Event
        {
            Kind = EventKind.Key, Window = window.Id, Key = new KeyData { Key = key, Mods = mods, Action = KeyAction.Press },
        });

        void WaitForPrompt()
        {
            for (var waited = Stopwatch.StartNew(); waited.Elapsed < Longest; Thread.Sleep(1))
            {
                workbench.DrawPendingFrame();
                if (editor.Terminal.Session is not { Screen: var shown }) continue;
                lock (shown.Gate)
                {
                    var last = shown.Dropped + shown.HistoryCount + shown.Row;
                    if (shown.TextBetween((last, 0), (last, shown.Columns)) == ">") return;
                }
            }

            throw new TimeoutException("The shell shows no prompt.");
        }
    }
}
