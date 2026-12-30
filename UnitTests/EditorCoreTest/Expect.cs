// SPDX-License-Identifier: MIT OR Apache-2.0
namespace Fluxion.Code.EditorCore.Tests;

internal static class Expect
{
    public static void True(bool value)
    {
        if (!value) throw new InvalidOperationException("Expected condition to be true.");
    }

    /// <summary>Counts the processor's time, which other programs on a busy computer hardly make longer.</summary>
    public static T Within<T>(TimeSpan limit, Func<T> work)
    {
        var before = Environment.CpuUsage.TotalTime;
        var result = work();
        var taken = Environment.CpuUsage.TotalTime - before;
        return taken < limit ? result : throw new InvalidOperationException($"It took {taken.TotalMilliseconds:0} ms of the processor's time, and may take {limit.TotalMilliseconds:0}.");
    }

    public static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Expected <{expected}> but received <{actual}>.");
    }
}
