// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Diagnostics;
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Code.RendererCore.EditorView;
using Fluxion.Code.Workbench.Shell;
using Fluxion.Core.Graphics;
using Fluxion.Platform;
using Event = Fluxion.Platform.Event;
using FontFace = Fluxion.RendererCore.Fonts.Font;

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
        using var font = new FontFace(File.ReadAllBytes(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "consola.ttf")));
        var themes = Path.Combine(AppContext.BaseDirectory, "Data", "Base", "Themes");
        var dark = Path.Combine(themes, "Dark.theme");
        using var editor = new EditorView(graphics, font, EditorDocument.Open(path), dark);
        using var workbench = new Workbench(context, window, graphics, editor, folder.FullName,
            File.ReadAllText(dark), File.ReadAllText(Path.Combine(themes, "Light.theme")));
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

file sealed class Samples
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
