// SPDX-License-Identifier: MIT OR Apache-2.0
namespace Fluxion.Code.EditorCore.Text;

public sealed record EditorBufferOptions
{
    public static EditorBufferOptions Default { get; } = new();

    public int InitialGapCapacity { get; init; } = 1024;
    public double GapGrowthRatio { get; init; } = 0.125;
    public int MaximumHistoryEntries { get; init; } = 400;
    public long MaximumHistoryBytes { get; init; } = 8 * 1024 * 1024;
    public TimeSpan TypingCoalesceInterval { get; init; } = TimeSpan.FromMilliseconds(600);
}
