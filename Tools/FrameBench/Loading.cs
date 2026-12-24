// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Diagnostics;
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Code.RendererCore.EditorView;
using Fluxion.Code.Workbench.Configuration;
using Fluxion.Code.Workbench.Shell;
using Fluxion.Core.Graphics;
using Fluxion.Platform;
using Event = Fluxion.Platform.Event;

/// <summary>How long the window is held while a solution loads, is compiled and is typed in.</summary>
internal static class Loading
{
    private static readonly TimeSpan Length = TimeSpan.FromSeconds(40);
    private static readonly TimeSpan KeyInterval = TimeSpan.FromMilliseconds(120);
    private const string Typed = "var text = string.Concat(\"a\", \"b\"); ";

    public static void Measure(string host, string solution, string file, string? memory)
    {
        // As the window's thread is while the program runs.
        Thread.CurrentThread.Priority = ThreadPriority.AboveNormal;
        using var context = Context.Create();
        var window = context.CreateWindow(new WindowOptions { Title = "Fluxion Code Frame Bench", Width = 1440, Height = 900, Visible = false });
        var (width, height) = window.FramebufferSize;
        using var graphics = GraphicsDevice.ForWindow((nint)window.NativeHandle, width, height, capture: true);
        var data = WorkbenchData.Load();
        using var fonts = InterfaceFonts.Load(data.Fonts.Text, data.Fonts.Strong, data.Fonts.Code, data.Fonts.Slanted, data.IconFontFile);
        using var editor = new EditorView(graphics, fonts, EditorDocument.Open(file));
        var clock = Stopwatch.StartNew();
        using var workbench = new Workbench(context, window, graphics, editor, data, new WorkbenchOptions
        {
            WorkspaceRoot = Path.GetDirectoryName(solution), WorkspaceProject = solution, Tooling = new ToolingPaths(host, string.Empty, memory),
        });
        Console.WriteLine($"opened in {clock.Elapsed.TotalMilliseconds:0} ms");
        editor.GoTo(editor.Document.LineCount / 2, 1);
        var holds = new List<(double Milliseconds, double At, int Collections)>();
        var keys = 0;
        while (clock.Elapsed < Length)
        {
            var startedAt = Stopwatch.GetTimestamp();
            var collections = GC.CollectionCount(0);
            var isKey = clock.Elapsed > keys * KeyInterval;
            if (isKey) workbench.Handle(new Event { Kind = EventKind.Char, Window = window.Id, Character = new CharData { Codepoint = Typed[keys++ % Typed.Length] } });
            workbench.DrawPendingFrame();
            holds.Add((Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds, clock.Elapsed.TotalSeconds, GC.CollectionCount(0) - collections));
            Thread.Sleep(1);
        }

        var worked = holds.Where(hold => hold.Milliseconds > 0.1).Select(hold => hold.Milliseconds).Order().ToArray();
        Console.WriteLine($"{worked.Length} frames with {keys} keys in {Length.TotalSeconds} s  p50 {At(0.5)}  p95 {At(0.95)}  p99 {At(0.99)}  longest {At(1)}");
        foreach (var hold in holds.OrderByDescending(hold => hold.Milliseconds).Take(8))
            Console.WriteLine($"  {hold.Milliseconds,7:0.0} ms at {hold.At:0.00} s{(hold.Collections > 0 ? ", with a collection" : string.Empty)}");

        string At(double share) => $"{worked[(int)Math.Ceiling(worked.Length * share) - 1]:0.0} ms";
    }
}
