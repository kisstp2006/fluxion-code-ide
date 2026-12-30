// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Diagnostics;
using Fluxion.Code.Tooling.Client;
using Fluxion.Code.Tooling.Contracts;

const int WarmUps = 3;
const int Samples = 20;
const int SoughtLetters = 6;
// Long enough for the analysis to be at work when the completion is asked for.
var headStart = TimeSpan.FromMilliseconds(30);

// Whole words, words by their starts, and letters that many names have.
string[] SoughtNames = ["Entity", "render", "Transform", "eventq", "stream", "_count", "aBuffer", "WorldS"];

if (args.Length is not (4 or 5))
{
    Console.Error.WriteLine("Pass the language host's assembly, a solution, one of its C# files, a text in it to type after,\n" +
        "and optionally a folder to remember projects in.");
    return 2;
}

var (solution, path) = (Path.GetFullPath(args[1]), Path.GetFullPath(args[2]));
var folder = Path.GetDirectoryName(solution)!;
var source = File.ReadAllText(path).ReplaceLineEndings("\n");
var at = source.IndexOf(args[3], StringComparison.Ordinal);
if (at < 0) throw new ArgumentException($"The file does not hold \"{args[3]}\".");
at += args[3].Length;

using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(5));
await using var host = new LanguageHost(Path.GetFullPath(args[0]), folder, Console.Error.WriteLine, args.ElementAtOrDefault(4));
var revision = 0L;
var sought = "c";

var opened = Stopwatch.GetTimestamp();
var known = await SolutionReader.ReadAsync(solution, limit.Token);
Console.WriteLine($"solution of {known.Projects.Length} read in {Stopwatch.GetElapsedTime(opened).TotalMilliseconds:0} ms");
opened = Stopwatch.GetTimestamp();
var model = await Ask(LanguageOperation.Open);
Console.WriteLine($"service started and {model.Projects.Length} projects open in {Stopwatch.GetElapsedTime(opened).TotalMilliseconds:0} ms");
// Projects that were remembered may be older than the file.
if (!model.Projects.Any(project => project.Documents.Contains(path, StringComparer.OrdinalIgnoreCase))) await Ask(LanguageOperation.Refresh);
Console.WriteLine($"first symbols         {await Time(LanguageOperation.Symbols):0} ms");
Console.WriteLine($"first completion      {await Time(LanguageOperation.Complete):0} ms");
Console.WriteLine($"first analysis        {await Time(LanguageOperation.Analyze):0} ms");
Console.WriteLine($"first analyzers       {await Time(LanguageOperation.Lint):0} ms");
// As after each file that comes or goes.
Console.WriteLine($"projects read again   {await Time(LanguageOperation.Refresh):0} ms, {await Time(LanguageOperation.Refresh):0} ms");
// Letter for letter, as they are typed.
var letters = 0;
await Measure("symbols, each letter", () =>
{
    var name = SoughtNames[letters / SoughtLetters % SoughtNames.Length];
    sought = name[..Math.Min(name.Length, letters++ % SoughtLetters + 1)];
    return Time(LanguageOperation.Symbols, edits: false);
}, SoughtNames.Length * SoughtLetters);
await Measure("completion alone", () => Time(LanguageOperation.Complete));
await Measure("analysis alone", () => Time(LanguageOperation.Analyze));
await Measure("analyzers alone", () => Time(LanguageOperation.Lint));
await Measure("completion, analysing", async () =>
{
    revision++;
    using var newer = CancellationTokenSource.CreateLinkedTokenSource(limit.Token);
    var analysis = Task.WhenAll(Ask(LanguageOperation.Analyze, newer.Token), Ask(LanguageOperation.Lint, newer.Token));
    await Task.Delay(headStart);
    var elapsed = await Time(LanguageOperation.Complete);
    // Newer text comes, and nobody wants to know of this one any more.
    newer.Cancel();
    try { await analysis; }
    catch (OperationCanceledException) { }
    return elapsed;
});
await Measure("hover, analysing", async () =>
{
    revision++;
    using var newer = CancellationTokenSource.CreateLinkedTokenSource(limit.Token);
    var analysis = Task.WhenAll(Ask(LanguageOperation.Analyze, newer.Token), Ask(LanguageOperation.Lint, newer.Token));
    await Task.Delay(headStart);
    var elapsed = await Time(LanguageOperation.Inspect, edits: false);
    // Newer text comes, and nobody wants to know of this one any more.
    newer.Cancel();
    try { await analysis; }
    catch (OperationCanceledException) { }
    return elapsed;
});
return 0;

async Task Measure(string name, Func<Task<double>> sample, int samples = Samples)
{
    for (var index = 0; index < WarmUps; index++) await sample();
    var times = new List<double>();
    for (var index = 0; index < samples; index++) times.Add(await sample());
    times.Sort();
    Console.WriteLine($"{name,-21} p50 {times[samples / 2]:0} ms  p95 {times[(int)(samples * 0.95) - 1]:0} ms  most {times[^1]:0} ms");
}

async Task<double> Time(LanguageOperation operation, bool edits = true)
{
    // Each question is about newer text, as it is for one who types.
    if (edits) revision++;
    var startedAt = Stopwatch.GetTimestamp();
    var reply = await Ask(operation);
    if (operation == LanguageOperation.Complete && reply.Completion is null) throw new InvalidOperationException("Nothing was completed.");
    return Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;
}

async Task<LanguageReply> Ask(LanguageOperation operation, CancellationToken stop = default)
{
    var text = $"{source.AsSpan(0, at)} // {revision}\n{source.AsSpan(at)}";
    var isOpen = operation == LanguageOperation.Open;
    var reply = await host.RequestAsync(new LanguageRequest(ToolingProtocol.Version, 0, operation, solution, "Release", null, isOpen ? null : path, at,
        isOpen ? [] : [new DocumentSnapshot(path, revision, text)]) { Name = sought }, stop.CanBeCanceled ? stop : limit.Token);
    return reply.Error is { } error ? throw new InvalidOperationException(error) : reply;
}
