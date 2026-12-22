// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Diagnostics;
using System.Runtime.InteropServices;

/// <summary>How long the program takes from being started to its window, and to the first picture in it.</summary>
internal static partial class Starting
{
    private const string User = "user32";
    private const int Runs = 9;
    private static readonly TimeSpan Longest = TimeSpan.FromSeconds(30);

    /// <param name="program">The program's file. It runs with settings of its own, so that nobody's session is touched.</param>
    public static void Measure(string program)
    {
        var folder = Directory.CreateTempSubdirectory("fluxion-code-start-bench-");
        try
        {
            var file = Path.Combine(folder.FullName, "Notes.cs");
            File.WriteAllText(file, string.Concat(Enumerable.Repeat("internal static class Notes { }\n", 200)));
            var user = folder.CreateSubdirectory("user").FullName;
            var times = Enumerable.Range(0, Runs + 1).Select(_ => Start(program, user, file)).ToArray();
            Console.WriteLine($"first     {Text(times[0])}");
            // The first one finds nothing in the system's cache.
            var later = times[1..];
            Console.WriteLine($"median    {Text((Middle(time => time.Window), Middle(time => time.Picture)))}");
            Console.WriteLine($"slowest   {Text((later.Max(time => time.Window), later.Max(time => time.Picture)))}");

            double Middle(Func<(double Window, double Picture), double> part) => later.Select(part).Order().ElementAt(Runs / 2);
            static string Text((double Window, double Picture) time) => $"window {time.Window,5:0} ms   picture {time.Picture,5:0} ms";
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static (double Window, double Picture) Start(string program, string user, string file)
    {
        var name = $"fluxion-code-started-{Guid.NewGuid():N}";
        using var started = new EventWaitHandle(false, EventResetMode.ManualReset, name);
        var clock = Stopwatch.StartNew();
        using var process = Process.Start(new ProcessStartInfo(program) { ArgumentList = { "--user-data", user, "--started", name, file } })
            ?? throw new IOException("The program did not start.");
        try
        {
            double? window = null;
            while (!started.WaitOne(1))
            {
                if (process.HasExited) throw new InvalidOperationException($"The program ended with {process.ExitCode}.");
                if (clock.Elapsed > Longest) throw new TimeoutException("The program showed no picture.");
                if (window is null && HasWindow((uint)process.Id)) window = clock.Elapsed.TotalMilliseconds;
            }

            var picture = clock.Elapsed.TotalMilliseconds;
            return (window ?? picture, picture);
        }
        finally
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
        }
    }

    private static unsafe bool HasWindow(uint process)
    {
        (uint Process, bool IsThere) search = (process, false);
        EnumWindows(&Look, (nint)(&search));
        return search.IsThere;
    }

    [UnmanagedCallersOnly]
    private static unsafe int Look(nint window, nint state)
    {
        var search = ((uint Process, bool IsThere)*)state;
        uint owner;
        _ = GetWindowThreadProcessId(window, &owner);
        if (owner == search->Process && IsWindowVisible(window) != 0) search->IsThere = true;
        return search->IsThere ? 0 : 1;
    }

    [LibraryImport(User)]
    private static unsafe partial int EnumWindows(delegate* unmanaged<nint, nint, int> look, nint state);

    [LibraryImport(User)]
    private static unsafe partial uint GetWindowThreadProcessId(nint window, uint* process);

    [LibraryImport(User)]
    private static partial int IsWindowVisible(nint window);
}
