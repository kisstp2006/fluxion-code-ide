// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.RendererCore.EditorView;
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
            (Window, Graphics, View) = (window, graphics, view);
            Side = new EditorSide(this, EditorSide.First, view.Code);
            Grid = new SplitGrid<EditorSide>(Side);
            Sides = [Side];
        }

        public Window Window { get; }
        public GraphicsDevice Graphics { get; }
        public EditorView View { get; }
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
        _editor.BuildFrame(width, height, _scale, seconds, _draw);
        window.Graphics.DrawFrame();

        var ui = _editor.Interface;
        window.IsAnimating = ui.Animating();
        if (window.IsAnimating || _editor.NeedsFrame) window.NeedsFrame = true;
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
}
