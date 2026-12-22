// SPDX-License-Identifier: MIT OR Apache-2.0
namespace Fluxion.Code.EditorCore.Commands;

/// <summary>What the caret's document can be told to do.</summary>
public enum EditorCommand
{
    Left, Right, WordLeft, WordRight, Up, Down, PageUp, PageDown, LineStart, LineEnd, TextStart, TextEnd, SelectAll,
    SelectNextOccurrence, SelectAllOccurrences, CaretAbove, CaretBelow,
    Backspace, Delete, DeleteWordLeft, DeleteWordRight, NewLine, Indent, Unindent, Undo, Redo,
    DuplicateLines, DeleteLines, MoveLinesUp, MoveLinesDown, ToggleComment, MatchingBracket,
}

/// <summary>How a document is typed in.</summary>
public sealed record EditingRules
{
    public int IndentationWidth { get; init; } = 4;
    public bool KeepIndentation { get; init; } = true;
    public bool ClosePairs { get; init; } = true;
    public string? LineComment { get; init; }
}
