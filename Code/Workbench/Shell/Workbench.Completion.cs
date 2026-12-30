// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Numerics;
using System.Text;
using Fluxion.Code.EditorCore.Search;
using Fluxion.Code.EditorCore.Text;
using Fluxion.Code.RendererCore.EditorView;
using Fluxion.Code.Tooling.Contracts;
using Fluxion.Code.Workbench.Workspace;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

/// <summary>What helps while typing: the entries that fit, the parameters of the call, and what is under the pointer.</summary>
public sealed partial class Workbench
{
    private const string CompletionList = "completion-list";
    /// <summary>How much of a word is typed before others of the file are offered.</summary>
    private const int WordLetters = 3;
    /// <summary>How many of them are made ready at a time.</summary>
    private const int MostWords = 200;
    /// <summary>In place of a reply's number where the words are the file's own.</summary>
    private const long NoReply = 0;
    private static readonly TimeSpan HoverDelay = TimeSpan.FromMilliseconds(500);

    /// <summary>The list as the service gave it, and the reply it came with.</summary>
    private (CodeCompletionList List, long Reply)? _offered;
    private CodeCompletion[] _completions = [];
    private int _completionIndex;
    /// <summary>Where the caret was when completions were asked for.</summary>
    private int _completionCaret;
    /// <summary>Whether words came up unasked, and none was picked yet: Enter is then a line break.</summary>
    private bool _offersAsTyped;
    /// <summary>Whether they are names or versions of packages.</summary>
    private bool _offersPackages;
    /// <summary>A word that no other in the file begins with, by its place and as far as it was typed.</summary>
    private (int Start, string Typed)? _unlikeOthers;
    private CancellationTokenSource? _completionStop;
    private CodeCall? _call;
    private readonly Label<(int, int)> _callCount = new();
    private CancellationTokenSource? _callStop;
    private string? _detail;
    private bool _detailIsHover;
    private CancellationTokenSource? _questionStop;
    private Timer? _hoverTimer;
    private Vector2 _hoverPoint;
    private bool _mouseHover;

    private bool HasLanguagePopup => _completions.Length > 0 || _detail is not null || _call is not null;

    /// <summary>Closes all of it, and gives up what is still being asked.</summary>
    private void ClearLanguagePopup()
    {
        CloseCompletions();
        CloseCall();
    }

    private void CloseCompletions()
    {
        _completionStop?.Cancel();
        _completionStop = null;
        _questionStop?.Cancel();
        _questionStop = null;
        _offered = null;
        _offersAsTyped = _offersPackages = false;
        _completions = [];
        _completionIndex = 0;
        _detail = null;
        _fixes = null;
    }

    private void CloseCall()
    {
        _callStop?.Cancel();
        _callStop = null;
        _call = null;
    }

    /// <summary>Gives the last question of a kind up for a new one.</summary>
    private static CancellationToken Renew(ref CancellationTokenSource? source, CancellationToken session)
    {
        source?.Cancel();
        source = CancellationTokenSource.CreateLinkedTokenSource(session);
        return source.Token;
    }

    // ---- Typing

    private void CharacterTyped(Rune rune)
    {
        _editor.WakeCaret();
        TextEdited();
        if (ActiveTab is not { } tab) return;
        if (!IsCSharp(tab.Document))
        {
            if (_offered is null && tab.Language is { Keywords.Length: > 0 } && _settings.IsOn("editing.completeWords")) OfferWords(asTyped: true);
            return;
        }

        if (_host is null) return;
        if (_call is null && rune.Value is '(' or ',' or '[' && _settings.IsOn("editing.parameterHints")) RequestCall(quietly: true);
        if (_offered is not null || _editor.Document.Buffer.HasSeveralCarets || !_settings.IsOn("editing.completeWhileTyping")) return;
        var buffer = _editor.Document.Buffer;
        var before = buffer.Caret > 1 ? buffer[buffer.Caret - 2] : ' ';
        var startsWord = (Rune.IsLetter(rune) || rune.Value == '_') && !IsWordLetter(before);
        if (startsWord || rune.Value == '.') RequestCompletions(quietly: true);
    }

    private static bool IsWordLetter(char character) => char.IsLetterOrDigit(character) || character == '_';

    /// <summary>The text changed at the caret: the list narrows with the word, or closes with its end.</summary>
    private void TextEdited()
    {
        _redrawRequested = true;
        if (_offered is not null) FilterCompletions();
        else if (_detail is not null || _fixes is not null) CloseCompletions();
        CallMoved();
    }

    // ---- Completions

    private void RequestCompletions(bool quietly)
    {
        // What is accepted goes to one place.
        if (ActiveTab is not { } tab || _editor.Document.Buffer.HasSeveralCarets) return;
        if (_host is not { } host || !IsCSharp(tab.Document))
        {
            if (!quietly && !OfferPackages()) OfferWords(asTyped: false);
            return;
        }

        var stop = Renew(ref _completionStop, host.Token);
        _detail = null;
        var request = CaptureRequest(LanguageOperation.Complete, tab.Document.Path);
        _ = AskHost(host, request, reply =>
        {
            if (stop.IsCancellationRequested || ActiveTab != tab) return;
            if (reply.Completion is not { } list)
            {
                // An older, longer list may still be shown: nothing of it fits any more.
                CloseCompletions();
                if (!quietly) OfferWords(asTyped: false);
                return;
            }

            _offered = (list, reply.Id);
            _completionCaret = request.Position;
            FilterCompletions();
        }, stop);
    }

    /// <summary>Offers the words of the file, the nearest first, where nothing knows better: in other languages, and in comments.</summary>
    /// <param name="asTyped">Unasked, once enough of a word is there, and only those that begin with it.</param>
    private void OfferWords(bool asTyped)
    {
        var buffer = _editor.Document.Buffer;
        if (buffer.HasSeveralCarets) return;
        var (start, end) = (buffer.Caret, buffer.Caret);
        while (start > 0 && IsWordLetter(buffer[start - 1])) start--;
        while (end < buffer.Length && IsWordLetter(buffer[end])) end++;
        if (asTyped && (buffer.Caret - start < WordLetters || char.IsDigit(buffer[start]))) return;

        CloseCompletions();
        var typed = buffer.TextIn(start, buffer.Caret - start);
        // One more letter does not make it like others.
        if (asTyped && _unlikeOthers is var (place, known) && place == start && typed.StartsWith(known, StringComparison.OrdinalIgnoreCase)) return;
        var beginning = asTyped ? typed : string.Empty;
        var words = NearbyWords.Around(buffer, start, end, beginning, asTyped ? MostWords : int.MaxValue);
        var keywords = (ActiveTab?.Language?.Keywords ?? []).Where(word => word.StartsWith(beginning, StringComparison.OrdinalIgnoreCase));
        CodeCompletion[] items = [.. words.Union(keywords).Where(word => word != typed).Select(static (word, index) => new CodeCompletion(index, word, string.Empty, word, null))];
        _unlikeOthers = asTyped && items.Length == 0 ? (start, typed) : null;
        _offered = (new CodeCompletionList(start, end - start, IsPartial: words.Count == MostWords, items), NoReply);
        _offersAsTyped = asTyped;
        _completionCaret = buffer.Caret;
        FilterCompletions();
        if (!asTyped && _completions.Length == 0) Notify(Tones.Plain, "note.noResult");
    }

    private void FilterCompletions()
    {
        if (_offered is not var (list, reply)) return;
        var buffer = _editor.Document.Buffer;
        var word = buffer.Caret >= list.Start ? buffer.TextIn(list.Start, buffer.Caret - list.Start) : null;
        if (word is null || !word.All(_offersPackages ? PackagePlace.IsLetter : IsWordLetter))
        {
            CloseCompletions();
            return;
        }

        _completions = [.. list.Items.Select(item => (Item: item, Rank: CompletionRank(item.Label, word))).Where(entry => entry.Rank != NoRank)
            // What needs an import comes after what is at hand.
            .OrderBy(entry => entry.Item.Origin is null ? 0 : 1).ThenBy(entry => entry.Rank).Select(entry => entry.Item)];
        _completionIndex = 0;
        _redrawRequested = true;
        // There was more than was sent: the longer word may have others. What there is stays until they come.
        if (list.IsPartial && buffer.Caret != _completionCaret)
        {
            if (_offersPackages) OfferPackages(SearchDelay);
            else if (reply == NoReply) OfferWords(_offersAsTyped);
            else RequestCompletions(quietly: true);
        }

        // The word is there already: nothing is left to complete.
        else if (_completions.Length == 0 || _completions is [{ Origin: null, Text: { } only }] && only == word) CloseCompletions();
    }

    private const int NoRank = int.MaxValue;

    private static int CompletionRank(string label, string word) =>
        label.StartsWith(word, StringComparison.Ordinal) ? 0 : label.StartsWith(word, StringComparison.OrdinalIgnoreCase) ? 1
        : label.Contains(word, StringComparison.OrdinalIgnoreCase) ? 2 : NameMatch.HasInOrder(label, word) ? 3 : NoRank;

    private void MoveCompletionSelection(int by)
    {
        if (_completions.Length == 0) return;
        _offersAsTyped = false;
        _completionIndex = Math.Abs(by) == 1 ? (_completionIndex + by + _completions.Length) % _completions.Length
            : Math.Clamp(_completionIndex + by, 0, _completions.Length - 1);
        KeepInView(CompletionList, _completionIndex, _metrics.RowHeight, _metrics.PopupRows);
    }

    private void AcceptCompletion(int index)
    {
        if (_fixes is { } fixes && index < _completions.Length)
        {
            var fix = _completions[index].Item;
            CloseCompletions();
            ApplyFix(fixes, fix);
            FocusEditor();
            return;
        }

        if (index >= _completions.Length || _offered is not var (list, reply)) return;
        var item = _completions[index];
        var asked = _completionCaret;
        CloseCompletions();
        if (item.Text is not { } text) AcceptByService(reply, item.Item);
        else
        {
            // What stood after the caret when it was asked for goes too; what was typed since is part of the word.
            var after = Math.Max(0, list.Start + list.Length - asked);
            var buffer = _editor.Document.Buffer;
            var (before, length) = (buffer.Caret - list.Start, Math.Min(buffer.Caret + after, buffer.Length) - list.Start);
            _editor.Code.Replace(list.Start, length, text);
            _recorder?.Replaced(before, length - before, text, buffer);
        }

        _editor.WakeCaret();
        CallMoved();
        FocusEditor();
    }

    /// <summary>Some entries change more than the word, as one that brings its namespace along: the service knows what.</summary>
    private void AcceptByService(long reply, int item)
    {
        if (_host is not { } host || ActiveTab is not { } tab) return;
        var revision = tab.Document.Revision;
        var request = CaptureRequest(LanguageOperation.Accept, tab.Document.Path) with { Subject = reply, Item = item };
        _ = AskHost(host, request, answer =>
        {
            // Edits of another text would land in the wrong places.
            if (ActiveTab != tab || tab.Document.Revision != revision || answer.Edits.Length == 0) return;
            _editor.Code.ReplaceAll(answer.Edits.Select(edit => (edit.Start, edit.Length, edit.Text)), answer.Caret ?? CaretAfter(answer.Edits, request.Position));
            if (EditAt(answer.Edits, request.Position) is { } own)
                _recorder?.Replaced(request.Position - own.Start, Math.Max(0, own.Start + own.Length - request.Position), own.Text, _editor.Document.Buffer);
            _editor.WakeCaret();
        }, host.Token);
    }

    /// <summary>The end of the edit the caret is in, once all of them are made.</summary>
    private static int CaretAfter(CodeEdit[] edits, int caret)
    {
        if (EditAt(edits, caret) is not { } own) return caret;
        return own.Start + own.Text.Length + edits.Where(edit => edit != own && edit.Start <= own.Start).Sum(edit => edit.Text.Length - edit.Length);
    }

    private static CodeEdit? EditAt(CodeEdit[] edits, int caret) => edits.Where(edit => edit.Start <= caret).MaxBy(edit => (edit.Start, edit.Length));

    // ---- The call's parameters

    /// <summary>The caret moved or the text changed: the parameters shown are those of the call it is in now.</summary>
    private void CallMoved()
    {
        if (_call is not { } call) return;
        if (_editor.Document.Buffer.Caret <= call.Start) CloseCall();
        else RequestCall(quietly: true);
    }

    private void RequestCall(bool quietly)
    {
        if (_host is not { } host || ActiveTab is not { } tab) return;
        var stop = Renew(ref _callStop, host.Token);
        _ = AskHost(host, CaptureRequest(LanguageOperation.Signature, tab.Document.Path), reply =>
        {
            if (stop.IsCancellationRequested || ActiveTab != tab) return;
            _call = reply.Call;
            if (_call is null && !quietly) Notify(Tones.Plain, "note.noResult");
        }, stop);
    }

    // ---- The pointer

    private void UpdateHover(float x, float y)
    {
        if (_detail is not null && _detailIsHover) CloseCompletions();
        _hoverPoint = new Vector2(x, y);
        _mouseHover = !_leftButtonDown && _host is not null && _quick is null && _menu is null && _contextMenu is null && _dialog is null &&
            !HasLanguagePopup && ActiveTab is { } tab && IsCSharp(tab.Document) && _editor.IsPointerOverSource;
        if (!_mouseHover)
        {
            _hoverTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            return;
        }

        _hoverTimer ??= new Timer(_ => Post(() =>
        {
            if (!_mouseHover || HasLanguagePopup || _editor.Code.OffsetAtPoint(_hoverPoint.X, _hoverPoint.Y) is not { } offset) return;
            if (ProblemAt(offset) is { } problem) (_detail, _detailIsHover) = (problem, true);
            else RequestLanguage(LanguageOperation.Inspect, offset, quietly: true);
        }));
        _hoverTimer.Change(HoverDelay, Timeout.InfiniteTimeSpan);
    }

    private string? ProblemAt(int offset)
    {
        var document = _editor.Document;
        var word = document.Buffer.WordAt(offset);
        foreach (var (problem, _) in _problems)
            if (problem.Location is { } at && at.Path.Equals(document.Path, StringComparison.OrdinalIgnoreCase) &&
                document.OffsetAt(at.Line, at.Column) is var start && start >= word.Start && start <= offset) return $"{problem.Code}: {problem.Message}";
        return null;
    }

    // ---- Drawing

    private void DrawLanguagePopup(Ui ui)
    {
        if (!HasLanguagePopup || !IsEditorShown) return;
        var caret = _editor.Code.CaretBox;
        if (_call is { } call) DrawCall(ui, call, caret);
        if (_completions.Length == 0 && _detail is null) return;
        var at = _detail is not null && _detailIsHover ? _hoverPoint + new Vector2(0, ui.Sizes.Section * _scale) : new Vector2(caret.X, caret.Y + caret.Height);
        // Above the line where there is no room below it.
        var rows = Math.Min(_completions.Length, _metrics.PopupRows);
        var height = rows * _metrics.RowHeight + ui.Sizes.Normal * 2;
        if (rows > 0 && at.Y / _scale + height > _height) at.Y = caret.Y - height * _scale;
        var floating = new Floating { Attach = Attach.Root, Offset = at / _scale, KeepOnScreen = true, ZIndex = Layer.Popup };
        BeginFloating(ui, _text["language-popup"], ref floating, Math.Min(_metrics.PopupWidth, _width));
        if (_detail is { } detail) SayWrapped(ui, detail, Inks.Text, InterfaceFonts.CodeSlot);
        else
        {
            ui.Open(new Declaration { Width = Sizing.Grow(), Height = Sizing.Fixed(rows * _metrics.RowHeight), Direction = Direction.TopToBottom });
            ui.VirtualList(_text[CompletionList], (uint)_completions.Length, _metrics.RowHeight, out var first, out var end);
            for (var index = (int)first; index < end; index++)
            {
                var item = _completions[index];
                var id = _text.Row("completion", index);
                BeginRow(ui, id, index == _completionIndex);
                if (_fixes is not null) DrawIcon(ui, "fix", Inks.Warning);
                else DrawIcon(ui, "dot", _metrics.ToolIcon, SymbolColor(item.Kind));
                SayFitting(ui, item.Label, ui.Ink(Inks.Text), _fixes is null ? InterfaceFonts.CodeSlot : (ushort)0);
                if (item.Origin is { } origin) Say(ui, origin, Inks.DimText, size: ui.Sizes.SmallerSize);
                if (EndControl(ui, id)) LaterComplete(index);
            }

            ui.VirtualListEnd();
            ui.Close();
        }

        ui.Close();
    }

    /// <summary>The call's parameters above its line, so that the completions have the room below it.</summary>
    private void DrawCall(Ui ui, CodeCall call, Box caret)
    {
        var height = _metrics.RowHeight + ui.Sizes.Normal * 2;
        var y = caret.Y / _scale - height;
        if (y < 0) y = (caret.Y + caret.Height) / _scale + (_completions.Length > 0 ? Math.Min(_completions.Length, _metrics.PopupRows) * _metrics.RowHeight + ui.Sizes.Normal * 2 : 0);
        var floating = new Floating { Attach = Attach.Root, Offset = new Vector2(caret.X / _scale, y), KeepOnScreen = true, ZIndex = Layer.Popup };
        BeginFloating(ui, _text["call-popup"], ref floating, Math.Min(_metrics.CallWidth, _width));
        ui.Open(new Declaration
        {
            Width = Sizing.Grow(), Height = Sizing.Fixed(_metrics.RowHeight), AlignY = AlignY.CenterY,
            Clip = new Clip { Horizontal = true, NoDragScroll = true },
        });
        var signature = call.Signatures[call.Signature];
        if (call.Signatures.Length > 1)
        {
            Say(ui, _callCount.Of((call.Signature + 1, call.Signatures.Length), _locale, static (locale, count) => locale.Format("code.overload", count.Item1, count.Item2)), Inks.DimText, size: ui.Sizes.SmallerSize);
            Space(ui, ui.Sizes.Normal);
        }

        Say(ui, signature.Before, font: InterfaceFonts.CodeSlot);
        for (var index = 0; index < signature.Parameters.Length; index++)
        {
            if (index > 0) Say(ui, ", ", Inks.DimText, font: InterfaceFonts.CodeSlot);
            Say(ui, signature.Parameters[index], index == call.Parameter ? Inks.Accent : Inks.DimText, font: InterfaceFonts.CodeSlot);
        }

        Say(ui, signature.After, font: InterfaceFonts.CodeSlot);
        ui.Close();
        ui.Close();
    }

    private void LaterComplete(int index) => Later(() => AcceptCompletion(index));
}
