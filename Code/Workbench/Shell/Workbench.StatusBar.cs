// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

public sealed partial class Workbench
{
    private readonly Label<(int Line, int Column, int Selected, int Carets)> _positionLabel = new();
    private readonly Label<(bool UsesTabs, int Width)> _indentationLabel = new();
    private readonly Label<string> _sdkText = new();
    /// <summary>What is being done now, the last begun first.</summary>
    private readonly List<string> _activities = [];

    private void BeginActivity(string text) => _activities.Insert(0, text);
    private void EndActivity(string text) => _activities.Remove(text);

    private void DrawStatusBar(Ui ui)
    {
        ui.Open(new Declaration
        {
            Width = Sizing.Grow(), Height = Sizing.Fixed(_metrics.StatusHeight), Padding = Padding.Xy(ui.Sizes.Normal, 0), Gap = ui.Sizes.Hair,
            AlignY = AlignY.CenterY, Clip = new Clip { Horizontal = true, NoDragScroll = true },
        });
        foreach (var item in _layout.StatusBar.Left) DrawStatus(ui, item);
        Fill(ui);
        foreach (var item in _layout.StatusBar.Right) DrawStatus(ui, item);
        ui.Close();
    }

    private void DrawStatus(Ui ui, string item)
    {
        var tab = _typed.Side.Front?.File;
        switch (item)
        {
            case "branch" when _branch is not null: DrawStatusItem(ui, item, "branch", _branch); break;
            case "problems" when _workspaceProject is not null: DrawProblemCount(ui); break;
            case "shortcut" when _waitingKey is { } key:
                DrawStatusItem(ui, item, "keyboard", _waitingLabel.Of(key, _locale, static (locale, key) => locale.Format("status.waitingKey", key.Describe(locale))));
                break;
            case "typedSearch" when _typedSearch is not null: DrawTypedSearch(ui, item); break;
            case "macro" when _recorder is not null: DrawStatusItem(ui, item, "record", Word("status.recording"), "macro.record", Inks.Bad); break;
            case "activity" when _activities.Count > 0:
                Space(ui, ui.Sizes.Tight);
                ui.Spinner(ui.Sizes.SmallerSize, ui.Ink(Inks.Accent));
                DrawStatusItem(ui, item, null, _activities[0]);
                break;
            case "position" when tab is not null:
                var buffer = tab.Document.Buffer;
                var (line, column) = tab.Document.PositionAt(buffer.Caret);
                DrawStatusItem(ui, item, null, _positionLabel.Of((line, column, Math.Abs(buffer.Anchor - buffer.Caret), buffer.OtherCarets.Count + 1), _locale, static (locale, at) => at.Carets > 1
                    ? locale.Format("status.carets", at.Carets) : at.Selected == 0
                    ? locale.Format("status.position", at.Line, at.Column) : locale.Format("status.selected", at.Line, at.Column, at.Selected)), "go.line");
                break;
            case "indentation" when tab is not null:
                DrawStatusItem(ui, item, null, _indentationLabel.Of((_editor.Code.Rules.UsesTabs, _editor.Code.Rules.IndentationWidth), _locale,
                    static (locale, indentation) => locale.Format(indentation.UsesTabs ? "status.tabs" : "status.spaces", indentation.Width)), "code.indentation");
                break;
            case "encoding" when tab is not null: DrawStatusItem(ui, item, null, tab.EncodingName); break;
            case "lineEnding" when tab is not null: DrawStatusItem(ui, item, null, tab.Document.LineEndingName); break;
            case "language" when tab is not null: DrawStatusItem(ui, item, null, tab.Language?.Name ?? Word("status.plainText")); break;
            case "framework" when _projects.Length > 0: DrawStatusItem(ui, item, null, _framework ?? StartupProject?.Framework ?? _projects[0].Framework, "build.framework"); break;
            case "sdk" when _sdkVersion is not null: DrawStatusItem(ui, item, null, _sdkText.Of(_sdkVersion, _locale, static (locale, version) => locale.Format("status.sdk", version))); break;
        }
    }

    private void DrawStatusItem(Ui ui, string name, string? icon, string text, string? command = null, int iconInk = Inks.DimText)
    {
        var id = _text.Id("status", name);
        // Only what does something lights up.
        if (command is null) ui.Open(new Declaration { Id = Str.Of(id), Padding = Padding.Xy(ui.Sizes.Normal, 0), Gap = ui.Sizes.Tight, AlignY = AlignY.CenterY });
        else BeginControl(ui, id, Sizing.Fit(), _metrics.StatusHeight - 2, inset: ui.Sizes.Normal);
        if (icon is not null) DrawIcon(ui, icon, ui.Sizes.SmallerSize, ui.Ink((byte)iconInk));
        Say(ui, text, Inks.DimText, size: ui.Sizes.SmallerSize);
        if (EndControl(ui, id, tip: command is null ? null : TipOf(command)) && command is not null) LaterRun(command);
    }

    private void DrawProblemCount(Ui ui)
    {
        var id = _text.Id("status", "problems");
        BeginControl(ui, id, Sizing.Fit(), _metrics.StatusHeight - 2, inset: ui.Sizes.Normal);
        DrawIcon(ui, "error", ui.Sizes.SmallerSize, ui.Ink((byte)(_errorCount > 0 ? Inks.Bad : Inks.DimText)));
        Say(ui, _errorText, Inks.DimText, size: ui.Sizes.SmallerSize);
        DrawIcon(ui, "warning", ui.Sizes.SmallerSize, ui.Ink((byte)(_warningCount > 0 ? Inks.Warning : Inks.DimText)));
        Say(ui, _warningText, Inks.DimText, size: ui.Sizes.SmallerSize);
        var tip = _problemsLabel.Of((_errorCount, _warningCount), _locale, static (locale, count) => locale.Format("status.problems", count.Errors, count.Warnings));
        if (EndControl(ui, id, tip: tip)) LaterRun("view.problems");
    }
}
