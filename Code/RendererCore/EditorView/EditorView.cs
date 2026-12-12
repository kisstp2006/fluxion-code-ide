using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Core.Graphics;
using Fluxion.Plugins.UI;
using Fluxion.RendererCore.Fonts;
using Fluxion.RendererCore.UI;
using FontFace = Fluxion.RendererCore.Fonts.Font;
using UiSize = Fluxion.RendererCore.UI.Size;

namespace Fluxion.Code.RendererCore.EditorView;

public sealed unsafe class EditorView : IDisposable
{
    private static readonly byte[] SourceFieldId = "source"u8.ToArray();
    private readonly Ui _ui = new();
    private readonly InterfaceRenderer _renderer;
    private readonly GCHandle _fontHandle;
    private readonly GraphicsDevice _graphics;
    private readonly Layer _layer;
    private readonly string _savedStatus = "Saved";
    private EditorDocument _document;
    private byte[] _statusText = [];
    private string? _shownText;
    private bool _frameOpen;
    private bool _saveRequested;
    private bool _openRequested;
    private string? _lastStatus;
    private string? _notice;

    public EditorView(GraphicsDevice graphics, FontFace font, EditorDocument document, string themePath)
    {
        _graphics = graphics;
        _document = document;
        _renderer = new InterfaceRenderer(graphics, font);
        _layer = new Layer(this);
        _fontHandle = GCHandle.Alloc(font);
        _ui.SetMeasurer(&MeasureUnmanaged, &LineHeightUnmanaged, (void*)GCHandle.ToIntPtr(_fontHandle));

        var theme = File.ReadAllText(themePath);
        if (_ui.ApplyTheme(theme, out var problem) != 0)
            throw new InvalidDataException($"The interface theme could not be read: {problem}");

        _ui.SetTextValue(SourceFieldId, Encoding.UTF8.GetBytes(document.Text));
        _shownText = document.Text;
        _ui.SetFocus(SourceFieldId);
        _graphics.AddLayer(_layer);
        UpdateStatus(0, 0);
    }

    public Ui Interface => _ui;
    public EditorDocument Document => _document;

    public bool WantsKeyboard => _ui.WantsKeyboard();

    public void BuildFrame(uint width, uint height, float scale, float seconds)
    {
        if (_document.Text != _shownText)
        {
            _ui.SetTextValue(SourceFieldId, Encoding.UTF8.GetBytes(_document.Text));
            _shownText = _document.Text;
        }

        var logicalWidth = width / scale;
        var logicalHeight = height / scale;
        _ui.Tick(seconds);
        _ui.Begin(Surface.Of(logicalWidth, logicalHeight, scale));
        _ui.Open(new Declaration
        {
            Width = Sizing.Grow(),
            Height = Sizing.Grow(),
            Padding = Padding.All(_ui.Sizes.Normal),
            Gap = _ui.Sizes.Tight,
            Direction = Direction.TopToBottom,
        });
        _ui.Open(new Declaration
        {
            Width = Sizing.Grow(),
            Height = Sizing.Fixed(_ui.Sizes.MenubarHeight),
            Gap = _ui.Sizes.Tight,
            Direction = Direction.LeftToRight,
            AlignY = AlignY.CenterY,
        });
        _ui.Heading("Fluxion Code"u8);
        _ui.Text("  C#"u8);
        if (_ui.Button("open"u8, "Open"u8)) _openRequested = true;
        if (_ui.Button("save"u8, "Save"u8)) _saveRequested = true;
        _ui.Close();

        _ui.Open(new Declaration
        {
            Width = Sizing.Grow(),
            Height = Sizing.Grow(),
        });
        _ui.TextInput(new Declaration
        {
            Id = Str.Of("source"u8),
            Width = Sizing.Grow(),
            Height = Sizing.Grow(),
        }, new Field
        {
            Multiline = true,
            FontSize = _ui.Sizes.FontSize,
            LineHeight = 0,
        });
        _ui.Close();
        _ui.Text(_statusText);
        _ui.Close();
        _frameOpen = true;
    }

    public bool SynchronizeText()
    {
        if (!_ui.TextValueOf(SourceFieldId, out var value)) return false;
        var updated = value.ToString();
        if (!_document.ReplaceText(updated)) return false;
        _shownText = updated;
        return true;
    }

    public bool TakeSaveRequest()
    {
        var requested = _saveRequested;
        _saveRequested = false;
        return requested;
    }

    public bool TakeOpenRequest()
    {
        var requested = _openRequested;
        _openRequested = false;
        return requested;
    }

    public void SetDocument(EditorDocument document)
    {
        _document = document;
        _notice = null;
        _shownText = null;
        _ui.SetTextValue(SourceFieldId, Encoding.UTF8.GetBytes(document.Text));
        _shownText = document.Text;
        _ui.SetFocus(SourceFieldId);
        UpdateStatus(0, 0);
    }

    public void SetNotice(string? notice)
    {
        _notice = notice;
        _lastStatus = null;
        UpdateStatus(0, 0);
    }

    public void UpdateDocumentStatus()
    {
        if (!_ui.EditOf(SourceFieldId, out var edit))
        {
            UpdateStatus(0, 0);
            return;
        }

        var byteOffset = checked((int)Math.Min(edit.Cursor, (nuint)edit.Value.Len));
        var characterOffset = Encoding.UTF8.GetCharCount(edit.Value.Span[..byteOffset]);
        var (line, column) = _document.PositionAt(characterOffset);
        UpdateStatus(line, column);
    }

    private void UpdateStatus(int line, int column)
    {
        var state = _document.IsModified ? "Modified" : _savedStatus;
        var status = $"{_document.Path}    Ln {line}, Col {column}    {_document.LineCount} lines    {state}";
        if (!string.IsNullOrWhiteSpace(_notice)) status += $"    {_notice}";
        if (string.Equals(status, _lastStatus, StringComparison.Ordinal)) return;
        _lastStatus = status;
        _statusText = Encoding.UTF8.GetBytes(status);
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
            if (view._ui.TextChanged(SourceFieldId) && view._ui.TextValueOf(SourceFieldId, out var value))
            {
                var text = value.ToString();
                if (view._document.ReplaceText(text)) view._shownText = text;
            }
            view.UpdateDocumentStatus();
            view._renderer.Draw(commands, target, 0);
        }

        public void Dispose() => view._renderer.Dispose();
    }
}
