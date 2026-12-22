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

public sealed unsafe partial class EditorView : IDisposable
{
    private static readonly byte[] SourceFieldId = "source"u8.ToArray();
    private readonly Ui _ui = new();
    private readonly InterfaceRenderer _renderer;
    private readonly GCHandle _fontHandle;
    private readonly GraphicsDevice _graphics;
    private readonly Layer _layer;
    private readonly Fluxion.Rhi.Texture[] _icons;
    private readonly string _savedStatus = "Saved";
    private EditorDocument _document;
    private byte[] _statusText = [];
    private string? _shownText;
    private byte[] _shownBytes = [];
    private bool _frameOpen;
    private bool _saveRequested;
    private bool _openRequested;
    private StatusSnapshot? _lastStatus;
    private string? _notice;
    private string? _workspaceStatus;
    private ushort? _fontSizeOverride;

    public EditorView(GraphicsDevice graphics, FontFace font, EditorDocument document, string themePath)
    {
        _graphics = graphics;
        _document = document;
        _renderer = new InterfaceRenderer(graphics, font);
        _icons = LoadIcons();
        _renderer.Batcher.SetTextures(_icons.Select(texture => texture.Bits).ToArray());
        _layer = new Layer(this);
        _fontHandle = GCHandle.Alloc(font);
        _ui.SetMeasurer(&MeasureUnmanaged, &LineHeightUnmanaged, (void*)GCHandle.ToIntPtr(_fontHandle));

        ApplyTheme(File.ReadAllText(themePath));

        _ui.SetFocus(SourceFieldId);
        _graphics.AddLayer(_layer);
        UpdateStatus(0, 0);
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
    public EditorDocument Document => _document;
    public ushort FontSize => _fontSizeOverride ?? _ui.Sizes.FontSize;

    public bool WantsKeyboard => _ui.WantsKeyboard();
    public bool SourceFocused => _ui.IsFocused(SourceFieldId);
    public int CaretOffset => _ui.EditOf(SourceFieldId, out var edit) ? TextOffset(edit.Value.Span, edit.Cursor) : 0;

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
            TextColor = _ui.Ink((byte)Inks.Text),
            CursorColor = _ui.Ink((byte)Inks.Text),
            SelectionColor = _ui.Ink((byte)Inks.Selected),
        });
        if (_shownText is not null) return false;

        SetSourceText();
        return true;
    }

    private void SetSourceText()
    {
        if (!ReferenceEquals(_shownText, _document.Text)) ClearClassifications();
        _shownText = _document.Text;
        _shownBytes = Encoding.UTF8.GetBytes(_shownText);
        _ui.SetTextValue(SourceFieldId, _shownBytes);
        if (SourceFocused)
        {
            var buffer = _document.Buffer;
            _ui.ReplaceFocusedText(_shownBytes, (nuint)Encoding.UTF8.GetByteCount(_shownText.AsSpan(0, buffer.Anchor)),
                (nuint)Encoding.UTF8.GetByteCount(_shownText.AsSpan(0, buffer.Caret)));
        }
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

    public bool SynchronizeText(bool typed = false)
    {
        if (_shownText is null || !_ui.EditOf(SourceFieldId, out var edit)) return false;
        var bytes = edit.Value.Span;
        if (bytes.SequenceEqual(_shownBytes)) return false;

        var caret = TextOffset(bytes, edit.Cursor);
        var anchor = edit.Anchor == nuint.MaxValue ? caret : TextOffset(bytes, edit.Anchor);
        var updated = Encoding.UTF8.GetString(bytes);
        var changed = _document.ApplyViewEdit(updated, anchor, caret, typed);
        if (changed) ClearClassifications();
        _shownText = _document.Text;
        if (string.Equals(updated, _shownText, StringComparison.Ordinal)) _shownBytes = bytes.ToArray();
        else SetSourceText();
        return changed;
    }

    public void CaptureSelection()
    {
        if (!SourceFocused || !_ui.EditOf(SourceFieldId, out var edit)) return;
        var caret = TextOffset(edit.Value.Span, edit.Cursor);
        var anchor = edit.Anchor == nuint.MaxValue ? caret : TextOffset(edit.Value.Span, edit.Anchor);
        if (anchor != _document.Buffer.Anchor || caret != _document.Buffer.Caret)
            _document.Buffer.Select(anchor, caret);
    }

    public void StepHistory(bool undo)
    {
        SynchronizeText();
        if (undo ? _document.Undo() : _document.Redo()) SetSourceText();
    }

    public void ReplaceRange(int start, int length, string replacement)
    {
        CaptureSelection();
        var text = _document.Text;
        if (start < 0 || length < 0 || start > text.Length - length) return;
        var updated = string.Concat(text.AsSpan(0, start), replacement, text.AsSpan(start + length));
        var caret = start + replacement.Length;
        if (_document.ApplyViewEdit(updated, caret, caret, typed: false)) SetSourceText();
    }

    public void GoTo(int line, int column)
    {
        var offset = _document.OffsetAt(line, column);
        _document.Buffer.Select(offset, offset);
        _ui.SetFocus(SourceFieldId);
        if (_ui.TextValueOf(SourceFieldId, out _)) SetSourceText();
    }

    private static int TextOffset(ReadOnlySpan<byte> bytes, nuint offset) =>
        Encoding.UTF8.GetCharCount(bytes[..checked((int)Math.Min(offset, (nuint)bytes.Length))]);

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
        _ui.SetFocus(SourceFieldId);
        if (_ui.TextValueOf(SourceFieldId, out _)) SetSourceText();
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
        var snapshot = new StatusSnapshot(_document, line, column, _document.LineCount, _document.IsModified, _workspaceStatus, _notice);
        if (_lastStatus == snapshot) return;
        _lastStatus = snapshot;
        var state = _document.IsReadOnly ? "Generated · Read only" : snapshot.Modified ? "Modified" : _savedStatus;
        var workspace = string.IsNullOrWhiteSpace(_workspaceStatus) ? string.Empty : $"{_workspaceStatus}    ";
        var status = $"{workspace}{_document.Path}    Ln {line}, Col {column}    {_document.LineCount} lines    {state}";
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
            if (view._ui.TextChanged(SourceFieldId)) view.SynchronizeText();
            view.UpdateDocumentStatus();
            view._renderer.Draw(view.ColorSourceCommands(commands), target, 0);
        }

        public void Dispose() => view._renderer.Dispose();
    }
}
