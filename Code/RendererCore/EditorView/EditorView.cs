// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Core.Graphics;
using Fluxion.Plugins.UI;
using Fluxion.RendererCore.Fonts;
using Fluxion.RendererCore.UI;
using FontFace = Fluxion.RendererCore.Fonts.Font;
using Command = Fluxion.RendererCore.UI.Command;
using CommandKind = Fluxion.RendererCore.UI.CommandKind;
using Focus = Fluxion.RendererCore.UI.Focus;
using UiSize = Fluxion.RendererCore.UI.Size;

namespace Fluxion.Code.RendererCore.EditorView;

public sealed unsafe partial class EditorView : IDisposable
{
    private static readonly byte[] SourceFieldId = "source"u8.ToArray();
    private const uint CodeSlot = 1;
    private readonly Ui _ui = new();
    private readonly InterfaceRenderer _renderer;
    private readonly GCHandle _fontHandle;
    private readonly GraphicsDevice _graphics;
    private readonly Layer _layer;
    private readonly Fluxion.Rhi.Texture[] _icons;
    private readonly string _savedStatus = "Saved";
    private byte[] _statusText = [];
    private readonly CodeView _code;
    private readonly List<Command> _commands = [];
    private float _scale = 1;
    private TimeSpan _caretTime;
    private bool _frameOpen;
    private StatusSnapshot? _lastStatus;
    private string? _notice;
    private string? _workspaceStatus;
    private ushort? _fontSizeOverride;

    public EditorView(GraphicsDevice graphics, FontFace font, EditorDocument document, string themePath, CodeViewOptions? options = null)
    {
        _graphics = graphics;
        _code = new CodeView(font, document, options);
        _renderer = new InterfaceRenderer(graphics, font);
        _icons = LoadIcons();
        _renderer.Batcher.SetTextures(_icons.Select(texture => texture.Bits).ToArray());
        _layer = new Layer(this);
        _fontHandle = GCHandle.Alloc(font);
        _ui.SetMeasurer(&MeasureUnmanaged, &LineHeightUnmanaged, (void*)GCHandle.ToIntPtr(_fontHandle));

        ApplyTheme(File.ReadAllText(themePath));

        _ui.SetFocus(SourceFieldId);
        _graphics.AddLayer(_layer);
        UpdateDocumentStatus();
    }

    public Ui Interface => _ui;

    private Fluxion.Rhi.Texture[] LoadIcons()
    {
        string[] names = ["file", "folder", "save", "play", "refresh"];
        var textures = new List<Fluxion.Rhi.Texture>(names.Length);
        try
        {
            foreach (var name in names)
            {
                var path = Path.Combine(AppContext.BaseDirectory, "Data", "Base", "Icons", name + ".png");
                var image = Fluxion.Image.Image.DecodeFile(path);
                textures.Add(_graphics.Device.CreateTexture(new Fluxion.Rhi.TextureDesc
                {
                    Width = (uint)image.Width, Height = (uint)image.Height,
                    Format = Fluxion.Rhi.Format.Rgba8Unorm, Usage = Fluxion.Rhi.Usage.Sampled,
                }, image.Pixels, name));
            }
            return textures.ToArray();
        }
        catch
        {
            foreach (var texture in textures) _graphics.Device.Destroy(texture);
            throw;
        }
    }

    public void DrawIcon(Ui ui, uint slot)
    {
        var image = new Fluxion.RendererCore.UI.Image
        {
            Texture = slot,
            Source = new Box { Width = 1, Height = 1 },
            Tint = ui.Ink((byte)Inks.DimText),
        };
        ui.Empty(new Declaration { Width = Sizing.Fixed(ui.Sizes.FontSize), Height = Sizing.Fixed(ui.Sizes.FontSize), Image = &image });
    }

    public CodeView Code => _code;
    public EditorDocument Document => _code.Document;
    public ushort FontSize => _fontSizeOverride ?? _ui.Sizes.FontSize;

    public bool WantsKeyboard => _ui.WantsKeyboard();
    public bool SourceFocused => _ui.IsFocused(SourceFieldId);
    public int CaretOffset => Document.Buffer.Caret;

    /// <summary>How long the caret shows and then hides; nought keeps it shown.</summary>
    public TimeSpan CaretBlink { get; set; }

    public bool CaretEnabled { get; set; } = true;

    /// <summary>Shows the caret again at once: it moved, or the text did.</summary>
    public void WakeCaret() => _caretTime = TimeSpan.Zero;

    public void BuildFrame(uint width, uint height, float scale, float seconds, Action<Ui> drawWorkbench)
    {
        _scale = scale;
        _caretTime += TimeSpan.FromSeconds(seconds);
        var logicalWidth = width / scale;
        var logicalHeight = height / scale;
        _ui.Tick(seconds);
        _ui.Begin(Surface.Of(logicalWidth, logicalHeight, scale));
        _ui.Open(new Declaration
        {
            Width = Sizing.Grow(),
            Height = Sizing.Grow(),
            Padding = Padding.All(0),
            Gap = 0,
            Direction = Direction.TopToBottom,
            BackgroundColor = _ui.Ink((byte)Inks.Window),
        });
        drawWorkbench(_ui);
        _ui.Open(new Declaration
        {
            Width = Sizing.Grow(), Height = Sizing.Fixed(_ui.Sizes.RowHeight),
            Direction = Direction.LeftToRight, AlignY = AlignY.CenterY,
            Padding = Padding.Xy(_ui.Sizes.Normal, 0), BackgroundColor = _ui.Ink((byte)Inks.Status),
        });
        _ui.Text(_statusText);
        _ui.Close();
        _ui.Close();
        _frameOpen = true;
    }

    /// <summary>Leaves room for the code, which is drawn into it once the frame is laid out.</summary>
    public void DrawCode()
    {
        var focus = new Focus { Keys = KeysTaken.All, NotATabStop = true };
        var pointer = _ui.PointerState().Position;
        _ui.Empty(new Declaration
        {
            Id = Str.Of(SourceFieldId),
            Width = Sizing.Grow(),
            Height = Sizing.Grow(),
            BackgroundColor = _ui.Ink((byte)Inks.Field),
            Custom = CodeSlot,
            Focus = &focus,
            Cursor = (byte)(_code.IsOverText(pointer.X, pointer.Y) ? Cursor.Ibeam : Cursor.Arrow),
        });
    }

    private ReadOnlySpan<Command> PlaceCode(ReadOnlySpan<Command> commands)
    {
        var slot = 0;
        while (slot < commands.Length && (commands[slot].Kind != CommandKind.Custom || commands[slot].As.Custom.Data != CodeSlot)) slot++;
        if (slot == commands.Length) return commands;

        _commands.Clear();
        _commands.AddRange(commands[..slot]);
        var blinkedOff = CaretBlink > TimeSpan.Zero && (long)(_caretTime / CaretBlink) % 2 != 0;
        _code.Draw(_commands, commands[slot], _ui, FontSize, _scale, CaretEnabled && SourceFocused && !blinkedOff);
        _commands.AddRange(commands[(slot + 1)..]);
        return CollectionsMarshal.AsSpan(_commands);
    }

    public void SetWorkspaceStatus(string? status)
    {
        if (string.Equals(_workspaceStatus, status, StringComparison.Ordinal)) return;
        _workspaceStatus = status;
        _lastStatus = null;
        UpdateDocumentStatus();
    }

    public void ApplyTheme(string themeText, ushort? fontSize = null)
    {
        ArgumentNullException.ThrowIfNull(themeText);
        var source = fontSize is { } size ? WithFontSize(themeText, size) : themeText;
        if (_ui.ApplyTheme(source, out var problem) != 0)
            throw new InvalidDataException($"The interface theme could not be read: {problem}");
        _fontSizeOverride = fontSize;
        _lastStatus = null;
        UpdateDocumentStatus();
    }

    public void GoTo(int line, int column)
    {
        var offset = Document.OffsetAt(line, column);
        _code.Select(offset, offset);
        _ui.SetFocus(SourceFieldId);
    }

    public void SetClassifications(IEnumerable<SourceClassification> classifications) => _code.SetClassifications(classifications);

    public void SetDocument(EditorDocument document)
    {
        _code.Document = document;
        _notice = null;
        _ui.SetFocus(SourceFieldId);
        UpdateDocumentStatus();
    }

    public void SetNotice(string? notice)
    {
        _notice = notice;
        _lastStatus = null;
        UpdateDocumentStatus();
    }

    public void UpdateDocumentStatus()
    {
        var (line, column) = Document.PositionAt(CaretOffset);
        UpdateStatus(line, column);
    }

    private void UpdateStatus(int line, int column)
    {
        var snapshot = new StatusSnapshot(Document, line, column, Document.LineCount, Document.IsModified, _workspaceStatus, _notice);
        if (_lastStatus == snapshot) return;
        _lastStatus = snapshot;
        var state = Document.IsReadOnly ? "Generated · Read only" : snapshot.Modified ? "Modified" : _savedStatus;
        var workspace = string.IsNullOrWhiteSpace(_workspaceStatus) ? string.Empty : $"{_workspaceStatus}    ";
        var status = $"{workspace}{Document.Path}    Ln {line}, Col {column}    {Document.LineCount} lines    {state}";
        if (!string.IsNullOrWhiteSpace(_notice)) status += $"    {_notice}";
        _statusText = Encoding.UTF8.GetBytes(status);
    }

    private readonly record struct StatusSnapshot(EditorDocument Document, int Line, int Column, int Count, bool Modified, string? Workspace, string? Notice);

    private static string WithFontSize(string theme, ushort fontSize)
    {
        var lines = theme.Split('\n');
        var found = false;
        for (var index = 0; index < lines.Length; index++)
        {
            if (!lines[index].TrimStart().StartsWith("metrics.font_size", StringComparison.Ordinal)) continue;
            lines[index] = $"metrics.font_size = {fontSize}";
            found = true;
        }

        return string.Join('\n', found ? lines : [.. lines, $"metrics.font_size = {fontSize}"]);
    }

    private static unsafe UiSize Measure(void* context, byte* text, nuint length, TextStyle* style)
    {
        var font = (FontFace)GCHandle.FromIntPtr((nint)context).Target!;
        var scale = font.ScaleFor(style->FontSize);
        return new UiSize
        {
            Width = font.Measure(scale, new ReadOnlySpan<byte>(text, checked((int)length))),
            Height = font.LineHeight(scale),
        };
    }

    private static unsafe float LineHeight(void* context, TextStyle* style)
    {
        var font = (FontFace)GCHandle.FromIntPtr((nint)context).Target!;
        var pixels = style->LineHeight == 0 ? style->FontSize : style->LineHeight;
        return font.LineHeight(font.ScaleFor(pixels));
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe UiSize MeasureUnmanaged(void* context, byte* text, nuint length, TextStyle* style) =>
        Measure(context, text, length, style);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe float LineHeightUnmanaged(void* context, TextStyle* style) => LineHeight(context, style);

    public void Dispose()
    {
        _graphics.RemoveLayer(_layer);
        _layer.Dispose();
        foreach (var texture in _icons) _graphics.Device.Destroy(texture);
        _ui.Dispose();
        if (_fontHandle.IsAllocated) _fontHandle.Free();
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
