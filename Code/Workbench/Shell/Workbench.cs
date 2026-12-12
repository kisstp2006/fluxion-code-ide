using System.Diagnostics;
using System.Text;
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Code.RendererCore.EditorView;
using Fluxion.Core.Graphics;
using Fluxion.Platform;
using Fluxion.RendererCore.UI;
using Event = Fluxion.Platform.Event;
using PlatformDialogOptions = Fluxion.Platform.DialogOptions;

namespace Fluxion.Code.Workbench.Shell;

public sealed class Workbench(Context context, Window window, GraphicsDevice graphics, EditorView editor)
{
    private readonly byte[] _typed = new byte[sizeof(int)];
    private bool _redrawRequested = true;
    private bool _leftButtonDown;
    private uint? _openDialog;
    private byte? _cursor;

    public void Run()
    {
        var clock = Stopwatch.StartNew();
        var previousFrame = clock.Elapsed;
        var (pointerX, pointerY) = context.CursorPos;
        _leftButtonDown = context.MouseDown(MouseButton.Left);
        editor.Interface.SetPointer((float)pointerX, (float)pointerY, _leftButtonDown);

        while (!window.ShouldClose)
        {
            if (_redrawRequested && window.IsIconified) _redrawRequested = false;

            if (_redrawRequested)
            {
                var now = clock.Elapsed;
                var seconds = (float)(now - previousFrame).TotalSeconds;
                previousFrame = now;
                var scale = window.ContentScale;
                var surfaceScale = Math.Max(scale.X, scale.Y);
                if (!float.IsFinite(surfaceScale) || surfaceScale <= 0)
                    throw new InvalidOperationException("The window reported an invalid content scale.");

                editor.SynchronizeText();
                editor.UpdateDocumentStatus();
                editor.BuildFrame(graphics.Width, graphics.Height, surfaceScale, seconds);
                graphics.DrawFrame();
                UpdateWindowTextState();
                _redrawRequested = false;
                ProcessEditorRequests();
            }

            var blinkInterval = window.IsFocused && !window.IsIconified && editor.Interface.FocusedEdit(out _)
                ? context.CaretBlinkTimeMs
                : 0;
            context.PumpWait(blinkInterval > 0 ? (int)Math.Min(blinkInterval, int.MaxValue) : -1);
            if (blinkInterval > 0) _redrawRequested = true;
            while (context.Poll(out var happened)) Handle(happened);
        }
    }

    private void Handle(in Event happened)
    {
        if (happened.Window != 0 && happened.Window != window.Id) return;

        switch (happened.Kind)
        {
            case EventKind.Close:
                editor.SynchronizeText();
                if (editor.Document.IsModified)
                {
                    editor.SetNotice("Save the current file before closing.");
                    _redrawRequested = true;
                }
                else window.ShouldClose = true;
                break;
            case EventKind.Refresh:
            case EventKind.Resize:
            case EventKind.Scale:
            case EventKind.Focus:
            case EventKind.Iconify:
            case EventKind.Maximize:
                _redrawRequested = true;
                break;
            case EventKind.FramebufferResize:
                graphics.Resize(happened.Size.Width, happened.Size.Height);
                _redrawRequested = true;
                break;
            case EventKind.Cursor:
                editor.Interface.SetPointer((float)happened.Cursor.X, (float)happened.Cursor.Y, _leftButtonDown);
                _redrawRequested = true;
                break;
            case EventKind.MouseButton:
                if (happened.Button.Button == MouseButton.Left)
                    _leftButtonDown = happened.Button.Action != KeyAction.Release;
                editor.Interface.SetPointer((float)happened.Button.X, (float)happened.Button.Y, _leftButtonDown);
                _redrawRequested = true;
                break;
            case EventKind.Scroll:
                editor.Interface.ScrollHovered((float)happened.Scroll.X, (float)happened.Scroll.Y);
                _redrawRequested = true;
                break;
            case EventKind.Char when editor.Interface.WantsKeyboard():
                TypeCharacter(happened.Character.Codepoint);
                _redrawRequested = true;
                break;
            case EventKind.Key:
                HandleKey(happened.Key);
                break;
            case EventKind.TextEdited:
                ApplyPlatformText();
                _redrawRequested = true;
                break;
            case EventKind.FileDialog when _openDialog == happened.Paths.Dialog:
                _openDialog = null;
                if (happened.Paths.Count > 0) OpenFile(happened.Paths[0]);
                else editor.SetNotice(null);
                _redrawRequested = true;
                break;
            case EventKind.Drop when happened.Paths.Count > 0:
                OpenFile(happened.Paths[0]);
                _redrawRequested = true;
                break;
        }
    }

    private void HandleKey(KeyData key)
    {
        if (key.Action == KeyAction.Release) return;
        var control = (key.Mods & (Mods.Control | Mods.Super)) != 0;
        editor.Interface.SetShift((key.Mods & Mods.Shift) != 0);

        if (control && key.Action == KeyAction.Press && key.Key == Key.S)
        {
            SaveFile();
            _redrawRequested = true;
            return;
        }

        if (control && key.Action == KeyAction.Press && key.Key == Key.O)
        {
            RequestOpenFile();
            _redrawRequested = true;
            return;
        }

        if (!editor.Interface.WantsKeyboard()) return;

        if (key.Key == Key.Tab)
        {
            if ((key.Mods & Mods.Shift) != 0) editor.Interface.Navigate((byte)Way.Previous);
            else editor.Interface.TypeText("\t"u8);
            _redrawRequested = true;
            return;
        }

        if (control && HandleClipboardShortcut(key.Key))
        {
            _redrawRequested = true;
            return;
        }

        var shift = (key.Mods & Mods.Shift) != 0;
        var word = control;
        var action = key.Key switch
        {
            Key.Backspace => new EditAction { Kind = (byte)(word ? EditKind.BackspaceWord : EditKind.Backspace) },
            Key.Delete => new EditAction { Kind = (byte)(word ? EditKind.DeleteWord : EditKind.Delete) },
            Key.Left => Move(word ? MoveTo.WordLeft : MoveTo.Left, shift),
            Key.Right => Move(word ? MoveTo.WordRight : MoveTo.Right, shift),
            Key.Up => Move(MoveTo.Up, shift),
            Key.Down => Move(MoveTo.Down, shift),
            Key.Home => Move(word ? MoveTo.TextStart : MoveTo.Start, shift),
            Key.End => Move(word ? MoveTo.TextEnd : MoveTo.End, shift),
            Key.Enter or Key.KpEnter => default,
            Key.A when control => new EditAction { Kind = EditKind.SelectAll },
            Key.Z when control => new EditAction { Kind = (byte)(shift ? EditKind.Redo : EditKind.Undo) },
            Key.Y when control => new EditAction { Kind = EditKind.Redo },
            _ => new EditAction { Kind = byte.MaxValue },
        };

        if (key.Key is Key.Enter or Key.KpEnter) editor.Interface.TypeText("\n"u8);
        else if (action.Kind != byte.MaxValue) editor.Interface.TextAction(action);
        else if (!control) return;
        _redrawRequested = true;
    }

    private unsafe bool HandleClipboardShortcut(Key key)
    {
        if (key == Key.V)
        {
            var paste = Encoding.UTF8.GetBytes(context.ClipboardText);
            fixed (byte* bytes = paste)
                editor.Interface.TextAction(new EditAction { Kind = EditKind.Paste, Text = new Str(bytes, (nuint)paste.Length) });
            return true;
        }

        if (key is not (Key.C or Key.X)) return false;
        var selected = editor.Interface.TextAction(new EditAction { Kind = (byte)(key == Key.C ? EditKind.Copy : EditKind.Cut) });
        if (selected.Len > 0) context.ClipboardText = selected.ToString();
        return true;
    }

    private void TypeCharacter(uint codepoint)
    {
        if (!Rune.IsValid((int)codepoint)) return;
        var rune = new Rune((int)codepoint);
        var length = rune.EncodeToUtf8(_typed);
        editor.Interface.TypeText(_typed.AsSpan(0, length));
    }

    private void ApplyPlatformText()
    {
        var edited = context.EditedText;
        var bytes = Encoding.UTF8.GetBytes(edited.Text);
        editor.Interface.ReplaceFocusedText(bytes, edited.SelectionStart, edited.SelectionEnd);
    }

    private void ProcessEditorRequests()
    {
        var requested = editor.TakeSaveRequest();
        if (requested) SaveFile();
        var openRequested = editor.TakeOpenRequest();
        if (openRequested) RequestOpenFile();
        if (requested || openRequested) _redrawRequested = true;
    }

    private void SaveFile()
    {
        try
        {
            editor.SynchronizeText();
            editor.Document.Save();
            editor.SetNotice("Saved");
        }
        catch (Exception failed) when (failed is IOException or UnauthorizedAccessException or EncoderFallbackException)
        {
            editor.SetNotice($"Save failed: {failed.Message}");
        }
    }

    private void RequestOpenFile()
    {
        editor.SynchronizeText();
        if (editor.Document.IsModified)
        {
            editor.SetNotice("Save the current file before opening another.");
            return;
        }
        if (_openDialog is not null) return;

        try
        {
            _openDialog = context.OpenDialog(new PlatformDialogOptions
            {
                Window = window,
                Title = "Open C# source",
                Filters = [new FileFilter("C# source", "cs", "csx"), new FileFilter("All files", "*")],
                InitialFolder = Path.GetDirectoryName(editor.Document.Path),
            });
            editor.SetNotice("Choose a source file.");
        }
        catch (PlatformException failed)
        {
            editor.SetNotice($"Open failed: {failed.Message}");
        }
    }

    private void OpenFile(string path)
    {
        editor.SynchronizeText();
        if (editor.Document.IsModified)
        {
            editor.SetNotice("Save the current file before opening another.");
            return;
        }

        try
        {
            editor.SetDocument(EditorDocument.Open(path));
            window.Title = $"Fluxion Code — {Path.GetFileName(path)}";
        }
        catch (Exception failed) when (failed is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            editor.SetNotice($"Open failed: {failed.Message}");
        }
    }

    private void UpdateWindowTextState()
    {
        var editing = editor.Interface.FocusedEdit(out _);
        if (window.TextInput != editing) window.TextInput = editing;
        if (editing && editor.Interface.Caret(out var caret))
        {
            var lineHeight = Math.Max(caret.Height, editor.Interface.Sizes.FontSize);
            window.SetTextInputArea((int)MathF.Floor(caret.X), (int)MathF.Floor(caret.Y),
                (uint)MathF.Ceiling(caret.Width), (uint)MathF.Ceiling(lineHeight));
        }

        var cursor = editor.Interface.Cursor();
        if (_cursor == cursor) return;
        _cursor = cursor;
        window.CursorShape = cursor == Cursor.None ? CursorShape.Arrow : (CursorShape)(cursor - 1);
    }

    private static EditAction Move(int to, bool select) => new() { Kind = EditKind.Move, To = (byte)to, Select = select };
}
