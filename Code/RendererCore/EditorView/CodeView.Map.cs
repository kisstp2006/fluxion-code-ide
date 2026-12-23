// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Code.EditorCore.Text;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.RendererCore.EditorView;

/// <summary>
/// The whole file in small beside the scrollbar. Its rows are painted into one texture, where a row stays in its place while
/// the map moves: only rows that come into it, or that changed, are painted and sent to the graphics card.
/// </summary>
public sealed partial class CodeView
{
    /// <summary>A letter is as wide as this many pixels at the usual scale, and twice as high.</summary>
    private const int MapLetter = 1;
    /// <summary>Beside a text of fewer columns there is no map.</summary>
    private const float LeastColumnsBesideMap = 50;
    private const int PixelBytes = 4, NoRow = -1, PreviewRows = 4;
    /// <summary>How strong a letter is: a small one is lighter above, and a mark is light.</summary>
    private const float MapInk = 0.8f, MapFaintInk = 0.3f, MapMark = 0.35f;
    private const float PreviewShare = 0.7f;

    /// <summary>Where the map's texture is kept.</summary>
    internal PictureStore? Pictures { get; set; }

    private uint? _mapPicture;
    private (int Width, int Rows, int Letter) _mapSize;
    private byte[] _mapPixels = [];
    /// <summary>The row that is painted in each place of the texture.</summary>
    private int[] _mapRows = [];
    private (EditorDocument? Document, long Rows, long Colors, int TabWidth) _mapOf;
    private RowsMap _map;
    private float _mapWidth;
    /// <summary>The row the pointer is on in the map, while it only looks.</summary>
    private int? _previewed;

    /// <summary>How many rows of the map were painted since the start.</summary>
    public long MapRowsPainted { get; private set; }

    /// <summary>Where the map is, or null while there is none.</summary>
    public Box? MapBox => _mapWidth > 0 ? new Box { X = TextLeft + TextWidth, Y = Area.Y, Width = _mapWidth, Height = Area.Height } : null;

    private int MapLetterSize => Math.Max(1, (int)MathF.Round(MapLetter * PixelScale));
    private float MapInset => Scaled(Options.MapInset);

    private void MeasureMap()
    {
        var width = Options.MapColumns * MapLetterSize + MapInset * 2;
        var hasRoom = Area.Width - _gutter - Scaled(Options.ScrollbarWidth) - width >= LeastColumnsBesideMap * CharacterWidth;
        _mapWidth = Options.ShowMap && _view.Compared is null && hasRoom ? width : 0;
    }

    private void PlaceMap(Ui ui)
    {
        _previewed = null;
        if (MapBox is not { } box) return;
        _map = new RowsMap(Rows.RowCount, MapLetterSize * 2, Area.Height, _view.Top, RowsInView);
        var pointer = ui.PointerState().Position;
        if (_drag == Drag.None && _glide is null && Contains(box, pointer.X, pointer.Y) && ui.IsPointerOver(Id)) _previewed = _map.RowAt(pointer.Y - Area.Y);
    }

    private static bool Contains(Box box, float x, float y) => x >= box.X && x < box.X + box.Width && y >= box.Y && y < box.Y + box.Height;

    /// <summary>Goes where the map is pressed: what is there comes to the middle.</summary>
    private bool PressMap(float x, float y)
    {
        if (MapBox is not { } box || !Contains(box, x, y)) return false;
        _drag = Drag.Map;
        var view = Area.Y + _map.ViewY;
        _dragOffset = y >= view && y < view + _map.ViewHeight ? y - view : _map.ViewHeight / 2;
        if (y < view || y >= view + _map.ViewHeight) _view.Top = _map.RowAt(y - Area.Y) - RowsInView / 2;
        ClampScroll();
        // From here on the pointer drags the view from where it is now.
        _map = new RowsMap(Rows.RowCount, MapLetterSize * 2, Area.Height, _view.Top, RowsInView);
        _dragOffset = y - Area.Y - _map.ViewY;
        return true;
    }

    private void DrawMap()
    {
        if (MapBox is not { } box || Pictures is not { } pictures) return;
        var letter = MapLetterSize;
        var rowHeight = letter * 2;
        var size = (Width: Options.MapColumns * letter, Rows: (int)MathF.Ceiling(Area.Height / rowHeight) + 1, letter);
        if (_mapSize != size)
        {
            _mapSize = size;
            _mapPixels = GC.AllocateUninitializedArray<byte>(size.Width * size.Rows * rowHeight * PixelBytes);
            _mapRows = new int[size.Rows];
            _mapPicture = pictures.Resize(_mapPicture, size.Width, size.Rows * rowHeight);
            _mapOf = default;
        }

        var first = (int)_map.FirstRow;
        var last = Math.Min(Rows.RowCount - 1, first + size.Rows - 1);
        ForgetMapRows();
        PaintMapRows(pictures, first, last, rowHeight);

        var left = MathF.Round(box.X + MapInset);
        var top = MathF.Round(Area.Y - (_map.FirstRow - first) * rowHeight);
        Scissor(box);
        // The rows go on at the texture's start where they reach its end.
        for (var row = first; row <= last;)
        {
            var place = row % size.Rows;
            var count = Math.Min(last - row + 1, size.Rows - place);
            Picture(_mapPicture!.Value, new Box { X = left, Y = top + (row - first) * rowHeight, Width = size.Width, Height = count * rowHeight },
                new Box { X = 0, Y = (float)place / size.Rows, Width = 1, Height = (float)count / size.Rows });
            row += count;
        }

        DrawMapMarks(box, top, first, last, rowHeight);
        Rectangle(box.X, Area.Y + _map.ViewY, box.Width, _map.ViewHeight, _colors.MapView);
        EndScissor();
    }

    /// <summary>What is not as it was painted is painted again when it is next seen.</summary>
    private void ForgetMapRows()
    {
        var of = (_document, _view.RowsVersion, _colors.Version, Rules.IndentationWidth);
        if (_mapOf != of)
        {
            _mapOf = of;
            Array.Fill(_mapRows, NoRow);
        }
        else if (_view.Repainted is var (firstLine, lastLine))
        {
            var from = Rows.RowOf(Math.Min(firstLine, _document.LineCount - 1));
            var until = lastLine >= _document.LineCount - 1 ? int.MaxValue : Rows.RowOf(lastLine) + Rows.RowsOf(lastLine) - 1;
            foreach (ref var row in _mapRows.AsSpan())
                if (row >= from && row <= until) row = NoRow;
        }

        _view.Repainted = null;
    }

    private void PaintMapRows(PictureStore pictures, int first, int last, int rowHeight)
    {
        var rowBytes = _mapSize.Width * rowHeight * PixelBytes;
        var (from, until) = (0, 0);
        for (var row = first; row <= last; row++)
        {
            var place = row % _mapSize.Rows;
            if (_mapRows[place] == row) continue;
            _mapRows[place] = row;
            PaintMapRow(row, _mapPixels.AsSpan(place * rowBytes, rowBytes));
            MapRowsPainted++;
            // Rows that are below each other go in one piece.
            if (place != until)
            {
                Send();
                from = place;
            }

            until = place + 1;
        }

        Send();

        void Send()
        {
            if (until > from) pictures.Write(_mapPicture!.Value, _mapPixels.AsSpan(from * rowBytes, (until - from) * rowBytes), from * rowHeight, _mapSize.Width, (until - from) * rowHeight);
        }
    }

    private void PaintMapRow(int row, Span<byte> pixels)
    {
        pixels.Clear();
        if (PieceAt(row) is not { } piece) return;
        var (buffer, syntax, letter) = (_document.Buffer, _inks.Syntax, _mapSize.Letter);
        var next = InkRange.FirstEndingAfter(syntax, piece.Start);
        var column = (int)MathF.Round(piece.Left / CharacterWidth);
        for (var at = piece.Start; at < piece.End && column < Options.MapColumns; at++)
        {
            var character = buffer[at];
            if (character == '\t') column += Math.Max(1, Rules.IndentationWidth) - column % Math.Max(1, Rules.IndentationWidth);
            if (character is ' ' or '\t')
            {
                if (character == ' ') column++;
                continue;
            }

            while (next < syntax.Count && syntax[next].End <= at) next++;
            var color = next < syntax.Count && syntax[next].Start <= at ? _colors[syntax[next].Ink] : _textColor;
            var isMark = !char.IsLetterOrDigit(character);
            Paint(pixels, column * letter, 0, color, isMark || char.IsLower(character) ? MapFaintInk : MapInk);
            Paint(pixels, column * letter, letter, color, isMark ? MapFaintInk : MapInk);
            column++;
        }
    }

    private void Paint(Span<byte> pixels, int x, int y, Color color, float strength)
    {
        var (width, letter) = (_mapSize.Width, _mapSize.Letter);
        for (var row = y; row < y + letter; row++)
            for (var at = (row * width + x) * PixelBytes; at < (row * width + x + letter) * PixelBytes; at += PixelBytes)
                (pixels[at], pixels[at + 1], pixels[at + 2], pixels[at + 3]) = (ByteOf(color.R), ByteOf(color.G), ByteOf(color.B), ByteOf(strength));

        static byte ByteOf(float part) => (byte)(part * byte.MaxValue + 0.5f);
    }

    /// <summary>The matches, the problems and what changed, each on its row.</summary>
    private void DrawMapMarks(Box box, float top, int first, int last, int rowHeight)
    {
        var buffer = _document.Buffer;
        for (var index = 0; index < Math.Min(_matches.Count, MostOverviewMarks); index++) At(_matches[index].Start, _colors.CurrentMatch);
        for (var index = 0; index < Math.Min(_inks.Marks.Count, MostOverviewMarks); index++) At(_inks.Marks[index].Start, _markColors[_inks.Marks[index].Ink]);
        var width = MapInset / 2;
        for (var index = 0; index < _inks.Changes.Count; index++)
        {
            var change = _inks.Changes[index];
            var from = Rows.RowOf(Math.Min(change.NewStart, buffer.LineCount - 1));
            if (from > last) break;
            var until = change.NewCount == 0 ? from : Rows.RowOf(Math.Min(change.NewEnd, buffer.LineCount) - 1);
            if (until < first) continue;
            Rectangle(box.X, top + (from - first) * rowHeight, width, (until - from + 1) * rowHeight, ColorOf(change));
        }

        void At(int offset, Color color)
        {
            var row = PieceWith(Math.Min(offset, buffer.Length)).Row;
            if (row >= first && row <= last) Rectangle(box.X + MapInset / 2, top + (row - first) * rowHeight, box.Width - MapInset / 2, rowHeight, color with { A = MapMark });
        }
    }

    /// <summary>The lines under the pointer as they are, beside the map.</summary>
    private void DrawPreview()
    {
        if (_previewed is not { } middle || MapBox is not { } map) return;
        var inset = Scaled(Options.PreviewInset);
        var width = TextWidth * PreviewShare;
        var height = (PreviewRows * 2 + 1) * LineHeight + inset * 2;
        var box = new Box { X = MathF.Round(map.X - width - inset), Y = MathF.Round(Math.Clamp(Area.Y + (middle - _map.FirstRow) * MapLetterSize * 2 - height / 2, Area.Y + inset, Math.Max(Area.Y + inset, Area.Y + Area.Height - height - inset))), Width = width, Height = height };
        var radius = Scaled(Options.PreviewRadius);
        var edge = Math.Max(1, Scaled(1));
        Rectangle(box.X - edge, box.Y - edge, box.Width + edge * 2, box.Height + edge * 2, _edgeColor, radius + edge);
        Rectangle(box.X, box.Y, box.Width, box.Height, _groundColor, radius);
        var (first, last) = PreviewedRows;
        var indentation = float.MaxValue;
        for (var row = first; row <= last; row++)
            if (Rows.LineAt(row) is { } line && IndentationOf(line) is { } own) indentation = Math.Min(indentation, own);
        Scissor(new Box { X = box.X + inset, Y = box.Y, Width = box.Width - inset * 2, Height = box.Height });
        for (var row = first; row <= last; row++)
        {
            var y = box.Y + inset + (row - middle + PreviewRows) * LineHeight;
            if (row == middle) Rectangle(box.X, y, box.Width, LineHeight, _colors.CurrentLine);
            if (PieceAt(row) is { } piece) DrawLine(piece, box.X + inset - (indentation < float.MaxValue ? indentation : 0), box.X + box.Width - inset, y);
        }

        EndScissor();
    }

    /// <summary>The rows the preview shows, which are none without one.</summary>
    private (int First, int Last) PreviewedRows => _previewed is { } middle ? (Math.Max(0, middle - PreviewRows), Math.Min(Rows.RowCount - 1, middle + PreviewRows)) : (0, -1);
}
