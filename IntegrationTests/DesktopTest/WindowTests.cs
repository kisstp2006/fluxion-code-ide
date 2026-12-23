// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text;
using Fluxion.Code.RendererCore.EditorView;
using Fluxion.Platform;

/// <summary>Editors in windows of their own, and all of them coming back with the session.</summary>
internal static class WindowTests
{
    public static readonly (string Name, Action<DesktopFixture> Run)[] All =
    [
        ("a file has a window of its own, which goes with it", desktop =>
        {
            var second = $"document:{desktop.SecondPath}";
            desktop.Open(desktop.SecondPath);
            desktop.Run("view.moveToWindow");
            desktop.Settle();
            desktop.Check(desktop.Others.Count == 1 && !desktop.HasBox(second) && desktop.Others[0].HasBox(second), "The file did not go into another window.");
            var other = desktop.Others[0];
            other.Type('x');
            desktop.Settle();
            desktop.Check(other.View.Document.Text == "xclass B { }" && desktop.Text == DesktopFixture.InitialText, "The other window does not type into its file.");
            // Its shortcuts and lists are its own.
            other.Key(Key.F, Mods.Control);
            desktop.Settle();
            desktop.Check(other.HasBox("find-text") && !desktop.HasBox("find-text"), "The other window has no search of its own.");

            desktop.Click("source");
            desktop.Settle();
            desktop.Type('y');
            desktop.Check(desktop.Text.Contains('y', StringComparison.Ordinal), "The main window does not type again.");
            other.Send(new Event { Kind = EventKind.Close });
            desktop.Settle();
            desktop.Check(other.HasBox("dialog.discard"), "The window was closed with an unsaved file in it.");
            other.Click("dialog.discard");
            desktop.WaitFor(() => desktop.Others.Count == 0, "The window did not close.");
            desktop.Check(desktop.HasBox($"document:{desktop.FirstPath}") && !desktop.IsClosing, "The main window lost its file, or closes as well.");
            desktop.Type('z');
            desktop.Check(desktop.Text.Contains('z', StringComparison.Ordinal), "It does not go on in the main window.");
        }),
        ("a tab is dragged out of its window and back", desktop =>
        {
            var second = $"document:{desktop.SecondPath}";
            desktop.Open(desktop.SecondPath);
            desktop.Settle();
            desktop.Pull(second, -900, 40);
            desktop.Settle();
            desktop.Check(desktop.Others.Count == 1 && desktop.Others[0].HasBox(second), "The tab did not make a window.");
            var other = desktop.Others[0];
            other.MoveBeside(desktop);
            // The pointer belongs to the window it was pressed in, wherever it goes.
            var from = other.CenterOf(second);
            var to = other.PointIn(desktop, "source", 0.5f, 0.95f);
            other.Pull(from, to);
            desktop.Settle();
            desktop.Check(desktop.Others.Count == 0, "The empty window stayed.");
            desktop.Check(desktop.HasBox($"{second}:2") && desktop.BoxOf("source:2").Y > desktop.BoxOf("source").Y, "The tab did not make a side below in the first window.");
        }),
        ("a session with four editors in two windows comes back as it was", desktop =>
        {
            var third = desktop.AddFile("C.cs", string.Concat(Enumerable.Repeat("// a line\n", 40)));
            desktop.Open(desktop.SecondPath);
            desktop.Run("view.split");
            desktop.Open(third);
            desktop.GoTo(12, 4);
            desktop.Run("file.pinTab");
            desktop.Run("view.splitDown");
            desktop.Settle();
            desktop.GoTo(30, 2);
            desktop.Pull("grid-splitter:0", 80, 0);
            desktop.Open(desktop.ChildPath);
            desktop.Run("view.moveToWindow");
            desktop.Settle();
            desktop.Others[0].Window.SetPosition(90, 120);
            desktop.Settle();
            var before = Describe(desktop);
            var session = desktop.SaveSession();

            desktop.Click("source");
            desktop.Run("file.closeAll");
            desktop.WaitFor(() => desktop.Others.Count == 0 && !desktop.HasBox("source"), "The files were not closed.");
            desktop.Restore(session);
            desktop.WaitFor(() => desktop.Others.Count == 1, "The other window did not come back.");
            desktop.Settle();
            var after = Describe(desktop);
            desktop.Check(before == after, $"It was {before} and came back as {after}.");
        }),
    ];

    /// <summary>What stands where, in all windows.</summary>
    private static string Describe(DesktopFixture desktop)
    {
        EditorView[] views = [desktop.View, .. desktop.Others.Select(static other => other.View)];
        return string.Concat(views.Select(static view => string.Concat(view.CodeViews.Select(code => Tell(view, code)).Order()))) + desktop.Others[0].Window.Position;

        static string Tell(EditorView view, CodeView code)
        {
            view.Interface.BoxOf(code.Id, out var box);
            return $"[{Path.GetFileName(code.Document.Path)} at {code.Document.PositionAt(code.CaretIn(code.Document))} in {MathF.Round(box.X)},{MathF.Round(box.Y)} {MathF.Round(box.Width)}x{MathF.Round(box.Height)}]";
        }
    }
}

/// <summary>A window beside the main one.</summary>
internal sealed class OtherWindow(Window window, EditorView view, DesktopFixture desktop)
{
    public Window Window => window;
    public EditorView View => view;

    public void Send(Event happened)
    {
        happened.Window = window.Id;
        desktop.Send(happened);
    }

    public bool HasBox(string id) => view.Interface.BoxOf(Encoding.UTF8.GetBytes(id), out _);
    public void Type(char letter) => Send(new Event { Kind = EventKind.Char, Character = new CharData { Codepoint = letter } });
    public void Key(Key key, Mods mods) => Send(new Event { Kind = EventKind.Key, Key = new KeyData { Key = key, Mods = mods, Action = KeyAction.Press } });

    public (float X, float Y) CenterOf(string id)
    {
        desktop.Check(view.Interface.BoxOf(Encoding.UTF8.GetBytes(id), out var box), $"Missing UI element '{id}' in the other window.");
        return (box.X + box.Width / 2, box.Y + box.Height / 2);
    }

    public void Click(string id)
    {
        var (x, y) = CenterOf(id);
        Button(KeyAction.Press, x, y);
        Button(KeyAction.Release, x, y);
        desktop.Draw();
    }

    public void Pull((float X, float Y) from, (float X, float Y) to)
    {
        Button(KeyAction.Press, from.X, from.Y);
        desktop.Draw();
        foreach (var share in (float[])[0.5f, 1])
        {
            Send(new Event { Kind = EventKind.Cursor, Cursor = new CursorData { X = from.X + (to.X - from.X) * share, Y = from.Y + (to.Y - from.Y) * share } });
            desktop.Draw();
        }

        Button(KeyAction.Release, to.X, to.Y);
        desktop.Draw();
    }

    /// <summary>Puts the window where it covers nothing of the main one.</summary>
    public void MoveBeside(DesktopFixture main)
    {
        var (x, y) = main.Window.Position;
        window.SetPosition(x + (int)main.Window.FramebufferSize.Width + 20, y);
    }

    /// <summary>Where a place in the main window is for this one.</summary>
    public (float X, float Y) PointIn(DesktopFixture main, string id, float across, float down)
    {
        var (box, there, here) = (main.BoxOf(id), main.Window.Position, window.Position);
        return (there.X - here.X + box.X + box.Width * across, there.Y - here.Y + box.Y + box.Height * down);
    }

    private void Button(KeyAction action, float x, float y) =>
        Send(new Event { Kind = EventKind.MouseButton, Button = new ButtonData { Button = MouseButton.Left, Action = action, X = x, Y = y } });
}

/// <summary>What the checks of the windows need of the main one.</summary>
internal sealed partial class DesktopFixture
{
    public Window Window => window;
    public EditorView View => editor;
    public List<OtherWindow> Others => [.. workbench.FurtherWindows.Select(other => new OtherWindow(other.Window, other.View, this))];

    public void Send(in Event happened) => workbench.Handle(happened);

    /// <summary>Opens what a session holds, as at the start of the program.</summary>
    public void Restore(Fluxion.Code.Workbench.Configuration.Session session)
    {
        workbench.RestoreLayout(session);
        workbench.RestoreFiles(session);
    }
}
