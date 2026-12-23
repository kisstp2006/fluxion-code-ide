// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text;
using Fluxion.RendererCore.UI;
using FontFace = Fluxion.RendererCore.Fonts.Font;

namespace Fluxion.Code.RendererCore.EditorView;

/// <summary>
/// A part of the window that draws its own rows of text and takes the pointer itself: code, or a terminal. It has a
/// place in the interface, and its commands go there once the frame is laid out. Places are in the window's pixels.
/// </summary>
public abstract unsafe class TextSurface
{
    private const int MostBytesPerCharacter = 3;
    private byte[] _bytes = [];
    private int _byteCount;
    private List<Command> _output = [];
    private Command _slot;
    private float _textTop;
    private Color _thumbColor;

    protected TextSurface(FontFace face, string id)
    {
        Face = face;
        Id = GC.AllocateUninitializedArray<byte>(Encoding.UTF8.GetByteCount(id), pinned: true);
        Encoding.UTF8.GetBytes(id, Id);
    }

    /// <summary>Its name in the interface, which has its focus and its place.</summary>
    public byte[] Id { get; }

    /// <summary>Whether the last frame has to be followed by another: a drag past the edge goes on scrolling.</summary>
    public bool NeedsFrame { get; protected set; }

    public Box CaretBox { get; protected set; }

    internal uint Number { get; set; }

    /// <summary>How long ago the last frame was, in seconds.</summary>
    internal float FrameTime { get; set; }

    protected FontFace Face { get; }
    protected Box Area { get; private set; }
    protected float PixelScale { get; private set; } = 1;
    protected float FontScale { get; private set; }
    protected float LineHeight { get; private set; }
    protected float CharacterWidth { get; private set; }
    private ushort FontPixels { get; set; }

    /// <summary>Whether the pointer is on the text, where its shape is a beam.</summary>
    public abstract bool IsOverText(float x, float y);

    /// <summary>Whether the pointer is on something in the text that does a thing when it is pressed.</summary>
    public virtual bool IsOverButton(float x, float y) => false;

    public abstract void Press(float x, float y, bool extendSelection);
    public abstract void DragTo(float x, float y);
    public abstract void Release();
    public abstract void Wheel(float x, float y);

    /// <summary>Draws where <paramref name="slot"/> is. The text the commands point at stays until the next call.</summary>
    internal void Draw(List<Command> output, in Command slot, Ui ui, float scale, bool isFocused, bool isCaretLit)
    {
        (_output, _slot, _byteCount) = (output, slot, 0);
        (Area, PixelScale) = (slot.Box, scale);
        _thumbColor = ui.Ink((byte)Inks.Scrollbar);
        Draw(ui, isFocused, isCaretLit);
    }

    protected abstract void Draw(Ui ui, bool isFocused, bool isCaretLit);

    protected float Scaled(float length) => MathF.Round(length * PixelScale);

    protected void MeasureFont(ushort size, float lineSpacing)
    {
        FontPixels = (ushort)Math.Max(1, MathF.Round(size * PixelScale));
        FontScale = Face.ScaleFor(FontPixels);
        LineHeight = MathF.Ceiling(Face.LineHeight(FontScale) * lineSpacing);
        _textTop = MathF.Round((LineHeight - Face.LineHeight(FontScale)) / 2);
        CharacterWidth = Face.Measure(FontScale, "0"u8);
    }

    /// <summary>Room for every character the frame draws, taken first: the commands point into it.</summary>
    protected void ReserveText(int characters)
    {
        var needed = characters * MostBytesPerCharacter;
        if (_bytes.Length < needed) _bytes = GC.AllocateUninitializedArray<byte>(needed * 2, pinned: true);
    }

    protected void Text(ReadOnlySpan<char> run, ref float x, float y, Color color)
    {
        if (run.IsEmpty) return;
        var bytes = _bytes.AsSpan(_byteCount);
        var length = Encoding.UTF8.GetBytes(run, bytes);
        var width = Face.Measure(FontScale, bytes[..length]);
        if (x + width > Area.X) Put(bytes, length, new Box { X = x, Y = y + _textTop, Width = width, Height = LineHeight }, color, FontPixels, InterfaceFonts.CodeSlot);
        x += width;
    }

    /// <summary>A letter of the icon font, small and in the middle of its room.</summary>
    protected void Icon(string letter, float x, float y, float width, Color color)
    {
        var bytes = _bytes.AsSpan(_byteCount);
        var length = Encoding.UTF8.GetBytes(letter, bytes);
        if (length == 0) return;
        var size = (ushort)Math.Max(1, FontPixels * 2 / 3);
        // An icon is as wide as it is high.
        Put(bytes, length, new Box { X = MathF.Round(x + (width - size) / 2), Y = MathF.Round(y + (LineHeight - size) / 2), Width = size, Height = size }, color, size, InterfaceFonts.IconSlot);
    }

    private void Put(Span<byte> bytes, int length, Box box, Color color, ushort size, ushort font)
    {
        // The array is pinned for its life, so its address outlives this statement.
        byte* text;
        fixed (byte* start = bytes) text = start;
        var command = At(CommandKind.Text, box);
        command.As.Text = new TextCommand { Text = text, Len = (uint)length, Color = color, FontSize = size, Font = font };
        _output.Add(command);
        _byteCount += length;
    }

    /// <summary>A scrollbar's thumb is thinner than the room it is taken by.</summary>
    protected void DrawThumb(Box room, float inset)
    {
        var (width, height) = (room.Width - inset * 2, room.Height - inset * 2);
        Rectangle(room.X + inset, room.Y + inset, width, height, _thumbColor, Math.Min(width, height) / 2);
    }

    protected void Rectangle(float x, float y, float width, float height, Color color, float radius = 0)
    {
        if (width <= 0 || height <= 0) return;
        var command = At(CommandKind.Rectangle, new Box { X = x, Y = y, Width = width, Height = height });
        command.As.Rectangle = new RectangleCommand { Color = color, CornerRadius = Corners.All(radius) };
        _output.Add(command);
    }

    /// <summary>A part of a picture, in fractions of it.</summary>
    protected void Picture(uint number, Box box, Box source)
    {
        var command = At(CommandKind.Image, box);
        command.As.Image = new ImageCommand { Texture = number, Source = source, Tint = Ui.Hex(0xFFFFFF) };
        _output.Add(command);
    }

    protected void Scissor(Box box) => _output.Add(At(CommandKind.ScissorStart, box));

    protected void EndScissor() => _output.Add(At(CommandKind.ScissorEnd, Area));

    private Command At(int kind, Box box) =>
        new() { Kind = (byte)kind, Box = box, Transform = _slot.Transform, Id = _slot.Id, ZIndex = _slot.ZIndex };
}
