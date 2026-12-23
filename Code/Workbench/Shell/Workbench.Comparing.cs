// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Code.EditorCore.Languages;
using Fluxion.Code.EditorCore.Text;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

/// <summary>A file beside another text: its last commit, itself on the disk, or another file.</summary>
public sealed partial class Workbench
{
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

    private void AddComparisonCommands()
    {
        _commands.Add("compare.commit", () => Compare(Word("compare.committed"), ActiveTab!.Committed!.Old), () => CanEdit && ActiveTab!.Committed is not null);
        _commands.Add("compare.saved", CompareWithSaved, () => CanEdit && ActiveTab!.Document is { IsUntitled: false, IsModified: true });
        _commands.Add("compare.file", () => RequestDialog(DialogPurpose.Compare), () => CanEdit);
        _commands.Add("compare.close", EndComparison, () => IsEditorShown && EditedTab!.Compared is not null);
    }

    private void CompareWithSaved()
    {
        var tab = ActiveTab!;
        InBackground(() => EditorDocument.ReadText(File.ReadAllBytes(tab.Document.Path)), text =>
        {
            if (ActiveTab == tab) Compare(Word("compare.onDisk"), text);
        }, error => Notify(Tones.Bad, "note.openFailed", tab.Name, error.Message));
    }

    private void CompareWithFile(string path)
    {
        if (!CanEdit) return;
        var tab = ActiveTab!;
        InBackground(() => EditorDocument.ReadText(File.ReadAllBytes(path)), text =>
        {
            if (ActiveTab == tab) Compare(path, text);
        }, error => Notify(Tones.Bad, "note.openFailed", path, error.Message));
    }

    private void Compare(string title, string text)
    {
        var side = _typed.Side;
        var old = EditorDocument.OpenGenerated(title, text);
        CloseFind();
        side.FileTab!.Compared = new Comparison(title, old, new LineComparison(text));
        ShowComparison(side);
        if (side.FileTab.File!.Language is not { } language) return;
        InBackground(() => new SourceLexer(language).Read(old.Text, _stop.Token), found => side.Code.SetClassifications(old, found));
    }

    /// <summary>Has a side show what its file is compared with, or that it is not compared.</summary>
    private void ShowComparison(EditorSide side)
    {
        if (side.FileTab is not { File: { } file } tab) return;
        side.Code.SetComparison(file.Document, tab.Compared?.Lines.Changes, isOld: false);
        if (tab.Compared is not { } compared)
        {
            side.Code.Partner = null;
            if (side.Compared is not null) side.Compared.Partner = null;
            return;
        }

        side.Compared ??= AddView(side.Window, side.NameOf("compared"));
        (side.Code.Partner, side.Compared.Partner) = (side.Compared, side.Code);
        side.Compared.Rules = side.Code.Rules;
        side.Compared.Document = compared.Old;
        side.Compared.SetComparison(compared.Old, compared.Lines.Changes, isOld: true);
    }

    private void EndComparison()
    {
        EditedTab!.Compared = null;
        ShowComparison(_typed.Side);
        FocusEditor();
    }

    private void DrawComparison(Ui ui, EditorSide side, SideTab tab, Comparison compared)
    {
        ui.Open(new Declaration { Width = Sizing.Grow(), Height = Sizing.Grow() });
        ui.Open(new Declaration { Width = Sizing.Percent(0.5f), Height = Sizing.Grow(), Direction = Direction.TopToBottom });
        BeginTextTitle(ui);
        SayFitting(ui, compared.Title, ui.Ink(Inks.DimText));
        ui.Close();
        DrawCode(ui, IdOf(side, "compared-area"), side.Compared!);
        ui.Close();
        DrawSideLine(ui);
        ui.Open(new Declaration { Width = Sizing.Grow(), Height = Sizing.Grow(), Direction = Direction.TopToBottom });
        BeginTextTitle(ui);
        SayFitting(ui, tab.File!.Name, ui.Ink(Inks.Text));
        CommandButton(ui, side.ComparePlace, "git.previousChange");
        CommandButton(ui, side.ComparePlace, "git.nextChange");
        CommandButton(ui, side.ComparePlace, "git.revertChange");
        CommandButton(ui, side.ComparePlace, "compare.close");
        ui.Close();
        DrawCode(ui, IdOf(side, "code-area"), side.Code);
        ui.Close();
        ui.Close();
    }

    private void BeginTextTitle(Ui ui) => ui.Open(new Declaration
    {
        Width = Sizing.Grow(), Height = Sizing.Fixed(_metrics.ToolButton), Padding = new Padding { Left = ui.Sizes.Wide, Right = ui.Sizes.Tight }, AlignY = AlignY.CenterY,
    });
}
