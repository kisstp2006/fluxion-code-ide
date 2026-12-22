// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.EditorCore.Text;

namespace Fluxion.Code.EditorCore.Commands;

/// <summary>Completes the word at each caret from those nearby: asked again it takes the next one, and after the last what was typed.</summary>
internal sealed class WordCompletion(EditorBuffer buffer)
{
    /// <summary>What fits at each caret, from the last to the first.</summary>
    private string[][] _offers = [];
    private int _taken;
    private (long State, CaretRange[] Carets) _last = (0, []);

    private CaretRange[] Carets => [buffer.MainCaret, .. buffer.OtherCarets];

    /// <summary>Begins anew with the next word that is asked for.</summary>
    public void Forget() => _offers = [];

    public bool Next()
    {
        if (_offers.Length == 0 || _last.State != buffer.State || !_last.Carets.AsSpan().SequenceEqual(Carets))
        {
            _offers = [.. buffer.OtherCarets.Append(buffer.MainCaret).OrderByDescending(static caret => caret.Start).Select(caret => OffersAt(caret.Caret))];
            _taken = 0;
        }

        var most = _offers.Max(static offers => offers.Length);
        if (most == 0) return false;
        // The one before is taken back, so all of them are one step.
        if (_taken > 0) buffer.Undo();
        if (_taken == most) _taken = 0;
        else
        {
            buffer.AtEachCaret(index => _taken < _offers[index].Length && Put(_offers[index][_taken]));
            _taken++;
        }

        _last = (buffer.State, Carets);
        return true;
    }

    private string[] OffersAt(int caret)
    {
        var (start, typed) = Typed(caret);
        // Those written as it was typed go before the others.
        return typed.Length == 0 ? [] : [.. NearbyWords.Around(buffer, start, buffer.WordAt(caret).End, typed)
            .Where(word => word.Length > typed.Length)
            .OrderBy(word => word.StartsWith(typed, StringComparison.Ordinal) ? 0 : 1)];
    }

    private bool Put(string word)
    {
        var caret = buffer.Caret;
        var start = Typed(caret).Start;
        return buffer.Replace(start, caret - start, word, start + word.Length, start + word.Length);
    }

    private (int Start, string Text) Typed(int caret)
    {
        var start = caret;
        while (start > 0 && NameParts.IsNameLetter(buffer[start - 1])) start--;
        return (start, buffer.TextIn(start, caret - start));
    }
}
