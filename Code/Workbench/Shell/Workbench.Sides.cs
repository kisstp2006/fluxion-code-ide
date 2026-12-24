// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.RendererCore.EditorView;
using Fluxion.Code.Workbench.Configuration;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

/// <summary>Editors beside and below each other, each with its own row of tabs.</summary>
public sealed partial class Workbench
{
    private const string EnlargeCommand = "view.enlarge";

    /// <summary>A place for one editor: its tabs, and what is in front of them.</summary>
    /// <param name="number">None in its window has the same one.</param>
    private sealed class EditorSide(EditorWindow window, int number, CodeView code)
    {
        public const int First = 1;

        public EditorWindow Window { get; } = window;
        public int Number { get; } = number;
        public string NumberText { get; } = number.ToString();
        public CodeView Code { get; } = code;
        /// <summary>Shows what the file is compared with. Made when it is first needed.</summary>
        public CodeView? Compared { get; set; }
        public List<SideTab> Tabs { get; } = [];
        public SideTab? Front { get; set; }
        /// <summary>The tab of the file that was last in front, and still is behind a page.</summary>
        public SideTab? FileTab { get; set; }
        public string ComparePlace { get; } = NameOf("compare", number);
        public string CrumbPlace { get; } = NameOf("crumbs", number);
        public string MarkdownRows { get; } = NameOf("markdown-row", number);
        public string MarkdownLinks { get; } = NameOf("markdown-link", number);
        public string MarkdownPictures { get; } = NameOf("markdown-picture", number);

        /// <summary>What something in this side is called in the interface. In the first one it has its plain name.</summary>
        public string NameOf(string name) => NameOf(name, Number);

        private static string NameOf(string name, int number) => number == First ? name : $"{name}:{number}";

        /// <summary>How many tabs are pinned. They are the first ones.</summary>
        public int PinnedCount => Tabs.Count(static tab => tab.IsPinned);

        /// <summary>Puts a tab after the one in front, or in a place of its own. Pinned ones stay before all others.</summary>
        public SideTab Add(SideTab tab, int? place = null)
        {
            var at = place ?? (Front is null ? Tabs.Count : Tabs.IndexOf(Front) + 1);
            Tabs.Insert(tab.IsPinned ? Math.Min(at, PinnedCount) : Math.Max(at, PinnedCount), tab);
            return tab;
        }
    }

    /// <summary>The same as <see cref="EditorSide.NameOf"/>, made once.</summary>
    private byte[] IdOf(EditorSide side, string name) => side.Number == EditorSide.First ? _text[name] : _text.Id(name, side.NumberText);

    /// <summary>How many of the grid's splitters and rows were drawn in this frame, which names them.</summary>
    private int _splittersDrawn, _rowsDrawn;

    private void AddSideCommands()
    {
        var hasOthers = () => _here.Sides.Count > 1;
        var hasFile = () => TargetTab?.Tab.File is not null;
        _commands.Add("view.split", () => Split(GridEdge.Right), hasFile);
        _commands.Add("view.splitDown", () => Split(GridEdge.Below), hasFile);
        _commands.Add("view.otherSide", () => GoTo(_here.Sides[(_here.Sides.IndexOf(_here.Side) + 1) % _here.Sides.Count]), hasOthers);
        _commands.Add("view.joinSides", JoinSides, hasOthers);
        _commands.Add("view.evenSides", () => _here.Grid.Even(), hasOthers);
        _commands.Add(EnlargeCommand, () => _here.Enlarged = _here.Enlarged is null ? _here.Side : null, hasOthers, () => _here.Enlarged is not null);
        AddWindowCommands();
        AddComparisonCommands();
        _commands.Add("code.fold", () => _editor.Code.Fold(), () => IsEditorShown && _editor.Code.CanFold);
        _commands.Add("code.unfold", () => _editor.Code.Unfold(), () => IsEditorShown && _editor.Code.HasFolds);
        _commands.Add("code.foldAll", () => _editor.Code.FoldAll(), () => IsEditorShown && EditedTab!.Compared is null);
        _commands.Add("code.unfoldAll", () => _editor.Code.UnfoldAll(), () => IsEditorShown && _editor.Code.HasFolds);
    }

    // ---- Coming and going

    /// <summary>Makes a view of code that looks and types as the others do.</summary>
    private CodeView AddView(EditorWindow window, string name)
    {
        var view = window.View.AddView(name);
        view.SetSyntax(_data.Syntax);
        view.SetColors(_theme.CodeColors);
        view.Options = ReadViewOptions();
        return view;
    }

    private EditorSide MakeSide(EditorWindow window)
    {
        var number = Enumerable.Range(EditorSide.First, int.MaxValue - EditorSide.First).First(number => !window.Sides.Exists(side => side.Number == number));
        var side = new EditorSide(window, number, AddView(window, number == EditorSide.First ? "source" : $"source:{number}"));
        side.Code.IsActive = false;
        return side;
    }

    private EditorSide AddSide(EditorSide beside, GridEdge edge)
    {
        var window = beside.Window;
        var side = MakeSide(window);
        window.Grid.Split(beside, edge, side);
        window.ListSides();
        window.Enlarged = null;
        return side;
    }

    /// <summary>Takes a side away, and gives its room to the one beside it. A window goes with its last one, but the main one keeps it.</summary>
    /// <returns>Whether it went.</returns>
    private bool RemoveSide(EditorSide side)
    {
        var window = side.Window;
        var place = window.Sides.IndexOf(side);
        if (!window.Grid.Remove(side))
        {
            if (window == _main) return false;
            CloseWindow(window);
            return true;
        }

        window.ListSides();
        if (window.Enlarged == side) window.Enlarged = null;
        var next = window.Sides[Math.Max(0, place - 1)];
        if (side == _typed.Side) GoTo(next);
        else if (window.Side == side) (window.Side, window.View.Code) = (next, next.Code);
        window.View.RemoveView(side.Code);
        if (side.Compared is { } compared) window.View.RemoveView(compared);
        _redrawRequested = true;
        return true;
    }

    /// <summary>Shows a file once more beside itself, scrolled as it is, and goes on there.</summary>
    private void Split(GridEdge edge)
    {
        var (from, tab) = TargetTab!.Value;
        var side = AddSide(from, edge);
        side.Code.TakeView(from.Code, tab.File!.Document);
        Show(side, side.Add(new SideTab(side, tab.File)));
        if (from.Front == tab) side.Code.ScrollTo(from.Code);
    }

    /// <summary>Puts the tabs of all sides into the one that is typed in.</summary>
    private void JoinSides()
    {
        var into = _typed.Side;
        foreach (var side in into.Window.Sides.Where(side => side != into).ToArray())
        {
            foreach (var tab in side.Tabs.ToArray()) MoveTab(side, tab, into);
        }
    }

    /// <summary>Gives a tab to another side, which has it once if it had it already, or another place in its own.</summary>
    /// <param name="place">Which one it becomes, of those that are there now. Without one it is the last.</param>
    private SideTab MoveTab(EditorSide from, SideTab tab, EditorSide to, int? place = null)
    {
        var moved = to.Tabs.Find(other => other.Page == tab.Page && other.File == tab.File);
        if (moved is null)
        {
            moved = tab.File is { } file ? new SideTab(to, file) { Compared = tab.Compared, Rendered = tab.Rendered is null ? null : new MarkdownView(), IsPinned = tab.IsPinned } : new SideTab(to, tab.Page!) { IsPinned = tab.IsPinned };
            to.Add(moved, place ?? to.Tabs.Count);
            if (tab.File is not null) to.Code.TakeView(from.Code, tab.File.Document);
        }
        else if (place is { } wanted)
        {
            var index = to.Tabs.IndexOf(moved);
            to.Tabs.RemoveAt(index);
            to.Add(moved, wanted > index ? wanted - 1 : wanted);
        }

        if (from != to) TakeOut(from, tab);
        return moved;
    }

    // ---- The one that is typed in

    /// <summary>Has what is typed go to a side from now on. What is open in it is the active file then.</summary>
    private void GoTo(EditorSide side)
    {
        if (side == _typed.Side) return;
        Enter(side);
        FrontChanged();
    }

    private void Enter(EditorSide side)
    {
        var from = _typed.Side;
        var isElsewhere = side.Window != _typed;
        if (isElsewhere) CloseLists();
        from.Code.SetMatches([]);
        _foundIn = null;
        from.Code.IsActive = false;
        (side.Window.Side, side.Window.View.Code) = (side, side.Code);
        side.Code.IsActive = true;
        if (side.Window.Enlarged is not null) side.Window.Enlarged = side.Window.Enlarged == side ? side : null;
        _typed = side.Window;
        TurnTo(_typed);
        if (!isElsewhere) return;
        if (_findShown)
        {
            FillField(FindField, _find.Text);
            FillField(ReplaceField, _replacement);
        }

        if (!_options.IsUnseen && _typed.IsShown && !_window.IsFocused) _window.Focus();
    }

    /// <summary>Closes what is open over a window for a moment, as another one is gone to.</summary>
    private void CloseLists()
    {
        CloseMenus();
        CloseQuickPick(accepted: false);
        ClearLanguagePopup();
        EndGliding();
        ClosePicker(keeps: true);
    }

    /// <summary>The side whose editor or page is under the pointer.</summary>
    private EditorSide? SideAtPointer()
    {
        foreach (var side in _here.Sides)
            if (_editor.Interface.IsPointerWithin(IdOf(side, "editor-pane"))) return side;
        return null;
    }

    private (EditorSide Side, SideTab Tab)? TabAtPointer()
    {
        foreach (var side in _here.Sides)
            foreach (var tab in side.Tabs)
                if (_editor.Interface.IsPointerWithin(tab.Id)) return (side, tab);
        return null;
    }

    // ---- Drawing

    private void DrawSides(Ui ui)
    {
        (_splittersDrawn, _rowsDrawn) = (0, 0);
        if (_here.Enlarged is { } only) DrawSide(ui, only, Sizing.Grow(), Sizing.Grow());
        else DrawPart(ui, _here.Grid.Root, Sizing.Grow(), Sizing.Grow());
        DragTab(ui);
    }

    private void DrawPart(Ui ui, SplitGrid<EditorSide>.Node node, Sizing width, Sizing height)
    {
        if (node.Item is { } side)
        {
            DrawSide(ui, side, width, height);
            return;
        }

        var id = _text.Row("grid", _rowsDrawn++);
        var (parts, firstSplitter) = (node.Parts, _splittersDrawn);
        _splittersDrawn += parts.Count - 1;
        // The lines between the parts take a little of what the parts share.
        var isKnown = ui.BoxOf(id, out var box);
        var whole = (node.IsColumn ? box.Height : box.Width) / _scale;
        var room = whole - _metrics.Gap * (parts.Count - 1);
        if (isKnown && room > 0)
        {
            var least = (node.IsColumn ? _metrics.EditorMinimumHeight + _metrics.TabHeight : _metrics.EditorMinimumWidth) / room;
            for (var index = 0; index < parts.Count - 1; index++)
            {
                var size = parts[index].Share * room;
                if (Pull(ui, _text.Row("grid-splitter", firstSplitter + index), ref size, node.IsColumn, grows: 1)) node.Move(index, size / room, least);
            }
        }
        else KeepMoving();

        ui.Open(new Declaration { Id = Str.Of(id), Width = width, Height = height, Direction = (byte)(node.IsColumn ? Direction.TopToBottom : Direction.LeftToRight) });
        for (var index = 0; index < parts.Count; index++)
        {
            if (index > 0) DrawSplitterLine(ui, _text.Row("grid-splitter", firstSplitter + index - 1), node.IsColumn);
            var share = index == parts.Count - 1 ? Sizing.Grow() : Sizing.Percent(isKnown && room > 0 ? parts[index].Share * room / whole : parts[index].Share);
            DrawPart(ui, parts[index], node.IsColumn ? Sizing.Grow() : share, node.IsColumn ? share : Sizing.Grow());
        }

        ui.Close();
    }

    private void DrawSide(Ui ui, EditorSide side, Sizing width, Sizing height)
    {
        ui.Open(new Declaration { Width = width, Height = height, Direction = Direction.TopToBottom });
        var hasTabs = side.Tabs.Count > 0;
        if (hasTabs) DrawTabs(ui, side);
        var radius = _metrics.PanelRadius;
        ui.Open(new Declaration
        {
            Id = Str.Of(IdOf(side, "editor-pane")), Width = Sizing.Grow(), Height = Sizing.Grow(), Direction = Direction.TopToBottom,
            BackgroundColor = ui.Ink(Inks.Panel),
            CornerRadius = new Corners { TopLeft = hasTabs ? 0 : radius, TopRight = radius, BottomLeft = radius, BottomRight = radius },
        });
        if (side.Front is not { } front) DrawWelcome(ui);
        else if (front.Page is { } page) DrawPage(ui, page);
        else DrawEditor(ui, side, front);
        ui.Close();
        ui.Close();
    }

    /// <summary>The editor of a side, with what it is compared with beside it.</summary>
    private void DrawEditor(Ui ui, EditorSide side, SideTab tab)
    {
        DrawBanners(ui, side, tab.File!);
        if (tab.Compared is { } compared) DrawComparison(ui, side, tab, compared);
        else
        {
            if (_settings.IsOn("appearance.breadcrumbs") && !IsZen) DrawBreadcrumbs(ui, side, tab.File!);
            if (tab.Rendered is { } view) DrawWithMarkdown(ui, side, tab, view);
            else DrawCode(ui, IdOf(side, "code-area"), side.Code);
        }
    }

    private static void DrawSideLine(Ui ui) => ui.Empty(new Declaration { Width = Sizing.Fixed(1), Height = Sizing.Grow(), BackgroundColor = ui.Ink(Inks.Border) });

    private static void DrawRowLine(Ui ui) => ui.Empty(new Declaration { Width = Sizing.Grow(), Height = Sizing.Fixed(1), BackgroundColor = ui.Ink(Inks.Border) });

    private void DrawCode(Ui ui, byte[] area, CodeView view)
    {
        ui.Open(new Declaration
        {
            Id = Str.Of(area), Width = Sizing.Grow(), Height = Sizing.Grow(), Padding = new Padding { Bottom = ui.Sizes.Tight, Right = ui.Sizes.Hair },
        });
        _editor.Draw(view);
        if (view == _typed.Side.Code) DrawFind(ui);
        ui.Close();
    }
}
