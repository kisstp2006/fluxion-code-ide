// SPDX-License-Identifier: MIT OR Apache-2.0
namespace Fluxion.Code.EditorCore.Text;

/// <summary>A caret, and where what it selects began.</summary>
public readonly record struct CaretRange(int Anchor, int Caret)
{
    public int Start => Math.Min(Anchor, Caret);
    public int End => Math.Max(Anchor, Caret);
    public bool IsEmpty => Anchor == Caret;

    /// <summary>Where it is once a change was made that is not its own.</summary>
    /// <param name="staysBefore">Whether it stays before what is put in right where it is.</param>
    public CaretRange After(TextChange change, bool staysBefore = false)
    {
        return new CaretRange(Moved(Anchor), Moved(Caret));

        int Moved(int offset) => staysBefore && offset == change.Start ? offset : offset >= change.Start + change.Removed ? offset + change.Inserted - change.Removed
            : offset > change.Start ? Math.Min(offset, change.Start + change.Inserted) : offset;
    }
}
