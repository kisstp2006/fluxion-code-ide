// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.RendererCore.EditorView;
using Fluxion.Code.Tooling.Contracts;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

public sealed partial class Workbench
{
    private readonly Label<(int Errors, int Warnings)> _problemsLabel = new();
    private int _shownOutput;

    private void DrawPanel(Ui ui)
    {
        BeginPane(ui, "bottom-pane", Sizing.Grow(), Sizing.Fixed(_panelHeight));
        ui.Open(new Declaration { Width = Sizing.Grow(), Height = Sizing.Fixed(_metrics.HeaderHeight), Gap = ui.Sizes.Tight, AlignY = AlignY.CenterY });
        foreach (var panel in _layout.Panels) DrawPanelTab(ui, panel);
        Fill(ui);
        if (_panel == TerminalPanel) DrawTerminalTabs(ui);
        if (_panel == OutputPanel && IconButton(ui, _text["output-clear"], "delete", Word("output.clear"))) _output.Clear();
        if (IconButton(ui, _text["panel-hide"], "close", Word("panel.hide"))) Later(() => _panelShown = false);
        ui.Close();
        switch (_panel)
        {
            case OutputPanel: DrawOutput(ui); break;
            case TerminalPanel: DrawTerminal(ui); break;
            case ReferencesPanel: DrawResults(ui); break;
            default: DrawProblems(ui); break;
        }

        ui.Close();
    }

    private void DrawPanelTab(Ui ui, string panel)
    {
        var id = _text.Id("panel", panel);
        BeginControl(ui, id, Sizing.Fit(), ui.Sizes.FieldHeight, _panel == panel, inset: ui.Sizes.Loose);
        Say(ui, Word($"view.{panel}"), _panel == panel ? Inks.Text : Inks.DimText);
        if (panel == ProblemsPanel && _problems.Length > 0) ui.Badge(_text[_problems.Length.ToString()], accent: false);
        if (EndControl(ui, id)) LaterShowPanel(panel);
    }

    private void LaterShowPanel(string panel) => Later(() => ShowPanel(panel, toggles: false));

    private void DrawProblems(Ui ui)
    {
        if (_problems.Length == 0)
        {
            DrawEmpty(ui, "check", "problems.empty", "problems.emptyHint");
            return;
        }

        ui.VirtualList("problems-list"u8, (uint)_problems.Length, _metrics.RowHeight, out var first, out var end);
        for (var index = (int)first; index < end; index++)
        {
            var row = _problems[index];
            var id = _text.Row("problem", index);
            BeginRow(ui, id);
            var (icon, ink) = row.Problem.Severity switch
            {
                ProblemSeverity.Error => ("error", Inks.Bad),
                ProblemSeverity.Warning => ("warning", Inks.Warning),
                _ => ("info", Inks.Accent),
            };
            DrawIcon(ui, icon, ink);
            Say(ui, row.Problem.Code, Inks.DimText);
            SayFitting(ui, row.Problem.Message, ui.Ink(Inks.Text));
            Say(ui, row.Where, Inks.DimText);
            if (EndControl(ui, id) && row.Problem.Location is { } location) LaterGo(location);
        }

        ui.VirtualListEnd();
    }

    private void DrawOutput(Ui ui)
    {
        var lines = _output.Snapshot;
        if (lines.Count == 0)
        {
            DrawEmpty(ui, "output", "output.empty", "output.emptyHint");
            return;
        }

        var height = ui.Sizes.TreeRow - ui.Sizes.Tight;
        ui.VirtualList("output-list"u8, (uint)lines.Count, height, out var first, out var end);
        for (var index = (int)first; index < end; index++)
        {
            ui.Open(new Declaration { Width = Sizing.Grow(), Height = Sizing.Fixed(height), Padding = Padding.Xy(ui.Sizes.Loose, 0), AlignY = AlignY.CenterY });
            ui.Text(lines[index].Utf8, new TextStyle
            {
                Color = ui.Ink(Inks.DimText), FontSize = ui.Sizes.SmallerSize, Font = InterfaceFonts.CodeSlot, Wrap = WrapMode.None,
            });
            ui.Close();
        }

        ui.VirtualListEnd();
        if (_shownOutput == lines.Count) return;
        // New lines come into view.
        _shownOutput = lines.Count;
        LaterScroll(lines.Count * height * _scale);
    }

    private void LaterScroll(float to) => Later(() => _main.View.Interface.ScrollTo("output-list"u8, 0, to));
}
