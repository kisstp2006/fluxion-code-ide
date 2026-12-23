// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Diagnostics;
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Code.RendererCore.EditorView;
using Fluxion.Code.Workbench.Configuration;
using Fluxion.Code.Workbench.Shell;
using Fluxion.Core.Graphics;
using Fluxion.Platform;
using Event = Fluxion.Platform.Event;

if (args is ["building", var buildHost, var logger])
{
    Building.Measure(Path.GetFullPath(buildHost), Path.GetFullPath(logger));
    return;
}

if (args is ["start", var program])
{
    Starting.Measure(Path.GetFullPath(program));
    return;
}

if (args is ["terminal"])
{
    Flood.Measure();
    return;
}

if (args is ["words"])
{
    Words.Measure();
    return;
}

if (args is [var host, var solution, var file, ..])
{
    Loading.Measure(Path.GetFullPath(host), Path.GetFullPath(solution), Path.GetFullPath(file), args.ElementAtOrDefault(3));
    return;
}

const int WarmUpFrames = 200;
const int SampleCount = 600;
const int Rounds = 3;
int[] lineCounts = [200, 5_000, 20_000];

// Lengths take turns, so a machine that slows down or speeds up does so for all of them.
var typing = lineCounts.ToDictionary(lines => lines, _ => new Samples());
var redrawing = lineCounts.ToDictionary(lines => lines, _ => new Samples());
for (var round = 0; round < Rounds; round++)
    foreach (var lines in lineCounts) Measure(lines, typing[lines], redrawing[lines]);

Console.WriteLine($"{Rounds} rounds of {SampleCount} frames in a hidden 1440x900 window");
foreach (var lines in lineCounts)
{
    Console.WriteLine($"{lines,6} lines  key and frame  {typing[lines]}");
    Console.WriteLine($"{lines,6} lines  redraw         {redrawing[lines]}");
}

static void Measure(int lines, Samples typing, Samples redrawing)
{
    var folder = Directory.CreateTempSubdirectory("fluxion-code-bench-");
    try
    {
        var path = Path.Combine(folder.FullName, "Long.cs");
        File.WriteAllText(path, string.Concat(Enumerable.Range(0, lines).Select(line => $"        var value{line} = Compute({line}, \"text\");\n")));
        using var context = Context.Create();
        var window = context.CreateWindow(new WindowOptions { Title = "Fluxion Code Frame Bench", Width = 1440, Height = 900, Visible = false });
        var (width, height) = window.FramebufferSize;
        using var graphics = GraphicsDevice.ForWindow((nint)window.NativeHandle, width, height, capture: true);
        var data = WorkbenchData.Load();
        using var fonts = InterfaceFonts.Load(data.Fonts.Text, data.Fonts.Strong, data.Fonts.Code, data.IconFontFile);
        using var editor = new EditorView(graphics, fonts, EditorDocument.Open(path));
        using var workbench = new Workbench(context, window, graphics, editor, data, new WorkbenchOptions { WorkspaceRoot = folder.FullName });
        var refresh = new Event { Kind = EventKind.Refresh, Window = window.Id };
        var key = new Event { Kind = EventKind.Char, Window = window.Id, Character = new CharData { Codepoint = 'x' } };
        var erase = new Event { Kind = EventKind.Key, Window = window.Id, Key = new KeyData { Key = Key.Backspace, Action = KeyAction.Press } };

        editor.GoTo(lines / 2, 1);
        for (var frame = 0; frame < WarmUpFrames; frame++) Frame(frame % 2 == 0 ? key : erase);
        // A key and its erasure take turns, so the line stays as long as it was.
        for (var frame = 0; frame < SampleCount; frame++) typing.Take(() => Frame(frame % 2 == 0 ? key : erase));
        for (var frame = 0; frame < WarmUpFrames; frame++) Frame(refresh);
        for (var frame = 0; frame < SampleCount; frame++) redrawing.Take(() => Frame(refresh));

        void Frame(Event happened)
        {
            workbench.Handle(happened);
            workbench.DrawPendingFrame();
        }
    }
    finally
    {
        folder.Delete(recursive: true);
    }
}

internal sealed class Samples
{
    private readonly List<double> _milliseconds = new(SampleRoom);
    private readonly List<long> _bytes = new(SampleRoom);
    private const int SampleRoom = 4096;

    public void Take(Action frame)
    {
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var startedAt = Stopwatch.GetTimestamp();
        frame();
        var elapsed = Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;
        _bytes.Add(GC.GetAllocatedBytesForCurrentThread() - allocated);
        _milliseconds.Add(elapsed);
    }

    public override string ToString() =>
        $"p50 {At(_milliseconds, 0.5):0.00} ms  p95 {At(_milliseconds, 0.95):0.00} ms  allocated p50 {At(_bytes, 0.5)} B  p95 {At(_bytes, 0.95)} B";

    private static T At<T>(List<T> samples, double share) => samples.Order().ElementAt((int)Math.Ceiling(samples.Count * share) - 1);
}
