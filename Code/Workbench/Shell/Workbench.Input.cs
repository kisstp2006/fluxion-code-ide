// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text;
using Fluxion.Code.EditorCore.Commands;
using Fluxion.Platform;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

public sealed partial class Workbench
{
    /// <summary>Does what a key means to the code. False when it means nothing there.</summary>
    private bool HandleCodeKey(Key key, bool control, bool shift)
    {
        EditorCommand? command = key switch
        {
            Key.Left => control ? EditorCommand.WordLeft : EditorCommand.Left,
            Key.Right => control ? EditorCommand.WordRight : EditorCommand.Right,
            Key.Up => EditorCommand.Up,
            Key.Down => EditorCommand.Down,
            Key.PageUp => EditorCommand.PageUp,
            Key.PageDown => EditorCommand.PageDown,
            Key.Home => control ? EditorCommand.TextStart : EditorCommand.LineStart,
            Key.End => control ? EditorCommand.TextEnd : EditorCommand.LineEnd,
            Key.Backspace => control ? EditorCommand.DeleteWordLeft : EditorCommand.Backspace,
            Key.Delete => control ? EditorCommand.DeleteWordRight : EditorCommand.Delete,
            Key.Enter or Key.KpEnter => EditorCommand.NewLine,
            Key.Tab => shift ? EditorCommand.Unindent : EditorCommand.Indent,
            Key.A when control => EditorCommand.SelectAll,
            Key.Z when control => shift ? EditorCommand.Redo : EditorCommand.Undo,
            Key.Y when control => EditorCommand.Redo,
            _ => null,
        };
        if (command is { } known) _editor.Code.Perform(known, shift);
        else if (control && key == Key.V) _editor.Code.Insert(_context.ClipboardText);
        else if (control && key is Key.C or Key.X)
        {
            if (!_editor.Document.Buffer.HasSelection) return true;
            _context.ClipboardText = _editor.Document.Buffer.SelectedText;
            if (key == Key.X) _editor.Code.Insert(string.Empty);
        }
        else return false;

        _editor.WakeCaret();
        _redrawRequested = true;
        return true;
    }

    private void HandleCodePointer(in ButtonData button)
    {
        if (button.Button != MouseButton.Left) return;
        if (button.Action == KeyAction.Release) _editor.Code.Release();
        else if (_editor.Interface.IsPointerOver("source"u8))
        {
            _editor.Code.Press((float)button.X, (float)button.Y, (button.Mods & Mods.Shift) != 0);
            _editor.WakeCaret();
        }
    }

    private void HandleScroll(float x, float y)
    {
        if (_editor.Interface.IsPointerOver("source"u8)) _editor.Code.Wheel(x, y);
        else _editor.Interface.ScrollHovered(x, y);
        ClearLanguagePopupOnScroll();
        _redrawRequested = true;
    }

    private void ApplyPreedit()
    {
        var preedit = _context.Preedit;
        var bytes = Encoding.UTF8.GetBytes(preedit.Text);
        var caret = preedit.CursorBegin < 0 ? bytes.Length : Math.Min(preedit.CursorBegin, bytes.Length);
        _editor.Code.SetPreedit(_editor.SourceFocused ? preedit.Text : string.Empty, Encoding.UTF8.GetCharCount(bytes, 0, caret));
        _redrawRequested = true;
    }
}
