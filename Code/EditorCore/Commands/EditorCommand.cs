// SPDX-License-Identifier: MIT OR Apache-2.0
namespace Fluxion.Code.EditorCore.Commands;

/// <summary>What the caret's document can be told to do.</summary>
public enum EditorCommand
{
    Left, Right, WordLeft, WordRight, Up, Down, PageUp, PageDown, LineStart, LineEnd, TextStart, TextEnd, SelectAll,
    Backspace, Delete, DeleteWordLeft, DeleteWordRight, NewLine, Indent, Unindent, Undo, Redo,
}
