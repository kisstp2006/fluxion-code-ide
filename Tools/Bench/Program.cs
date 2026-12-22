// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Diagnostics;
using Fluxion.Code.EditorCore.Text;

const int SourceLineCount = 20_000;
const int SampleCount = 9;
const string SourceLine = "var value = 42;\n";
const string TypedInput = "x";

var source = string.Concat(Enumerable.Repeat(SourceLine, SourceLineCount));
WarmUp(source);

var elapsedSamples = new double[SampleCount];
var allocatedSamples = new long[SampleCount];
for (var sample = 0; sample < SampleCount; sample++)
{
    var buffer = new EditorBuffer(source);
    var insertionPoint = SourceLine.Length * (SourceLineCount / 2);
    buffer.Select(insertionPoint, insertionPoint);

    var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
    var startedAt = Stopwatch.GetTimestamp();
    buffer.Insert(TypedInput, typed: true);
    buffer.Backspace();
    elapsedSamples[sample] = Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;
    allocatedSamples[sample] = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
}

var orderedElapsed = elapsedSamples.Order().ToArray();
var orderedAllocated = allocatedSamples.Order().ToArray();
var medianMilliseconds = orderedElapsed[SampleCount / 2];
var p95Milliseconds = orderedElapsed[(int)Math.Ceiling(SampleCount * 0.95) - 1];
var medianAllocated = orderedAllocated[SampleCount / 2];
var privateMemory = Process.GetCurrentProcess().PrivateMemorySize64;

Console.WriteLine($"Buffer type/backspace, {SourceLineCount} lines, {SampleCount} samples, 2 operations/sample");
Console.WriteLine($"Median: {medianMilliseconds / 2:0.000} ms/operation; p95 sample: {p95Milliseconds:0.000} ms/operation pair");
Console.WriteLine($"Median managed allocation: {medianAllocated} B/operation pair");
Console.WriteLine($"Source: {source.Length:N0} UTF-16 code units; process private bytes: {privateMemory:N0} B");

static void WarmUp(string source)
{
    var buffer = new EditorBuffer(source);
    var insertionPoint = source.Length / 2;
    buffer.Select(insertionPoint, insertionPoint);
    buffer.Insert("warm", typed: true);
    buffer.Undo();
    buffer.Insert("x", typed: true);
    buffer.Backspace();
    buffer.Undo();
    buffer.Undo();
}
