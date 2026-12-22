// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.EditorCore.Text;

namespace Fluxion.Code.EditorCore.Commands;

/// <summary>Brackets and quotes, which come in twos.</summary>
public static class TypedPairs
{
    private const string Openers = "([{\"'";
    private const string Closers = ")]}\"'";
    private const int BracketOpeners = 3;
    private const int LongestSearch = 200_000;

    public static char CloserOf(char opener) => Openers.IndexOf(opener) is >= 0 and var index ? Closers[index] : '\0';

    internal static bool IsOne(char typed) => Openers.Contains(typed) || Closers.Contains(typed);

    /// <summary>Types a bracket or a quote with its other half, or steps over the half already there.</summary>
    internal static bool Type(EditorBuffer buffer, char typed)
    {
        var next = buffer.Caret < buffer.Length ? buffer[buffer.Caret] : '\0';
        if (!buffer.HasSelection && next == typed && Closers.Contains(typed))
        {
            buffer.MoveRight();
            return true;
        }

        var closer = CloserOf(typed);
        if (closer == '\0') return false;
        if (buffer.HasSelection)
        {
            var (start, length) = (Math.Min(buffer.Anchor, buffer.Caret), Math.Abs(buffer.Anchor - buffer.Caret));
            return buffer.Replace(start, length, typed + buffer.SelectedText + closer, start + 1, start + 1 + length);
        }

        var before = buffer.Caret > 0 ? buffer[buffer.Caret - 1] : '\0';
        var isQuote = typed == closer;
        if (char.IsLetterOrDigit(next) || next == '_' || isQuote && (char.IsLetterOrDigit(before) || before == typed || before == '\\')) return false;
        return buffer.Replace(buffer.Caret, 0, $"{typed}{closer}", buffer.Caret + 1, buffer.Caret + 1);
    }

    /// <summary>Deletes both halves of a pair with nothing between them.</summary>
    internal static bool Backspace(EditorBuffer buffer)
    {
        var caret = buffer.Caret;
        if (buffer.HasSelection || caret == 0 || caret == buffer.Length || CloserOf(buffer[caret - 1]) is var closer && (closer == '\0' || buffer[caret] != closer)) return false;
        return buffer.Replace(caret - 1, 2, string.Empty, caret - 1, caret - 1);
    }

    /// <summary>The bracket at the caret and its match.</summary>
    public static (int At, int Match)? FindMatch(EditorBuffer buffer, int caret)
    {
        foreach (var at in (ReadOnlySpan<int>)[caret, caret - 1])
        {
            if (at < 0 || at >= buffer.Length) continue;
            var bracket = buffer[at];
            var opens = Openers.AsSpan(0, BracketOpeners).IndexOf(bracket);
            var closes = Closers.AsSpan(0, BracketOpeners).IndexOf(bracket);
            if (opens < 0 && closes < 0) continue;
            var other = opens >= 0 ? Closers[opens] : Openers[closes];
            var step = opens >= 0 ? 1 : -1;
            var depth = 0;
            for (int offset = at, seen = 0; offset >= 0 && offset < buffer.Length && seen < LongestSearch; offset += step, seen++)
            {
                if (buffer[offset] == bracket) depth++;
                else if (buffer[offset] == other && --depth == 0) return (at, offset);
            }
        }

        return null;
    }
}
