// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Runtime.InteropServices;

namespace Fluxion.Code.EditorCore.Text;

/// <summary>Lists that have an entry for each line of a text.</summary>
internal static class LineList
{
    /// <summary>Makes or takes room below a line for as many lines as came or went there. What is known of the others moves with them.</summary>
    public static void Resize<T>(List<T> lines, int line, int difference)
    {
        if (difference < 0) lines.RemoveRange(line + 1, -difference);
        if (difference <= 0) return;
        var count = lines.Count;
        CollectionsMarshal.SetCount(lines, count + difference);
        var all = CollectionsMarshal.AsSpan(lines);
        all[(line + 1)..count].CopyTo(all[(line + 1 + difference)..]);
    }
}
