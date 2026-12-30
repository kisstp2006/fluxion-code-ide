// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text;
using Fluxion.Code.RendererCore.EditorView;
using Fluxion.Code.Tooling.Client;
using Fluxion.Code.Workbench.Configuration;
using Fluxion.Platform;
using Fluxion.RendererCore.UI;
using Event = Fluxion.Platform.Event;

namespace Fluxion.Code.Workbench.Shell;

public sealed partial class Workbench
{
    private const string GlobalKeys = "global", TextKeys = Keymap.CodeContext, ListKeys = "list", WordListKeys = "words", FieldKeys = "field", TerminalKeys = "terminal", FindKeys = "find", PickerKeys = "picker", MenuKeys = "menu", MessageKeys = "message", DialogKeys = "dialog", PageKeys = "page", PackageKeys = "packages";

    private bool TakesText => _editor.FocusedSurface is not null || _editor.Interface.FocusedEdit(out _);

    private Box? CaretBox => _editor.FocusedSurface is { } surface ? surface.CaretBox : _editor.Interface.Caret(out var caret) ? caret : null;

    /// <summary>Where a key is looked up, the nearest place first.</summary>
    private string[] KeyContexts =>
        _dialog is not null ? [DialogKeys, FieldKeys]
        : _menu is not null || _contextMenu is not null ? [MenuKeys]
        : _quick is not null ? [PickerKeys, ListKeys, FieldKeys, GlobalKeys]
        : _editor.SourceFocused ? _typedSearch is not null ? [TypedKeys, TextKeys, GlobalKeys]
            : _completions.Length > 0 ? [_offersAsTyped ? WordListKeys : ListKeys, TextKeys, GlobalKeys] : [TextKeys, GlobalKeys]
        : _editor.Interface.IsFocused(_text[FilterField]) ? [FilterKeys, FieldKeys, GlobalKeys]
        : _editor.Interface.IsFocused(_text[MessageField]) ? [MessageKeys, FieldKeys, GlobalKeys]
        : IsTerminalFocused ? [TerminalKeys]
        : _editor.Interface.IsFocused(_text[FindField]) || _editor.Interface.IsFocused(_text[ReplaceField]) ? [FindKeys, FieldKeys, GlobalKeys]
        : FrontPage is { Answer: not null } page && TakesPageKeys(page) ? page.Id == PackagesPage ? [PackageKeys, PageKeys, FieldKeys, GlobalKeys] : [PageKeys, FieldKeys, GlobalKeys]
        : _editor.Interface.FocusedEdit(out _) ? [FieldKeys, GlobalKeys]
        : [GlobalKeys];

    /// <summary>An open list has a field of its own to look for something in, and Enter there is not about the page.</summary>
    private bool TakesPageKeys(Page page) => !_editor.Interface.FocusedEdit(out _) || _editor.Interface.IsFocused(_text[page.Search]) || Array.Exists(page.Fields, field => _editor.Interface.IsFocused(_text[field.Key]));

    /// <summary>The first stroke of a shortcut of two, until the second one comes.</summary>
    private Chord? _waitingKey;
    /// <summary>Whether the last key was a shortcut's second stroke, whose letter is not to be typed.</summary>
    private bool _dropsCharacter;
    private readonly Label<Chord> _waitingLabel = new();

    internal void Handle(in Event happened)
    {
        if (WindowOf(happened.Window) is not { } window) return;
        if (window != _typed)
        {
            // A question is answered first. Other windows are drawn meanwhile, and do nothing.
            if (_dialog is not null && happened.Kind is EventKind.MouseButton or EventKind.Cursor or EventKind.Scroll or EventKind.Key or EventKind.Char or EventKind.Close or EventKind.Drop) return;
            // A window that is pressed in or brought forward is typed in from then on.
            if (_dialog is null && happened is { Kind: EventKind.MouseButton, Button.Action: not KeyAction.Release } or { Kind: EventKind.Focus, State.Value: true } or { Kind: EventKind.Key or EventKind.Char or EventKind.Drop or EventKind.Close })
                GoTo(window.Side);
        }

        TurnTo(window);
        if (happened.Kind is EventKind.MouseButton or EventKind.Focus) _waitingKey = null;
        switch (happened.Kind)
        {
            case EventKind.Close:
                RequestClose(window);
                break;
            case EventKind.Move:
                KeepBounds(window);
                break;
            case EventKind.Focus:
                EndGliding();
                RefreshGit();
                // The keys that are let go elsewhere are not told of here.
                if (!happened.State.Value && _quick is { IsHeld: true }) CloseQuickPick(accepted: false);
                if (happened.State.Value && _data.RenewEditorTheme()) ApplySettings();
                if (!happened.State.Value && _settings.Text("files.autoSave") == SavesWhenLeft) SaveUnasked();
                break;
            case EventKind.FramebufferResize:
                window.Graphics.Resize(happened.Size.Width, happened.Size.Height);
                KeepBounds(window);
                break;
            case EventKind.Scale:
                // On another screen, or after its setting changed, the window shows as much as before.
                WindowSizing.Fit(_context, _window, _metrics, _width, _height);
                break;
            case EventKind.Cursor:
                SetPointer(happened.Cursor.X, happened.Cursor.Y, _leftButtonDown);
                if (_leftButtonDown) _pressed?.DragTo((float)happened.Cursor.X, (float)happened.Cursor.Y);
                _gliding?.GlideTo((float)happened.Cursor.X, (float)happened.Cursor.Y);
                if (window == _typed) UpdateHover((float)happened.Cursor.X, (float)happened.Cursor.Y);
                break;
            case EventKind.MouseButton:
                HandleMouseButton(happened.Button);
                break;
            case EventKind.Scroll:
                HandleScroll((float)happened.Scroll.X, (float)happened.Scroll.Y, happened.Scroll.Mods);
                break;
            case EventKind.Char:
                HandleCharacter(happened.Character.Codepoint);
                break;
            case EventKind.Key:
                HandleKey(happened.Key);
                break;
            case EventKind.Preedit:
                ApplyPreedit();
                break;
            case EventKind.TextEdited:
                var edited = _context.EditedText;
                _editor.Interface.ReplaceFocusedText(Encoding.UTF8.GetBytes(edited.Text), edited.SelectionStart, edited.SelectionEnd);
                break;
            case EventKind.FileDialog when _fileDialog?.Id == happened.Paths.Dialog:
                FileDialogClosed(happened.Paths.Count > 0 ? happened.Paths[0] : null);
                break;
            case EventKind.Drop:
                for (var index = 0; index < happened.Paths.Count; index++) RequestOpen(happened.Paths[index]);
                break;
        }

        // Where the pointer goes nothing changes in the other windows.
        if (happened.Kind == EventKind.Cursor) window.NeedsFrame = true;
        else _redrawRequested = true;
        TurnTo(_typed);
    }

    private void SetPointer(double x, double y, bool down)
    {
        // The interface keeps one button transition. Consume it before another pointer event replaces it.
        if (_editor.Interface.PointerState().State is PointerState.PressedThisFrame or PointerState.ReleasedThisFrame) DrawInBetween();

        _leftButtonDown = down;
        _editor.Interface.SetPointer((float)x, (float)y, down);
    }

    private void HandleMouseButton(in ButtonData button)
    {
        var (x, y) = ((float)button.X, (float)button.Y);
        var isPressed = button.Action != KeyAction.Release;
        SetPointer(x, y, button.Button == MouseButton.Left ? isPressed : _leftButtonDown);
        var surface = _editor.SurfaceUnderPointer;
        if (!isPressed)
        {
            if (button.Button == MouseButton.Middle) _gliding?.ReleaseGlide();
            if (button.Button != MouseButton.Left) return;
            _pressed?.Release();
            _pressed = null;
            return;
        }

        // The press that ends it does nothing else.
        if (EndGliding()) return;
        if (!_editor.Interface.IsPointerWithin(_text[ColorPopup])) ClosePicker(keeps: true);
        ClearLanguagePopup();
        EndTypedSearch();
        if (_dialog is not null) return;
        if (_menu is null && _contextMenu is null && _quick is null && SideAtPointer() is { } side) GoTo(side);
        switch (button.Button)
        {
            case MouseButton.Left when surface is CodeView view && _menu is null && _contextMenu is null && PressColor(view, x, y):
                break;
            case MouseButton.Left when surface is not null && _menu is null && _contextMenu is null:
                _pressed = surface;
                if (surface is CodeView code) code.Press(x, y, (button.Mods & Mods.Shift) != 0, addsCaret: (button.Mods & Mods.Alt) != 0);
                else surface.Press(x, y, (button.Mods & Mods.Shift) != 0);
                _editor.WakeCaret();
                if (surface == _editor.Code && (button.Mods & Mods.Control) != 0) _commands.TryRun("go.definition");
                break;
            case MouseButton.Right:
                OpenContextMenuAt(x, y, surface);
                break;
            case MouseButton.Middle when TabAtPointer() is { } at:
                CloseTab(at.Side, at.Tab);
                break;
            case MouseButton.Middle when surface is CodeView view && _settings.IsOn("editor.middleScroll"):
                StartGliding(view, x, y);
                break;
            case MouseButton.Button4:
                _commands.TryRun("go.back");
                break;
            case MouseButton.Button5:
                _commands.TryRun("go.forward");
                break;
        }
    }

    /// <summary>The surface that has the pointer until its button goes up.</summary>
    private TextSurface? _pressed;

    private void OpenContextMenuAt(float x, float y, TextSurface? surface)
    {
        CloseMenus();
        if (surface == Screen) OpenContextMenu(TerminalMenu, null);
        else if (surface == _editor.Code)
        {
            var buffer = _editor.Document.Buffer;
            var offset = _editor.Code.OffsetAtPoint(x, y);
            // A click in the selection keeps it: it is what the menu is for.
            if (offset is null || offset < Math.Min(buffer.Anchor, buffer.Caret) || offset >= Math.Max(buffer.Anchor, buffer.Caret))
            {
                _editor.Code.Press(x, y, extendSelection: false);
                _editor.Code.Release();
            }

            OpenContextMenu("editor", null);
        }
        else if (TabAtPointer() is { Tab.File: { } file } at) OpenContextMenu("tab", file.Document.Path, at);
        else if (Array.Find(SideViews, view => _editor.Interface.IsPointerWithin(_text.Id("activity", view))) is { } button) OpenContextMenu(SideViewMenu, button);
        else if (_editor.Interface.IsPointerWithin(_text[PanelTabs])) OpenContextMenu(PanelMenu, null);
        else if (BarAtPointer() is { View: { } view } && (view != ExplorerView || _tree is null)) OpenContextMenu(SideViewMenu, view);
        else if (IsViewShown(ExplorerView) && _tree is not null && _editor.Interface.IsPointerWithin(_text[BarOf(ExplorerView).Pane]))
        {
            if (ShowsSolution)
            {
                OpenSolutionMenu();
                return;
            }

            foreach (var (node, _) in ShownFiles!.VisibleNodes)
                if (_editor.Interface.IsPointerWithin(node.IdBytes))
                {
                    OpenContextMenu(!node.IsDirectory && ProjectTarget.IsSupported(node.Path) ? "solutionFile" : "tree", node.Path);
                    return;
                }

            OpenContextMenu("tree", _tree.Root.Path);
        }
    }

    private SideBar? BarAtPointer() => Array.Find([_firstBar, _secondBar], bar => bar.IsShown && _editor.Interface.IsPointerWithin(_text[bar.Pane]));

    /// <summary>Moves what is under the pointer by as many lines as a person set for a notch of the wheel.</summary>
    /// <param name="x">The notches to the right.</param>
    /// <param name="y">The notches up.</param>
    private void HandleScroll(float x, float y, Mods mods)
    {
        if ((mods & Mods.Shift) != 0 && x == 0) (x, y) = (-y, 0);
        if ((mods & Mods.Alt) != 0 && _settings.Number("editor.fastWheel") is var faster) (x, y) = (x * faster, y * faster);
        if (_editor.SurfaceUnderPointer is not { } surface)
        {
            var ui = _editor.Interface;
            var notch = _settings.Number("editor.wheelLines") * ui.Sizes.TreeRow * _scale;
            // What only goes sideways, as the tabs do, goes there with a wheel that is turned down.
            if (!ui.ScrollHovered(x * notch, -y * notch) && x == 0) ui.ScrollHovered(-y * notch, 0);
            return;
        }

        surface.Wheel(x, y);
        ClosePicker(keeps: true);
        ClearLanguagePopup();
    }

    private void HandleKey(KeyData key)
    {
        SettleFields(beforeKey: true);
        var ui = _editor.Interface;
        ui.SetShift((key.Mods & Mods.Shift) != 0);
        ui.SetControl((key.Mods & Mods.Control) != 0);
        if (key.Action == KeyAction.Release)
        {
            KeyReleased(key.Key);
            return;
        }

        _dropsCharacter = false;
        if (key.Key == Key.Escape && EndGliding()) return;
        if (key.Key == Key.Escape && _pulledTab is { Moves: true })
        {
            _pulledTab = null;
            return;
        }

        if (Chord.Of(key) is not { } chord) return;
        _mouseHover = false;
        if (_waitingKey is { } first)
        {
            if (!chord.IsHeldAlone && !(key.Action == KeyAction.Repeat && chord == first)) FinishShortcut(first, chord);
            return;
        }

        if (key.Key == Key.Escape && !IsTerminalFocused) ui.PressEscape();
        foreach (var context in KeyContexts)
        {
            if (_keymap.Begins(context, chord))
            {
                _waitingKey = chord;
                return;
            }

            if (_keymap.CommandFor(context, chord) is not { } command) continue;
            if (key.Action == KeyAction.Repeat && context == GlobalKeys && _quick is not { IsHeld: true }) return;
            if (context != TypedKeys) EndTypedSearch();
            _heldKeys = chord.Mods;
            var hasRun = _commands.TryRun(command);
            _heldKeys = default;
            // A key whose command has nothing to do goes to the shell: Ctrl+C copies, or stops a program.
            if (!hasRun && context == TerminalKeys) break;
            return;
        }

        if (IsTerminalFocused) SendKey(chord);
    }

    private void FinishShortcut(Chord first, Chord second)
    {
        _waitingKey = null;
        _dropsCharacter = second.Writes;
        if (second.Key == Key.Escape) return;
        var keys = new Shortcut(first, second);
        if (KeyContexts.Select(context => _keymap.CommandFor(context, keys)).FirstOrDefault(command => command is not null) is { } command) _commands.TryRun(command);
        else Notify(Tones.Plain, "note.noShortcut", keys.Describe(_locale));
    }

    private void HandleCharacter(uint codepoint)
    {
        SettleFields(beforeKey: false);
        if (!Rune.IsValid((int)codepoint) || new Rune((int)codepoint) is var rune && Rune.IsControl(rune)) return;
        if (_dropsCharacter || _waitingKey is not null)
        {
            _dropsCharacter = false;
            return;
        }

        if (_menu is not null || _contextMenu is not null) return;
        if (IsTerminalFocused)
        {
            SendText(rune.ToString());
            return;
        }

        if (_editor.SourceFocused && _typedSearch is { } search)
        {
            LookForTyped(search.Text + rune);
            return;
        }

        if (_editor.SourceFocused)
        {
            if (!_editor.Code.Type(rune.ToString())) return;
            _recorder?.Typed(rune.ToString(), _editor.Document.Buffer);
            CharacterTyped(rune);
            return;
        }

        Span<byte> encoded = stackalloc byte[4];
        _editor.Interface.TypeText(encoded[..rune.EncodeToUtf8(encoded)]);
        _fieldWasTyped = true;
    }

    private void ApplyPreedit()
    {
        var preedit = _context.Preedit;
        var bytes = Encoding.UTF8.GetBytes(preedit.Text);
        var caret = preedit.CursorBegin < 0 ? bytes.Length : Math.Min(preedit.CursorBegin, bytes.Length);
        _editor.Code.SetPreedit(_editor.SourceFocused ? preedit.Text : string.Empty, Encoding.UTF8.GetCharCount(bytes, 0, caret));
    }

    private enum FieldFocus { None, AtEnd, Selected }

    /// <summary>The fields that are in the window that is typed in. All others are in the main one.</summary>
    private static readonly string[] MovingFields = [QuickField, FindField, ReplaceField, NameField];
    private readonly List<(string Field, string Text, FieldFocus Focus)> _fills = [];
    private readonly List<(string Field, string Text, FieldFocus Focus)> _filled = [];

    private EditorWindow WindowOfField(string field) => MovingFields.Contains(field) ? _typed : _main;

    /// <summary>Puts text into a field. One that was never drawn has no text yet: it takes it after the next frame.</summary>
    private void FillField(string field, string text, FieldFocus focus = FieldFocus.None)
    {
        if (focus != FieldFocus.None) WindowOfField(field).View.Interface.SetFocus(_text[field]);
        _fills.RemoveAll(fill => fill.Field == field);
        _fills.Add((field, text, focus));
        _redrawRequested = true;
    }

    private bool _fieldWasTyped;

    private void ApplyFills()
    {
        var ui = _editor.Interface;
        foreach (var fill in _fills)
        {
            var (field, text, focus) = fill;
            if (WindowOfField(field) != _here) continue;
            _filled.Add(fill);
            ui.SetTextValue(_text[field], _text[text]);
            if (focus == FieldFocus.None) continue;
            ui.SetFocus(_text[field]);
            ui.TextAction(focus == FieldFocus.Selected ? new EditAction { Kind = EditKind.SelectAll } : new EditAction { Kind = EditKind.Move, To = MoveTo.TextEnd });
        }

        if (_filled.Count == 0) return;
        _redrawRequested = true;
        foreach (var fill in _filled) _fills.Remove(fill);
        _filled.Clear();
    }

    /// <summary>
    /// Fields take their text with a frame. One is drawn before the next event where that event depends on it: what is typed
    /// goes after the text a field was just given, and a key acts on all that was typed before it.
    /// </summary>
    private void SettleFields(bool beforeKey)
    {
        if (_fills.Count == 0 && !(beforeKey && _fieldWasTyped)) return;
        DrawInBetween();
    }

    /// <summary>Takes what was typed into the shell's fields since the last frame.</summary>
    private void ReadFields()
    {
        _fieldWasTyped = false;
        if (_quick is not null && Changed(QuickField, _quickText, out var quick))
        {
            _quickText = quick;
            RefreshQuickItems(isNewText: true);
        }

        if (_findShown && _here == _typed)
        {
            if (Changed(FindField, _find.Text, out var find)) SetFind(_find with { Text = find });
            if (Changed(ReplaceField, _replacement, out var replacement)) _replacement = replacement;
            UpdateFound();
        }

        if (Changed(SearchField, _search.Text, out var search)) SetSearch(_search with { Text = search });
        if (Changed(SearchReplaceField, _searchReplacement, out var searchReplacement)) _searchReplacement = searchReplacement;
        if (Changed(MessageField, _commitMessage, out var message)) _commitMessage = message;
        if (_filterShown && Changed(FilterField, _filterText, out var filter))
        {
            _filterText = filter;
            Filter();
            _redrawRequested = true;
        }

        if (_dialog?.Check is not null && Changed(NameField, _dialogName, out var name))
        {
            _dialogName = name;
            _redrawRequested = true;
        }

        if (_here != _main) return;
        foreach (var side in _main.Sides)
            if (side.Front?.Page is { } page) ReadPage(page);
    }

    private bool Changed(string field, string known, out string value)
    {
        value = known;
        if (!_editor.Interface.TextChanged(_text[field]) || !_editor.Interface.TextValueOf(_text[field], out var bytes)) return false;
        value = bytes.ToString();
        return value != known;
    }

    private void UpdateWindowTextState()
    {
        var editing = TakesText;
        if (_window.TextInput != editing) _window.TextInput = editing;
        if (editing && CaretBox is { } caret)
            _window.SetTextInputArea((int)MathF.Floor(caret.X), (int)MathF.Floor(caret.Y), (uint)MathF.Ceiling(caret.Width),
                (uint)MathF.Ceiling(Math.Max(caret.Height, _editor.Interface.Sizes.FontSize)));

        var cursor = _editor.Interface.Cursor();
        if (_here.Cursor == cursor) return;
        _here.Cursor = cursor;
        _window.CursorShape = cursor == Cursor.None ? CursorShape.Arrow : (CursorShape)(cursor - 1);
    }
}
