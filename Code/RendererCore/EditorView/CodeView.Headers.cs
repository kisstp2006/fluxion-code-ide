// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.EditorCore.Text;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.RendererCore.EditorView;

/// <summary>The headers of the blocks one is in, which stay at the top while what is in them moves below.</summary>
public sealed partial class CodeView
{
    /// <summary>The lines at the top, the outermost block's first.</summary>
    private readonly List<int> _headers = [];
    private readonly List<int> _around = [];
    private (LineDepths Depths, long State, int Row, long Rows, int Most) _headersOf;
    /// <summary>The part of the view that headers may take.</summary>
    private const float MostHeaders = 1 / 3f;

    /// <summary>How many headers are at the top.</summary>
    public int HeaderCount => _headers.Count;

    private int MostHeaderLines => Math.Min(Options.HeaderLines, (int)(RowsInView * MostHeaders));
    private float HeadersHeight => _headers.Count * LineHeight;

    private bool IsOnHeader(float x, float y) => _headers.Count > 0 && y >= Area.Y && y < Area.Y + HeadersHeight && x >= Area.X && x < TextLeft + TextWidth;

    private void FindHeaders()
    {
        if (_inks.Depths is not { } depths || _view.Compared is not null)
        {
            _headers.Clear();
            _headersOf = default;
            return;
        }

        var top = (int)MathF.Ceiling(_view.Top);
        var most = MostHeaderLines;
        var of = (depths, _document.Buffer.State, top, _view.RowsVersion, most);
        if (_headersOf == of) return;
        _headersOf = of;
        // Each header covers a row, and the next row may be in fewer blocks, or in more.
        var count = 0;
        for (; count < most && top + count < Rows.RowCount; count++)
        {
            BlockHeaders.Read(depths, Rows.NearestLineAt(top + count), _around);
            if (_around.Count <= count) break;
        }

        _headers.Clear();
        if (count == 0) return;
        BlockHeaders.Read(depths, Rows.NearestLineAt(top + count - 1), _around);
        _headers.AddRange(_around[..count]);
    }

    /// <summary>How many rows above a line its headers cover.</summary>
    private int HeadersAbove(int line)
    {
        if (_inks.Depths is not { } depths || _view.Compared is not null) return 0;
        BlockHeaders.Read(depths, line, _around);
        return Math.Min(_around.Count, MostHeaderLines);
    }

    /// <summary>Goes to the header that is pressed.</summary>
    private bool PressHeader(float x, float y)
    {
        if (!IsOnHeader(x, y)) return false;
        var index = (int)((y - Area.Y) / LineHeight);
        var line = _headers[index];
        var start = _document.Buffer.LineStart(line);
        while (_document.Buffer[start] is ' ' or '\t') start++;
        Select(start, start);
        _view.Top = Math.Max(0, Rows.RowOf(line) - index);
        ClampScroll();
        return true;
    }

    private void DrawHeaders(int caretLine)
    {
        if (_headers.Count == 0) return;
        var width = TextLeft + TextWidth - Area.X;
        Rectangle(Area.X, Area.Y, width, HeadersHeight, _groundColor);
        Rectangle(Area.X, Area.Y + HeadersHeight, width, Math.Max(1, Scaled(1)), _edgeColor);
        for (var index = 0; index < _headers.Count; index++)
            if (Options.ShowLineNumbers) DrawLineNumber(_headers[index], Area.Y + index * LineHeight, _headers[index] == caretLine ? _colors.CurrentLineNumber : _colors.LineNumber);
        Scissor(new Box { X = TextLeft, Y = Area.Y, Width = TextWidth, Height = HeadersHeight });
        for (var index = 0; index < _headers.Count; index++) DrawLine(PieceOf(_headers[index], 0), TextLeft - _view.Left, TextLeft + TextWidth, Area.Y + index * LineHeight);
        EndScissor();
    }
}
