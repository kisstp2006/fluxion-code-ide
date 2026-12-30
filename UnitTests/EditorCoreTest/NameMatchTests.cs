// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.EditorCore.Search;
using static Fluxion.Code.EditorCore.Tests.Expect;

namespace Fluxion.Code.EditorCore.Tests;

internal static class NameMatchTests
{
    public static readonly (string Name, Action Run)[] All = [("names are found by their start, their words and their letters, in this order", Ranks)];

    private static void Ranks()
    {
        Equal(NameRank.Equal, NameMatch.Of("Buffer", "buffer"));
        Equal(NameRank.Starts, NameMatch.Of("BufferView", "buffer"));
        Equal(NameRank.StartsWords, NameMatch.Of("CSharpSession", "cses"));
        Equal(NameRank.StartsWords, NameMatch.Of("CSharpSession", "CSS"));
        Equal(NameRank.StartsWords, NameMatch.Of("read_all_lines", "ral"));
        Equal(NameRank.StartsWords, NameMatch.Of("Go to line", "gtl"));
        Equal(NameRank.ContainsWord, NameMatch.Of("EditorBuffer", "buf"));
        Equal(NameRank.Contains, NameMatch.Of("Unbuffered", "buf"));
        Equal(NameRank.LaterWords, NameMatch.Of("OldCSharpSession", "cses"));
        Equal(NameRank.InOrder, NameMatch.Of("Scattered", "std"));
        Equal(NameRank.None, NameMatch.Of("Buffer", "bufx"));
        Equal(NameRank.None, NameMatch.Of("Buffer", "fub"));
        // Nothing asked for fits everything.
        Equal(NameRank.Starts, NameMatch.Of("Buffer", ""));
    }
}
