// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Globalization;
using System.Numerics;
using Fluxion.Code.EditorCore.Commands;
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Code.RendererCore.EditorView;
using Fluxion.Platform;
using Fluxion.RendererCore.UI;
using UiColor = Fluxion.RendererCore.UI.Color;

namespace Fluxion.Code.Workbench.Shell;

/// <summary>How the code is shown: what its settings say, alone in the window, scrolled by the middle button, and with its colours to be picked.</summary>
public sealed partial class Workbench
{
    private const string WrapSetting = "editor.wordWrap", WhitespaceSetting = "editor.whitespace", MapSetting = "editor.codeMap", HeadersSetting = "editor.headerLines";
    private const string ColorPopup = "color-popup", ColorPicker = "color-picker";

    /// <summary>What a switch of several choices goes back to: the one that was set before it.</summary>
    private readonly Dictionary<string, string> _formerChoices = new() { [WrapSetting] = nameof(LineWrapping.Window), [WhitespaceSetting] = nameof(WhitespaceShown.Selection) };

    private int _formerHeaders;
    private bool _isZen;
    private CodeView? _gliding;
    private PickedColor? _picked;

    private bool IsZen => _isZen && IsEditorShown;

    private void AddLookCommands()
    {
        AddChoice("view.wordWrap", WrapSetting, nameof(LineWrapping.Never), restsAt: true);
        AddChoice("view.whitespace", WhitespaceSetting, nameof(WhitespaceShown.Always), restsAt: false);
        _commands.Add("view.codeMap", () => _settings.Set(MapSetting, !_settings.IsOn(MapSetting)), isOn: () => _settings.IsOn(MapSetting));
        _commands.Add("view.headers", () =>
        {
            var lines = _settings.Number(HeadersSetting);
            if (lines == 0 && _formerHeaders == 0) _settings.Reset(HeadersSetting);
            else _settings.Set(HeadersSetting, lines == 0 ? _formerHeaders : 0);
            _formerHeaders = lines;
        }, isOn: () => _settings.Number(HeadersSetting) > 0);
        _commands.Add("view.zen", () => SetZen(!_isZen), () => IsEditorShown, () => IsZen);
        _commands.Add("code.foldDefinitions", () => _editor.Code.FoldBodies(), () => IsEditorShown && ActiveTab!.Compared is null);

        // Goes between one choice and the other one that was set last.
        void AddChoice(string command, string setting, string choice, bool restsAt)
        {
            _commands.Add(command, () =>
            {
                var now = _settings.Text(setting);
                _settings.Set(setting, (Is(choice) ? _formerChoices[setting] : choice).ToLowerInvariant());
                if (!string.Equals(now, choice, StringComparison.OrdinalIgnoreCase)) _formerChoices[setting] = now;
            }, isOn: () => Is(choice) != restsAt);

            bool Is(string value) => string.Equals(_settings.Text(setting), value, StringComparison.OrdinalIgnoreCase);
        }
    }

    // ---- What the settings say

    private CodeViewOptions ReadViewOptions() => _editor.Code.Options with
    {
        OpenIcon = _data.LetterOf("chevronDown"),
        FoldedIcon = _data.LetterOf("chevronRight"),
        FontSize = (ushort)_settings.Number("editor.fontSize"),
        ShowLineNumbers = _settings.IsOn("editor.lineNumbers"),
        ShowIndentGuides = _settings.IsOn("editor.indentGuides"),
        ShowCurrentLine = _settings.IsOn("editor.currentLine"),
        WheelLines = _settings.Number("editor.wheelLines"),
        Wrapping = Enum.Parse<LineWrapping>(_settings.Text(WrapSetting), ignoreCase: true),
        WrapColumn = _settings.Number("editor.wrapColumn"),
        Whitespace = Enum.Parse<WhitespaceShown>(_settings.Text(WhitespaceSetting), ignoreCase: true),
        Rulers = ReadColumns(_settings.Text("editor.rulers")),
        ShowFileRuler = _settings.IsOn("editor.fileRuler"),
        HeaderLines = _settings.Number(HeadersSetting),
        ColorBrackets = _settings.IsOn("editor.bracketColors"),
        ShowBracketLine = _settings.IsOn("editor.bracketLine"),
        ShowColors = _settings.IsOn("editor.colors"),
        ShowMap = _settings.IsOn(MapSetting) && !_isZen,
        ReaderSpacing = _settings.IsOn("editor.readerMode") ? _metrics.ReaderSpacing : null,
    };

    private void ApplyViewOptions()
    {
        var options = ReadViewOptions();
        foreach (var view in _editor.CodeViews) view.Options = options;
        _redrawRequested = true;
    }

    /// <summary>The numbers in a text, whatever is between them.</summary>
    private static int[] ReadColumns(string text) =>
    [
        .. text.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries)
            .Select(static column => int.TryParse(column, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0)
            .Where(static column => column > 0).Distinct(),
    ];

    /// <summary>Has each view go by the rules of the file in it.</summary>
    private void ApplyEditingRules()
    {
        _editor.Code.Rules = _editor.Compared.Rules = RulesOf(ActiveTab);
        if (_otherTab is not null) OtherSide.Rules = RulesOf(_otherTab);
    }

    private EditingRules RulesOf(DocumentTab? tab)
    {
        var usual = new FileIndentation(_settings.IsOn("editor.useTabs"), _settings.Number("editor.tabSize"));
        var known = tab is null ? usual : tab.Indentation.Or(_settings.IsOn("editor.fileIndentation") ? tab.Document.Style.Indentation : default).Or(usual);
        return new EditingRules
        {
            UsesTabs = known.UsesTabs!.Value,
            IndentationWidth = known.Width ?? usual.Width!.Value,
            KeepIndentation = _settings.IsOn("editing.keepIndentation"),
            ClosePairs = _settings.IsOn("editing.closePairs"),
            StopsInNames = _settings.IsOn("editing.stopInNames"),
            LongestLine = tab?.Document.Style.LongestLine,
            Language = tab?.Language,
        };
    }

    // ---- Alone in the window

    private void SetZen(bool isOn)
    {
        if (_isZen == isOn) return;
        _isZen = isOn;
        ApplyViewOptions();
        if (isOn) FocusEditor();
    }

    /// <summary>Brings the rest of the window back, because a part of it was asked for.</summary>
    /// <returns>Whether it was away, so that the part shows from now on.</returns>
    private bool LeaveZen()
    {
        var was = IsZen;
        SetZen(false);
        return was;
    }

    /// <summary>The code in the middle of the window, and nothing beside it.</summary>
    private void DrawZen(Ui ui)
    {
        var sides = ActiveTab!.Compared is null && _otherTab is null ? 1 : 2;
        ui.Open(new Declaration { Width = Sizing.Grow(), Height = Sizing.Grow(), AlignX = AlignX.CenterX, BackgroundColor = ui.Ink(Inks.Panel) });
        ui.Open(new Declaration { Width = Sizing.Fixed(Math.Min(_metrics.ZenWidth * sides, _width)), Height = Sizing.Grow(), Direction = Direction.TopToBottom });
        DrawEditor(ui, ActiveTab);
        ui.Close();
        ui.Close();
    }

    // ---- Scrolling by the middle button

    private void StartGliding(CodeView view, float x, float y)
    {
        ActivatePressed(view);
        _gliding = view;
        view.StartGlide(x, y);
    }

    /// <returns>Whether the text was moving.</returns>
    private bool EndGliding()
    {
        var wasGliding = _gliding is { IsGliding: true };
        _gliding?.EndGlide();
        _gliding = null;
        return wasGliding;
    }

    // ---- Picking a colour

    /// <summary>A colour in the code while another is picked for it. That is written once it is let go of, as one step to undo.</summary>
    private sealed class PickedColor(EditorDocument document, CodeColor color)
    {
        public EditorDocument Document { get; } = document;
        public CodeColor Color { get; set; } = color;
        /// <summary>The text it was found in. After any other edit it may be elsewhere.</summary>
        public long State { get; set; } = document.Buffer.State;
        public PickerState Picker = Ui.PickerStateOf(new UiColor { R = color.Color.X, G = color.Color.Y, B = color.Color.Z, A = color.Color.W });
        public bool HasChanged { get; set; }
        /// <summary>Whether what is typed in one of its fields is all of it.</summary>
        public bool IsSubmitted { get; set; }
    }

    /// <summary>Opens the picker where the square of a colour was pressed.</summary>
    private bool PressColor(CodeView view, float x, float y)
    {
        if (view.Document.IsReadOnly || view.ColorAt(x, y) is not { } color) return false;
        ActivatePressed(view);
        _picked = new PickedColor(view.Document, color);
        return true;
    }

    private void ClosePicker(bool keeps)
    {
        if (keeps) WritePicked();
        _picked = null;
    }

    private void WritePicked()
    {
        if (_picked is not { HasChanged: true } picked || !IsFound(picked)) return;
        var color = Ui.PickerColor(picked.Picker);
        picked.HasChanged = picked.IsSubmitted = false;
        if (_editor.Code.WriteColor(picked.Color, new Vector4(color.R, color.G, color.B, color.A)) is not { } written) return;
        (picked.Color, picked.State) = (written, picked.Document.Buffer.State);
        TextEdited();
    }

    private bool IsFound(PickedColor picked) => IsEditorShown && _editor.Document == picked.Document && picked.Document.Buffer.State == picked.State;

    private void DrawColorPopup(Ui ui)
    {
        if (_picked is not { } picked) return;
        if (!IsFound(picked))
        {
            _picked = null;
            return;
        }

        var id = _text[ColorPopup];
        var (x, y) = _editor.Code.PointAt(picked.Color.Start);
        var below = y + _editor.Code.CaretBox.Height;
        // Above the line where there is no room below it.
        if (ui.BoxOf(id, out var last) && below + last.Height > _height * _scale) below = y - last.Height;
        var floating = new Floating { Attach = Attach.Root, Offset = new Vector2(x, below) / _scale, KeepOnScreen = true, ZIndex = Layer.Popup };
        BeginFloating(ui, id, ref floating, Sizing.Fit());
        picked.HasChanged |= ui.Picker(ref picked.Picker, new PickerOptions
        {
            Id = Str.Of(_text[ColorPicker]), Size = _metrics.PickerSize, Alpha = picked.Color.HasAlpha,
            SquareName = Str.Of(_text[Word("color.square")]), WheelName = Str.Of(_text[Word("color.wheel")]),
            Style = new PickerStyle
            {
                FontSize = (ushort)ui.Sizes.SmallerSize, Text = ui.Ink(Inks.Text), Dim = ui.Ink(Inks.DimText), Field = ui.Ink(Inks.Field), Border = ui.Ink(Inks.Border),
                Accent = ui.Ink(Inks.Accent), Checker = ui.Ink(Inks.DisabledText), Radius = ui.Sizes.Tight,
            },
        });
        ui.Close();
        if (picked is { HasChanged: true, Picker.Held: 0 } && (picked.IsSubmitted || !ui.FocusedEdit(out _))) Later(WritePicked);
    }
}
