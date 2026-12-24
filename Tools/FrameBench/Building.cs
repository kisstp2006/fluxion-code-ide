// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Diagnostics;
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Code.RendererCore.EditorView;
using Fluxion.Code.Workbench.Configuration;
using Fluxion.Code.Workbench.Shell;
using Fluxion.Core.Graphics;
using Fluxion.Platform;
using Event = Fluxion.Platform.Event;

/// <summary>How long the window is held while a large solution is built, and while a build never ends and is stopped.</summary>
internal static class Building
{
    private const int Projects = 12, FilesEach = 30;
    private const double Frame = 1000.0 / 60;
    private static readonly TimeSpan Longest = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan StuckFor = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan KeyInterval = TimeSpan.FromMilliseconds(120);

    public static void Measure(string host, string logger)
    {
        foreach (var isStuck in (bool[])[false, true])
        {
            var folder = Directory.CreateTempSubdirectory("fluxion-code-build-bench-");
            try { Run(folder.FullName, isStuck, new ToolingPaths(host, logger)); }
            finally
            {
                try { folder.Delete(recursive: true); }
                catch (IOException error) { Console.WriteLine($"left behind: {error.Message}"); }
            }
        }
    }

    private static void Run(string folder, bool isStuck, ToolingPaths tooling)
    {
        var solution = Write(folder, isStuck);
        Thread.CurrentThread.Priority = ThreadPriority.AboveNormal;
        using var context = Context.Create();
        var window = context.CreateWindow(new WindowOptions { Title = "Fluxion Code Build Bench", Width = 1440, Height = 900, Visible = false });
        var (width, height) = window.FramebufferSize;
        using var graphics = GraphicsDevice.ForWindow((nint)window.NativeHandle, width, height, capture: true);
        var data = WorkbenchData.Load();
        using var fonts = InterfaceFonts.Load(data.Fonts.Text, data.Fonts.Strong, data.Fonts.Code, data.Fonts.Slanted, data.IconFontFile);
        using var editor = new EditorView(graphics, fonts, EditorDocument.Open(Path.Combine(folder, "Notes.txt")));
        using var workbench = new Workbench(context, window, graphics, editor, data, new WorkbenchOptions { WorkspaceRoot = folder, WorkspaceProject = solution, Tooling = tooling });
        for (var frame = 0; frame < 50 || workbench.IsReadingProjects; frame++)
        {
            Step(isKey: false);
            Thread.Sleep(1);
        }

        Press(Key.F6);
        var clock = Stopwatch.StartNew();
        var holds = new List<double>();
        var longest = new List<(double Milliseconds, double At, int Collections)>();
        var keys = 0;
        TimeSpan? stoppedAt = null;
        double? stopping = null;
        while (workbench.IsBuilding && clock.Elapsed < Longest || clock.Elapsed < TimeSpan.FromSeconds(1))
        {
            var isKey = clock.Elapsed > keys * KeyInterval;
            if (isKey) keys++;
            if (isStuck && stoppedAt is null && clock.Elapsed > StuckFor)
            {
                stoppedAt = clock.Elapsed;
                stopping = Timed(() => Press(Key.F5, Mods.Shift));
            }

            var collections = GC.CollectionCount(0);
            var hold = Timed(() => Step(isKey));
            holds.Add(hold);
            if (hold > Frame) longest.Add((hold, clock.Elapsed.TotalSeconds, GC.CollectionCount(0) - collections));
            Thread.Sleep(1);
        }

        var worked = holds.Where(hold => hold > 0.1).Order().ToArray();
        Console.WriteLine($"{(isStuck ? "stuck build" : $"build of {Projects} projects")}: {(workbench.IsBuilding ? "STILL RUNNING after" : "over after")} {clock.Elapsed.TotalSeconds:0.0} s, " +
            $"{keys} keys  p50 {At(0.5)}  p95 {At(0.95)}  p99 {At(0.99)}  longest {At(1)}");
        foreach (var hold in longest.OrderByDescending(hold => hold.Milliseconds).Take(8))
            Console.WriteLine($"  {hold.Milliseconds,6:0.0} ms at {hold.At:0.0} s{(hold.Collections > 0 ? ", with a collection" : string.Empty)}");
        if (stoppedAt is { } at) Console.WriteLine($"  Stop took {stopping:0.0} ms of the window, and the build was over {(clock.Elapsed - at).TotalMilliseconds:0} ms later");

        string At(double share) => $"{worked[(int)Math.Ceiling(worked.Length * share) - 1]:0.0} ms";

        void Step(bool isKey)
        {
            if (isKey) workbench.Handle(new Event { Kind = EventKind.Char, Window = window.Id, Character = new CharData { Codepoint = 'x' } });
            workbench.DrawPendingFrame();
        }

        void Press(Key key, Mods mods = default) => workbench.Handle(new Event { Kind = EventKind.Key, Window = window.Id, Key = new KeyData { Key = key, Mods = mods, Action = KeyAction.Press } });
    }

    private static double Timed(Action work)
    {
        var start = Stopwatch.GetTimestamp();
        work();
        return Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }

    private static string Write(string folder, bool isStuck)
    {
        File.WriteAllText(Path.Combine(folder, "Notes.txt"), string.Empty);
        var count = isStuck ? 1 : Projects;
        var endless = isStuck ? "<Target Name=\"Wait\" Condition=\"'$(DesignTimeBuild)' != 'true'\" BeforeTargets=\"CoreCompile\"><Exec Command=\"ping -t 127.0.0.1\" /></Target>" : string.Empty;
        for (var project = 0; project < count; project++)
        {
            var own = Directory.CreateDirectory(Path.Combine(folder, $"Part{project}")).FullName;
            File.WriteAllText(Path.Combine(own, $"Part{project}.csproj"),
                $"<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>{endless}</Project>");
            for (var file = 0; file < (isStuck ? 1 : FilesEach); file++)
                File.WriteAllText(Path.Combine(own, $"File{file}.cs"),
                    $"namespace Part{project}; public class File{file} {{ {string.Concat(Enumerable.Range(0, 60).Select(index => $"public int M{index}(int a) {{ {(index % 12 == 0 ? "int unused; " : string.Empty)}return a + {index}; }} "))} }}");
        }

        var solution = Path.Combine(folder, "Parts.slnx");
        File.WriteAllText(solution, $"<Solution>{string.Concat(Enumerable.Range(0, count).Select(project => $"<Project Path=\"Part{project}/Part{project}.csproj\" />"))}</Solution>");
        return solution;
    }
}
