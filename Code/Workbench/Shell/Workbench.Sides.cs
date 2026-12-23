// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Code.EditorCore.Languages;
using Fluxion.Code.EditorCore.Text;
using Fluxion.Code.RendererCore.EditorView;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

/// <summary>Two texts beside each other: two editors, or an editor and what its text is compared with.</summary>
public sealed partial class Workbench
{
    /// <summary>What the side shows that is not typed in, or null while there is only one.</summary>
    private DocumentTab? _otherTab;

    private CodeView OtherSide => _editor.Sides[0] == _editor.Code ? _editor.Sides[1] : _editor.Sides[0];

    /// <summary>A text and what is not the same in a document, found again after its edits.</summary>
    private sealed class LineComparison(string old)
    {
        public string Old { get; } = old;
        /// <summary>The document's revision it was last compared at, or -1.</summary>
        public long Revision { get; set; } = -1;
        public bool IsRunning { get; set; }
        public IReadOnlyList<LineChange> Changes { get; set; } = [];
    }

    private sealed record Comparison(string Title, EditorDocument Old, LineComparison Lines);

    private void AddSideCommands()
    {
        _commands.Add("view.split", ToggleSplit, () => IsEditorShown && ActiveTab!.Compared is null, () => _otherTab is not null);
        _commands.Add("view.otherSide", () => ActivateSide(OtherSide), () => IsEditorShown && _otherTab is not null && ActiveTab!.Compared is null);
        _commands.Add("compare.commit", () => Compare(Word("compare.committed"), ActiveTab!.Committed!.Old), () => CanEdit && ActiveTab!.Committed is not null);
        _commands.Add("compare.saved", CompareWithSaved, () => CanEdit && ActiveTab!.Document is { IsUntitled: false, IsModified: true });
        _commands.Add("compare.file", () => RequestDialog(DialogPurpose.Compare), () => CanEdit);
        _commands.Add("compare.close", EndComparison, () => IsEditorShown && ActiveTab!.Compared is not null);
        _commands.Add("code.fold", () => _editor.Code.Fold(), () => IsEditorShown && _editor.Code.CanFold);
        _commands.Add("code.unfold", () => _editor.Code.Unfold(), () => IsEditorShown && _editor.Code.HasFolds);
        _commands.Add("code.foldAll", () => _editor.Code.FoldAll(), () => IsEditorShown && ActiveTab!.Compared is null);
        _commands.Add("code.unfoldAll", () => _editor.Code.UnfoldAll(), () => IsEditorShown && _editor.Code.HasFolds);
    }

    // ---- Sides

    private void ToggleSplit()
    {
        if (_otherTab is not null)
        {
            _otherTab = null;
            return;
        }

        var side = OtherSide;
        side.Document = _active!.Document;
        side.ScrollTo(_editor.Code);
        _otherTab = _active;
        ActivateSide(side);
    }

    /// <summary>Goes on in the other editor. What is open in it is the active file from then on.</summary>
    private void ActivateSide(CodeView side)
    {
        if (side == _editor.Code || _otherTab is not { } tab) return;
        _editor.Code.SetMatches([]);
        _foundIn = null;
        _otherTab = _active;
        _editor.Activate(side);
        Activate(tab);
    }

    // ---- Comparing

    private void CompareWithSaved()
    {
        var tab = ActiveTab!;
        InBackground(() => EditorDocument.ReadText(File.ReadAllBytes(tab.Document.Path)), text =>
        {
            if (_active == tab) Compare(Word("compare.onDisk"), text);
        }, error => Notify(Tones.Bad, "note.openFailed", tab.Name, error.Message));
    }

    private void CompareWithFile(string path)
    {
        if (!CanEdit) return;
        var tab = ActiveTab!;
        InBackground(() => EditorDocument.ReadText(File.ReadAllBytes(path)), text =>
        {
            if (_active == tab) Compare(path, text);
        }, error => Notify(Tones.Bad, "note.openFailed", path, error.Message));
    }

    private void Compare(string title, string text)
    {
        var tab = ActiveTab!;
        var old = EditorDocument.OpenGenerated(title, text);
        CloseFind();
        tab.Compared = new Comparison(title, old, new LineComparison(text));
        ShowComparison(tab);
        if (tab.Language is not { } language) return;
        InBackground(() => new SourceLexer(language).Read(old.Text, _stop.Token), found => _editor.Compared.SetClassifications(old, found));
    }

    /// <summary>Has the editors show what the open file is compared with, or that it is not compared.</summary>
    private void ShowComparison(DocumentTab tab)
    {
        var compared = tab.Compared;
        _editor.Compared.Partner = compared is null ? null : _editor.Code;
        _editor.Code.Partner = compared is null ? null : _editor.Compared;
        _editor.Code.SetComparison(tab.Document, compared?.Lines.Changes, isOld: false);
        if (compared is null) return;
        _editor.Compared.Document = compared.Old;
        _editor.Compared.SetComparison(compared.Old, compared.Lines.Changes, isOld: true);
    }

    private void EndComparison()
    {
        ActiveTab!.Compared = null;
        ShowComparison(ActiveTab);
        FocusEditor();
    }

    // ---- Drawing

    private void DrawSides(Ui ui, DocumentTab tab)
    {
        if (tab.Compared is null && _otherTab is null)
        {
            DrawSide(ui, "code-area", tab, _editor.Code);
            return;
        }

        ui.Open(new Declaration { Width = Sizing.Grow(), Height = Sizing.Grow() });
        if (tab.Compared is { } compared)
        {
            ui.Open(new Declaration { Width = Sizing.Percent(0.5f), Height = Sizing.Grow(), Direction = Direction.TopToBottom });
            BeginSideTitle(ui);
            SayFitting(ui, compared.Title, ui.Ink(Inks.DimText));
            ui.Close();
            DrawCode(ui, "compared-area", _editor.Compared);
            ui.Close();
            DrawSideLine(ui);
            ui.Open(new Declaration { Width = Sizing.Grow(), Height = Sizing.Grow(), Direction = Direction.TopToBottom });
            BeginSideTitle(ui);
            SayFitting(ui, tab.Name, ui.Ink(Inks.Text));
            CommandButton(ui, "compare", "git.previousChange");
            CommandButton(ui, "compare", "git.nextChange");
            CommandButton(ui, "compare", "git.revertChange");
            CommandButton(ui, "compare", "compare.close");
            ui.Close();
            DrawCode(ui, "code-area", _editor.Code);
            ui.Close();
        }
        else
            for (var index = 0; index < _editor.Sides.Count; index++)
            {
                var side = _editor.Sides[index];
                if (index > 0) DrawSideLine(ui);
                ui.Open(new Declaration { Width = index == 0 ? Sizing.Percent(0.5f) : Sizing.Grow(), Height = Sizing.Grow(), Direction = Direction.TopToBottom });
                DrawSide(ui, index == 0 ? "code-area" : "code-area-2", side == _editor.Code ? tab : _otherTab!, side);
                ui.Close();
            }

        ui.Close();
    }

    private void BeginSideTitle(Ui ui) => ui.Open(new Declaration
    {
        Width = Sizing.Grow(), Height = Sizing.Fixed(_metrics.ToolButton), Padding = new Padding { Left = ui.Sizes.Wide, Right = ui.Sizes.Tight }, AlignY = AlignY.CenterY,
    });

    private static void DrawSideLine(Ui ui) => ui.Empty(new Declaration { Width = Sizing.Fixed(1), Height = Sizing.Grow(), BackgroundColor = ui.Ink(Inks.Border) });

    private void DrawSide(Ui ui, string area, DocumentTab tab, CodeView view)
    {
        if (_settings.IsOn("appearance.breadcrumbs") && !IsZen) DrawBreadcrumbs(ui, tab, isActive: view == _editor.Code);
        DrawCode(ui, area, view);
    }

    private void DrawCode(Ui ui, string area, CodeView view)
    {
        ui.Open(new Declaration
        {
            Id = Str.Of(_text[area]), Width = Sizing.Grow(), Height = Sizing.Grow(), Padding = new Padding { Bottom = ui.Sizes.Tight, Right = ui.Sizes.Hair },
        });
        _editor.Draw(view);
        if (view == _editor.Code) DrawFind(ui);
        ui.Close();
    }
}
