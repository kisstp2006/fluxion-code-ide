// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text;
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Code.EditorCore.Languages;
using Fluxion.Code.EditorCore.Text;
using Fluxion.Code.Workbench.Workspace;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

/// <summary>The open files, and the tabs that each side has of them.</summary>
public sealed partial class Workbench
{
    /// <summary>The open files, each once, however many sides show it.</summary>
    private readonly List<DocumentTab> _tabs = [];

    /// <summary>An open file with what the shell keeps of it.</summary>
    private sealed class DocumentTab
    {
        public DocumentTab(EditorDocument document, LanguageDefinition? language, string? root)
        {
            Document = document;
            Language = language;
            Name = Path.GetFileName(document.Path);
            EncodingName = document.EncodingName;
            KnownLines = document.LineCount;
            var shown = root is not null && !document.IsUntitled && IsWithin(document.Path, root) ? Path.GetRelativePath(root, document.Path) : document.Path;
            Crumbs = shown.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        }

        public EditorDocument Document { get; }
        public LanguageDefinition? Language { get; }
        public string Name { get; }
        public string EncodingName { get; }
        public string[] Crumbs { get; }
        public bool HasChangedOnDisk { get; set; }
        /// <summary>What it shows of a search, if it is not a file.</summary>
        public SearchDocument? Found { get; set; }
        /// <summary>How many lines it had before the edit that is told of.</summary>
        public int KnownLines { get; set; }
        /// <summary>What was picked for the file here, over what it says itself.</summary>
        public FileIndentation Indentation { get; set; }
        /// <summary>The revision last coloured without the compiler, or -1.</summary>
        public long LexedRevision { get; set; } = -1;
        /// <summary>Stops the reading of its colours that is under way.</summary>
        public CancellationTokenSource? LexStop { get; set; }
        /// <summary>Whether its colours are to be read once the keys rest.</summary>
        public bool AwaitsLexer { get; set; }
        public bool HasCompilerColors { get; set; }
        /// <summary>Whether they were found before everything was compiled, so that some may still change.</summary>
        public bool HasDraftColors { get; set; }
        /// <summary>The revision that is saved once the keys rest, or -1.</summary>
        public long AwaitedRevision { get; set; } = -1;
        /// <summary>The text of the last commit, or null where the file is not in one.</summary>
        public LineComparison? Committed { get; set; }
    }

    /// <summary>A tab in the row of a side: of a file, or of a page.</summary>
    private sealed class SideTab
    {
        public SideTab(EditorSide side, DocumentTab file)
        {
            File = file;
            (Id, CloseId) = (Pin(side.NameOf($"document:{file.Document.Path}")), Pin(side.NameOf($"document:{file.Document.Path}:close")));
        }

        public SideTab(EditorSide side, Page page)
        {
            Page = page;
            (Id, CloseId) = (Pin(side.NameOf($"{page.Id}-tab")), Pin(side.NameOf($"{page.Id}-close")));
        }

        public DocumentTab? File { get; }
        public Page? Page { get; }
        public byte[] Id { get; }
        public byte[] CloseId { get; }
        /// <summary>When it was last in front of the side that is typed in: the later, the higher.</summary>
        public long UsedAt { get; set; }
        /// <summary>Whether it stays before the others, and open when they are closed.</summary>
        public bool IsPinned { get; set; }
        /// <summary>Whether the next file that is only looked at takes its place.</summary>
        public bool IsPreview { get; set; }
        /// <summary>What the file is shown beside, if it is.</summary>
        public Comparison? Compared { get; set; }
        /// <summary>The file as it is read, where that is shown beside its text.</summary>
        public MarkdownView? Rendered { get; set; }
        /// <summary>The changes that are shown, and are stepped through and reverted.</summary>
        public LineComparison? ShownLines => Compared?.Lines ?? File?.Committed;

        private static byte[] Pin(string text)
        {
            var bytes = GC.AllocateUninitializedArray<byte>(Encoding.UTF8.GetByteCount(text), pinned: true);
            Encoding.UTF8.GetBytes(text, bytes);
            return bytes;
        }
    }

    /// <summary>The tab of the file that is edited, if there is one. A page may be in front of it.</summary>
    private SideTab? EditedTab => _typed.Side.FileTab;

    /// <summary>The file being edited, if there is one.</summary>
    private DocumentTab? ActiveTab => EditedTab?.File;

    /// <summary>The page in front of the editor, if one is.</summary>
    private Page? FrontPage => _typed.Side.Front?.Page;

    private DocumentTab? TabOf(string? path) => path is null ? null : _tabs.Find(tab => tab.Document.Path.Equals(path, StringComparison.OrdinalIgnoreCase));

    /// <summary>All tabs, those of the side that is typed in first, and then those of its window.</summary>
    private IEnumerable<(EditorSide Side, SideTab Tab)> AllTabs => _windows.SelectMany(static window => window.Sides)
        .OrderBy(side => side == _typed.Side ? 0 : side.Window == _typed ? 1 : 2).SelectMany(static side => side.Tabs, static (side, tab) => (side, tab));

    private IEnumerable<(EditorSide Side, SideTab Tab)> PlacesOf(DocumentTab file) => AllTabs.Where(place => place.Tab.File == file);

    // ---- In front

    private DocumentTab MakeFile(EditorDocument document)
    {
        document.Buffer.Changed += change =>
        {
            // One that was saved under another name has another tab.
            if (_tabs.Find(tab => tab.Document == document) is { } file) TextChanged(file, change);
        };
        return new DocumentTab(document, _data.LanguageOf(Path.GetFileName(document.Path)), _tree?.Root.Path);
    }

    /// <param name="isPreview">Whether it is only looked at, in the tab for that.</param>
    private DocumentTab AddTab(EditorDocument document, bool isPreview = false)
    {
        var file = MakeFile(document);
        _tabs.Add(file);
        SettleBookmarks(file);
        var side = _typed.Side;
        var used = isPreview ? side.Tabs.Find(static tab => tab is { IsPreview: true, File.Document.IsModified: false }) : null;
        Show(side, side.Add(new SideTab(side, file) { IsPreview = isPreview }, used is null ? null : side.Tabs.IndexOf(used)));
        if (used is not null) TakeOut(side, used);
        return file;
    }

    /// <summary>Shows an open file: where it has a tab already, or in a new one here.</summary>
    private void Activate(DocumentTab file)
    {
        var (side, tab) = PlacesOf(file).FirstOrDefault();
        if (tab is null) (side, tab) = (_typed.Side, _typed.Side.Add(new SideTab(_typed.Side, file)));
        Show(side, tab);
    }

    /// <summary>Goes on with a tab, in its side.</summary>
    private void Show(EditorSide side, SideTab tab)
    {
        // A jump has already said where it left from, and a step back or forward leaves the way as it is.
        if (_navigation is null && tab.File is { } file && file != ActiveTab) RememberPlace();
        if (side != _typed.Side) Enter(side);
        SetFront(side, tab);
    }

    /// <summary>Puts a tab in front of its side, or nothing. It is not gone to, where another side is typed in.</summary>
    private void SetFront(EditorSide side, SideTab? tab)
    {
        side.Front = tab;
        if (tab?.File is { } file)
        {
            side.FileTab = tab;
            side.Code.Document = file.Document;
            side.Code.Rules = RulesOf(file);
            ShowComparison(side);
            ReadCommitted(file);
        }
        else if (tab is null) side.FileTab = null;

        if (side == _typed.Side) FrontChanged();
        _redrawRequested = true;
    }

    /// <summary>Tells everything that is about the open file that it is another one, or a page.</summary>
    private void FrontChanged()
    {
        ClearLanguagePopup();
        EndTypedSearch();
        FocusEditor();
        if (_typed.Side.Front is { } front) front.UsedAt = ++_tabUses;
        if (FrontPage is { } page)
        {
            RenewFields(page);
            FillFields(page);
        }

        _outline = [];
        _outlineRevision = null;
        _problemsAreOld = true;
        UpdateFound();
        CompleteNavigation();
        UpdateTitle();
        _redrawRequested = true;
    }

    private void StepTab(int by)
    {
        var side = _typed.Side;
        if (side.Tabs.Count > 1) Show(side, side.Tabs[(side.Tabs.IndexOf(side.Front!) + by + side.Tabs.Count) % side.Tabs.Count]);
    }

    private void FocusEditor()
    {
        if (_here.Side.Front?.File is not null) _editor.FocusSource();
        else _editor.Interface.ClearFocus();
    }

    private void Keep(DocumentTab file)
    {
        foreach (var (_, tab) in PlacesOf(file)) tab.IsPreview = false;
    }

    private void SwitchPin(EditorSide side, SideTab tab)
    {
        side.Tabs.Remove(tab);
        tab.IsPinned = !tab.IsPinned;
        tab.IsPreview = false;
        side.Add(tab, side.PinnedCount);
    }

    // ---- Closing

    private void CloseTab(EditorSide side, SideTab tab) => CloseTabs([(side, tab)]);

    /// <summary>Closes tabs, and asks about the unsaved files that have no other.</summary>
    private void CloseTabs((EditorSide Side, SideTab Tab)[] places) => AskToSave(
        [.. places.Select(static place => place.Tab.File).OfType<DocumentTab>().Distinct().Where(file => file.Document.IsModified && !PlacesOf(file).Except(places).Any())], () =>
        {
            // The one in front goes last, so that no other is shown for a moment.
            foreach (var (side, tab) in places.OrderBy(static place => place.Side.Front == place.Tab)) TakeOut(side, tab);
        });

    /// <summary>Closes a file, wherever it is open.</summary>
    private void RemoveTab(DocumentTab file)
    {
        foreach (var (side, tab) in PlacesOf(file).ToArray()) TakeOut(side, tab);
    }

    /// <summary>Takes a tab away. A file that has no other is closed with it, and so is a side where there is another one.</summary>
    private void TakeOut(EditorSide side, SideTab tab)
    {
        var index = side.Tabs.IndexOf(tab);
        if (index < 0) return;
        side.Tabs.RemoveAt(index);
        CloseMarkdown(side.Window, tab);
        _redrawRequested = true;
        if (tab.Page is { } page)
        {
            if (!Pages.Contains(page)) PageClosed(page);
        }
        else if (!PlacesOf(tab.File!).Any())
        {
            tab.File!.LexStop?.Cancel();
            _tabs.Remove(tab.File);
            Log("note.closed", tab.File.Document.Path);
        }

        if (side.Tabs.Count == 0)
        {
            if (RemoveSide(side)) return;
            if (_findShown) CloseFind();
            SetFront(side, null);
            return;
        }

        var near = side.Tabs[Math.Min(index, side.Tabs.Count - 1)];
        // A page was in front of a file, and leaves it there.
        if (side.Front == tab) SetFront(side, tab.Page is not null && side.FileTab is { } behind ? behind : near);
        else if (side.FileTab == tab)
        {
            side.FileTab = side.Tabs.Find(static other => other.File is not null);
            if (side.FileTab?.File is { } file) side.Code.Document = file.Document;
        }

        if (tab.File is { } gone) side.Code.Forget(gone.Document);
    }

    // ---- What it looks like

    private void DrawTabs(Ui ui, EditorSide side)
    {
        BeginTabRow(ui);
        ui.Open(new Declaration
        {
            Id = Str.Of(IdOf(side, "document-tabs")), Width = Sizing.Grow(), Height = Sizing.Grow(), Clip = new Clip { Horizontal = true, ScrollX = true, NoDragScroll = true },
        });
        foreach (var tab in side.Tabs) DrawTab(ui, side, tab);
        ui.Close();
        // What the buttons do is done to the side that is typed in.
        if (side == _typed.Side)
            foreach (var command in _layout.TabRow)
                if (_commands.Find(command)!.IsEnabled) CommandButton(ui, "side-tool", command, showsState: true);
        ui.Close();
    }

    private void DrawTab(Ui ui, EditorSide side, SideTab tab)
    {
        var isShown = side.Front == tab;
        var isActive = isShown && side == _typed.Side;
        BeginTab(ui, tab.Id, isShown, isActive, _metrics.TabMinimumWidth);
        if (tab.File is { } file)
        {
            var (picture, color) = FileIcon(ui, file.Name);
            DrawIcon(ui, picture, _metrics.ToolIcon, color);
        }
        else DrawIcon(ui, tab.Page!.Icon);

        var ink = tab.IsPreview ? isActive ? Inks.DimText : Inks.DisabledText : isActive ? Inks.Text : Inks.DimText;
        SayFitting(ui, tab.File?.Name ?? TitleOf(tab.Page!), ui.Ink((byte)ink));
        // The mark of unsaved text gives way to the button under the pointer.
        var isModified = tab.File is { Document.IsModified: true } && !ui.IsPointerWithin(tab.Id);
        var (icon, word) = isModified ? ("dot", "tab.unsaved") : tab.IsPinned ? ("pin", "tab.unpin") : ("close", "tab.close");
        if (IconButton(ui, tab.CloseId, icon, Word(word), side: ui.Sizes.TreeRow - ui.Sizes.Tight, iconSize: ui.Sizes.SmallerSize))
        {
            if (tab.IsPinned) LaterUnpin(side, tab);
            else LaterClose(side, tab);
        }
        else if (EndTab(ui)) LaterClick(side, tab);
        PressTab(ui, side, tab);
        ui.Close();
    }

    /// <summary>A tab that is one surface with the card below it while it is the open one. Close it with <see cref="EndTab"/>.</summary>
    /// <param name="isActive">Whether its card is the one that is typed in, or the only one of its place.</param>
    private void BeginTab(Ui ui, byte[] id, bool isShown, bool isActive, float least = 0)
    {
        var radius = _metrics.TabRadius;
        ui.Open(new Declaration
        {
            Id = Str.Of(id), Width = Sizing.Fit(least, _metrics.TabMaximumWidth), Height = Sizing.Grow(),
            Padding = new Padding { Left = ui.Sizes.Loose, Right = ui.Sizes.Loose }, Gap = ui.Sizes.Normal, AlignY = AlignY.CenterY, PreserveFocus = true,
            BackgroundColor = isShown ? ui.Ink(Inks.Panel) : ui.IsPointerWithin(id) ? ui.Ink(Inks.Hover) with { A = Lit } : default,
            CornerRadius = new Corners { TopLeft = radius, TopRight = radius },
            Border = isShown ? new Border { Color = ui.Ink((byte)(isActive ? Inks.Accent : Inks.ButtonHover)), Width = new Padding { Top = (ushort)_metrics.AccentLine } } : default,
        });
    }

    /// <summary>The row above a card: tabs, and buttons at its end. Close it.</summary>
    private void BeginTabRow(Ui ui) =>
        ui.Open(new Declaration { Width = Sizing.Grow(), Height = Sizing.Fixed(_metrics.TabHeight), Gap = ui.Sizes.Tight, AlignY = AlignY.CenterY });

    /// <summary>The surface below a row of tabs. Close it.</summary>
    /// <param name="joinsTab">Whether the tab in its upper left corner is the open one, and goes over into it.</param>
    private void BeginCard(Ui ui, bool joinsTab, byte[]? id = null, ushort padding = 0, int ink = Inks.Panel) => ui.Open(new Declaration
    {
        Id = id is null ? default : Str.Of(id), Width = Sizing.Grow(), Height = Sizing.Grow(), Direction = Direction.TopToBottom, Padding = Padding.Xy(0, padding),
        BackgroundColor = ui.Ink((byte)ink),
        Border = _theme.CardEdge.A > 0 ? new Border { Color = _theme.CardEdge, Width = Padding.All(ui.Sizes.Hair) } : default,
        CornerRadius = new Corners { TopLeft = joinsTab ? 0 : _metrics.PanelRadius, TopRight = _metrics.PanelRadius, BottomLeft = _metrics.PanelRadius, BottomRight = _metrics.PanelRadius },
    });

    private static bool EndTab(Ui ui) => ui.JustReleased();

    private (SideTab? Tab, TimeSpan At) _clicked;

    /// <summary>Shows a tab. Two clicks have it stay.</summary>
    private void LaterClick(EditorSide side, SideTab tab) => Later(() =>
    {
        var now = _clock.Elapsed;
        if (_clicked.Tab == tab && (now - _clicked.At).TotalMilliseconds <= _context.DoubleClickTimeMs) tab.IsPreview = false;
        _clicked = (tab, now);
        Show(side, tab);
    });

    private void LaterUnpin(EditorSide side, SideTab tab) => Later(() => SwitchPin(side, tab));
    private void LaterClose(EditorSide side, SideTab tab) => Later(() => CloseTab(side, tab));
}
