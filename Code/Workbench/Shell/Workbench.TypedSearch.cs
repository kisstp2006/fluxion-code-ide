// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.EditorCore.Search;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

/// <summary>Search as one types: the caret goes along with each letter, and there is no field for them.</summary>
public sealed partial class Workbench
{
    private const string TypedKeys = "typed";
    private TypedSearch? _typedSearch;
    private string _lastTypedText = string.Empty;
    private readonly Label<(string Text, bool IsFound)> _typedLabel = new();

    /// <param name="Anchor">Where the selection was when it began.</param>
    private sealed record TypedSearch(DocumentTab Tab, int Anchor, int Caret)
    {
        public string Text { get; set; } = string.Empty;
        /// <summary>From where on it looks.</summary>
        public int From { get; set; } = Math.Min(Anchor, Caret);
        public List<TextMatch> Found { get; set; } = [];
        public int Index { get; set; } = -1;
        public bool IsFound => Index >= 0 || Text.Length == 0;
    }

    private void AddTypedSearchCommands()
    {
        _commands.Add("find.typed", () => SearchTyped(1), () => IsEditorShown);
        _commands.Add("find.typedPrevious", () => SearchTyped(-1), () => IsEditorShown);
        _commands.Add("typed.back", () => LookForTyped(_typedSearch!.Text.Length > 0 ? _typedSearch.Text[..^1] : string.Empty), () => _typedSearch is not null);
        _commands.Add("typed.accept", () => EndTypedSearch(), () => _typedSearch is not null);
        _commands.Add("typed.cancel", () => EndTypedSearch(goesBack: true), () => _typedSearch is not null);
    }

    /// <summary>Begins, goes on to the next place, or looks for what was looked for last.</summary>
    private void SearchTyped(int by)
    {
        if (_typedSearch is not { } search)
        {
            var buffer = ActiveTab!.Document.Buffer;
            _typedSearch = new TypedSearch(ActiveTab, buffer.Anchor, buffer.Caret);
            _editor.FocusSource();
            _redrawRequested = true;
        }
        else if (search.Text.Length == 0) LookForTyped(_lastTypedText);
        else if (search.Found.Count > 0)
        {
            search.Index = (search.Index + by + search.Found.Count) % search.Found.Count;
            search.From = search.Found[search.Index].Start;
            ShowTyped(search);
        }
    }

    private void LookForTyped(string text)
    {
        var search = _typedSearch!;
        search.Text = text;
        // A capital letter is only typed where it matters.
        var finder = TextSearch.Create(new SearchQuery(text, MatchCase: text.Any(char.IsUpper)), out _, TextSearch.ShortSearch);
        search.Found = finder?.FindAll(search.Tab.Document.Text, MostMatches) ?? [];
        search.Index = search.Found.Count == 0 ? -1 : Math.Max(0, search.Found.FindIndex(match => match.Start >= search.From));
        ShowTyped(search);
    }

    private void ShowTyped(TypedSearch search)
    {
        if (search.Index >= 0) _editor.Code.Show(search.Found[search.Index].Start, search.Found[search.Index].End);
        else if (search.Text.Length == 0) _editor.Code.Show(search.Anchor, search.Caret);
        _editor.Code.SetMatches(search.Found, search.Index);
        _editor.WakeCaret();
        _redrawRequested = true;
    }

    private void EndTypedSearch(bool goesBack = false)
    {
        if (_typedSearch is not { } search) return;
        _typedSearch = null;
        if (search.Text.Length > 0) _lastTypedText = search.Text;
        if (ActiveTab == search.Tab)
        {
            var buffer = search.Tab.Document.Buffer;
            if (goesBack) _editor.Code.Show(search.Anchor, search.Caret);
            else if (buffer.LineAt(buffer.Caret) != buffer.LineAt(search.Caret) && PlaceIn(search.Tab, search.Caret) is { } began) RememberPlace(began);
        }

        // The marks are those of the find bar again.
        _foundIn = null;
        _editor.Code.SetMatches([]);
        UpdateFound();
        _redrawRequested = true;
    }

    private void DrawTypedSearch(Ui ui, string item)
    {
        var search = _typedSearch!;
        DrawStatusItem(ui, item, "search", _typedLabel.Of((search.Text, search.IsFound), _locale, static (locale, typed) => locale.Format(typed.IsFound ? "status.typedSearch" : "status.typedNone", typed.Text)),
            iconInk: search.IsFound ? Inks.Accent : Inks.Bad);
    }
}
