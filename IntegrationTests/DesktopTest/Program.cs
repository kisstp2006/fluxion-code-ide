// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Diagnostics;
using System.Text;
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Code.RendererCore.EditorView;
using Fluxion.Code.Workbench.Shell;
using Fluxion.Core.Graphics;
using Fluxion.Platform;
using Fluxion.RendererCore.UI;
using Event = Fluxion.Platform.Event;
using FontFace = Fluxion.RendererCore.Fonts.Font;
using UiColor = Fluxion.RendererCore.UI.Color;

if (!OperatingSystem.IsWindows())
{
    Console.Error.WriteLine("The desktop integration tests require Windows and a graphics device.");
    return 1;
}

var failed = 0;
var tests = new (string Name, Action<DesktopFixture> Run)[]
{
    ("starting with a nonempty file preserves its contents", desktop =>
    {
        desktop.Check(desktop.Text == DesktopFixture.InitialText && !desktop.IsModified,
            "The original text was lost on startup.");
        desktop.Key(Key.S, Mods.Control);
        desktop.Draw();
        desktop.Check(File.ReadAllText(desktop.FirstPath) == DesktopFixture.InitialText,
            "Startup changed the source file on disk.");
    }),
    ("source classifications change rendered glyph colors", desktop =>
    {
        desktop.Check(desktop.ClassificationChangesPixels(), "The source classification did not change the rendered frame.");
    }),
    ("typing, Tab and Ctrl+S in one event batch", desktop =>
    {
        desktop.Key(Key.A, Mods.Control);
        desktop.Type('x');
        desktop.Key(Key.Tab);
        desktop.Key(Key.S, Mods.Control);
        desktop.WaitFor(() => desktop.Text == "x   " && !desktop.IsModified, "The save did not finish.");
        desktop.Check(File.ReadAllText(desktop.FirstPath) == "x   ", "Saved text did not reach disk.");
        desktop.Key(Key.Z, Mods.Control);
        desktop.Draw();
        desktop.Check(desktop.Text == "x", "Undo did not remove the indentation.");
        desktop.Key(Key.Y, Mods.Control);
        desktop.Draw();
        desktop.Check(desktop.Text == "x   ", "Redo did not restore the indentation.");
    }),
    ("a long file draws only its rows and follows the caret", desktop =>
    {
        desktop.Insert(new string('w', 400) + string.Concat(Enumerable.Range(1, 5000).Select(line => $"line {line}\n")));
        desktop.Draw();
        desktop.Check(desktop.FirstLine > 4900, "The caret at the end is not in view.");
        desktop.Check(desktop.CaretIsUncovered, "The caret is under the horizontal scrollbar.");
        desktop.Key(Key.Home, Mods.Control);
        desktop.Draw();
        desktop.Check(desktop.FirstLine == 0 && desktop.Position == (1, 1), "Ctrl+Home did not show the first line.");
        desktop.Key(Key.PageDown);
        desktop.Draw();
        desktop.Check(desktop.FirstLine > 5 && desktop.Position.Line > 5, "Page Down did not move the view and the caret.");
        var line = desktop.Position.Line;
        desktop.Scroll(-2);
        desktop.Draw();
        desktop.Check(desktop.Position.Line == line, "The wheel moved the caret.");
        desktop.Type('x');
        desktop.Draw();
        desktop.Check(desktop.Position == (line, 2), "Typing did not go to the caret.");
    }),
    ("the mouse places the caret and selects words, lines and drags", desktop =>
    {
        desktop.Insert("alpha beta\n\tgamma\n");
        desktop.Draw();
        desktop.ClickText(1, 8);
        desktop.Check(desktop.Position == (1, 8), $"A click went to {desktop.Position}.");
        desktop.ClickText(1, 8);
        desktop.Check(desktop.Selected == "beta", "A double click did not select the word.");
        desktop.ClickText(1, 8);
        desktop.Check(desktop.Selected == "alpha beta\n", "A third click did not select the line.");
        desktop.ClickText(2, 2);
        desktop.Check(desktop.Position == (2, 2), "A click after a tab missed its character.");
        desktop.DragText((1, 3), (2, 4));
        desktop.Check(desktop.Selected == "pha beta\n\tga", $"A drag selected '{desktop.Selected}'.");
        desktop.Key(Key.Delete);
        desktop.Key(Key.Z, Mods.Control);
        desktop.Check(desktop.Text.StartsWith("alpha beta\n\tgamma\n"), "Undo did not bring the dragged text back.");
    }),
    ("an input method shows its text without changing the document", desktop =>
    {
        desktop.Draw();
        var before = desktop.CaretX;
        desktop.Compose("ni");
        desktop.Draw();
        desktop.Check(desktop.CaretX > before, "The composed text was not shown before the caret.");
        desktop.Check(!desktop.IsModified, "Composing changed the document.");
        desktop.Compose(string.Empty);
        desktop.Draw();
        desktop.Check(desktop.CaretX == before, "The caret did not come back.");
    }),
    ("colours follow the text while it is typed", desktop =>
    {
        desktop.Classify(0, "class".Length, "keyword");
        desktop.Draw();
        var colored = desktop.AccentPixels();
        desktop.Check(colored > 0, "The keyword was not coloured.");
        desktop.Key(Key.End);
        desktop.Type(' ');
        desktop.Draw();
        desktop.Check(desktop.AccentPixels() == colored, "Typing elsewhere changed the keyword's colour.");
        desktop.Key(Key.Home);
        desktop.Type(' ');
        desktop.Draw();
        desktop.Check(desktop.AccentPixels() == colored, "The colour did not move with its word.");
    }),
    ("Quick Open and a single click on an inactive tab", desktop =>
    {
        desktop.Key(Key.P, Mods.Control);
        desktop.Draw();
        desktop.Type('B');
        desktop.WaitFor(() => desktop.HasBox($"quick-open-result:{desktop.SecondPath}"), "Quick Open did not show the match.");
        desktop.Key(Key.Enter);
        desktop.WaitFor(() => desktop.Path == desktop.SecondPath, "Quick Open did not activate B.cs.");
        var closeId = $"document:{desktop.FirstPath}:close";
        desktop.Click(closeId);
        desktop.WaitFor(() => !desktop.HasBox(closeId), "The inactive tab survived one click.");
        desktop.Check(desktop.Path == desktop.SecondPath, "Closing an inactive tab changed the active file.");
    }),
    ("Undo stays with the document across tab switches", desktop =>
    {
        desktop.Key(Key.A, Mods.Control);
        desktop.Type('x');
        desktop.Draw();
        desktop.Key(Key.P, Mods.Control);
        desktop.Draw();
        desktop.Type('B');
        desktop.WaitFor(() => desktop.HasBox($"quick-open-result:{desktop.SecondPath}"), "Quick Open did not show B.");
        desktop.Key(Key.Enter);
        desktop.WaitFor(() => desktop.Path == desktop.SecondPath, "B did not open.");
        desktop.Key(Key.Z, Mods.Control);
        desktop.Draw();
        desktop.Check(desktop.Text == "class B { }", "Undo restored the edit from a different tab.");
        desktop.Key(Key.Tab, Mods.Control);
        desktop.Draw();
        desktop.Key(Key.Z, Mods.Control);
        desktop.Draw();
        desktop.Check(desktop.Path == desktop.FirstPath && desktop.Text == DesktopFixture.InitialText,
            "The original tab lost its undo history.");
    }),
    ("project tree expands and collapses with following rows", desktop =>
    {
        desktop.WaitFor(() => desktop.HasBox(desktop.FolderPath), "The project folder did not appear.");
        desktop.Click(desktop.FolderPath);
        desktop.WaitFor(() => desktop.HasBox(desktop.ChildPath), "The folder did not expand.");
        desktop.Click(desktop.FolderPath);
        desktop.WaitFor(() => !desktop.HasBox(desktop.ChildPath), "The folder did not collapse.");
        desktop.Check(desktop.HasBox(desktop.SecondPath), "A following row disappeared when the folder closed.");
    }),
    ("dirty tab protection and theme toggle", desktop =>
    {
        var closeId = $"document:{desktop.FirstPath}:close";
        desktop.Key(Key.A, Mods.Control);
        desktop.Type('é');
        desktop.Click(closeId);
        desktop.Draw();
        desktop.Check(desktop.HasBox(closeId) && desktop.Text == "é" && File.ReadAllText(desktop.FirstPath) == DesktopFixture.InitialText,
            "The close button discarded or saved unsaved text.");

        var inks = new[] { Inks.Window, Inks.Panel, Inks.Field, Inks.Menu };
        var dark = inks.Select(desktop.Ink).ToArray();
        var (darkExplorer, darkSource) = desktop.SampleSurfaceColors();
        desktop.Click("toolbar-theme");
        desktop.Draw();
        desktop.Check(inks.Select(desktop.Ink).Zip(dark).All(pair => pair.First.R > pair.Second.R),
            "The light theme did not update all surface colors.");
        var (lightExplorer, lightSource) = desktop.SampleSurfaceColors();
        desktop.Check(lightExplorer > darkExplorer && lightSource > darkSource,
            "The rendered explorer or editor stayed dark.");
    }),
};

foreach (var (name, run) in tests)
{
    try
    {
        DesktopFixture.Run(run);
        Console.WriteLine($"PASS {name}");
    }
    catch (Exception error)
    {
        failed++;
        Console.Error.WriteLine($"FAIL {name}: {error}");
    }
}

var testCount = tests.Length;
if (args.Length == 2)
{
    testCount++;
    try
    {
        DesktopFixture.Run(desktop =>
        {
            desktop.WaitFor(() => desktop.HasBox("explorer-view"), "The evaluated C# project did not appear.");
            desktop.GoTo(1, "class A { ".Length + 1);
            desktop.Key(Key.F12);
            desktop.WaitFor(() => desktop.Path == desktop.SecondPath, "F12 did not open the definition in B.cs.");
            desktop.Key(Key.A, Mods.Control);
            foreach (var character in "class Renamed { }") desktop.Type(character);
            desktop.Key(Key.F6);
            desktop.WaitFor(() => !desktop.IsModified, "Build did not save the changed source file.");
            desktop.Click("toolbar-problems");
            desktop.WaitFor(() => desktop.HasBox("problem:0"), "The build diagnostic did not appear in Problems.");
            desktop.Click("problem:0");
            desktop.WaitFor(() => desktop.Path == desktop.FirstPath, "The build diagnostic did not navigate to A.cs.");
        }, new ToolingPaths(Path.GetFullPath(args[0]), Path.GetFullPath(args[1])));
        Console.WriteLine("PASS project loading, definition, build and diagnostic navigation through the workbench");
    }
    catch (Exception error)
    {
        failed++;
        Console.Error.WriteLine($"FAIL workbench tooling: {error}");
    }
}
Console.WriteLine($"{testCount - failed}/{testCount} desktop integration checks passed.");
return failed == 0 ? 0 : 1;

file sealed class DesktopFixture(Window window, GraphicsDevice graphics, EditorView editor, Workbench workbench,
    string firstPath, string secondPath, string folderPath, string childPath)
{
    public const string InitialText = "class A { }";
    private const uint WindowWidth = 1440;
    private const uint WindowHeight = 900;
    private const int RgbaBytesPerPixel = 4;
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(10);

    public static void Run(Action<DesktopFixture> test, ToolingPaths? tooling = null)
    {
        var workspace = Directory.CreateTempSubdirectory("fluxion-code-test-");
        var firstPath = System.IO.Path.Combine(workspace.FullName, "A.cs");
        var secondPath = System.IO.Path.Combine(workspace.FullName, "B.cs");
        var folderPath = System.IO.Path.Combine(workspace.FullName, "Sources");
        var childPath = System.IO.Path.Combine(folderPath, "Nested.cs");
        try
        {
            File.WriteAllText(firstPath, tooling is null ? InitialText : "class A { B Value = new B(); }");
            File.WriteAllText(secondPath, "class B { }");
            Directory.CreateDirectory(folderPath);
            File.WriteAllText(childPath, "class Nested { }");
            if (tooling is not null)
                File.WriteAllText(System.IO.Path.Combine(workspace.FullName, "Example.csproj"), """
                    <Project Sdk="Microsoft.NET.Sdk">
                      <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                    </Project>
                    """);
            using var context = Context.Create();
            var window = context.CreateWindow(new WindowOptions
            {
                Title = "Fluxion Code Desktop Tests",
                Width = WindowWidth,
                Height = WindowHeight,
                Visible = false,
            });
            var (width, height) = window.FramebufferSize;
            using var graphics = GraphicsDevice.ForWindow((nint)window.NativeHandle, width, height, capture: true);
            var fonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
            using var font = new FontFace(File.ReadAllBytes(System.IO.Path.Combine(fonts, "consola.ttf")));
            var themes = System.IO.Path.Combine(AppContext.BaseDirectory, "Data", "Base", "Themes");
            var dark = System.IO.Path.Combine(themes, "Dark.theme");
            var light = System.IO.Path.Combine(themes, "Light.theme");
            using var editor = new EditorView(graphics, font, EditorDocument.Open(firstPath), dark);
            using var workbench = new Workbench(context, window, graphics, editor, workspace.FullName,
                File.ReadAllText(dark), File.ReadAllText(light), tooling: tooling);
            var desktop = new DesktopFixture(window, graphics, editor, workbench, firstPath, secondPath, folderPath, childPath);
            desktop.Draw();
            desktop.Draw();
            test(desktop);
        }
        finally
        {
            var temp = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(System.IO.Path.GetTempPath()));
            if (string.Equals(workspace.Parent?.FullName, temp, StringComparison.OrdinalIgnoreCase) &&
                workspace.Name.StartsWith("fluxion-code-test-", StringComparison.Ordinal))
                workspace.Delete(recursive: true);
        }
    }

    public string FirstPath { get; } = firstPath;
    public string SecondPath { get; } = secondPath;
    public string FolderPath { get; } = folderPath;
    public string ChildPath { get; } = childPath;
    public string Path => editor.Document.Path;
    public string Text => editor.Document.Text;
    public bool IsModified => editor.Document.IsModified;

    public void Draw() => workbench.DrawPendingFrame();

    public int FirstLine => editor.Code.FirstLine;
    public (int Line, int Column) Position => editor.Document.PositionAt(editor.Document.Buffer.Caret);
    public string Selected => editor.Document.Buffer.SelectedText;

    public void Insert(string text)
    {
        editor.Code.Insert(text);
        Refresh();
    }

    public void Compose(string text)
    {
        editor.Code.SetPreedit(text, text.Length);
        Refresh();
    }

    public bool CaretIsUncovered => editor.Code.IsOverText(editor.Code.CaretBox.X, editor.Code.CaretBox.Y + editor.Code.CaretBox.Height - 1);

    public float CaretX => editor.Code.CaretBox.X;

    private void Refresh() => workbench.Handle(new Event { Kind = EventKind.Refresh, Window = window.Id });

    public void Classify(int start, int length, string name)
    {
        editor.SetClassifications([new SourceClassification(start, length, name)]);
        Refresh();
    }

    public void Scroll(float notches)
    {
        MovePointer(TextPoint(1, 1));
        workbench.Handle(new Event { Kind = EventKind.Scroll, Window = window.Id, Scroll = new ScrollData { Y = notches } });
    }

    public void ClickText(int line, int column) => DragText((line, column), (line, column));

    public void DragText((int Line, int Column) from, (int Line, int Column) to)
    {
        var start = TextPoint(from.Line, from.Column);
        var end = TextPoint(to.Line, to.Column);
        SendMouseButton(KeyAction.Press, start.X, start.Y);
        Draw();
        if (start != end) MovePointer(end);
        SendMouseButton(KeyAction.Release, end.X, end.Y);
        Draw();
    }

    /// <summary>How many pixels of the code are in the accent colour.</summary>
    public int AccentPixels()
    {
        var accent = Ink(Inks.Accent);
        Check(editor.Interface.BoxOf("source"u8, out var box), "The code was missing from the rendered frame.");
        var pixels = graphics.ReadPixels();
        var found = 0;
        for (var y = (int)box.Y; y < (int)(box.Y + box.Height); y++)
        for (var x = (int)box.X; x < (int)(box.X + box.Width); x++)
        {
            var at = checked((int)(y * graphics.Width + x)) * RgbaBytesPerPixel;
            if (Near(pixels[at], accent.R) && Near(pixels[at + 1], accent.G) && Near(pixels[at + 2], accent.B)) found++;
        }

        return found;

        static bool Near(byte pixel, float ink) => Math.Abs(pixel - (ink > 1 ? ink : ink * byte.MaxValue)) <= 2;
    }

    private (float X, float Y) TextPoint(int line, int column)
    {
        var point = editor.Code.PointAt(editor.Document.OffsetAt(line, column));
        return (point.X + 1, point.Y + 1);
    }

    private void MovePointer((float X, float Y) to) => workbench.Handle(new Event
    {
        Kind = EventKind.Cursor, Window = window.Id, Cursor = new CursorData { X = to.X, Y = to.Y },
    });

    public void GoTo(int line, int column) => editor.GoTo(line, column);

    public bool ClassificationChangesPixels()
    {
        editor.Interface.ClearFocus();
        Refresh();
        var plain = graphics.ReadPixels();
        editor.SetClassifications([new SourceClassification(0, "class".Length, "keyword")]);
        Refresh();
        return !plain.AsSpan().SequenceEqual(graphics.ReadPixels());

        void Refresh()
        {
            workbench.Handle(new Event { Kind = EventKind.Refresh, Window = window.Id });
            Draw();
        }
    }

    public void Type(char character) => workbench.Handle(new Event
    {
        Kind = EventKind.Char, Window = window.Id, Character = new CharData { Codepoint = character },
    });

    public void Key(Key key, Mods mods = default) => workbench.Handle(new Event
    {
        Kind = EventKind.Key, Window = window.Id, Key = new KeyData { Key = key, Mods = mods, Action = KeyAction.Press },
    });

    public bool HasBox(string id) => editor.Interface.BoxOf(Encoding.UTF8.GetBytes(id), out _);

    public UiColor Ink(int ink) => editor.Interface.Ink((byte)ink);

    public (byte Explorer, byte Source) SampleSurfaceColors()
    {
        var pixels = graphics.ReadPixels();
        return (Sample("project-pane"u8), Sample("source"u8));

        byte Sample(ReadOnlySpan<byte> id)
        {
            Check(editor.Interface.BoxOf(id, out var box), "A surface was missing from the rendered frame.");
            var x = (int)(box.X + box.Width / 2);
            var y = (int)(box.Y + box.Height / 2);
            return pixels[checked((int)(y * graphics.Width + x) * RgbaBytesPerPixel)];
        }
    }

    public void Click(string id)
    {
        Check(editor.Interface.BoxOf(Encoding.UTF8.GetBytes(id), out var box), $"Missing UI element '{id}'.");
        var x = box.X + box.Width / 2;
        var y = box.Y + box.Height / 2;
        SendMouseButton(KeyAction.Press, x, y);
        SendMouseButton(KeyAction.Release, x, y);
        workbench.Handle(new Event
        {
            Kind = EventKind.Cursor, Window = window.Id, Cursor = new CursorData { X = x, Y = y },
        });
    }

    private void SendMouseButton(KeyAction action, float x, float y) => workbench.Handle(new Event
    {
        Kind = EventKind.MouseButton,
        Window = window.Id,
        Button = new ButtonData { Button = MouseButton.Left, Action = action, X = x, Y = y },
    });

    public void WaitFor(Func<bool> ready, string error)
    {
        var timer = Stopwatch.StartNew();
        do
        {
            Draw();
            if (ready()) return;
            Thread.Sleep(PollInterval);
        } while (timer.Elapsed < WaitLimit);

        throw new InvalidOperationException(error);
    }

    public void Check(bool condition, string error)
    {
        if (!condition) throw new InvalidOperationException(error);
    }
}
