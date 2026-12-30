// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.RendererCore.EditorView;
using Fluxion.Code.Tooling.Contracts;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

public sealed partial class Workbench
{
    private readonly Label<(int Errors, int Warnings)> _problemsLabel = new();
    private int _shownOutput;

    private const string ProblemsPanel = "problems", OutputPanel = "output", PanelMenu = "panel", PanelTabs = "panel-tabs";
    private string _panel = ProblemsPanel;
    private bool _panelShown = true;
    /// <summary>Where the panel stands: below the code, or left or right of it. It has a size for each way.</summary>
    private GridEdge _panelEdge = GridEdge.Below;
    private float _panelHeight, _panelWidth;

    private void AddPanelCommands()
    {
        foreach (var panel in _layout.Panels)
            _commands.Add($"view.{panel}", () => ShowPanel(panel), isOn: () => _panelShown && _panel == panel);
        _commands.Add("view.panel", () => _panelShown = LeaveZen() || !_panelShown, isOn: () => _panelShown);
        foreach (var edge in (GridEdge[])[GridEdge.Below, GridEdge.Left, GridEdge.Right])
            _commands.Add($"view.panel{edge}", () => MovePanel(edge), isOn: () => _panelEdge == edge);
    }

    private void MovePanel(GridEdge edge)
    {
        LeaveZen();
        (_panelShown, _panelEdge) = (true, edge);
    }

    private void ShowPanel(string panel, bool toggles = true)
    {
        if (panel == TerminalPanel)
        {
            ShowTerminal();
            return;
        }

        _panelShown = LeaveZen() || !toggles || !_panelShown || _panel != panel;
        _panel = panel;
    }

    private void DrawEditorsAndPanel(Ui ui)
    {
        ui.Open(new Declaration { Width = Sizing.Grow(), Height = Sizing.Grow(), Direction = (byte)(_panelEdge == GridEdge.Below ? Direction.TopToBottom : Direction.LeftToRight) });
        if (_panelShown && _panelEdge == GridEdge.Left)
        {
            DrawPanel(ui);
            DrawPanelSplitter(ui);
        }

        DrawSides(ui);
        if (_panelShown && _panelEdge != GridEdge.Left)
        {
            DrawPanelSplitter(ui);
            DrawPanel(ui);
        }

        ui.Close();
    }

    private void DrawPanelSplitter(Ui ui)
    {
        if (_panelEdge == GridEdge.Below)
        {
            var most = _height - _metrics.TitleHeight - _metrics.ToolbarHeight - _metrics.StatusHeight - _metrics.EditorMinimumHeight - _metrics.TabHeight;
            DrawSplitter(ui, "panel-splitter", ref _panelHeight, _metrics.PanelMinimumHeight, most, vertical: true, grows: -1);
            return;
        }

        var bars = (_firstBar.IsShown ? _firstBar.Width : 0) + (_secondBar.IsShown ? _secondBar.Width : 0);
        DrawSplitter(ui, "panel-splitter", ref _panelWidth, _metrics.PanelMinimumWidth, _width - _metrics.ActivityWidth - bars - _metrics.EditorMinimumWidth, vertical: false,
            grows: _panelEdge == GridEdge.Left ? 1 : -1);
    }

    private void DrawPanel(Ui ui)
    {
        var isBelow = _panelEdge == GridEdge.Below;
        BeginPane(ui, "bottom-pane", isBelow ? Sizing.Grow() : Sizing.Fixed(_panelWidth), isBelow ? Sizing.Fixed(_panelHeight) : Sizing.Grow());
        BeginTabRow(ui);
        // Where there is no room for all of them the wheel moves them.
        BeginPanelRow(ui, PanelTabs, Sizing.Grow());
        foreach (var panel in _layout.Panels) DrawPanelTab(ui, panel);
        ui.Close();
        if (_panel == TerminalPanel && isBelow) DrawTerminalTabs(ui);
        if (_panel == OutputPanel && IconButton(ui, _text["output-clear"], "delete", Word("output.clear"))) _output.Clear();
        if (IconButton(ui, _text["panel-hide"], "close", Word("panel.hide"))) Later(() => _panelShown = false);
        ui.Close();
        BeginCard(ui, joinsTab: _layout.Panels[0] == _panel, padding: ui.Sizes.Normal);
        if (_panel == TerminalPanel && !isBelow)
        {
            BeginPanelRow(ui, "terminal-tabs", Sizing.Fixed(_metrics.TabHeight));
            DrawTerminalTabs(ui);
            ui.Close();
        }

        switch (_panel)
        {
            case OutputPanel: DrawOutput(ui); break;
            case TerminalPanel: DrawTerminal(ui); break;
            case ReferencesPanel: DrawResults(ui); break;
            case BookmarksPanel: DrawBookmarks(ui); break;
            default: DrawProblems(ui); break;
        }

        ui.Close();
        ui.Close();
    }

    /// <summary>A row that may hold more than there is room for.</summary>
    private void BeginPanelRow(Ui ui, string id, Sizing height) => ui.Open(new Declaration
    {
        Id = _text.Of(id), Width = Sizing.Grow(), Height = height, Gap = ui.Sizes.Tight, AlignY = AlignY.CenterY, Clip = new Clip { Horizontal = true, NoDragScroll = true },
    });

    private void DrawPanelTab(Ui ui, string panel)
    {
        var (id, view) = (_text.Id("panel", panel), _text.Name("view", panel));
        var isShown = _panel == panel;
        BeginTab(ui, id, isShown, isActive: true);
        DrawIcon(ui, _layout.Icons[view], Inks.DimText);
        Say(ui, Word(view), isShown ? Inks.Text : Inks.DimText);
        if (panel == ProblemsPanel && _problems.Length > 0) ui.Badge(_text[_problems.Length.ToString()], accent: false);
        if (EndTab(ui)) LaterShowPanel(panel);
        ui.Close();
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
