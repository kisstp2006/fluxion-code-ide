// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.Workbench.Workspace;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

/// <summary>Looking for a file in the explorer: its tree shows only what fits what is typed over it.</summary>
public sealed partial class Workbench
{
    private const string FilterField = "explorer-filter", FilterKeys = "filter";
    private const int MostFiltered = 5000;
    private bool _filterShown;
    private string _filterText = string.Empty;
    private CancellationTokenSource? _filterStop;
    private FilteredTree<WorkspaceTree>? _foundFiles;
    private FilteredTree<SolutionTree>? _foundNodes;
    private readonly Label<(int Count, bool IsCut)> _foundLabel = new();

    private bool IsFiltered => _filterShown && _filterText.Length > 0;
    /// <summary>The trees as the explorer shows them now. Until something was found the last ones stay.</summary>
    private WorkspaceTree? ShownFiles => IsFiltered && _foundFiles is { } found ? found.Tree : _tree;
    private SolutionTree? ShownNodes => IsFiltered && _foundNodes is { } found ? found.Tree : _solutionTree;

    private void AddFilterCommands()
    {
        _commands.Add("explorer.filter", ShowFilter, () => _tree is not null);
        _commands.Add("filter.close", CloseFilter);
        _commands.Add("filter.accept", () =>
        {
            if ((ShowsSolution ? _foundNodes?.First : _foundFiles?.First) is { } first) RequestDocumentOpen(first);
        });
    }

    private void ShowFilter()
    {
        ShowSideView(ExplorerView, toggles: false);
        _filterShown = true;
        FillField(FilterField, _filterText, FieldFocus.Selected);
        Filter();
    }

    private void CloseFilter()
    {
        _filterShown = false;
        _filterStop?.Cancel();
        (_foundFiles, _foundNodes) = (null, null);
        FocusEditor();
        _redrawRequested = true;
    }

    /// <summary>Has the tree on show filtered again: something else is looked for, or there is something else to find.</summary>
    private void Filter()
    {
        _filterStop?.Cancel();
        if (!IsFiltered || _tree is not { } tree)
        {
            (_foundFiles, _foundNodes) = (null, null);
            return;
        }

        var (query, stop) = (_filterText, (_filterStop = CancellationTokenSource.CreateLinkedTokenSource(_workspaceStop.Token)).Token);
        if (ShowsSolution)
        {
            if (_solutionTree is { } solution) InBackground(() => solution.Filter(query, stop), found => _foundNodes = found, stop: stop);
            return;
        }

        RefreshFiles();
        var (root, paths) = (tree.Root.Path, _files.Paths);
        if (_filesAreRead) InBackground(() => WorkspaceTree.Filter(root, paths, query, MostFiltered, stop), found => _foundFiles = found, stop: stop);
    }

    private void DrawFilter(Ui ui)
    {
        if (!_filterShown) return;
        ui.Open(new Declaration
        {
            Width = Sizing.Grow(), Gap = ui.Sizes.Tight, AlignY = AlignY.CenterY,
            Padding = new Padding { Left = ui.Sizes.Tight, Right = ui.Sizes.Tight, Bottom = ui.Sizes.Tight },
        });
        ui.TextField(_text[FilterField], new TextFieldOptions { Placeholder = _text.Of(Word("explorer.filterHint")) });
        var (count, isCut) = ShowsSolution ? (_foundNodes?.Count, false) : (_foundFiles?.Count, _foundFiles?.IsCut ?? false);
        if (IsFiltered && count is { } known)
            Say(ui, _foundLabel.Of((known, isCut), _locale, static (locale, found) => locale.Format(found.IsCut ? "explorer.foundMore" : "explorer.found", found.Count)), Inks.DimText, size: ui.Sizes.SmallerSize);
        if (IconButton(ui, _text["filter-close"], "close", Word("explorer.filterEnd"))) Later(CloseFilter);
        ui.Close();
    }
}
