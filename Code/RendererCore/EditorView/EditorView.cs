// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Globalization;
using System.Text;
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Code.EditorCore.Text;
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
    private string? _workspaceStatus;
    private ushort? _fontSizeOverride;

    public EditorView(GraphicsDevice graphics, FontFace font, EditorDocument document, string themePath)
    {
        _graphics = graphics;
        _document = document;
        _renderer = new InterfaceRenderer(graphics, font);
        _layer = new Layer(this);
        _fontHandle = GCHandle.Alloc(font);
        _ui.SetMeasurer(&MeasureUnmanaged, &LineHeightUnmanaged, (void*)GCHandle.ToIntPtr(_fontHandle));

        ApplyTheme(File.ReadAllText(themePath));

        _ui.SetFocus(SourceFieldId);
        _graphics.AddLayer(_layer);
        UpdateStatus(0, 0);
    }

    public Ui Interface => _ui;
    public EditorDocument Document => _document;
    public ushort FontSize => _fontSizeOverride ?? _ui.Sizes.FontSize;

    public bool WantsKeyboard => _ui.WantsKeyboard();

    public void BuildFrame(uint width, uint height, float scale, float seconds, Action<Ui> drawWorkbench)
    {
        if (_document.Text != _shownText && _ui.TextValueOf(SourceFieldId, out _))
            SetSourceText();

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
        _ui.Text(_statusText);
        _ui.Close();
        _frameOpen = true;
    }

    public bool DrawEditorInput()
    {
        _ui.TextInput(new Declaration
        {
            Id = Str.Of(SourceFieldId),
            Width = Sizing.Grow(),
            Height = Sizing.Grow(),
            BackgroundColor = _ui.Ink((byte)Inks.Field),
        }, new Field
        {
            Multiline = true,
            FontSize = FontSize,
            LineHeight = 0,
        });
        if (_shownText is not null) return false;

        SetSourceText();
        return true;
    }

    private void SetSourceText()
    {
        _ui.SetTextValue(SourceFieldId, Encoding.UTF8.GetBytes(_document.Text));
        _shownText = _document.Text;
    }

    public bool InsertIndent(int indentationWidth)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(indentationWidth);
        if (!_ui.EditOf(SourceFieldId, out var edit)) return false;

        var value = edit.Value.Span;
        var cursor = checked((int)Math.Min(edit.Cursor, (nuint)value.Length));
        var lineStart = value[..cursor].LastIndexOf((byte)'\n') + 1;
        var column = StringInfo.ParseCombiningCharacters(Encoding.UTF8.GetString(value[lineStart..cursor])).Length;
        var spaces = EditorIndentation.SpacesToNextStop(column, indentationWidth);
        var indentation = Encoding.UTF8.GetBytes(new string(' ', spaces));
        fixed (byte* bytes = indentation)
            _ui.TextAction(new EditAction { Kind = EditKind.Paste, Text = new Str(bytes, (nuint)indentation.Length) });
        return true;
    }

    public bool RemoveIndent(int indentationWidth)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(indentationWidth);
        if (!_ui.EditOf(SourceFieldId, out var edit)) return false;

        var value = edit.Value.Span;
        var cursor = checked((int)Math.Min(edit.Cursor, (nuint)value.Length));
        var lineStart = value[..cursor].LastIndexOf((byte)'\n') + 1;
        var lineEnd = value[lineStart..].IndexOf((byte)'\n');
        if (lineEnd < 0) lineEnd = value.Length;
        else lineEnd += lineStart;

        var indentEnd = lineStart;
        while (indentEnd < lineEnd && value[indentEnd] is (byte)' ' or (byte)'\t') indentEnd++;
        if (indentEnd == lineStart) return false;

        var removedBytes = EditorIndentation.LeadingCharactersToRemove(value[lineStart..indentEnd], indentationWidth);
        var columnBeforeCursor = StringInfo.ParseCombiningCharacters(Encoding.UTF8.GetString(value[lineStart..cursor])).Length;
        var columnAfterRemoval = Math.Max(0, columnBeforeCursor - removedBytes);
        _ui.TextAction(new EditAction { Kind = EditKind.Move, To = MoveTo.Start });
        for (var index = 0; index < removedBytes; index++)
            _ui.TextAction(new EditAction { Kind = EditKind.Delete });
        for (var index = 0; index < columnAfterRemoval; index++)
            _ui.TextAction(new EditAction { Kind = EditKind.Move, To = MoveTo.Right });
        return true;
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

    public bool SynchronizeText()
    {
        if (_shownText is null || !_ui.TextValueOf(SourceFieldId, out var value)) return false;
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
        if (_ui.TextValueOf(SourceFieldId, out _)) SetSourceText();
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
        var workspace = string.IsNullOrWhiteSpace(_workspaceStatus) ? string.Empty : $"{_workspaceStatus}    ";
        var status = $"{workspace}{_document.Path}    Ln {line}, Col {column}    {_document.LineCount} lines    {state}";
        if (!string.IsNullOrWhiteSpace(_notice)) status += $"    {_notice}";
        if (string.Equals(status, _lastStatus, StringComparison.Ordinal)) return;
        _lastStatus = status;
        _statusText = Encoding.UTF8.GetBytes(status);
    }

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
