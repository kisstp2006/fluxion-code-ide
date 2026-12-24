// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Diagnostics;
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Code.RendererCore.EditorView;
using Fluxion.Code.Workbench.Configuration;
using Fluxion.Code.Workbench.Shell;
using Fluxion.Core.Graphics;
using Fluxion.Platform;
using Event = Fluxion.Platform.Event;

/// <summary>What a long Markdown text costs while it is shown beside itself as it is read.</summary>
internal static class Reading
{
    private const int Parts = 2_000, LinesInPart = 10, SampleCount = 300, Rounds = 3;
    private static readonly TimeSpan MostWait = TimeSpan.FromSeconds(10);

    public static void Measure()
    {
        var folder = Directory.CreateTempSubdirectory("fluxion-code-reading-bench-");
        try
        {
            var path = Path.Combine(folder.FullName, "Long.md");
            File.WriteAllText(path, string.Concat(Enumerable.Range(0, Parts).Select(static part =>
                $"## Part {part}\n\nSome **strong** words, *slanted* ones, `code` and [a link](#part-{part}) that go on until the row is full and one more is needed.\n\n- first\n- second\n\n```cs\nint value{part} = {part}; // a comment\n```\n")));
            Console.WriteLine($"{Parts * LinesInPart} lines of Markdown, with what they look like beside them or without");
            var (off, on) = (new Costs(), new Costs());
            for (var round = 0; round < Rounds; round++)
            {
                Measure(path, isShown: false, off);
                Measure(path, isShown: true, on);
            }

            Console.WriteLine($"  without  key and frame   {off.Typing}");
            Console.WriteLine($"  without  redraw          {off.Redrawing}");
            Console.WriteLine($"  with     key and frame   {on.Typing}");
            Console.WriteLine($"  with     result taken    {on.Arriving}");
            Console.WriteLine($"  with     redraw          {on.Redrawing}");
            Console.WriteLine($"  with     scroll          {on.Scrolling}");
            Console.WriteLine($"  a page is there after a median of {on.Waits.Order().ElementAt(on.Waits.Count / 2):0} ms");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private sealed class Costs
    {
        public Samples Typing { get; } = new();
        public Samples Arriving { get; } = new();
        public Samples Redrawing { get; } = new();
        public Samples Scrolling { get; } = new();
        /// <summary>The milliseconds from a key to its page.</summary>
        public List<double> Waits { get; } = [];
    }

    private static void Measure(string path, bool isShown, Costs costs)
    {
        using var context = Context.Create();
        var window = context.CreateWindow(new WindowOptions { Title = "Fluxion Code Reading Bench", Width = 1440, Height = 900, Visible = false });
        var (width, height) = window.FramebufferSize;
        using var graphics = GraphicsDevice.ForWindow((nint)window.NativeHandle, width, height, capture: true);
        var data = WorkbenchData.Load();
        using var fonts = InterfaceFonts.Load(data.Fonts.Text, data.Fonts.Strong, data.Fonts.Code, data.Fonts.Slanted, data.IconFontFile);
        using var editor = new EditorView(graphics, fonts, EditorDocument.Open(path));
        using var workbench = new Workbench(context, window, graphics, editor, data);
        var key = new Event { Kind = EventKind.Char, Window = window.Id, Character = new CharData { Codepoint = 'x' } };
        var erase = new Event { Kind = EventKind.Key, Window = window.Id, Key = new KeyData { Key = Key.Backspace, Action = KeyAction.Press } };
        var refresh = new Event { Kind = EventKind.Refresh, Window = window.Id };
        // Down and up in turns, by enough that other rows are in view each time.
        var (down, up) = (Wheel(-10), Wheel(10));
        editor.GoTo(Parts * LinesInPart / 2 + 3, 1);
        if (isShown) workbench.Run("markdown.preview");
        Frame(refresh);
        Await(null);

        for (var index = -SampleCount / 4; index < SampleCount; index++)
        {
            var before = workbench.Markdown?.Page;
            var typed = Stopwatch.GetTimestamp();
            if (index < 0) Frame(index % 2 == 0 ? key : erase);
            else costs.Typing.Take(() => Frame(index % 2 == 0 ? key : erase));
            if (isShown) Await(before, index < 0 ? null : costs.Arriving);
            if (isShown && index >= 0) costs.Waits.Add(Stopwatch.GetElapsedTime(typed).TotalMilliseconds);
        }

        for (var index = 0; index < SampleCount; index++) costs.Redrawing.Take(() => Frame(refresh));
        for (var index = 0; index < SampleCount; index++) costs.Scrolling.Take(() => Frame(index % 2 == 0 ? down : up));

        Event Wheel(float notches) => new() { Kind = EventKind.Scroll, Window = window.Id, Scroll = new ScrollData { Y = notches } };

        // Draws until another page than the one before is shown.
        void Await(MarkdownPage? before, Samples? samples = null)
        {
            for (var waited = Stopwatch.StartNew(); isShown && workbench.Markdown?.Page == before; Thread.Sleep(1))
            {
                if (waited.Elapsed > MostWait) throw new InvalidOperationException("The Markdown was not read.");
                if (!workbench.HasPosts) continue;
                if (samples is null) workbench.DrawPendingFrame();
                else samples.Take(workbench.DrawPendingFrame);
            }
        }

        void Frame(Event happened)
        {
            workbench.Handle(happened);
            workbench.DrawPendingFrame();
        }
    }
}
