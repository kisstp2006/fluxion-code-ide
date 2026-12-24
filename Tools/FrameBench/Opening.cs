// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Diagnostics;
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Code.RendererCore.EditorView;
using Fluxion.Code.Workbench.Configuration;
using Fluxion.Code.Workbench.Shell;
using Fluxion.Core.Graphics;
using Fluxion.Platform;

/// <summary>When each thing of a solution is there after it was opened: the first time, and once it is remembered.</summary>
internal static class Opening
{
    private static readonly TimeSpan LongestWait = TimeSpan.FromMinutes(3);

    public static void Measure(string host, string solution, string file)
    {
        // As the window's thread is while the program runs.
        Thread.CurrentThread.Priority = ThreadPriority.AboveNormal;
        var memory = Directory.CreateTempSubdirectory("fluxion-code-bench-");
        try
        {
            Open("first time", host, solution, file, memory.FullName);
            Open("remembered", host, solution, file, memory.FullName);
        }
        finally
        {
            memory.Delete(recursive: true);
        }
    }

    private static void Open(string name, string host, string solution, string file, string memory)
    {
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

        // One that is there before the one it comes after has the same time.
        (string Name, Func<bool> IsThere)[] steps =
        [
            ("its tree", () => workbench.HasSolutionTree), ("its projects", () => workbench.HasLanguage),
            ("its first colors", () => workbench.HasFirstColors), ("the compiler's own", () => workbench.HasCompilerColors), ("read to the end", () => workbench.HasLanguage && !workbench.IsReadingProjects),
        ];
        var times = new double[steps.Length];
        var longest = 0.0;
        while (times.Contains(0) && clock.Elapsed < LongestWait)
        {
            var startedAt = Stopwatch.GetTimestamp();
            workbench.DrawPendingFrame();
            longest = Math.Max(longest, Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);
            for (var step = 0; step < steps.Length; step++)
                if (times[step] == 0 && steps[step].IsThere()) times[step] = clock.Elapsed.TotalSeconds;
            Thread.Sleep(1);
        }

        Console.WriteLine($"{name}: {string.Join(", ", steps.Select((step, index) => $"{step.Name} {(times[index] > 0 ? $"{times[index]:0.0} s" : "never")}"))}; longest frame {longest:0} ms");
    }
}
