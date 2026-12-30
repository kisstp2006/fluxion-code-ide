// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.RendererCore.EditorView;
using Fluxion.Code.Workbench.Configuration;
using Fluxion.Core.Graphics;
using Fluxion.Platform;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

/// <summary>The program's windows: the main one with everything in it, and others with nothing but editors.</summary>
public sealed partial class Workbench
{
    private readonly List<EditorWindow> _windows = [];
    private readonly EditorWindow _main;
    /// <summary>The window that is typed in.</summary>
    private EditorWindow _typed;
    /// <summary>The window that is being drawn, or that something happened in. Between those it is the one typed in.</summary>
    private EditorWindow _here;
    // What is asked for all the time of that window.
    private EditorView _editor;
    private Window _window;
    private float _width, _height, _scale = 1;

    private sealed class EditorWindow
    {
        public EditorWindow(Window window, GraphicsDevice graphics, EditorView view)
        {
            (Window, Graphics, View, Frame) = (window, graphics, view, WindowFrame.Of(window));
            Side = new EditorSide(this, EditorSide.First, view.Code);
            Grid = new SplitGrid<EditorSide>(Side);
            Sides = [Side];
        }

        public Window Window { get; }
        public GraphicsDevice Graphics { get; }
        public EditorView View { get; }
        public WindowFrame Frame { get; }
        /// <summary>What in its title is not to move the window by.</summary>
        public List<byte[]> TitleControls { get; } = [];
        /// <summary>What is open in it, as its title says it.</summary>
        public string Heading { get; set; } = string.Empty;
        public SplitGrid<EditorSide> Grid { get; set; }
        /// <summary>All that is in the grid, from the left to the right and from above down.</summary>
        public List<EditorSide> Sides { get; }
        /// <summary>The side that is typed in, or was when the window last was.</summary>
        public EditorSide Side { get; set; }
        /// <summary>The side that has all the room for now, if one does.</summary>
        public EditorSide? Enlarged { get; set; }
        /// <summary>The size at a scale of one.</summary>
        public float Width { get; set; }
        public float Height { get; set; }
        public float Scale { get; set; } = 1;
        public byte? Cursor { get; set; }
        /// <summary>Where it is, and how large while it is not maximized.</summary>
        public SavedBounds? Bounds { get; set; }
        /// <summary>A window is shown with its first picture.</summary>
        public bool IsShown { get; set; }
        /// <summary>Whether this window has to be drawn, though the others need not.</summary>
        public bool NeedsFrame { get; set; }
        public bool IsAnimating { get; set; }
        public TimeSpan PreviousFrame { get; set; }

        /// <summary>To be told after every change of the grid.</summary>
        public void ListSides()
        {
            Sides.Clear();
            Sides.AddRange(Grid.Items);
        }
    }

    /// <summary>Has everything go by a window: what is drawn, pointed at and typed is in it.</summary>
    private void TurnTo(EditorWindow window)
    {
        (_here, _editor, _window) = (window, window.View, window.Window);
        (_width, _height, _scale) = (window.Width, window.Height, window.Scale);
    }

    // ---- Coming and going

    /// <summary>The windows beside the main one.</summary>
    internal IEnumerable<(Window Window, GraphicsDevice Graphics, EditorView View)> FurtherWindows =>
        _windows.Where(window => window != _main).Select(static window => (window.Window, window.Graphics, window.View));

    private void AddWindowCommands() => _commands.Add("view.moveToWindow", () => MoveToWindow(TargetTab!.Value.Side, TargetTab.Value.Tab, null), () => TargetTab is { Tab.File: not null } at && !IsAlone(at.Side));

    /// <summary>Whether a side is all that a further window has, with one tab: another window would be the same again.</summary>
    private bool IsAlone(EditorSide side) => side.Window != _main && side.Window.Sides.Count == 1 && side.Tabs.Count == 1;

    /// <summary>Opens a window with nothing but an empty side in it. It shows with its first picture.</summary>
    /// <returns>The window, or null where there is none to be had, which is told.</returns>
    private EditorWindow? OpenWindow(SavedBounds bounds)
    {
        var window = _context.CreateWindow(new WindowOptions { Title = Word("app.title"), Width = (uint)bounds.Width, Height = (uint)bounds.Height, Visible = false });
        GraphicsDevice? graphics = null;
        try
        {
            WindowSizing.Open(_context, window, _metrics, bounds);
            var (width, height) = window.FramebufferSize;
            graphics = GraphicsDevice.ForWindow((nint)window.NativeHandle, width, height, capture: _options.IsUnseen);
            var view = new EditorView(graphics, _main.View.Fonts);
            view.Code.IsActive = false;
            SetIcons(view.Interface);
            Dress(view, _theme);
            view.Code.SetSyntax(_data.Syntax);
            view.Code.Options = ReadViewOptions();
            var made = new EditorWindow(window, graphics, view) { NeedsFrame = true, Bounds = bounds };
            ConnectFrame(made);
            _windows.Add(made);
            return made;
        }
        catch (Exception error)
        {
            graphics?.Dispose();
            window.Destroy();
            Notify(Tones.Bad, "note.failed", error.Message);
            return null;
        }
    }

    /// <summary>Gives a tab a window of its own.</summary>
    /// <param name="at">Where its corner goes on the desktop, or null for a little beside the window it is in.</param>
    private void MoveToWindow(EditorSide from, SideTab tab, (int X, int Y)? at)
    {
        var (window, step) = (from.Window, (int)(_metrics.HeaderHeight * from.Window.Scale));
        if (at is { } place && IsAlone(from))
        {
            window.Window.SetPosition(place.X, place.Y);
            return;
        }

        // It is as large as its side was.
        var isKnown = window.View.Interface.BoxOf(IdOf(from, "editor-pane"), out var box);
        var (width, height) = isKnown ? (box.Width / window.Scale, box.Height / window.Scale + _metrics.TabHeight) : (_metrics.WindowWidth, _metrics.WindowHeight);
        var (x, y) = at ?? (window.Window.Position.X + (int)box.X + step, window.Window.Position.Y + (int)box.Y + step);
        if (OpenWindow(new SavedBounds(x, y, width, height, false)) is not { } made) return;
        tab.IsPreview = false;
        Show(made.Side, MoveTab(from, tab, made.Side));
    }

    /// <summary>Takes a window off the desktop, with nothing left in it.</summary>
    private void CloseWindow(EditorWindow window)
    {
        if (window == _typed) GoTo(_main.Side);
        _windows.Remove(window);
        if (window == _here) TurnTo(_typed);
        End(window);
        _redrawRequested = true;
    }

    private static void End(EditorWindow window)
    {
        window.Frame.Forget();
        window.View.Dispose();
        window.Graphics.Dispose();
        window.Window.Destroy();
    }

    /// <summary>Goes on in the main window, where the side bars, the panel and the pages are.</summary>
    private void GoToMain()
    {
        if (_typed != _main) GoTo(_main.Side);
    }

    /// <summary>Keeps where a window is. What it goes back to from being maximized is not to be asked for then.</summary>
    private void KeepBounds(EditorWindow window)
    {
        var handle = window.Window;
        if (handle.IsIconified) return;
        var ((x, y), (width, height), scale) = (handle.Position, handle.Size, handle.ContentScale.X);
        window.Bounds = handle.IsMaximized ? (window.Bounds ?? new SavedBounds(x, y, _metrics.WindowWidth, _metrics.WindowHeight, true)) with { X = x, Y = y, IsMaximized = true }
            : new SavedBounds(x, y, width / scale, height / scale, false);
    }

    // ---- Drawing

    private EditorWindow? WindowOf(uint id) => id == 0 ? _typed : _windows.Find(window => window.Window.Id == id);

    private bool NeedsFrame => _redrawRequested || _windows.Exists(static window => window.NeedsFrame);

    /// <summary>Draws those of the windows that show something else by now.</summary>
    internal void DrawPendingFrame()
    {
        while (_posted.TryDequeue(out var action)) action();
        DrainBuildEvents();
        if (_problemsAreOld) UpdateProblems();
        if (!NeedsFrame) return;
        var all = _redrawRequested;
        _redrawRequested = false;
        _text.Trim();
        // One of them may open or close another.
        for (var index = 0; index < _windows.Count; index++)
        {
            var window = _windows[index];
            if (!all && !window.NeedsFrame) continue;
            window.NeedsFrame = false;
            if (window.Window.IsIconified) continue;
            TurnTo(window);
            DrawWindow(window);
        }

        QueueAnalysis();
        TurnTo(_typed);
    }

    /// <summary>Draws in the middle of what happened in a window, and goes on in it.</summary>
    private void DrawInBetween()
    {
        var here = _here;
        _redrawRequested = true;
        DrawPendingFrame();
        if (_windows.Contains(here)) TurnTo(here);
    }

    private void DrawWindow(EditorWindow window)
    {
        // After a rest the first step is a short one: motion starts, and does not end at once.
        var now = _clock.Elapsed;
        var seconds = (float)(now - window.PreviousFrame).TotalSeconds;
        window.PreviousFrame = now;
        if (!window.IsAnimating) seconds = Math.Min(seconds, LongestStep);
        window.Scale = _options.Scale ?? _window.ContentScale.X;
        if (!float.IsFinite(window.Scale) || window.Scale <= 0) throw new InvalidOperationException("The window reported an invalid content scale.");

        var (width, height) = _window.FramebufferSize;
        (window.Width, window.Height) = (width / window.Scale, height / window.Scale);
        TurnTo(window);
        _editor.CaretEnabled = _options.IsUnseen || _window.IsFocused;
        _editor.BuildFrame(width, height, _scale, seconds, _draw);
        window.Graphics.DrawFrame();
        if (!window.IsShown) ShowFirst(window);

        var ui = _editor.Interface;
        window.IsAnimating = ui.Animating();
        if (window.IsAnimating || _editor.NeedsFrame || IsAheadOfMarkdown(window)) window.NeedsFrame = true;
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

        if (!_windows.Contains(window)) return;
        TurnTo(window);
        if (!_leftButtonDown && !ui.WantsKeyboard() && _dialog is null) FocusEditor();
        UpdateWindowTextState();
    }

    private void ShowFirst(EditorWindow window)
    {
        window.IsShown = true;
        if (window == _main || _options.IsUnseen) return;
        _window.Show();
        if (window.Bounds is { IsMaximized: true }) _window.Maximize();
        if (window == _typed) _window.Focus();
    }
}
