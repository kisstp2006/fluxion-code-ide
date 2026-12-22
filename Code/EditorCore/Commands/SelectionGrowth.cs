// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.EditorCore.Text;

namespace Fluxion.Code.EditorCore.Commands;

/// <summary>Selects the next larger thing at each caret, and goes back the way it came.</summary>
internal sealed class SelectionGrowth(EditorBuffer buffer)
{
    private readonly Stack<CaretRange[]> _smaller = [];
    private (long State, CaretRange[] Carets) _last = (0, []);

    private CaretRange[] Carets => [buffer.MainCaret, .. buffer.OtherCarets];

    public bool Grow(CodeStructure structure)
    {
        var carets = Carets;
        if (!IsWhereItWas) _smaller.Clear();
        var larger = Array.ConvertAll(carets, caret => structure.Around(caret.Start, caret.End) is var (start, end) ? new CaretRange(start, end) : caret);
        if (larger.Zip(carets).All(static pair => pair.First.Start == pair.Second.Start && pair.First.End == pair.Second.End)) return false;
        _smaller.Push(carets);
        Take(larger);
        return true;
    }

    public bool Shrink()
    {
        if (!IsWhereItWas || !_smaller.TryPop(out var smaller)) return false;
        Take(smaller);
        return true;
    }

    /// <summary>Whether neither the text nor the carets changed since.</summary>
    private bool IsWhereItWas => _last.State == buffer.State && _last.Carets.AsSpan().SequenceEqual(Carets);

    private void Take(CaretRange[] carets)
    {
        buffer.SetCarets(carets[0], carets.AsSpan(1).ToArray());
        _last = (buffer.State, Carets);
    }
}
