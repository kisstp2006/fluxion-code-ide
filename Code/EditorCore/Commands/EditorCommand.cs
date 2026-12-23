// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.EditorCore.Languages;

namespace Fluxion.Code.EditorCore.Commands;

/// <summary>What the caret's document can be told to do.</summary>
public enum EditorCommand
{
    Left, Right, WordLeft, WordRight, Up, Down, PageUp, PageDown, LineStart, LineEnd, BlockStart, BlockEnd, TextStart, TextEnd, SelectAll,
    GrowSelection, ShrinkSelection,
    SelectNextOccurrence, SelectAllOccurrences, CaretAbove, CaretBelow,
    Backspace, Delete, DeleteWordLeft, DeleteWordRight, NewLine, LineAbove, LineBelow, Indent, Unindent, JoinLines,
    SwapWords, DeleteSpaces, UpperCase, LowerCase, CamelCase, PascalCase, SnakeCase, CompleteWord, Undo, Redo,
    DuplicateLines, DeleteLines, MoveLinesUp, MoveLinesDown, ToggleComment, MatchingBracket,
}

/// <summary>How a document is typed in.</summary>
public sealed record EditingRules
{
    public int IndentationWidth { get; init; } = 4;
    public bool UsesTabs { get; init; }
    /// <summary>What goes before a line that is one step deeper.</summary>
    public string OneStep => UsesTabs ? "\t" : new string(' ', IndentationWidth);
    public bool KeepIndentation { get; init; } = true;
    public bool ClosePairs { get; init; } = true;
    /// <summary>Whether the caret goes from part to part of a name, and not over all of it.</summary>
    public bool StopsInNames { get; init; }
    /// <summary>How many columns a line should have at most, where the file says it.</summary>
    public int? LongestLine { get; init; }
    public LanguageDefinition? Language { get; init; }
}
