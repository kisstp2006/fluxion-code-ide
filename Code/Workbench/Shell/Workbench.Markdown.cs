// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Code.EditorCore.Languages;
using Fluxion.Code.EditorCore.Markdown;
using Fluxion.Code.RendererCore.EditorView;
using Fluxion.RendererCore.UI;
using Picture = Fluxion.RendererCore.UI.Image;

namespace Fluxion.Code.Workbench.Shell;

/// <summary>Markdown as it is read, beside its text. The two scroll as one.</summary>
public sealed partial class Workbench
{
    private const float LeastMarkdownShare = 0.2f;
    /// <summary>A place that is off by less is the same one.</summary>
    private const float SamePlace = 1;
    /// <summary>A larger picture is made smaller before it is shown.</summary>
    private const int LargestPicture = 2048;

    private float _markdownShare = 0.5f;
    private Timer? _markdownTimer;

    private readonly record struct ShownPicture(uint Number, int Width, int Height);

    /// <summary>What a tab keeps of the Markdown that is shown beside its text.</summary>
    private sealed class MarkdownView
    {
        public MarkdownPage? Page { get; set; }
        /// <summary>The revision of the text that the page was read from.</summary>
        public long Revision { get; set; } = -1;
        public bool IsReading { get; set; }
        /// <summary>The revision that is read once the keys rest.</summary>
        public long AwaitedRevision { get; set; } = -1;
        /// <summary>How far down it is, and the line of the text at the top then.</summary>
        public float Place { get; set; }
        public double TextLine { get; set; }
        /// <summary>The line it was scrolled to by itself, or null while it follows the text.</summary>
        public double? OwnLine { get; set; }
        /// <summary>Where it was sent last without getting there, as there was not that much to scroll yet.</summary>
        public float? Missed { get; set; }
        /// <summary>The rows that were drawn last, whose heights are known now.</summary>
        public (MarkdownPage Page, int First, int Count)? Drawn { get; set; }
        /// <summary>The pictures by what the text calls them, or null for one that is being read or cannot be.</summary>
        public Dictionary<string, ShownPicture?> Pictures { get; } = [];
        public bool IsClosed { get; set; }
    }

    /// <summary>The Markdown that is shown for the file that is edited, and how far down it is.</summary>
    internal (MarkdownPage Page, float Place)? Markdown => EditedTab?.Rendered is { Page: { } page } view ? (page, view.Place) : null;

    internal bool IsMarkdownNew => EditedTab is { File: { } file, Rendered: { } view } && view.Revision == file.Document.Revision;

    private void AddMarkdownCommands() => _commands.Add("markdown.preview", () =>
    {
        var tab = EditedTab!;
        if (tab.Rendered is null) tab.Rendered = new MarkdownView();
        else CloseMarkdown(_typed, tab);
    }, () => IsEditorShown && EditedTab is { File.Language.HasPreview: true, Compared: null }, () => EditedTab?.Rendered is not null);

    private static void CloseMarkdown(EditorWindow window, SideTab tab)
    {
        if (tab.Rendered is not { } view) return;
        (tab.Rendered, view.IsClosed) = (null, true);
        foreach (var picture in view.Pictures.Values.OfType<ShownPicture>()) window.View.RemovePicture(picture.Number);
    }

    /// <summary>Has a text read that is another one than the page shows: the first time at once, later when the keys rest, so that it is not copied for each of them.</summary>
    private void QueueMarkdown(EditorDocument document, MarkdownView view)
    {
        if (view.IsReading || view.Revision == document.Revision || view.AwaitedRevision == document.Revision) return;
        if (view.Revision < 0)
        {
            ReadMarkdown(document, view);
            return;
        }

        view.AwaitedRevision = document.Revision;
        _markdownTimer ??= new Timer(_ => Post(() =>
        {
            foreach (var window in _windows)
                foreach (var side in window.Sides)
                    foreach (var tab in side.Tabs)
                        if (tab is { File: { } file, Rendered: { IsReading: false } waiting } && waiting.AwaitedRevision == file.Document.Revision) ReadMarkdown(file.Document, waiting);
        }));
        _markdownTimer.Change(LexDelay, Timeout.InfiniteTimeSpan);
    }

    private void ReadMarkdown(EditorDocument document, MarkdownView view)
    {
        (view.IsReading, view.AwaitedRevision) = (true, -1);
        var (text, revision) = (document.Text, document.Revision);
        InBackground(() => MarkdownPage.Read(text, LanguageNamed, name => _data.Syntax.GetValueOrDefault(name), _stop.Token), page =>
        {
            (view.IsReading, view.Revision) = (false, revision);
            if (view.Page is { } before) page.TakeHeights(before);
            view.Page = page;
        }, error =>
        {
            (view.IsReading, view.Revision) = (false, revision);
            Notify(Tones.Bad, "note.failed", error.Message);
        });
    }

    /// <summary>The language that code in Markdown names: by its name, another one it goes by, or the ending of its files.</summary>
    private LanguageDefinition? LanguageNamed(string name) => name.Length == 0 ? null : Array.Find(_data.Languages, language => language.Name.Equals(name, StringComparison.OrdinalIgnoreCase)
        || language.OtherNames.Contains(name, StringComparer.OrdinalIgnoreCase) || language.Extensions.Contains($".{name}", StringComparer.OrdinalIgnoreCase));

    // ---- Links and pictures

    /// <summary>The file that a text means by a way from its own folder, if it is there. Anybody may have written it: no other computer is asked for it.</summary>
    private static string? FileMeant(string document, string way)
    {
        var folder = Path.GetDirectoryName(document)!;
        way = Uri.UnescapeDataString(way.Split('#', '?')[0]);
        if (way.Length == 0) return null;
        var path = Path.GetFullPath(way, folder);
        return (!path.StartsWith(@"\\", StringComparison.Ordinal) || IsWithin(path, folder)) && File.Exists(path) ? path : null;
    }

    private void LaterFollow(EditorSide side, SideTab tab, string link) => Later(() =>
    {
        if (link.StartsWith('#'))
        {
            if (tab.Rendered?.Page?.LineOf(Uri.UnescapeDataString(link[1..])) is > 0 and var line) side.Code.ScrollToLine(line - 1);
        }
        else if (link.Contains("://", StringComparison.Ordinal)) LaterBrowseTo(link);
        else
        {
            InBackground(() => FileMeant(tab.File!.Document.Path, link), path =>
            {
                if (path is null) Notify(Tones.Plain, "note.noLinkedFile", link);
                else RequestDocumentOpen(path);
            });
        }
    });

    private ShownPicture? PictureOf(EditorSide side, SideTab tab, MarkdownView view, string source)
    {
        if (view.Pictures.TryGetValue(source, out var known)) return known;
        view.Pictures[source] = null;
        var document = tab.File!.Document.Path;
        InBackground(() =>
        {
            if (source.Contains("://", StringComparison.Ordinal) || FileMeant(document, source) is not { } path) return default;
            var read = Fluxion.Image.Image.DecodeFile(path);
            return Shrink(read.Pixels.ToArray(), read.Width, read.Height);
        }, read =>
        {
            if (read.Pixels is null || view.IsClosed) return;
            view.Pictures[source] = new ShownPicture(side.Window.View.AddPicture(read.Pixels, read.Width, read.Height), read.Width, read.Height);
        }, static _ => { });
        return null;
    }

    /// <summary>Halves a picture until it is small enough.</summary>
    private static (byte[] Pixels, int Width, int Height) Shrink(byte[] pixels, int width, int height)
    {
        const int Channels = 4;
        while (Math.Max(width, height) > LargestPicture)
        {
            var (across, down) = (Math.Max(1, width / 2), Math.Max(1, height / 2));
            var half = new byte[across * down * Channels];
            for (var y = 0; y < down; y++)
                for (var x = 0; x < across; x++)
                    for (var channel = 0; channel < Channels; channel++)
                    {
                        var (right, below) = (Math.Min(x * 2 + 1, width - 1), Math.Min(y * 2 + 1, height - 1));
                        half[(y * across + x) * Channels + channel] = (byte)((At(x * 2, y * 2) + At(right, y * 2) + At(x * 2, below) + At(right, below) + 2) / 4);

                        int At(int column, int row) => pixels[(row * width + column) * Channels + channel];
                    }

            (pixels, width, height) = (half, across, down);
        }

        return (pixels, width, height);
    }

    // ---- What it looks like

    private void DrawWithMarkdown(Ui ui, EditorSide side, SideTab tab, MarkdownView view)
    {
        var (area, splitter) = (IdOf(side, "markdown-area"), IdOf(side, "markdown-splitter"));
        if (ui.BoxOf(area, out var box) && box.Width > 0)
        {
            var whole = box.Width / _scale;
            var size = _markdownShare * whole;
            if (Pull(ui, splitter, ref size, vertical: false, grows: 1)) _markdownShare = Math.Clamp(size / whole, LeastMarkdownShare, 1 - LeastMarkdownShare);
        }

        ui.Open(new Declaration { Id = Str.Of(area), Width = Sizing.Grow(), Height = Sizing.Grow() });
        ui.Open(new Declaration { Width = Sizing.Percent(_markdownShare), Height = Sizing.Grow() });
        DrawCode(ui, IdOf(side, "code-area"), side.Code);
        ui.Close();
        DrawSplitterLine(ui, splitter, vertical: false);
        ui.Open(new Declaration { Width = Sizing.Grow(), Height = Sizing.Grow(), Direction = Direction.TopToBottom });
        DrawMarkdown(ui, side, tab, view);
        ui.Close();
        ui.Close();
    }

    private void DrawMarkdown(Ui ui, EditorSide side, SideTab tab, MarkdownView view)
    {
        QueueMarkdown(tab.File!.Document, view);
        if (view.Page is not { } page) return;
        MeasureDrawn(ui, side, view, page);
        var id = IdOf(side, "markdown-view");
        var room = ui.ScrollOf(id, out var scroll) ? scroll.Viewport.Height / _scale : _height;
        var place = MeetText(ui, id, side, view, page);
        ui.ScrollArea(id, new ScrollAreaOptions { Look = Look.Max, Padding = Padding.Xy(ui.Sizes.Section, 0) });
        var first = page.RowAt(place - ui.Sizes.Wide);
        Space(ui, ui.Sizes.Wide + page.TopOf(first));
        var (index, links, areKnown) = (first, 0, true);
        for (; index < page.Rows.Length && page.TopOf(index) < place + room; index++)
        {
            areKnown &= page.IsMeasured(index);
            DrawMarkdownRow(ui, side, tab, view, page, index, index - first, ref links);
        }

        // The last line can come to the top, as it can in the text.
        Space(ui, Math.Max(0, page.Height - page.TopOf(index) + room - ui.Sizes.Wide));
        ui.Close();
        view.Drawn = (page, first, index - first);
        if (!areKnown) KeepMoving();

        static void Space(Ui ui, float height) => ui.Empty(new Declaration { Width = Sizing.Grow(), Height = Sizing.Fixed(height) });
    }

    /// <summary>Takes how high the rows of the last frame were.</summary>
    private void MeasureDrawn(Ui ui, EditorSide side, MarkdownView view, MarkdownPage page)
    {
        if (view.Drawn is not { } drawn || drawn.Page != page) return;
        var isNew = false;
        for (var row = 0; row < drawn.Count; row++)
            if (ui.BoxOf(_text.Row(side.MarkdownRows, row), out var box)) isNew |= page.Measure(drawn.First + row, box.Height / _scale);
        if (isNew) page.Settle();
    }

    /// <summary>Has the one that was not scrolled go where the other one is.</summary>
    /// <returns>How far down the Markdown is.</returns>
    private float MeetText(Ui ui, byte[] id, EditorSide side, MarkdownView view, MarkdownPage page)
    {
        var line = side.Code.TopLine;
        if (!ui.ScrollOf(id, out var scroll))
        {
            // It can be scrolled once it is there.
            KeepMoving();
            return view.Place = 0;
        }

        var now = PlaceIn(scroll);
        if (Math.Abs(now - view.Place) > SamePlace)
        {
            view.OwnLine = page.LineAt(now);
            side.Code.ScrollToLine(view.OwnLine.Value);
            (view.Place, view.TextLine) = (now, side.Code.TopLine);
            return now;
        }

        if (line != view.TextLine) view.OwnLine = null;
        view.TextLine = line;
        var wanted = page.PlaceOf(view.OwnLine ?? line);
        if (Math.Abs(wanted - now) > SamePlace)
        {
            ui.ScrollTo(id, 0, wanted * _scale);
            ui.ScrollOf(id, out scroll);
            now = PlaceIn(scroll);
        }

        // There may be more to scroll once this frame is laid out. Once is enough to find out.
        float? missed = Math.Abs(wanted - now) > SamePlace ? wanted : null;
        if (missed is not null && missed != view.Missed) KeepMoving();
        view.Missed = missed;

        return view.Place = now;

        float PlaceIn(in Scroll scroll) => Math.Abs(scroll.Position.Y) / _scale;
    }

    /// <summary>Whether a text of the window went on after its Markdown was drawn.</summary>
    private static bool IsAheadOfMarkdown(EditorWindow window)
    {
        foreach (var side in window.Sides)
            if (side.Front is { Compared: null, Rendered: { Page: not null } view } && side.Code.TopLine != view.TextLine) return true;
        return false;
    }

    private void DrawMarkdownRow(Ui ui, EditorSide side, SideTab tab, MarkdownView view, MarkdownPage page, int index, int slot, ref int links)
    {
        ref readonly var row = ref page.Rows[index];
        var (block, sizes) = (row.Block, ui.Sizes);
        ui.Open(new Declaration { Id = Str.Of(_text.Row(side.MarkdownRows, slot)), Width = Sizing.Grow(), Gap = sizes.Normal });
        for (var quote = 0; quote < block.Quotes; quote++) ui.Empty(new Declaration { Width = Sizing.Fixed(_metrics.MarkdownQuote), Height = Sizing.Grow(), BackgroundColor = ui.Ink(Inks.Border) });
        if (block.Lists > 0) DrawMarker(ui, block);
        var isInList = block.Lists > 0 && index + 1 < page.Rows.Length && page.Rows[index + 1].Block.Lists > 0;
        ui.Open(new Declaration
        {
            Width = Sizing.Grow(), Direction = Direction.TopToBottom,
            Padding = new Padding { Top = block.Kind == MarkdownKind.Heading ? sizes.Normal : (ushort)0, Bottom = !row.IsLast ? (ushort)0 : isInList ? sizes.Tight : sizes.Section },
        });
        switch (block.Kind)
        {
            case MarkdownKind.Rule: DrawRowLine(ui); break;
            case MarkdownKind.Code: DrawMarkdownCode(ui, side, tab, page, row, ref links); break;
            case MarkdownKind.TableHead or MarkdownKind.TableRow: DrawMarkdownCells(ui, side, tab, page, row, ref links); break;
            case MarkdownKind.Picture when PictureOf(side, tab, view, block.Source) is { } picture: DrawMarkdownPicture(ui, side, picture, slot); break;
            case MarkdownKind.Heading:
                DrawMarkdownWords(ui, side, tab, page, row.FirstCell, sizes.FontSize * _metrics.MarkdownHeadings[block.Level - 1], true, ref links);
                if (block.Level <= _metrics.MarkdownLinedHeadings) DrawRowLine(ui);
                break;
            default: DrawMarkdownWords(ui, side, tab, page, row.FirstCell, sizes.FontSize, false, ref links, block.Quotes > 0 || block.Kind == MarkdownKind.Picture); break;
        }

        ui.Close();
        ui.Close();
    }

    private void DrawMarker(Ui ui, MarkdownBlock block)
    {
        ui.Open(new Declaration { Width = Sizing.Fixed(block.Lists * _metrics.MarkdownIndent), Height = Sizing.Fixed(ui.Sizes.FontSize * _metrics.ReaderSpacing), AlignX = AlignX.Right, AlignY = AlignY.CenterY });
        if (block.IsDone is { } isDone) DrawIcon(ui, isDone ? "taskDone" : "task", isDone ? Inks.Good : Inks.DimText);
        else if (block.Marker is { } marker) Say(ui, marker, Inks.DimText, size: ui.Sizes.FontSize);
        ui.Close();
    }

    private void DrawMarkdownCode(Ui ui, EditorSide side, SideTab tab, MarkdownPage page, in MarkdownPage.Row row, ref int links)
    {
        var (sizes, radius) = (ui.Sizes, _metrics.PanelRadius);
        ui.Open(new Declaration
        {
            Width = Sizing.Grow(), Direction = Direction.TopToBottom, BackgroundColor = ui.Ink(Inks.Window),
            Padding = new Padding { Left = sizes.Wide, Right = sizes.Wide, Top = row.IsFirst ? sizes.Normal : (ushort)0, Bottom = row.IsLast ? sizes.Normal : (ushort)0 },
            CornerRadius = new Corners { TopLeft = row.IsFirst ? radius : 0, TopRight = row.IsFirst ? radius : 0, BottomLeft = row.IsLast ? radius : 0, BottomRight = row.IsLast ? radius : 0 },
        });
        DrawMarkdownWords(ui, side, tab, page, row.FirstCell, sizes.SmallSize, false, ref links);
        ui.Close();
    }

    private void DrawMarkdownCells(Ui ui, EditorSide side, SideTab tab, MarkdownPage page, in MarkdownPage.Row row, ref int links)
    {
        var isHead = row.Block.Kind == MarkdownKind.TableHead;
        ui.Open(new Declaration { Width = Sizing.Grow(), BackgroundColor = isHead ? ui.Ink(Inks.Window) : default });
        for (var cell = 0; cell < row.CellCount; cell++)
        {
            ui.Open(new Declaration { Width = Sizing.Percent(row.Shares![cell]), Direction = Direction.TopToBottom, Padding = Padding.Xy(ui.Sizes.Normal, ui.Sizes.Tight) });
            DrawMarkdownWords(ui, side, tab, page, row.FirstCell + cell, ui.Sizes.SmallSize, isHead, ref links);
            ui.Close();
        }

        ui.Close();
        DrawRowLine(ui);
    }

    private unsafe void DrawMarkdownPicture(Ui ui, EditorSide side, ShownPicture picture, int slot)
    {
        // Wide ones are as wide as the room, which is known from the frame before.
        var room = ui.BoxOf(IdOf(side, "markdown-view"), out var box) ? box.Width / _scale - 2 * ui.Sizes.Section : picture.Width;
        var width = Math.Min(picture.Width, Math.Max(1, room - _metrics.ToolIcon));
        var image = new Picture { Texture = picture.Number };
        ui.Empty(new Declaration { Id = Str.Of(_text.Row(side.MarkdownPictures, slot)), Width = Sizing.Fixed(width), Height = Sizing.Fixed(width * picture.Height / picture.Width), Image = &image });
    }

    /// <summary>Words that go on in the next row where there is no more room.</summary>
    private void DrawMarkdownWords(Ui ui, EditorSide side, SideTab tab, MarkdownPage page, int cell, float size, bool isStrong, ref int links, bool isDim = false)
    {
        var plain = new TextStyle { FontSize = (ushort)MathF.Round(size), LineHeight = (ushort)MathF.Round(size * _metrics.ReaderSpacing), Color = ui.Ink((byte)(isDim ? Inks.DimText : Inks.Text)) };
        var pieces = page.PiecesOf(cell);
        if (pieces is [{ Wraps: true } whole])
        {
            ui.Text(page.TextOf(whole), plain with { Font = isStrong ? ui.Sizes.StrongFont : InterfaceFonts.TextSlot, Wrap = WrapMode.Words });
            return;
        }

        var line = new Declaration { Width = Sizing.Grow(), Height = Sizing.Fit(plain.LineHeight), Wrap = true };
        ui.Open(line);
        foreach (ref readonly var piece in pieces)
        {
            if (piece.IsBreak)
            {
                ui.Close();
                ui.Open(line);
                continue;
            }

            var isLink = piece.Link >= 0;
            var style = plain with { Wrap = WrapMode.None, Font = FontOf(ui, piece.Style, isStrong) };
            if (isLink) style.Color = ui.Ink(Inks.Accent);
            else if (piece.Color is { } color) style.Color = _theme.CodeColors[color];
            else if (piece.Style.HasFlag(MarkdownStyle.Struck)) style.Color = ui.Ink(Inks.DisabledText);

            if (!isLink)
            {
                ui.Text(page.TextOf(piece), style);
                continue;
            }

            var id = _text.Row(side.MarkdownLinks, links++);
            ui.Open(new Declaration { Id = Str.Of(id), Direction = Direction.TopToBottom, Cursor = (byte)Cursor.PointingHand, PreserveFocus = true });
            ui.Text(page.TextOf(piece), style);
            ui.Empty(new Declaration { Width = Sizing.Grow(), Height = Sizing.Fixed(1), BackgroundColor = style.Color });
            if (EndControl(ui, id, tip: page.Links[piece.Link])) LaterFollow(side, tab, page.Links[piece.Link]);
        }

        ui.Close();
    }

    private static ushort FontOf(Ui ui, MarkdownStyle style, bool isStrong) => style.HasFlag(MarkdownStyle.Code) ? InterfaceFonts.CodeSlot
        : isStrong || style.HasFlag(MarkdownStyle.Strong) ? ui.Sizes.StrongFont : style.HasFlag(MarkdownStyle.Emphasis) ? InterfaceFonts.SlantedSlot : InterfaceFonts.TextSlot;
}
