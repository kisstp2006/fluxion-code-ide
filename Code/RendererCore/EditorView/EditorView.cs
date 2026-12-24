// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Core.Graphics;
using Fluxion.Plugins.UI;
using Fluxion.RendererCore.UI;
using Fluxion.Rhi;
using FontFace = Fluxion.RendererCore.Fonts.Font;
using Command = Fluxion.RendererCore.UI.Command;
using CommandKind = Fluxion.RendererCore.UI.CommandKind;
using Focus = Fluxion.RendererCore.UI.Focus;
using Surface = Fluxion.RendererCore.UI.Surface;
using UiSize = Fluxion.RendererCore.UI.Size;

namespace Fluxion.Code.RendererCore.EditorView;

/// <summary>The window's interface and the code in it, drawn as one layer.</summary>
public sealed unsafe class EditorView : IDisposable
{
    private readonly Ui _ui = new();
    private readonly InterfaceRenderer _renderer;
    private readonly GCHandle _facesHandle;
    private readonly GraphicsDevice _graphics;
    private readonly Layer _layer;
    private readonly List<Command> _commands = [];
    private readonly List<TextSurface> _surfaces = [];
    private readonly List<CodeView> _codeViews = [];
    private readonly PictureStore _pictures;
    private float _scale = 1;
    private long _caretWokenAt = Stopwatch.GetTimestamp();
    private bool _frameOpen;
    /// <summary>The number of the surface that was made last. None is given twice.</summary>
    private uint _lastNumber;

    public EditorView(GraphicsDevice graphics, InterfaceFonts fonts, EditorDocument? document = null)
    {
        _graphics = graphics;
        Fonts = fonts;
        Terminal = Add(new TerminalView(fonts.Code, "terminal"));
        _renderer = new InterfaceRenderer(graphics, fonts.Faces[InterfaceFonts.TextSlot]);
        _renderer.Batcher.SetFaces(fonts.Faces);
        // A letter the code's face lacks is drawn from the interface's.
        _renderer.Batcher.SetFallbacks([InterfaceFonts.TextSlot]);
        _pictures = new PictureStore(graphics.Device, _renderer.Batcher);
        Code = AddView("source", document);
        _layer = new Layer(this);
        _facesHandle = GCHandle.Alloc(fonts.Faces);
        _ui.SetMeasurer(&Measure, &LineHeight, (void*)GCHandle.ToIntPtr(_facesHandle));
        _ui.SetFonts(InterfaceFonts.StrongSlot, InterfaceFonts.IconSlot);
        _graphics.AddLayer(_layer);
    }

    public Ui Interface => _ui;
    public InterfaceFonts Fonts { get; }
    /// <summary>The editor that is typed in.</summary>
    public CodeView Code { get; set; }
    public IReadOnlyList<CodeView> CodeViews => _codeViews;
    public TerminalView Terminal { get; }
    public EditorDocument Document => Code.Document;
    public bool SourceFocused => IsFocused(Code);
    public bool IsPointerOverSource => _ui.IsPointerOver(Code.Id);
    public TextSurface? FocusedSurface => _surfaces.Find(IsFocused);
    public TextSurface? SurfaceUnderPointer => _surfaces.Find(surface => _ui.IsPointerOver(surface.Id));
    /// <summary>Whether a surface goes on moving by itself.</summary>
    public bool NeedsFrame => _surfaces.Exists(static surface => surface.NeedsFrame);

    /// <summary>How long the caret shows and then hides; nought keeps it shown.</summary>
    public TimeSpan CaretBlink { get; set; }

    public bool CaretEnabled { get; set; } = true;

    /// <summary>Shows the caret again at once: it moved, or the text did.</summary>
    public void WakeCaret() => _caretWokenAt = Stopwatch.GetTimestamp();

    /// <summary>Lays out one frame. The device draws it with its next frame.</summary>
    public void BuildFrame(uint width, uint height, float scale, float seconds, Action<Ui> draw)
    {
        _scale = scale;
        foreach (var surface in _surfaces) surface.FrameTime = seconds;
        _ui.Tick(seconds);
        _ui.Begin(Surface.Of(width, height, scale));
        draw(_ui);
        _frameOpen = true;
    }

    private bool IsFocused(TextSurface surface) => _ui.IsFocused(surface.Id);

    private T Add<T>(T surface) where T : TextSurface
    {
        _surfaces.Add(surface);
        surface.Number = ++_lastNumber;
        return surface;
    }

    /// <summary>Makes another view of code.</summary>
    /// <param name="name">What it is called in the interface.</param>
    public CodeView AddView(string name, EditorDocument? document = null)
    {
        var view = Add(new CodeView(Fonts.Code, name, document ?? EditorDocument.OpenGenerated(string.Empty, string.Empty)) { Pictures = _pictures });
        _codeViews.Add(view);
        return view;
    }

    public void RemoveView(CodeView view)
    {
        _codeViews.Remove(view);
        _surfaces.Remove(view);
        view.Leave();
    }

    /// <summary>Keeps a picture to be drawn in the interface.</summary>
    /// <param name="pixels">Red, green, blue and alpha, eight bits each, the top row first.</param>
    /// <returns>The number an <see cref="Fluxion.RendererCore.UI.Image"/> names it by.</returns>
    public uint AddPicture(ReadOnlySpan<byte> pixels, int width, int height) => _pictures.Add(pixels, width, height);

    /// <summary>Lets go of a picture. Its number may be another one's afterwards.</summary>
    public void RemovePicture(uint number) => _pictures.Free(number);

    /// <summary>Leaves room for a surface, which is drawn into it once the frame is laid out.</summary>
    public void Draw(TextSurface surface)
    {
        var focus = new Focus { Keys = KeysTaken.All, NotATabStop = true };
        var pointer = _ui.PointerState().Position;
        _ui.Empty(new Declaration
        {
            Id = Str.Of(surface.Id),
            Width = Sizing.Grow(),
            Height = Sizing.Grow(),
            Custom = surface.Number,
            Focus = &focus,
            Cursor = (byte)(surface.IsOverButton(pointer.X, pointer.Y) ? Cursor.PointingHand : surface.IsOverText(pointer.X, pointer.Y) ? Cursor.Ibeam : Cursor.Arrow),
        });
    }

    public void Focus(TextSurface surface) => _ui.SetFocus(surface.Id);
    public void FocusSource() => Focus(Code);

    public void ApplyTheme(string interfaceText)
    {
        _ui.ResetRecipes();
        if (_ui.ApplyTheme(interfaceText, out var problem) != 0)
            throw new InvalidDataException($"The interface theme could not be read: {problem}");
    }

    public void GoTo(int line, int column)
    {
        var offset = Document.OffsetAt(line, column);
        Code.Show(offset, offset);
        FocusSource();
    }

    public void SetDocument(EditorDocument document)
    {
        Code.Document = document;
        FocusSource();
    }

    private ReadOnlySpan<Command> PlaceSurfaces(ReadOnlySpan<Command> commands)
    {
        _commands.Clear();
        var isCaretLit = CaretBlink == TimeSpan.Zero || (long)(Stopwatch.GetElapsedTime(_caretWokenAt) / CaretBlink) % 2 == 0;
        var placed = 0;
        for (var slot = 0; slot < commands.Length; slot++)
        {
            if (commands[slot].Kind != CommandKind.Custom || SurfaceOf(commands[slot].As.Custom.Data) is not { } surface) continue;
            _commands.AddRange(commands[placed..slot]);
            surface.Draw(_commands, commands[slot], _ui, _scale, CaretEnabled && IsFocused(surface), isCaretLit);
            placed = slot + 1;
        }

        if (placed == 0) return commands;
        _commands.AddRange(commands[placed..]);
        return CollectionsMarshal.AsSpan(_commands);
    }

    private TextSurface? SurfaceOf(uint number)
    {
        foreach (var surface in _surfaces)
            if (surface.Number == number) return surface;
        return null;
    }

    private static FontFace FaceOf(void* context, TextStyle* style)
    {
        var faces = (FontFace[])GCHandle.FromIntPtr((nint)context).Target!;
        return faces[style->Font < faces.Length ? style->Font : InterfaceFonts.TextSlot];
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static UiSize Measure(void* context, byte* text, nuint length, TextStyle* style)
    {
        var font = FaceOf(context, style);
        var scale = font.ScaleFor(style->FontSize);
        return new UiSize { Width = font.Measure(scale, new ReadOnlySpan<byte>(text, checked((int)length))), Height = font.LineHeight(scale) };
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static float LineHeight(void* context, TextStyle* style)
    {
        var font = FaceOf(context, style);
        return font.LineHeight(font.ScaleFor(style->LineHeight == 0 ? style->FontSize : style->LineHeight));
    }

    public void Dispose()
    {
        _graphics.RemoveLayer(_layer);
        _layer.Dispose();
        _pictures.Dispose();
        _ui.Dispose();
        _facesHandle.Free();
    }

    private sealed class Layer(EditorView view) : RenderLayer, IDisposable
    {
        public override int Order => RenderOrder.Interface;

        public override void Render(GraphicsDevice graphics, in RenderTarget target)
        {
            if (!view._frameOpen) return;
            view._frameOpen = false;
            var commands = view._ui.End();
            view._renderer.Draw(view.PlaceSurfaces(commands), target, 0);
        }

        public void Dispose() => view._renderer.Dispose();
    }
}
