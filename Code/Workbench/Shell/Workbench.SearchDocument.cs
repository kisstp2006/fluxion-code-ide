// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Code.EditorCore.Languages;
using Fluxion.Code.RendererCore.EditorView;
using Fluxion.Code.Tooling.Contracts;
using Fluxion.Code.Workbench.Workspace;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

/// <summary>What a search found as a document. Saving it writes its edited lines to their files, as a change that can be undone.</summary>
public sealed partial class Workbench
{
    private const string LinesAroundSetting = "search.linesAround";
    private int _searchDocuments;

    private void AddSearchDocumentCommands()
    {
        _commands.Add("search.toDocument", OpenFound, () => _searchResult is { Count: > 0 } && _searchStop is null);
        _commands.Add("search.changedOnly", () =>
        {
            _searchesChanged = !_searchesChanged;
            StartTextSearch();
        }, () => _repository is not null, () => _searchesChanged);
    }

    private void OpenFound()
    {
        if (_searchResult is not { } result || _tree is not { } tree) return;
        var (root, unsaved, around, limits) = (tree.Root.Path, UnsavedTexts(), _settings.Number(LinesAroundSetting), _options.SearchLimits);
        var heading = _locale.Format("search.documentHeading", _search.Text, result.Count, result.Files.Length);
        InBackground(() => SearchDocument.Make(root, result.Files, heading, path => unsaved.GetValueOrDefault(path) ?? WorkspaceTextSearch.ReadText(path, limits), around), found =>
        {
            var tab = AddTab(EditorDocument.CreateUntitled(_locale.Format("search.documentName", ++_searchDocuments), found.Text));
            tab.Found = found;
            ColorFound(tab);
        }, stop: _workspaceStop.Token);
    }

    private void ColorFound(DocumentTab tab) => _editor.Code.SetClassifications(tab.Document,
        [.. tab.Found!.Additions(tab.Document.Text).Select(static part => new SourceClassification(part.Start, part.Length, part.IsTitle ? "method name" : "comment"))]);

    /// <summary>Writes the edited lines to their files. Those of files that are others by now stay unsaved here.</summary>
    private void SaveFound(DocumentTab tab, Action? then)
    {
        var (found, edited, state) = (tab.Found!, tab.Document.Text, tab.Document.Buffer.State);
        var open = OpenTexts;
        InBackground(() => found.Read(edited, path => open.GetValueOrDefault(path) ?? ReadAsEdited(path)), read =>
        {
            foreach (var path in read.Changed) Notify(Tones.Warning, "changes.kept", Path.GetFileName(path));
            if (read.Changes.Length == 0) Accept();
            else ApplyChanges(read.Changes, (places, files) =>
            {
                Notify(Tones.Good, "search.written", places, files);
                Accept();
            });

            void Accept()
            {
                var isSame = tab.Document.Buffer.State == state;
                var text = found.Accept(edited, read.Changed, mayRenumber: isSame);
                // What was typed since is not saved.
                if (!isSame || !_tabs.Contains(tab)) return;
                if (text != edited)
                {
                    tab.Document.ReplaceText(text);
                    ColorFound(tab);
                }

                if (read.Changed.Length > 0) return;
                tab.Document.MarkSaved();
                _redrawRequested = true;
                then?.Invoke();
            }
        }, error => Notify(Tones.Bad, "changes.failed", error.Message));

        // As the changes are made for it: with its own encoding, and with single line breaks.
        static string? ReadAsEdited(string path)
        {
            try { return EditorDocument.ReadText(File.ReadAllBytes(path)); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.DecoderFallbackException) { return null; }
        }
    }

    /// <summary>Goes to where the line of the caret is from.</summary>
    /// <returns>Whether the open file is one of results.</returns>
    private bool GoToFound()
    {
        if (ActiveTab is not { Found: { } found } tab) return false;
        var (line, column) = tab.Document.PositionAt(tab.Document.Buffer.Caret);
        if (found.PlaceAt(tab.Document.Text, line - 1) is { } place) NavigateTo(new SourceLocation(place.Path, place.Line, Math.Max(1, column - SearchDocument.TextColumn)));
        return true;
    }
}
