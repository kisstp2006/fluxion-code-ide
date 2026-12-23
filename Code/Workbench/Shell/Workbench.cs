// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Collections.Concurrent;
using System.Diagnostics;
using Fluxion.Code.EditorCore.Commands;
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Code.RendererCore.EditorView;
using Fluxion.Code.Workbench.Clipboard;
using Fluxion.Code.Workbench.Commands;
using Fluxion.Code.Workbench.Configuration;
using Fluxion.Code.Workbench.Output;
using Fluxion.Code.Workbench.Workspace;
using Fluxion.Core.Graphics;
using Fluxion.Platform;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

public sealed record WorkbenchOptions
{
    /// <summary>The folder to open, or null to start without one.</summary>
    public string? WorkspaceRoot { get; init; }
    public string? WorkspaceProject { get; init; }
    public ToolingPaths? Tooling { get; init; }
    public Session Session { get; init; } = new();
    public WorkspaceLimits FileLimits { get; init; } = new();
    public TextSearchLimits SearchLimits { get; init; } = new();
    /// <summary>What the interface is drawn at in place of the window's own scale.</summary>
    public float? Scale { get; init; }
    /// <summary>What stands in for the system's clipboard.</summary>
    public IClipboard? Clipboard { get; init; }
}

/// <summary>
/// The window's shell. What stands where, its words, colours, keys and sizes are <see cref="WorkbenchData"/>; what it
/// can do is the <see cref="CommandTable"/>. The parts here draw the one and run the other.
/// </summary>
public sealed partial class Workbench : IDisposable
{
    private const float LongestStep = 1 / 30f;
    private readonly Context _context;
    private readonly Window _window;
    private readonly GraphicsDevice _graphics;
    private readonly EditorView _editor;
    private readonly WorkbenchData _data;
    private readonly WorkbenchLayout _layout;
    private readonly LayoutMetrics _metrics;
    private readonly Settings _settings;
    private readonly WorkbenchOptions _options;
    private readonly IClipboard _clipboard;
    private readonly CopyHistory _copied = new();
    private readonly CommandTable _commands = new();
    private readonly Action<Ui> _draw;
    private readonly WorkbenchOutput _output = new();
    private readonly ConcurrentQueue<Action> _posted = new();
    private readonly Queue<Action> _afterFrame = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly TextCache _text = new();
    private readonly Dictionary<string, ushort> _icons = [];
    private Keymap _keymap;
    private Locale _locale;
    private Theme _theme;
    private Session _session;
    private float _width;
    private float _height;
    private float _scale = 1;
    private byte? _cursor;
    private bool _redrawRequested = true;
    private bool _isAnimating;
    private bool _leftButtonDown;
    private TimeSpan _previousFrame;

    public Workbench(Context context, Window window, GraphicsDevice graphics, EditorView editor, WorkbenchData data,
        WorkbenchOptions? options = null)
    {
        _context = context;
        _window = window;
        _graphics = graphics;
        _editor = editor;
        _data = data;
        _layout = data.Layout;
        _metrics = data.Layout.Metrics;
        _menuPart = _layout.MenuBar[0];
        _menuTitles = _layout.MenuBar.ToDictionary(menu => menu.Id, menu => $"menu.{menu.Id}");
        _options = options ?? new WorkbenchOptions();
        _clipboard = _options.Clipboard ?? new SystemClipboard(context, (nint)window.NativeHandle);
        _session = _options.Session;
        _draw = Draw;
        _settings = new Settings(data.Settings, data.UserFile(Settings.FileName));
        _macros = MacroList.Load(data.UserFile(MacroList.FileName));
        _keymap = new Keymap(data, _macros.Keys);
        _theme = data.Themes.Values.First();
        _locale = data.Locales.Values.First();
        AddCommands();
        SetIcons();
        foreach (var view in _editor.CodeViews) view.SetSyntax(data.Syntax);
        ApplySettings();
        _settings.Changed += _ => ApplySettings();
        TellProblems();

        RestoreLayout();
        if (_options.WorkspaceRoot is { } root) OpenWorkspace(root, _options.WorkspaceProject);
        if (_editor.Document.Path.Length > 0) AddTab(_editor.Document);
        UpdateTitle();
    }

    /// <param name="started">Called once, when the window shows its first picture.</param>
    public void Run(Action? started = null)
    {
        // Work in the background may take every processor: the window still answers.
        Thread.CurrentThread.Priority = ThreadPriority.AboveNormal;
        var (x, y) = _context.CursorPos;
        _editor.Interface.SetPointer((float)x, (float)y, _leftButtonDown = _context.MouseDown(MouseButton.Left));
        RestoreFiles();
        DrawPendingFrame();
        _window.Show();
        started?.Invoke();
        try
        {
            while (!_window.ShouldClose) Turn();
        }
        finally
        {
            SaveSession();
            _stop.Cancel();
        }
    }

    /// <summary>One turn of the window's loop: a frame where one is due, and then what the system has said since.</summary>
    internal void Turn()
    {
        DrawPendingFrame();
        // The system is heard while something moves too: a window that only draws does not answer.
        if (_redrawRequested) _context.Pump();
        else
        {
            var blink = _window.IsFocused && !_window.IsIconified && TakesText ? _context.CaretBlinkTimeMs : 0;
            _editor.CaretBlink = TimeSpan.FromMilliseconds(blink);
            _editor.CaretEnabled = _window.IsFocused;
            _context.PumpWait(blink > 0 ? (int)Math.Min(blink, int.MaxValue) : -1);
            if (blink > 0) _redrawRequested = true;
        }

        while (_context.Poll(out var happened)) Handle(happened);
    }

    internal void DrawPendingFrame()
    {
        while (_posted.TryDequeue(out var action)) action();
        DrainBuildEvents();
        if (_problemsAreOld) UpdateProblems();
        if (_redrawRequested && _window.IsIconified) _redrawRequested = false;
        if (!_redrawRequested) return;
        _redrawRequested = false;

        // After a rest the first step is a short one: motion starts, and does not end at once.
        var now = _clock.Elapsed;
        var seconds = (float)(now - _previousFrame).TotalSeconds;
        _previousFrame = now;
        if (!_isAnimating) seconds = Math.Min(seconds, LongestStep);
        _scale = _options.Scale ?? _window.ContentScale.X;
        if (!float.IsFinite(_scale) || _scale <= 0) throw new InvalidOperationException("The window reported an invalid content scale.");

        var (width, height) = _window.FramebufferSize;
        _width = width / _scale;
        _height = height / _scale;
        _text.Trim();
        _editor.BuildFrame(width, height, _scale, seconds, _draw);
        _graphics.DrawFrame();

        var ui = _editor.Interface;
        _isAnimating = ui.Animating();
        if (_isAnimating || _editor.NeedsFrame) _redrawRequested = true;
        var pointer = ui.PointerState();
        if (pointer.State is PointerState.PressedThisFrame or PointerState.ReleasedThisFrame)
            ui.SetPointer(pointer.Position.X, pointer.Position.Y, _leftButtonDown);
        ApplyFills();
        ReadFields();
        while (_afterFrame.TryDequeue(out var action))
        {
            action();
            _redrawRequested = true;
        }

        if (!_leftButtonDown && !ui.WantsKeyboard() && _dialog is null) FocusEditor();
        QueueAnalysis();
        UpdateWindowTextState();
    }

    private void Draw(Ui ui)
    {
        ui.Open(new Declaration
        {
            Width = Sizing.Grow(), Height = Sizing.Grow(), Direction = Direction.TopToBottom, BackgroundColor = ui.Ink(Inks.Window),
        });
        DrawToolbar(ui);
        ui.Open(new Declaration { Width = Sizing.Grow(), Height = Sizing.Grow(), Padding = new Padding { Right = _metrics.Gap } });
        DrawActivityBar(ui);
        if (_sideBarShown) DrawSideBar(ui);
        DrawEditorsAndPanel(ui);
        ui.Close();
        DrawStatusBar(ui);
        ui.Close();

        DrawMenus(ui);
        DrawQuickPick(ui);
        DrawLanguagePopup(ui);
        DrawDialog(ui);
        ui.Toasts();
    }

    /// <summary>Runs on the window's thread before its next frame, and has one drawn.</summary>
    private void Post(Action action)
    {
        if (_stop.IsCancellationRequested) return;
        _posted.Enqueue(() =>
        {
            action();
            _redrawRequested = true;
        });
        lock (_wakeGate)
            if (!_disposed) _context.Post();
    }

    /// <summary>Runs once the frame being drawn is done: what a click does may change what the frame shows.</summary>
    private void Later(Action action) => _afterFrame.Enqueue(action);

    /// <summary>Has another frame drawn after the one that is due.</summary>
    internal void KeepMoving() => Later(static () => { });

    /// <summary>Runs work away from the window's thread, and what comes of it on the window's.</summary>
    private void InBackground<T>(Func<T> work, Action<T> done, Action<Exception>? failed = null, CancellationToken stop = default) => Task.Run(() =>
    {
        try
        {
            var result = work();
            Post(() => { if (!stop.IsCancellationRequested) done(result); });
        }
        catch (OperationCanceledException)
        {
            // Nobody waits for it any more.
        }
        catch (Exception error)
        {
            Post(() => { if (failed is not null) failed(error); else Notify(Tones.Bad, "note.failed", error.Message); });
        }
    }, CancellationToken.None);

    /// <summary>The same for work that waits, for a program or for the language service.</summary>
    private void Await<T>(Func<CancellationToken, Task<T>> work, Action<T> done, Action<Exception> failed, CancellationToken stop) => Task.Run(async () =>
    {
        try
        {
            var result = await work(stop).ConfigureAwait(false);
            Post(() => { if (!stop.IsCancellationRequested) done(result); });
        }
        catch (Exception error)
        {
            Post(() => { if (!stop.IsCancellationRequested) failed(error); });
        }
    }, CancellationToken.None);

    private void Log(string word, params ReadOnlySpan<object?> values) => _output.Add(_locale.Format(word, values));

    /// <summary>Says something in a corner of the window for a while, and keeps it in the output.</summary>
    private void Notify(int tone, string word, params ReadOnlySpan<object?> values)
    {
        var message = _locale.Format(word, values);
        _output.Add(message);
        _editor.Interface.Toast(_text[message], (byte)tone, 0);
        _redrawRequested = true;
    }

    private void SetIcons()
    {
        var kit = new Dictionary<string, int>
        {
            ["check"] = Icon.Check, ["chevronDown"] = Icon.ChevronDown, ["chevronRight"] = Icon.ChevronRight, ["chevronUp"] = Icon.ChevronUp,
            ["chevronLeft"] = Icon.ChevronLeft, ["close"] = Icon.Close, ["plus"] = Icon.Plus, ["minus"] = Icon.Minus, ["search"] = Icon.Search,
            ["info"] = Icon.Info, ["dot"] = Icon.Dot, ["warning"] = Icon.Warning, ["error"] = Icon.Error, ["menu"] = Icon.Menu, ["more"] = Icon.More,
        };
        foreach (var (name, code) in _data.Icons.Kit) Set(name, kit[name], code);
        var next = Icon.Count;
        foreach (var (name, code) in _data.Icons.Own) Set(name, next++, code);

        void Set(string name, int slot, string code)
        {
            _icons[name] = (ushort)slot;
            _editor.Interface.SetIcon((ushort)slot, _text[char.ConvertFromUtf32(Convert.ToInt32(code, 16))]);
        }
    }

    private void ApplySettings()
    {
        _theme = _data.Theme(_settings);
        var locale = _data.Locale(_settings);
        if (locale != _locale)
        {
            _locale = locale;
            BuildSolutionTree();
        }

        ShowTheme(_theme);
        _editor.Interface.SetPace(_settings.IsOn("appearance.motion") ? 1 : 0);
        var options = _editor.Code.Options with
        {
            OpenIcon = IconText("chevronDown"),
            FoldedIcon = IconText("chevronRight"),
            FontSize = (ushort)_settings.Number("editor.fontSize"),
            ShowLineNumbers = _settings.IsOn("editor.lineNumbers"),
            ShowIndentGuides = _settings.IsOn("editor.indentGuides"),
            ShowCurrentLine = _settings.IsOn("editor.currentLine"),
            WheelLines = _settings.Number("editor.wheelLines"),
        };
        foreach (var view in _editor.CodeViews) view.Options = options;
        _editor.Terminal.Options = _editor.Terminal.Options with { FontSize = (ushort)_settings.Number("terminal.fontSize"), WheelLines = _settings.Number("editor.wheelLines") };
        ApplyEditingRules();
        ApplyWorkspaceSettings();
        ForgetLabels();
        UpdateTitle();
        _redrawRequested = true;
    }

    private void ShowTheme(Theme theme)
    {
        _editor.ApplyTheme($"{theme.InterfaceText}metrics.font_size = {_settings.Number("appearance.fontSize")}\n");
        foreach (var view in _editor.CodeViews) view.SetColors(theme.CodeColors);
        _editor.Terminal.SetColors(theme.CodeColors);
        _redrawRequested = true;
    }

    private string IconText(string name) => char.ConvertFromUtf32(Convert.ToInt32(_data.Icons.Kit[name], 16));

    private void ApplyEditingRules()
    {
        var usual = new FileIndentation(_settings.IsOn("editor.useTabs"), _settings.Number("editor.tabSize"));
        var known = ActiveTab is not { } tab ? usual : tab.Indentation.Or(_settings.IsOn("editor.fileIndentation") ? tab.Document.Indentation : default).Or(usual);
        _editor.Code.Rules = _editor.Compared.Rules = new EditingRules
        {
            UsesTabs = known.UsesTabs!.Value,
            IndentationWidth = known.Width ?? usual.Width!.Value,
            KeepIndentation = _settings.IsOn("editing.keepIndentation"),
            ClosePairs = _settings.IsOn("editing.closePairs"),
            StopsInNames = _settings.IsOn("editing.stopInNames"),
            Language = ActiveTab?.Language,
        };
    }

    private void TellProblems()
    {
        if (_settings.Problem is { } settings) Notify(Tones.Warning, "note.settingsBroken", Settings.FileName, settings);
        if (_keymap.Problem is { } keys) Notify(Tones.Warning, "note.settingsBroken", Keymap.FileName, keys);
        foreach (var unknown in _keymap.Unknown.Concat(_keymap.CommandIds.Where(id => id.Length > 0 && _commands.Find(id) is null)).Distinct())
            Notify(Tones.Warning, "note.keymapUnknown", unknown);
        if (_macros.Problem is { } macros) Notify(Tones.Warning, "note.settingsBroken", MacroList.FileName, macros);
        foreach (var unknown in _macros.All.SelectMany(static macro => macro.Steps).Select(static step => step.Run).OfType<string>().Where(id => !MacroRecorder.CanHave(id) || _commands.Find(id) is null).Distinct())
            Notify(Tones.Warning, "note.macroUnknown", unknown);
    }

    private void UpdateTitle()
    {
        var name = ActiveTab?.Name ?? (_tree is null ? null : _workspaceName);
        _window.Title = name is null ? _locale["app.title"] : _locale.Format("app.windowTitle", name);
    }

    public void Dispose()
    {
        _stop.Cancel();
        lock (_wakeGate) _disposed = true;
        _watcher?.Dispose();
        _gitWatcher?.Dispose();
        DisposeTooling();
        foreach (var terminal in _terminals) terminal.Session.Dispose();
        _stop.Dispose();
    }
}
