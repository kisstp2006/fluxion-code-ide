// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Core.Graphics;
using Fluxion.Plugins.UI;
using Fluxion.RendererCore.UI;
using FontFace = Fluxion.RendererCore.Fonts.Font;
using Command = Fluxion.RendererCore.UI.Command;
using CommandKind = Fluxion.RendererCore.UI.CommandKind;
using Focus = Fluxion.RendererCore.UI.Focus;
using UiSize = Fluxion.RendererCore.UI.Size;

namespace Fluxion.Code.RendererCore.EditorView;

/// <summary>The window's interface and the code in it, drawn as one layer.</summary>
public sealed unsafe class EditorView : IDisposable
{
    private const uint CodeCommand = 1;
    private static readonly byte[] SourceId = "source"u8.ToArray();
    private readonly Ui _ui = new();
    private readonly InterfaceRenderer _renderer;
    private readonly GCHandle _facesHandle;
    private readonly GraphicsDevice _graphics;
    private readonly Layer _layer;
    private readonly List<Command> _commands = [];
    private float _scale = 1;
    private long _caretWokenAt = Stopwatch.GetTimestamp();
    private bool _frameOpen;

    public EditorView(GraphicsDevice graphics, InterfaceFonts fonts, EditorDocument? document = null)
    {
        _graphics = graphics;
        Code = new CodeView(fonts.Code, document ?? EditorDocument.OpenGenerated(string.Empty, string.Empty));
        _renderer = new InterfaceRenderer(graphics, fonts.Faces[InterfaceFonts.TextSlot]);
        _renderer.Batcher.SetFaces(fonts.Faces);
        // A letter the code's face lacks is drawn from the interface's.
        _renderer.Batcher.SetFallbacks([InterfaceFonts.TextSlot]);
        _layer = new Layer(this);
        _facesHandle = GCHandle.Alloc(fonts.Faces);
        _ui.SetMeasurer(&Measure, &LineHeight, (void*)GCHandle.ToIntPtr(_facesHandle));
        _ui.SetFonts(InterfaceFonts.StrongSlot, InterfaceFonts.IconSlot);
        _graphics.AddLayer(_layer);
    }

    public Ui Interface => _ui;
    public CodeView Code { get; }
    public EditorDocument Document => Code.Document;
    public bool SourceFocused => _ui.IsFocused(SourceId);
    public bool IsPointerOverSource => _ui.IsPointerOver(SourceId);

    /// <summary>How long the caret shows and then hides; nought keeps it shown.</summary>
    public TimeSpan CaretBlink { get; set; }

    public bool CaretEnabled { get; set; } = true;

    /// <summary>Shows the caret again at once: it moved, or the text did.</summary>
    public void WakeCaret() => _caretWokenAt = Stopwatch.GetTimestamp();

    /// <summary>Lays out one frame. The device draws it with its next frame.</summary>
    public void BuildFrame(uint width, uint height, float scale, float seconds, Action<Ui> draw)
    {
        _scale = scale;
        _ui.Tick(seconds);
        _ui.Begin(Surface.Of(width / scale, height / scale, scale));
        draw(_ui);
        _frameOpen = true;
    }

    /// <summary>Leaves room for the code, which is drawn into it once the frame is laid out.</summary>
    public void DrawCode()
    {
        var focus = new Focus { Keys = KeysTaken.All, NotATabStop = true };
        var pointer = _ui.PointerState().Position;
        _ui.Empty(new Declaration
        {
            Id = Str.Of("source"u8),
            Width = Sizing.Grow(),
            Height = Sizing.Grow(),
            Custom = CodeCommand,
            Focus = &focus,
            Cursor = (byte)(Code.IsOverText(pointer.X, pointer.Y) ? Cursor.Ibeam : Cursor.Arrow),
        });
    }

    public void FocusSource() => _ui.SetFocus(SourceId);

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

    private ReadOnlySpan<Command> PlaceCode(ReadOnlySpan<Command> commands)
    {
        var slot = 0;
        while (slot < commands.Length && (commands[slot].Kind != CommandKind.Custom || commands[slot].As.Custom.Data != CodeCommand)) slot++;
        if (slot == commands.Length) return commands;

        _commands.Clear();
        _commands.AddRange(commands[..slot]);
        var blinkedOff = CaretBlink > TimeSpan.Zero && (long)(Stopwatch.GetElapsedTime(_caretWokenAt) / CaretBlink) % 2 != 0;
        Code.Draw(_commands, commands[slot], _ui, _scale, CaretEnabled && SourceFocused && !blinkedOff);
        _commands.AddRange(commands[(slot + 1)..]);
        return CollectionsMarshal.AsSpan(_commands);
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
            view._renderer.Draw(view.PlaceCode(commands), target, 0);
        }

        public void Dispose() => view._renderer.Dispose();
    }
}
