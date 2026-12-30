// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Diagnostics;
using Fluxion.Code.Workbench.Workspace;

/// <summary>How long the window waits for the files of each letter that is typed in the search box.</summary>
internal static class Finding
{
    private static readonly string[] Words = ["Scene", "Workbench", "Render", "Light", "Sound", "Shader", "Mesh", "Editor", "Panel", "Timeline", "Import", "Physics"];
    private static readonly string[] Queries = ["workbenchpanel", "scenelight.cs", "sr", "importsound"];
    private const int Rounds = 20;

    public static void Measure()
    {
        foreach (var count in (int[])[5_000, 50_000, 200_000])
        {
            var files = Enumerable.Range(0, count).Select(static number => $@"C:\Work\Code\{Words[number % 7]}\{Words[number % 11]}{Words[number % 12]}{number}.cs").ToArray();
            var times = new List<double>();
            foreach (var query in Enumerable.Repeat(Queries, Rounds).SelectMany(static queries => queries))
                for (var letters = 1; letters <= query.Length; letters++)
                {
                    var started = Stopwatch.GetTimestamp();
                    WorkspaceFiles.Rank(@"C:\Work", files, query[..letters], 200);
                    times.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                }

            // The first round has the code made.
            times.RemoveRange(0, times.Count / Rounds);
            times.Sort();
            Console.WriteLine($"{count,7} files: {times[times.Count / 2]:0.00} ms a letter in the middle, {times[times.Count * 95 / 100]:0.00} ms p95");
        }
    }
}
