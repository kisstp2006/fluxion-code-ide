// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Code.RendererCore.EditorView;
using Fluxion.Code.EditorCore.Languages;
using Fluxion.Code.Tooling.Contracts;
using Fluxion.Code.Workbench.Clipboard;
using Fluxion.Code.Workbench.Configuration;
using Fluxion.Code.Workbench.Shell;
using Fluxion.Core.Graphics;
using Fluxion.Platform;
using Fluxion.RendererCore.UI;
using Event = Fluxion.Platform.Event;
using UiColor = Fluxion.RendererCore.UI.Color;

if (!OperatingSystem.IsWindows())
{
    Console.Error.WriteLine("The desktop integration tests require Windows and a graphics device.");
    return 1;
}

// "--part 2/3" runs every third test from the second on, so that parts can run side by side.
var (part, parts) = (1, 1);
if (args is ["--part", var share, .. var rest])
{
    (part, parts) = (int.Parse(share.Split('/')[0]), int.Parse(share.Split('/')[1]));
    args = rest;
}

// "--only folder" runs those that have the word in their name.
var only = string.Empty;
if (args is ["--only", var word, .. var kept]) (only, args) = (word, kept);

// "--scale 1.5" runs them as on a screen of that scale.
if (args is ["--scale", var scaleText, .. var others])
{
    DesktopFixture.Scale = float.Parse(scaleText, System.Globalization.CultureInfo.InvariantCulture);
    args = others;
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
    ("the window has a title of its own that the system moves it by, with its menus and buttons in it", desktop =>
    {
        const int Content = 1, Title = 2, TopEdge = 12, Maximize = 9;
        desktop.Check(desktop.TitleHeightOfSystem == 0, "The system's title is still above the window.");
        var (x, y) = desktop.EndOf("tool:search");
        desktop.Check(desktop.PartAt(x + 4, y) == Title, "The window cannot be moved by its title.");
        desktop.Check(desktop.PartAt(x + 4, 0) == TopEdge, "The window cannot be sized by its upper edge.");
        foreach (var control in (string[])["tool:search", "menu:file", "menu:help", "window:window.minimize", "window:window.close", "source"])
            desktop.Check(desktop.PartAt(control) == Content, $"{control} does not hear of the pointer.");
        desktop.Check(desktop.PartAt("window:window.maximize") == Maximize, "The system does not know the button that maximizes the window.");

        desktop.Click("menu:file");
        desktop.Draw();
        desktop.Check(desktop.HasBox("entry:file.open"), "The menu does not open in the title.");
        desktop.Check(desktop.PartAt(x + 4, y) == Content, "A press on the title does not reach the program while a menu is open.");
        desktop.Key(Key.Escape);
        desktop.Draw();
        desktop.Check(!desktop.HasBox("entry:file.open") && desktop.PartAt(x + 4, y) == Title, "The menu stays open.");

        var place = desktop.MoveWindow(120, 90);
        desktop.Check(place == (120, 90, DesktopFixture.WindowWidth * DesktopFixture.Scale, DesktopFixture.WindowHeight * DesktopFixture.Scale), $"The window is at {place} and not where it was put.");

        desktop.Run("view.zen");
        desktop.Draw();
        desktop.Check(desktop.HasBox("window:window.close") && !desktop.HasBox("menu:file") && desktop.PartAt(x + 4, y) == Title, "Alone with the code there is no title to move the window by.");
        desktop.Run("view.zen");
        desktop.Draw();
        desktop.Click("window:window.close");
        desktop.Draw();
        desktop.Check(desktop.IsClosing, "The button does not close the window.");
    }),
    ("source classifications change rendered glyph colors", desktop =>
    {
        desktop.Check(desktop.ClassificationChangesPixels(), "The source classification did not change the rendered frame.");
    }),
    ("the window hears keys while something in it keeps moving", desktop =>
    {
        desktop.Key(Key.A, Mods.Control);
        for (var turn = 0; turn < 3; turn++)
        {
            // Work that ends asks for the next frame, turn after turn.
            desktop.KeepMoving();
            desktop.SendToSystem('x');
            desktop.Turn();
        }

        desktop.Check(desktop.Text == "xxx", $"The window took '{desktop.Text}' of what was typed.");
    }),
    ("the interface fills the window at any scale", desktop =>
        desktop.Check(desktop.IsFilled, "The interface has another size than its window.")),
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
        // At the end the caret covers no letter that is counted.
        desktop.Key(Key.End);
        desktop.WaitFor(() => desktop.KeywordPixels() > 0, "The language was not coloured.");
        var colored = desktop.KeywordPixels();
        desktop.Check(colored > 0, "The keyword was not coloured.");
        desktop.Key(Key.End);
        desktop.Type(' ');
        desktop.Draw();
        desktop.Check(IsAsColored(), "Typing elsewhere changed the keyword's colour.");
        desktop.Key(Key.Home);
        desktop.Type(' ');
        desktop.Draw();
        desktop.Check(IsAsColored(), "The colour did not move with its word.");

        // Letters stand between pixels at most scales, and their edges then differ by where they are.
        bool IsAsColored() => Math.Abs(desktop.KeywordPixels() - colored) <= (DesktopFixture.Scale == 1 ? 0 : colored / 2);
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
        desktop.Release(Key.LeftControl);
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
    ("closing unsaved text asks first", desktop =>
    {
        var closeId = $"document:{desktop.FirstPath}:close";
        desktop.Key(Key.A, Mods.Control);
        desktop.Type('é');
        desktop.Click(closeId);
        desktop.WaitFor(() => desktop.HasBox("dialog.save"), "Closing did not ask about the unsaved text.");
        desktop.Key(Key.Escape);
        desktop.Draw();
        desktop.Check(!desktop.HasBox("dialog.save") && desktop.HasBox(closeId) && desktop.Text == "é", "Cancelling did not keep the tab.");
        desktop.Check(File.ReadAllText(desktop.FirstPath) == DesktopFixture.InitialText, "Cancelling wrote the file.");
        desktop.CloseWindow();
        desktop.Draw();
        desktop.Check(!desktop.IsClosing && desktop.HasBox("dialog.save"), "The window closed over unsaved text.");
        desktop.Key(Key.Escape);
        desktop.Draw();
        desktop.Click(closeId);
        desktop.WaitFor(() => desktop.HasBox("dialog.save"), "Closing did not ask again.");
        desktop.Click("dialog.save");
        desktop.WaitFor(() => !desktop.HasBox(closeId), "The tab did not close after its save.");
        desktop.Check(File.ReadAllText(desktop.FirstPath) == "é", "The text was not saved.");
        desktop.Check(desktop.HasBox("welcome:file.open"), "The welcome page did not show without files.");
        desktop.WaitFor(() => desktop.HasBox("welcome-picture"), "The welcome page has no picture.");
        // The lower left of the tile has nothing on it but its own colour.
        var (red, _, blue) = desktop.ColorIn("welcome-picture", 0.14f, 0.8f);
        desktop.Check(blue > red + 60, $"The picture is not to be seen: its red is {red} and its blue {blue}.");
    }),
    ("every button at the side of the window has its icon", desktop =>
    {
        var buttons = WorkbenchData.Load().Layout.ActivityBar;
        foreach (var command in buttons.Top.Concat(buttons.Bottom))
            if (desktop.HasBox($"activity:{command}")) desktop.Check(desktop.HasPicture($"activity:{command}"), $"The button of {command} is empty.");
        desktop.Check(desktop.HasBox("activity:app.settings"), "The settings have no button.");
    }),
    ("the About page tells the version, and whose work the program is made with", desktop =>
    {
        desktop.Check(desktop.Run("app.about"), "The page cannot be opened.");
        desktop.WaitFor(() => desktop.HasBox("about-tab") && desktop.HasBox("about-logo"), "The page did not open with the program's picture.");
        desktop.Check(desktop.HasPicture("about-logo"), "The picture is not to be seen.");
        desktop.Click("about-copy");
        desktop.Draw();
        desktop.Check(desktop.Clipboard.Text.StartsWith("Fluxion Code 0.") && desktop.Clipboard.Text.Contains($".NET {Environment.Version}"), $"What was copied is {desktop.Clipboard.Text}.");
        desktop.Check(desktop.HasBox("credit-license:fluxionCode"), "The program's own license is not shown at first.");
        var part = WorkbenchData.Load().Credits.Parts[0].Id;
        desktop.Click($"credit:{part}");
        desktop.Draw();
        desktop.Check(desktop.HasBox($"credit-license:{part}") && !desktop.HasBox("credit-license:fluxionCode"), "The license of a part is not shown when it is clicked.");
        desktop.Click("about-close");
        desktop.Draw();
        desktop.Check(!desktop.HasBox("about-tab") && !desktop.HasBox("about-logo"), "The page did not close.");
    }),
    ("a theme is shown while it is chosen, and dropped with Escape", desktop =>
    {
        var inks = new[] { Inks.Window, Inks.Panel, Inks.Field, Inks.Menu };
        var dark = inks.Select(desktop.Ink).ToArray();
        var (darkExplorer, darkSource) = desktop.SampleSurfaceColors();
        PickLight();
        desktop.Check(IsLighter(), "The light theme was not shown.");
        desktop.Key(Key.Escape);
        desktop.Draw();
        desktop.Check(desktop.Ink(Inks.Window).R == dark[0].R, "Escape kept the theme that was only looked at.");
        PickLight();
        desktop.Key(Key.Enter);
        desktop.Draw();
        desktop.Draw();
        desktop.Check(IsLighter(), "The light theme did not update all surface colors.");
        var (lightExplorer, lightSource) = desktop.SampleSurfaceColors();
        desktop.Check(lightExplorer > darkExplorer && lightSource > darkSource, "The rendered explorer or editor stayed dark.");

        bool IsLighter() => inks.Select(desktop.Ink).Zip(dark).All(pair => pair.First.R > pair.Second.R);

        void PickLight()
        {
            desktop.Click("activity:view.theme");
            desktop.Draw();
            for (var step = 0; step < WorkbenchData.Load().Themes.Count && !IsLighter(); step++) desktop.Key(Key.Down);
            desktop.Draw();
        }
    }),
    ("the command palette runs a command and Go to line goes there", desktop =>
    {
        desktop.Insert(string.Concat(Enumerable.Range(1, 300).Select(line => $"line {line}\n")));
        // The keys come in one batch: none may be lost before the picker was ever drawn.
        desktop.Key(Key.G, Mods.Control);
        foreach (var digit in "250") desktop.Type(digit);
        desktop.Key(Key.Enter);
        desktop.Draw();
        desktop.Check(desktop.Position == (250, 1), $"Go to line went to {desktop.Position}.");
        desktop.Key(Key.P, Mods.Control | Mods.Shift);
        foreach (var letter in "duplicate line") desktop.Type(letter);
        desktop.WaitFor(() => desktop.HasBox("command:text.duplicateLines") && !desktop.HasBox("command:text.caretAbove"), "The palette did not find the command.");
        desktop.Key(Key.Enter);
        desktop.Draw();
        desktop.Check(desktop.Text.Contains("line 250\nline 250\nline 251"), "The palette did not run the command.");
    }),
    ("a turn of the wheel moves lists, tabs, the code and the terminal as many lines, and the way it is turned", desktop =>
    {
        const float Lines = 3, Row = 24;
        var step = Lines * Row * DesktopFixture.Scale;
        desktop.Key(Key.P, Mods.Control | Mods.Shift);
        // The list is still as it opens.
        desktop.Turn(TimeSpan.FromMilliseconds(400));
        desktop.Draw();
        const string Command = "command:file.close";
        var before = desktop.PlaceOf(Command);
        desktop.TurnWheel(Command, down: 1);
        desktop.Check(Math.Abs(before.Y - desktop.PlaceOf(Command).Y - step) < 1, $"A list went from {before.Y} to {desktop.PlaceOf(Command).Y} for a notch down.");
        desktop.TurnWheel(Command, down: -1);
        desktop.Check(Math.Abs(before.Y - desktop.PlaceOf(Command).Y) < 1, "A list did not come back for a notch up.");
        desktop.Key(Key.Escape);
        desktop.Draw();

        // Tabs lie beside each other, and the wheel goes along them.
        for (var count = 0; count < 16; count++) desktop.Key(Key.N, Mods.Control | Mods.Shift);
        desktop.Draw();
        var tab = $"document:{desktop.FirstPath}";
        before = desktop.PlaceOf(tab);
        desktop.TurnWheel("document-tabs", down: 1);
        desktop.Check(before.X - desktop.PlaceOf(tab).X > 1, "The tabs did not go on for a notch down.");
        desktop.TurnWheel("document-tabs", down: -1);
        desktop.Check(Math.Abs(before.X - desktop.PlaceOf(tab).X) < 1, "The tabs did not come back for a notch up.");

        desktop.Insert(new string('w', 400) + string.Concat(Enumerable.Range(1, 500).Select(static line => $"line {line}\n")));
        desktop.Key(Key.Home, Mods.Control);
        desktop.Draw();
        before = desktop.PointOf(1, 1);
        desktop.TurnWheel("source", right: 1);
        desktop.Check(desktop.PointOf(1, 1).X < before.X, "The code did not go to the right with the wheel.");
        desktop.TurnWheel("source", right: -1);
        desktop.Check(desktop.PointOf(1, 1) == before, "The code did not come back from the right.");
        desktop.TurnWheel("source", down: 1, mods: Mods.Shift);
        desktop.Check(desktop.PointOf(1, 1).X < before.X && desktop.FirstLine == 0, "With Shift the wheel did not go to the right.");
        desktop.TurnWheel("source", right: -1);
        desktop.TurnWheel("source", down: 1);
        desktop.Check(desktop.FirstLine == Lines, $"The code begins at line {desktop.FirstLine} after a notch down.");

        desktop.Key(Key.GraveAccent, Mods.Control);
        desktop.WaitFor(() => desktop.TerminalText.EndsWith('>'), "No shell started.");
        foreach (var letter in "for /L %i in (1,1,90) do @echo row %i") desktop.Type(letter);
        desktop.Key(Key.Enter);
        // The shell and its console take turns for each row, and wait for each turn on a busy computer.
        desktop.WaitFor(() => desktop.TerminalText.Contains("row 90\n", StringComparison.Ordinal) && desktop.TerminalText.EndsWith('>'), "The rows were not written.", DesktopFixture.BuildLimit);
        var first = desktop.FirstTerminalRow;
        // A touchpad sends a notch in small parts.
        for (var part = 0; part < 10; part++) desktop.TurnWheel("terminal", down: -0.1f);
        desktop.Check(desktop.FirstTerminalRow == first - Lines, $"The terminal went from row {first} to {desktop.FirstTerminalRow} for a notch up in ten parts.");
    }),
    ("find steps through the matches and replaces them", desktop =>
    {
        desktop.Key(Key.A, Mods.Control);
        desktop.Insert("cat dog cat dog cat");
        desktop.Key(Key.Home, Mods.Control);
        desktop.Key(Key.H, Mods.Control);
        foreach (var letter in "cat") desktop.Type(letter);
        desktop.Draw();
        desktop.Key(Key.Enter);
        desktop.Draw();
        desktop.Check(desktop.Selected == "cat" && desktop.Position == (1, 4), $"Enter went to {desktop.Position}.");
        desktop.Key(Key.Enter);
        desktop.Draw();
        desktop.Check(desktop.Position == (1, 12), $"The second Enter went to {desktop.Position}.");
        desktop.Key(Key.Tab);
        foreach (var letter in "cow") desktop.Type(letter);
        desktop.Draw();
        desktop.Click("find-replace-one");
        desktop.Draw();
        desktop.Check(desktop.Text == "cat dog cow dog cat", $"Replace made '{desktop.Text}'.");
        desktop.Click("find-replace-all");
        desktop.Draw();
        desktop.Check(desktop.Text == "cow dog cow dog cow", $"Replace all made '{desktop.Text}'.");
        desktop.Key(Key.Escape);
        desktop.Draw();
        desktop.Check(!desktop.HasBox("find-pane"), "Escape did not close the search.");
        desktop.Key(Key.Z, Mods.Control);
        desktop.Draw();
        desktop.Check(desktop.Text == "cat dog cow dog cat", "Replace all was not one step to undo.");
    }),
    ("search in files opens the match", desktop =>
    {
        desktop.Key(Key.F, Mods.Control | Mods.Shift);
        foreach (var letter in "Nested") desktop.Type(letter);
        desktop.WaitFor(() => desktop.HasBox("search-result:1"), "The search found nothing.");
        desktop.Click("search-result:1");
        desktop.WaitFor(() => desktop.Path == desktop.ChildPath && desktop.Selected == "Nested", "The match was not opened and selected.");
    }),
    ("a file that changes on disk reloads, or asks when both changed", desktop =>
    {
        File.WriteAllText(desktop.FirstPath, "class Changed { }");
        desktop.WaitFor(() => desktop.Text == "class Changed { }", "The file was not read again.");
        desktop.Type('x');
        File.WriteAllText(desktop.FirstPath, "class Theirs { }");
        desktop.WaitFor(() => desktop.HasBox("banner-keep"), "Nothing told of the change on disk.");
        desktop.Check(desktop.Text == "xclass Changed { }", "The unsaved text was lost.");
        desktop.Click("banner-keep");
        desktop.Draw();
        desktop.Key(Key.S, Mods.Control);
        desktop.WaitFor(() => !desktop.IsModified, "The kept text was not saved.");
        desktop.Check(File.ReadAllText(desktop.FirstPath) == "xclass Changed { }", "The kept text did not go over the disk.");
    }),
    ("files are made and renamed in the explorer", desktop =>
    {
        desktop.Key(Key.N, Mods.Control);
        foreach (var letter in "New.cs") desktop.Type(letter);
        desktop.Key(Key.Enter);
        var made = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(desktop.FirstPath)!, "New.cs");
        desktop.WaitFor(() => desktop.Path == made && desktop.HasBox(made), "The new file was not made and opened.");
        desktop.RightClick(made);
        desktop.WaitFor(() => desktop.HasBox("entry:explorer.rename"), "The explorer has no menu.");
        desktop.Click("entry:explorer.rename");
        desktop.Draw();
        desktop.Key(Key.A, Mods.Control);
        foreach (var letter in "Old.cs") desktop.Type(letter);
        desktop.Key(Key.Enter);
        var renamed = made.Replace("New.cs", "Old.cs");
        desktop.WaitFor(() => desktop.Path == renamed && !desktop.HasBox($"document:{made}:close"), "The open tab did not follow the rename.");
        desktop.Check(File.Exists(renamed) && !File.Exists(made), "The file was not renamed.");
    }),
    ("a setting takes effect at once and is kept", desktop =>
    {
        desktop.Key(Key.Comma, Mods.Control);
        desktop.Draw();
        desktop.Click("settings-group:editor");
        desktop.Draw();
        desktop.Click("less:editor.tabSize");
        desktop.Draw();
        desktop.Click("less:editor.tabSize");
        desktop.Draw();
        desktop.Click($"document:{desktop.FirstPath}");
        desktop.Draw();
        desktop.Key(Key.Home, Mods.Control);
        desktop.Key(Key.Tab);
        desktop.Check(desktop.Text == "  " + DesktopFixture.InitialText, "The tab size did not change.");
        desktop.Check(File.ReadAllText(desktop.SettingsPath).Contains("editor.tabSize"), "The setting was not written.");
    }),
    ("letters of shortcuts are those of the keyboard's layout", desktop =>
    {
        desktop.Key(Key.A, Mods.Control);
        desktop.Type('x');
        // Z and Y stand in each other's place on a Hungarian keyboard.
        desktop.Key(Key.Y, Mods.Control, virtualKey: Key.Z);
        desktop.Check(desktop.Text == DesktopFixture.InitialText, "The key with Z on it did not undo.");
        desktop.Key(Key.Z, Mods.Control, virtualKey: Key.Y);
        desktop.Check(desktop.Text == "x", "The key with Y on it did not redo.");
    }),
    ("a shortcut of two strokes waits for the second, and types neither", desktop =>
    {
        const string Prose = "hello";
        desktop.Key(Key.A, Mods.Control);
        desktop.Insert(Prose);
        desktop.Key(Key.K, Mods.Control);
        desktop.Draw();
        desktop.Check(desktop.HasBox("status:shortcut"), "The status bar does not show the waiting key.");
        desktop.Key(Key.LeftControl, Mods.Control);
        desktop.Key(Key.P);
        desktop.Type('p');
        desktop.Draw();
        desktop.Check(desktop.Text == "Hello", $"The second stroke did not run its command: {desktop.Text}.");
        desktop.Check(!desktop.HasBox("status:shortcut"), "The key still waits after its shortcut.");
        desktop.Key(Key.K, Mods.Control);
        desktop.Key(Key.Escape);
        desktop.Key(Key.End);
        desktop.Key(Key.X);
        desktop.Type('x');
        desktop.Check(desktop.Text == "Hellox", "Typing did not go on after a shortcut was given up.");
        desktop.Key(Key.K, Mods.Control);
        desktop.Key(Key.Q);
        desktop.Type('q');
        desktop.Key(Key.Y);
        desktop.Type('y');
        desktop.Check(desktop.Text == "Helloxy", $"A shortcut that means nothing left {desktop.Text}.");
    }),
    ("a file is indented as it is, as its .editorconfig says, or as was picked", desktop =>
    {
        File.WriteAllText(desktop.SecondPath, "class B\n{\n\tint first;\n\tint second;\n}\n");
        desktop.Key(Key.P, Mods.Control);
        desktop.Type('B');
        desktop.WaitFor(() => desktop.HasBox($"quick-open-result:{desktop.SecondPath}"), "Quick Open did not find the file.");
        desktop.Key(Key.Enter);
        desktop.WaitFor(() => desktop.Path == desktop.SecondPath, "The file did not open.");
        IndentsWith("\t", "tabs, as it is");
        File.WriteAllText(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(desktop.SecondPath)!, ".editorconfig"), "[*.cs]\nindent_style = space\nindent_size = 3\n");
        desktop.WaitFor(() => desktop.Indentation == (false, 3), "The new .editorconfig was not read.");
        IndentsWith("   ", "three spaces, as .editorconfig says");
        desktop.Run("code.indentation");
        desktop.Draw();
        foreach (var letter in "tabs: 8") desktop.Type(letter);
        desktop.Key(Key.Enter);
        desktop.Draw();
        desktop.Check(desktop.Indentation == (true, 8), $"The picked indentation is not used, but {desktop.Indentation}.");

        void IndentsWith(string text, string why)
        {
            desktop.GoTo(1, 1);
            desktop.Key(Key.Tab);
            desktop.Check(desktop.Text.StartsWith(text + "class"), $"Tab did not put in {why}.");
            desktop.Key(Key.Z, Mods.Control);
        }
    }),
    ("copied code is trimmed and coloured for others, whole here, and comes back later", desktop =>
    {
        const string Code = "class A\n{\n    int first;\n        int second;\n}\n";
        desktop.Key(Key.A, Mods.Control);
        desktop.Insert(Code);
        desktop.Classify(Code.IndexOf("int first"), 3, "keyword");
        desktop.Key(Key.C, Mods.Control);
        desktop.Check(desktop.Clipboard.Text == "\n", $"An empty line was not copied as one: '{desktop.Clipboard.Text}'.");
        desktop.DragText((3, 5), (4, 20));
        desktop.Key(Key.C, Mods.Control);
        desktop.Check(desktop.Clipboard.Text == "int first;\n    int second;", $"The indentation was not left out: '{desktop.Clipboard.Text}'.");
        desktop.Check(desktop.Clipboard.Html?.Contains(">int</span> first;\n    int second;</pre>") == true, $"The colours are missing: {desktop.Clipboard.Html}");
        desktop.GoTo(6, 1);
        desktop.Key(Key.V, Mods.Control);
        desktop.Check(desktop.Text == Code + "int first;\n        int second;", "Pasted here, the text was not as it was copied.");
        desktop.DragText((1, 1), (1, 6));
        desktop.Key(Key.C, Mods.Control);
        desktop.Clipboard.Put("from elsewhere");
        desktop.GoTo(6, 1);
        desktop.Key(Key.V, Mods.Control);
        desktop.Check(desktop.Text.Contains("}\nfrom elsewhereint first;"), "What another program copied was not pasted.");
        desktop.Key(Key.V, Mods.Control | Mods.Shift);
        desktop.Draw();
        foreach (var letter in "int fi") desktop.Type(letter);
        desktop.Key(Key.Enter);
        desktop.Check(desktop.Text.Contains("from elsewhereint first;\n        int second;int first;"), "The earlier copy did not come back.");
        desktop.Check(desktop.Clipboard.Text == "int first;\n        int second;", "The earlier copy is not the clipboard's now.");
    }),
    ("words from the file are offered while typing, and Enter stays a line break", desktop =>
    {
        var lua = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(desktop.SecondPath)!, "words.lua");
        File.WriteAllText(lua, "local window = 1\nlocal windowed = 2\n");
        desktop.Open(lua);
        desktop.GoTo(3, 1);
        foreach (var letter in "wi") desktop.Type(letter);
        desktop.Draw();
        desktop.Check(!desktop.HasBox("language-popup"), "Words were offered too soon.");
        desktop.Type('n');
        desktop.Draw();
        desktop.Check(desktop.HasBox("language-popup"), "The words of the file were not offered.");
        desktop.Key(Key.Enter);
        desktop.Check(desktop.Text.EndsWith("\nwin\n"), "Enter took a word nobody picked.");
        foreach (var letter in "win") desktop.Type(letter);
        desktop.Key(Key.Down);
        desktop.Key(Key.Enter);
        desktop.Check(desktop.Text.EndsWith("\nwin\nwindow"), $"The picked word was not put in: {desktop.Text}");
        desktop.Key(Key.Enter);
        desktop.Type('l');
        desktop.Key(Key.Space, Mods.Control);
        desktop.Draw();
        desktop.Check(desktop.HasBox("language-popup"), "Asked for, the words did not come.");
        desktop.Key(Key.Escape);
        desktop.Key(Key.Slash, Mods.Alt);
        desktop.Check(desktop.Text.EndsWith("\nwindow\nlocal"), "The nearest word was not completed.");
    }),
    ("keys are recorded, played as one step, named, and play from their own keys", desktop =>
    {
        const string Before = "one\ntwo\nthree\nfour";
        desktop.Key(Key.A, Mods.Control);
        desktop.Insert(Before);
        desktop.GoTo(1, 1);
        desktop.Key(Key.K, Mods.Control);
        desktop.Key(Key.R, Mods.Control);
        desktop.Draw();
        desktop.Check(desktop.HasBox("status:macro"), "Nothing tells that a macro is recorded.");
        desktop.Type('<');
        desktop.Key(Key.End);
        desktop.Type('>');
        desktop.Key(Key.Down);
        desktop.Key(Key.Home);
        desktop.Key(Key.K, Mods.Control);
        desktop.Key(Key.R, Mods.Control);
        desktop.Draw();
        desktop.Check(!desktop.HasBox("status:macro"), "The recording did not end.");
        desktop.Key(Key.R, Mods.Control | Mods.Shift);
        desktop.Check(desktop.Text == "<one>\n<two>\nthree\nfour", $"The macro did not do the same again: {desktop.Text}");
        desktop.Key(Key.Z, Mods.Control);
        desktop.Check(desktop.Text == "<one>\ntwo\nthree\nfour", $"The macro was not one step: {desktop.Text}");

        desktop.Run("macro.save");
        desktop.Draw();
        Answer("Wrap");
        Answer("Ctrl+K 1");
        desktop.WaitFor(() => File.Exists(System.IO.Path.Combine(desktop.UserFolder, "macros.json")), "The macro was not saved.");
        desktop.GoTo(3, 1);
        desktop.Key(Key.K, Mods.Control);
        desktop.Key(Key.D1);
        desktop.Type('1');
        desktop.Check(desktop.Text == "<one>\ntwo\n<three>\nfour", $"Its own keys did not play the macro: {desktop.Text}");

        void Answer(string text)
        {
            desktop.WaitFor(() => desktop.HasBox("dialog-name"), "No name or keys were asked for.");
            foreach (var letter in text) desktop.Type(letter);
            desktop.Draw();
            desktop.Key(Key.Enter);
            desktop.Draw();
        }
    }),
    ("a terminal takes keys, stops a program, copies and ends", desktop =>
    {
        desktop.Key(Key.GraveAccent, Mods.Control);
        desktop.WaitFor(() => desktop.TerminalText.EndsWith('>'), "No shell started.");
        TypeLine("echo árvíz 100%&cd");
        desktop.WaitFor(() => desktop.TerminalText.Contains("\nárvíz 100%\n") && desktop.TerminalText.Contains(System.IO.Path.GetDirectoryName(desktop.FirstPath)!),
            "The shell did not answer in the workspace's folder.");
        desktop.Check(desktop.Text == DesktopFixture.InitialText, "What was typed went into the code.");
        TypeLine("ping -t 127.0.0.1");
        desktop.WaitFor(() => desktop.TerminalText.Split("127.0.0.1").Length > 3, "The program did not run.");
        desktop.Key(Key.C, Mods.Control);
        desktop.WaitFor(() => desktop.TerminalText.EndsWith('>'), "Ctrl+C did not stop the program.");
        desktop.Key(Key.GraveAccent, Mods.Control);
        desktop.Draw();
        desktop.Check(!desktop.HasBox("terminal"), "The same keys did not hide the terminal.");
        desktop.Type('x');
        desktop.Check(desktop.Text == "x" + DesktopFixture.InitialText, "The code did not get the keys back.");
        desktop.Key(Key.GraveAccent, Mods.Control);
        desktop.Draw();
        desktop.Check(desktop.TerminalText.Contains("árvíz"), "The terminal lost its text while it was hidden.");
        desktop.Key(Key.GraveAccent, Mods.Control | Mods.Shift);
        desktop.WaitFor(() => desktop.HasBox("terminal:2: cmd") && !desktop.TerminalText.Contains("árvíz") && desktop.TerminalText.EndsWith('>'), "A second terminal did not start.");
        desktop.Click("terminal:1: cmd");
        desktop.WaitFor(() => desktop.TerminalText.Contains("árvíz"), "A click did not show the first terminal.");
        TypeLine("exit");
        desktop.WaitFor(() => !desktop.HasBox("terminal:1: cmd"), "The terminal stayed after its shell ended.");
        desktop.Click("panel-tool:terminal.close");
        desktop.WaitFor(() => !desktop.HasBox("terminal"), "The last terminal did not close.");

        void TypeLine(string line)
        {
            foreach (var letter in line) desktop.Type(letter);
            desktop.Key(Key.Enter);
        }
    }),
    ("changes since the commit show beside the code, are reverted, staged and committed", desktop =>
    {
        desktop.Git("init", "--quiet", "--initial-branch=main");
        foreach (var (name, value) in (ReadOnlySpan<(string, string)>)[("user.name", "Test"), ("user.email", "test@example.invalid"), ("commit.gpgsign", "false"), ("core.autocrlf", "false")])
            desktop.Git("config", name, value);
        File.WriteAllText(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(desktop.FirstPath)!, ".gitignore"), "bin/\n");
        desktop.Git("add", "--all");
        desktop.Git("commit", "--quiet", "-m", "First");
        desktop.Key(Key.G, Mods.Control | Mods.Shift);
        desktop.WaitFor(() => desktop.HasBox("commit"), "The changes view did not find the repository.");
        desktop.GoTo(1, 1);
        desktop.Insert("// new\n");
        desktop.WaitFor(() => desktop.ChangePixels() > 0, "The new line got no mark.");
        desktop.GoTo(1, 1);
        desktop.Key(Key.P, Mods.Control | Mods.Shift);
        foreach (var letter in "Revert this") desktop.Type(letter);
        desktop.Draw();
        desktop.Key(Key.Enter);
        desktop.WaitFor(() => desktop.Text == DesktopFixture.InitialText, "The change was not reverted.");
        desktop.WaitFor(() => desktop.ChangePixels() == 0, "The mark stayed after the change was gone.");
        desktop.Insert("// kept\n");
        desktop.Key(Key.S, Mods.Control);
        desktop.WaitFor(() => desktop.HasBox("change:1") && desktop.CanRun("git.stageAll"), "The saved file is not among the changes.");
        // The list stays while the folder is read again.
        desktop.Run("explorer.refresh");
        for (var timer = Stopwatch.StartNew(); timer.Elapsed < TimeSpan.FromSeconds(1); desktop.Draw())
            desktop.Check(desktop.HasBox("change:1"), "The changes went away while the folder was read.");
        desktop.Click("changes:git.stageAll");
        desktop.WaitFor(() => desktop.Git("diff", "--cached", "--name-only") == "A.cs", "The file was not staged.");
        desktop.Click("commit-message");
        desktop.Draw();
        foreach (var letter in "Másodík") desktop.Type(letter);
        desktop.Draw();
        desktop.WaitFor(() => desktop.CanCommit, "The commit is not possible.");
        desktop.Key(Key.Enter, Mods.Control);
        desktop.WaitFor(() => desktop.Git("log", "-1", "--format=%s") == "Másodík", "The commit was not made.");
        desktop.WaitFor(() => !desktop.HasBox("change:0"), "The committed file is still among the changes.");
        desktop.WaitFor(() => desktop.ChangePixels() == 0, "The committed line is still marked.");
    }),
    ("several carets are put with the keyboard and the pointer, and type together", desktop =>
    {
        desktop.Insert("aa\nbb\ncc\n");
        desktop.GoTo(1, 1);
        desktop.Key(Key.Down, Mods.Control | Mods.Alt);
        desktop.ClickText(3, 1, Mods.Alt);
        desktop.Type('x');
        desktop.Check(desktop.Text.StartsWith("xaa\nxbb\nxcc\n", StringComparison.Ordinal), $"Not every caret typed: {desktop.Text}");
        desktop.Draw();
        desktop.Key(Key.Escape);
        desktop.Type('y');
        desktop.Check(desktop.Text.Count(letter => letter == 'y') == 1, "Escape did not leave one caret.");
        desktop.Key(Key.Z, Mods.Control);
        desktop.Key(Key.Z, Mods.Control);
        desktop.Check(desktop.Text.StartsWith("aa\nbb\ncc\n", StringComparison.Ordinal), "The carets' typing is not one step.");
        desktop.DragText((1, 1), (3, 2), Mods.Alt | Mods.Shift);
        desktop.Check(desktop.Selected == "a\nb\nc", $"The box selected \"{desktop.Selected}\".");
    }),
    ("code folds, is passed over, and opens where it is gone to", desktop =>
    {
        desktop.Insert("class C\n{\n    void D()\n    {\n    }\n}\nlast\n");
        desktop.GoTo(3, 5);
        desktop.Draw();
        var before = desktop.PointOf(7, 1).Y;
        desktop.Run("code.foldAll");
        desktop.Draw();
        desktop.Check(desktop.Position.Line == 1, "The caret stayed in the fold.");
        desktop.Check(desktop.PointOf(7, 1).Y < before, "The lines below did not move up.");
        desktop.Key(Key.Down);
        desktop.Check(desktop.Position.Line == 7, $"Down went to line {desktop.Position.Line}.");
        desktop.GoTo(4, 1);
        desktop.Draw();
        desktop.Check(desktop.PointOf(7, 1).Y == before, "The fold did not open.");
        desktop.PressBeside(3);
        desktop.Draw();
        desktop.Check(desktop.PointOf(7, 1).Y < before, "The arrow did not fold.");
        desktop.GoTo(7, 1);
        desktop.Insert("more\n");
        desktop.GoTo(1, 1);
        desktop.Insert("top\n");
        desktop.Draw();
        desktop.Check(desktop.PointOf(6, 1).Y == desktop.PointOf(4, 1).Y, "The fold did not follow its lines.");
    }),
    ("one file is edited in two sides, each with its own caret", desktop =>
    {
        desktop.GoTo(1, 3);
        desktop.Run("view.split");
        desktop.Draw();
        desktop.Draw();
        desktop.Check(desktop.HasBox("source") && desktop.HasBox("source:2"), "There are no two sides.");
        desktop.GoTo(1, 1);
        desktop.Type('x');
        desktop.Check(desktop.Text == "x" + DesktopFixture.InitialText, "The second side does not type.");
        desktop.Run("view.otherSide");
        desktop.Draw();
        desktop.Check(desktop.Position == (1, 4), $"The first side's caret is at {desktop.Position}.");
        desktop.Click(desktop.SecondPath);
        desktop.WaitFor(() => desktop.Path == desktop.SecondPath, "B did not open in the first side.");
        desktop.Click("source:2");
        desktop.Draw();
        desktop.Check(desktop.Path == desktop.FirstPath, "A click did not go to the other side.");
        desktop.Run("file.close");
        desktop.WaitFor(() => desktop.Path == desktop.SecondPath && desktop.HasBox("source") && !desktop.HasBox("source:2"), "The side did not end with its last tab.");
        desktop.Check(desktop.HasBox($"document:{desktop.FirstPath}"), "The file was closed in the first side too.");
        desktop.Click($"document:{desktop.FirstPath}");
        desktop.WaitFor(() => desktop.Path == desktop.FirstPath && desktop.IsModified, "The unsaved text is gone.");
        desktop.Run("file.close");
        desktop.WaitFor(() => desktop.HasBox("dialog.discard"), "The last tab of an unsaved file was closed unasked.");
        desktop.Click("dialog.discard");
        desktop.WaitFor(() => desktop.Path == desktop.SecondPath && !desktop.HasBox($"document:{desktop.FirstPath}"), "The file was not closed.");
    }),
    ("an untitled text is saved as a file", desktop =>
    {
        desktop.Key(Key.N, Mods.Control | Mods.Shift);
        desktop.Draw();
        foreach (var letter in "hello") desktop.Type(letter);
        desktop.Key(Key.S, Mods.Control);
        desktop.Draw();
        desktop.Draw();
        desktop.Key(Key.A, Mods.Control);
        foreach (var letter in desktop.SecondPath) desktop.Type(letter);
        desktop.Draw();
        desktop.Key(Key.Enter);
        desktop.WaitFor(() => desktop.HasBox("dialog.replace"), "It was not asked about the file that is there.");
        desktop.Check(File.ReadAllText(desktop.SecondPath) == "class B { }", "The file was written over unasked.");
        desktop.Click("dialog.replace");
        desktop.WaitFor(() => desktop.Path == desktop.SecondPath && !desktop.IsModified && desktop.HasBox($"document:{desktop.SecondPath}"), "The text did not become the file's.");
        desktop.Check(File.ReadAllText(desktop.SecondPath) == "hello", "The file has another text.");
    }),
    ("the open text is compared with the saved one, and a change is taken back", desktop =>
    {
        desktop.Insert("one\ntwo\n");
        desktop.Draw();
        desktop.Run("compare.saved");
        desktop.WaitFor(() => desktop.HasBox("compared") && desktop.RowsBeside > 0, "The comparison did not show.");
        desktop.GoTo(1, 1);
        desktop.WaitFor(() => desktop.CanRun("git.revertChange"), "There is no change to take back.");
        desktop.Run("git.revertChange");
        desktop.Check(desktop.Text == DesktopFixture.InitialText, "The change was not taken back.");
        desktop.WaitFor(() => desktop.RowsBeside == 0, "The empty rows stayed.");
        desktop.Run("compare.close");
        desktop.WaitFor(() => !desktop.HasBox("compared"), "The comparison did not end.");
    }),
    ("both sides of a comparison are scrolled to the same lines", desktop =>
    {
        desktop.Insert(string.Concat(Enumerable.Range(1, 200).Select(line => $"line {line}\n")));
        desktop.Key(Key.S, Mods.Control);
        desktop.WaitFor(() => !desktop.IsModified, "The file was not saved.");
        desktop.GoTo(50, 1);
        desktop.Insert("new\nnew\nnew\n");
        desktop.GoTo(150, 1);
        desktop.Draw();
        desktop.Run("compare.saved");
        desktop.WaitFor(() => desktop.RowsBeside == 3 && desktop.IsAligned(153, 150), "The sides do not start at the same lines.");
        desktop.Scroll(10);
        desktop.WaitFor(() => desktop.IsAligned(120, 117), "The sides are not scrolled together.");
        desktop.GoTo(10, 1);
        desktop.WaitFor(() => desktop.IsAligned(10, 10), "The other side did not follow the caret.");
    }),
    ("a text is replaced in all files, and undone in all", desktop =>
    {
        desktop.Key(Key.F, Mods.Control | Mods.Shift);
        desktop.Draw();
        desktop.Draw();
        foreach (var letter in "class") desktop.Type(letter);
        desktop.Draw();
        desktop.WaitFor(() => desktop.CanRun("find.replaceInFiles"), "Nothing was found.");
        desktop.Click("search-replace");
        desktop.Draw();
        foreach (var letter in "struct") desktop.Type(letter);
        desktop.Draw();
        desktop.Run("find.replaceInFiles");
        desktop.WaitFor(() => desktop.HasBox("find.replaceAll"), "It was not asked first.");
        desktop.Check(desktop.Text == DesktopFixture.InitialText, "It was replaced unasked.");
        desktop.Click("find.replaceAll");
        desktop.WaitFor(() => desktop.Text == "struct A { }" && ReadClosed() == "struct Nested { }", "Not every file was changed.");
        desktop.Run("changes.undo");
        desktop.WaitFor(() => desktop.Text == DesktopFixture.InitialText && ReadClosed() == "class Nested { }", "Not every file was undone.");

        string ReadClosed()
        {
            try { return File.ReadAllText(desktop.ChildPath); }
            catch (IOException) { return string.Empty; }
        }
    }),
    ("another folder takes the place of the open one, whose files are closed", desktop =>
    {
        var other = Directory.CreateDirectory(System.IO.Path.Combine(desktop.WorkspacePath, "Other"));
        var otherFile = System.IO.Path.Combine(other.FullName, "Other.cs");
        File.WriteAllText(otherFile, "class Other { }");
        desktop.Open(desktop.SecondPath);
        desktop.WaitFor(() => desktop.Path == desktop.SecondPath, "B did not open.");
        desktop.Type('x');
        desktop.Choose(other.FullName);
        desktop.WaitFor(() => desktop.HasBox("dialog.save"), "Unsaved text was not asked about.");
        desktop.Click("dialog.cancel");
        desktop.WaitFor(() => !desktop.HasBox("dialog.save"), "The question did not go.");
        desktop.Check(desktop.Text == "xclass B { }" && desktop.HasBox($"document:{desktop.FirstPath}:close"), "Cancelling did not keep the open files.");
        desktop.Choose(other.FullName);
        desktop.WaitFor(() => desktop.HasBox("dialog.save"), "Unsaved text was not asked about again.");
        desktop.Click("dialog.save");
        desktop.WaitFor(() => desktop.HasBox(otherFile), "The other folder did not open.");
        desktop.Check(File.ReadAllText(desktop.SecondPath) == "xclass B { }", "The text was not saved.");
        desktop.Check(!desktop.HasBox($"document:{desktop.FirstPath}:close") && !desktop.HasBox($"document:{desktop.SecondPath}:close"), "Files of the folder before stayed open.");
        desktop.Check(!desktop.CanRun("go.back"), "The places of the folder before are still gone back to.");
        desktop.Choose(desktop.WorkspacePath);
        desktop.WaitFor(() => desktop.HasBox(desktop.SecondPath) && !desktop.HasBox(otherFile), "The first folder did not come back.");
        desktop.Run("file.closeWorkspace");
        desktop.WaitFor(() => desktop.HasBox("welcome:file.openSolution") && !desktop.HasBox(desktop.SecondPath), "Closing the folder did not leave the welcome page.");
    }),
    ("the button beside the project's name closes it with its files", desktop =>
    {
        const string Button = "tool:file.closeWorkspace";
        desktop.Check(desktop.HasBox(Button) && desktop.HasPicture(Button), "The open folder has no button to close it with.");
        desktop.Type('x');
        desktop.Click(Button);
        desktop.WaitFor(() => desktop.HasBox("dialog.save"), "Unsaved text was not asked about.");
        desktop.Click("dialog.discard");
        desktop.WaitFor(() => desktop.HasBox("welcome:file.openSolution") && !desktop.HasBox(desktop.SecondPath), "Closing did not leave the welcome page.");
        desktop.Check(!desktop.HasBox(Button), "There is still a button to close what is not open.");
        var session = desktop.SaveSession();
        desktop.Check(session is { Workspace: null, Project: null, Windows: [{ Grid.Side: { Active: null, Files.Length: 0 } }] }, "The next start would open it again.");
    }),
    ("the session remembers what was open", desktop =>
    {
        desktop.WaitFor(() => desktop.HasBox(desktop.SecondPath), "The explorer did not show B.");
        desktop.Click(desktop.SecondPath);
        desktop.WaitFor(() => desktop.Path == desktop.SecondPath, "B did not open.");
        var session = desktop.SaveSession();
        desktop.Check(session.Windows is [{ Grid.Side: { Files.Length: 2 } side }] && side.Active == desktop.SecondPath, "The session does not hold the open files.");
    }),
};

// What is remembered shows before the language service has started. Here it never does.
var unservedTests = new (string Name, Action<DesktopFixture> Run)[]
{
    ("a new solution of either format has the files it was asked for, and takes no one else's place", desktop =>
    {
        foreach (var format in (string[])["slnx", "sln"])
        {
            desktop.Run("file.newSolution");
            desktop.WaitFor(() => desktop.HasBox("newSolution:name"), "The page for a new solution did not open.");
            desktop.Check(!desktop.HasBox("newSolution-search"), "A page with one group has a search.");
            desktop.Fill("newSolution:folder", desktop.FolderPath);
            desktop.Fill("newSolution:name", "Sho*p");
            desktop.WaitFor(() => !desktop.CanRun("page.accept"), "A name that no file can have is taken.");
            desktop.Fill("newSolution:name", $"Shop.{format}");
            if (format == "sln")
            {
                desktop.Click("newSolution:format");
                desktop.WaitFor(() => desktop.HasBox("newSolution:format-item1"), "The formats are not listed.");
                desktop.Click("newSolution:format-item1");
            }

            desktop.WaitFor(() => desktop.CanRun("page.accept"), "The solution cannot be made.");
            desktop.Click("newSolution-accept");
            var home = Path.Combine(desktop.FolderPath, $"Shop.{format}");
            desktop.WaitFor(() => File.Exists(Path.Combine(home, $"Shop.{format}.{format}")), "The solution was not made.");
            desktop.WaitFor(() => !desktop.HasBox("newSolution:name") && desktop.HasBox("newProject-tab"), "The page stayed, or did not go on to a project.");
            desktop.Check(File.ReadAllText(Path.Combine(home, ".gitignore")).Contains("obj/", StringComparison.Ordinal) && File.Exists(Path.Combine(home, ".editorconfig")), "The solution has not the files it was asked for.");
            desktop.Check(!desktop.HasBox($"document:{desktop.FirstPath}:close"), "A file of the folder before stayed open.");
        }

        desktop.Run("file.newSolution");
        desktop.WaitFor(() => desktop.HasBox("newSolution:name"), "The page for a new solution did not open again.");
        desktop.Fill("newSolution:folder", desktop.FolderPath);
        var taken = Path.Combine(desktop.FolderPath, "Shop.slnx", "Shop.slnx.slnx");
        // The program may be reading it just now.
        desktop.WaitFor(() =>
        {
            File.AppendAllText(taken, "<!-- kept -->");
            return true;
        }, "The solution's file is held.");
        var kept = File.ReadAllText(taken);
        // Whether the place is free is looked up in the background. The button may be pressed sooner, which must harm nothing.
        using (new HeldThreads(leftFree: 0))
        {
            desktop.Fill("newSolution:name", "Shop.slnx");
            desktop.Check(desktop.CanRun("page.accept"), "The page waits for the look at the place.");
            desktop.Click("newSolution-accept");
        }

        desktop.WaitFor(() => !desktop.CanRun("page.accept") && desktop.Output.Any(static line => line.Contains("is there already", StringComparison.Ordinal)), "A solution may be made where another one is.");
        desktop.Check(File.ReadAllText(taken) == kept && desktop.HasBox("newSolution:name"), "The solution that was there is not as it was.");
    }),
    ("a solution shows without the language service, and leaves nothing behind for the folder that is opened next", desktop =>
    {
        var solution = desktop.WriteSolution();
        desktop.Choose(solution);
        desktop.WaitFor(() => desktop.HasBox($"project:{desktop.AppProject}") && desktop.HasBox($"project:{desktop.LibraryProject}"), "The solution waits for the language service.");
        desktop.Choose(desktop.FolderPath);
        desktop.WaitFor(() => desktop.HasBox(desktop.ChildPath), "The folder did not show its file.");
        desktop.Check(!desktop.HasBox($"project:{desktop.AppProject}") && !desktop.CanRun("explorer.solution"), "The solution before is still shown.");
    }),
    ("two clicks on a solution in the folder open it, and one shows its text", desktop =>
    {
        var solution = desktop.WriteSolution();
        var folder = System.IO.Path.GetDirectoryName(solution)!;
        File.WriteAllText(System.IO.Path.Combine(folder, "Other.slnx"), "<Solution />");
        desktop.Choose(folder);
        desktop.WaitFor(() => desktop.HasBox("choice:0"), "Nothing asked which of two solutions is meant.");
        desktop.Key(Key.Escape);
        desktop.WaitFor(() => desktop.HasBox(solution), "The folder does not show its solution.");
        desktop.Click(solution);
        desktop.WaitFor(() => desktop.Path == solution, "One click did not show the text.");
        desktop.Check(!desktop.HasBox($"project:{desktop.AppProject}"), "One click opened the solution.");
        desktop.Click(solution);
        desktop.Click(solution);
        desktop.WaitFor(() => desktop.HasBox($"project:{desktop.AppProject}"), "Two clicks did not open the solution.");
        desktop.Check(!desktop.HasBox($"document:{solution}:close"), "The text of the folder before stayed open.");
    }),
    ("a folder with several solutions asks which one, and takes it the next time", desktop =>
    {
        var solution = desktop.WriteSolution();
        var folder = System.IO.Path.GetDirectoryName(solution)!;
        File.WriteAllText(System.IO.Path.Combine(folder, "Other.slnx"), "<Solution />");
        desktop.Choose(folder);
        desktop.WaitFor(() => desktop.HasBox("choice:1"), "Nothing asked which of two solutions is meant.");
        foreach (var letter in "Shop") desktop.Type(letter);
        desktop.Draw();
        desktop.Key(Key.Enter);
        desktop.WaitFor(() => desktop.HasBox($"project:{desktop.AppProject}"), "The solution that was picked did not open.");
        desktop.Choose(desktop.FolderPath);
        desktop.WaitFor(() => desktop.HasBox(desktop.ChildPath), "The other folder did not open.");
        desktop.Choose(folder);
        desktop.WaitFor(() => desktop.HasBox($"project:{desktop.AppProject}"), "The solution that was picked last did not open.");
        desktop.Check(!desktop.HasBox("choice:0"), "It was asked again.");
    }),
    ("a solution of several platforms is built for the one picked, which is kept", desktop =>
    {
        var solution = desktop.WriteSolution();
        File.WriteAllText(solution, File.ReadAllText(solution).Replace("<Solution>",
            """<Solution><Configurations><BuildType Name="Debug" /><BuildType Name="Release" /><Platform Name="Any CPU" /><Platform Name="x64" /></Configurations>""", StringComparison.Ordinal));
        desktop.Choose(solution);
        desktop.WaitFor(() => desktop.HasBox($"project:{desktop.AppProject}"), "The solution did not open.");
        desktop.Run("build.configuration");
        desktop.WaitFor(() => desktop.HasBox("choice:3"), "Not every configuration and platform is offered.");
        foreach (var letter in "Release | x64") desktop.Type(letter);
        desktop.Draw();
        desktop.Key(Key.Enter);
        desktop.Draw();
        desktop.Check(desktop.SaveSession().StateOf(solution)?.Configuration == "Release|x64", "The platform was not kept for the solution.");
        desktop.Check(desktop.HasBox($"project:{desktop.AppProject}"), "The tree went while the language service starts again.");
    }),
};

var testCount = 0;
RunAll([.. tests, .. FindTests.All, .. ViewTests.All, .. SideTests.All, .. TabTests.All, .. WindowTests.All, .. BarTests.All, .. TreeTests.All, .. TemplateTests.All, .. ProfileTests.All, .. MarkdownTests.All, .. StartTests.All, .. FluxionTests.All], null);
RunAll(unservedTests, new ToolingPaths("none.dll", "none.dll"));

void RunAll((string Name, Action<DesktopFixture> Run)[] all, ToolingPaths? tooling)
{
    foreach (var (name, run) in all.Where((test, index) => index % parts == part - 1 && test.Name.Contains(only, StringComparison.Ordinal)))
    {
        testCount++;
        try
        {
            DesktopFixture.Run(run, tooling);
            Console.WriteLine($"PASS {name}");
        }
        catch (Exception error)
        {
            failed++;
            Console.Error.WriteLine($"FAIL {name}: {error}");
        }
    }
}

if (args.Length == 2)
{
    (string Name, Action<DesktopFixture> Run)[] languageTests =
    [
        ("what comes with the program for C# has its credits", desktop =>
        {
            var foreign = Directory.EnumerateFiles(Path.GetDirectoryName(args[0])!, "*.dll").Select(static file => Path.GetFileName(file)!).ToArray();
            var uncredited = string.Join(", ", WorkbenchData.Load().Credits.Uncredited(foreign));
            desktop.Check(foreign.Length > 20 && uncredited.Length == 0, $"Nobody is told to have made {uncredited}.");
        }),
        ("project loading, definition, build and diagnostic navigation through the workbench", desktop =>
        {
            desktop.WaitFor(() => desktop.HasLanguage && desktop.HasBox($"project:{desktop.ProjectPath}"), "The evaluated C# project did not appear.", DesktopFixture.BuildLimit);
            var original = desktop.Text;
            desktop.GoTo(1, original.Length);
            desktop.Insert("void Use() {  } ");
            desktop.GoTo(1, original.Length + "void Use() { ".Length);
            foreach (var letter in "Val") desktop.Type(letter);
            desktop.WaitFor(() => desktop.HasBox("completion:0"), "Typing a name did not offer completions.");
            desktop.Key(Key.Enter);
            desktop.Check(desktop.Text.Contains("{ Value }"), $"Accepting a completion made '{desktop.Text}'.");
            desktop.Click("activity:view.outline");
            desktop.WaitFor(() => desktop.HasBox("outline:1"), "The outline did not show the file's symbols.");
            desktop.Click("activity:view.explorer");
            desktop.Key(Key.A, Mods.Control);
            desktop.Insert("class A { string Use() =>  }");
            desktop.GoTo(1, "class A { string Use() => ".Length + 1);
            foreach (var letter in "string.Join(") desktop.Type(letter);
            desktop.WaitFor(() => desktop.HasBox("call-popup"), "Opening a call did not show its parameters.");
            foreach (var letter in "\"\", 1") desktop.Type(letter);
            desktop.Check(desktop.HasBox("call-popup"), "The parameters went away inside the call.");
            desktop.Key(Key.Home);
            desktop.WaitFor(() => !desktop.HasBox("call-popup"), "The parameters stayed after the caret left the call.");
            desktop.Key(Key.A, Mods.Control);
            desktop.Insert("class A {  }");
            desktop.GoTo(1, "class A { ".Length + 1);
            foreach (var letter in "Regex") desktop.Type(letter);
            desktop.WaitFor(() => desktop.HasBox("completion:0"), "A type of another namespace was not offered.");
            desktop.Key(Key.Enter);
            desktop.WaitFor(() => desktop.Text == "using System.Text.RegularExpressions;\n\nclass A { Regex }", $"Accepting a type did not import its namespace.");
            desktop.Key(Key.Z, Mods.Control);
            desktop.Check(desktop.Text == "class A { Regex }", "The import is not undone together with the word.");
            desktop.Key(Key.A, Mods.Control);
            desktop.Insert(original);
            desktop.GoTo(1, "class A { ".Length + 1);
            desktop.Key(Key.F12);
            desktop.WaitFor(() => desktop.Path == desktop.SecondPath, "F12 did not open the definition in B.cs.");
            desktop.Key(Key.A, Mods.Control);
            desktop.Insert("class Renamed { }");
            desktop.Key(Key.F6);
            desktop.WaitFor(() => !desktop.IsModified, "Build did not save the changed source file.");
            desktop.Click("panel:problems");
            desktop.WaitFor(() => desktop.HasBox("problem:0"), "The build diagnostic did not appear in Problems.");
            desktop.Click("problem:0");
            desktop.WaitFor(() => desktop.Path == desktop.FirstPath, "The build diagnostic did not navigate to A.cs.");
        }),
        ("references, a rename over files with one undo, format and fixes", desktop =>
        {
            desktop.WaitFor(() => desktop.HasLanguage, "The C# service did not start.", DesktopFixture.BuildLimit);
            var original = desktop.Text;
            var second = File.ReadAllText(desktop.SecondPath);
            desktop.GoTo(1, "class A { ".Length + 1);
            desktop.Key(Key.F12, Mods.Shift);
            desktop.WaitFor(() => desktop.HasBox("result:4"), "The references did not show up with their files.");
            desktop.Check(!desktop.HasBox("result:5"), "There are more references than there should be.");
            using (new HeldThreads()) Rename();
            desktop.Check(desktop.Text == original && ReadSecond() == second, "A rename over files was made before it was accepted.");
            desktop.Click("results-drop");
            desktop.WaitFor(() => !desktop.HasBox("results-apply"), "The changes did not go when they were dropped.");
            Rename();
            desktop.Click("results-apply");
            desktop.WaitFor(() => desktop.Text == "class A { Box Value = new Box(); }" && ReadSecond() == "class Box { }", "The rename did not reach the open and the closed file.");
            desktop.Key(Key.Z, Mods.Control);
            desktop.WaitFor(() => desktop.Text == original && ReadSecond() == second, "One undo did not take the rename back in both files.");
            desktop.Key(Key.Y, Mods.Control);
            desktop.WaitFor(() => desktop.Text.Contains("new Box()") && ReadSecond() == "class Box { }", "The rename could not be done again.");
            desktop.Key(Key.Z, Mods.Control);
            desktop.WaitFor(() => desktop.Text == original && ReadSecond() == second, "The second undo did not take the rename back.");

            desktop.Key(Key.A, Mods.Control);
            desktop.Insert("class A\n{\nB   Value=new B( );\nList<int> Numbers;\n}\n");
            desktop.Key(Key.F, Mods.Shift | Mods.Alt);
            desktop.WaitFor(() => desktop.Text == "class A\n{\n    B Value = new B();\n    List<int> Numbers;\n}\n", "The code was not laid out.");
            desktop.GoTo(4, 6);
            desktop.Key(Key.Period, Mods.Control);
            desktop.WaitFor(() => desktop.HasBox("completion:0"), "There were no fixes for a missing namespace.");
            desktop.Key(Key.Enter);
            desktop.WaitFor(() => desktop.Text.StartsWith("using System.Collections.Generic;"), "The first fix did not import the namespace.");
            desktop.Key(Key.Z, Mods.Control);
            desktop.Check(desktop.Text.StartsWith("class A\n"), "The fix was not undone in one step.");

            void Rename()
            {
                desktop.GoTo(1, "class A { ".Length + 1);
                desktop.Key(Key.F2);
                desktop.WaitFor(() => desktop.HasBox("dialog-name"), "F2 did not ask for a name.");
                desktop.Draw();
                foreach (var letter in "Box") desktop.Type(letter);
                desktop.Draw();
                desktop.Key(Key.Enter);
                desktop.WaitFor(() => desktop.HasBox("results-apply"), "A rename over two files was not shown first.");
            }

            string ReadSecond()
            {
                try { return File.ReadAllText(desktop.SecondPath); }
                catch (IOException) { return string.Empty; }
            }
        }),
        ("a solution opens over the folder, and its projects are built, started and grown from its tree", desktop =>
        {
            var solution = desktop.WriteSolution();
            desktop.Open(desktop.SecondPath);
            desktop.Choose(solution);
            desktop.WaitFor(() => desktop.HasBox($"project:{desktop.AppProject}") && desktop.HasBox($"project:{desktop.LibraryProject}") && desktop.HasLanguage, "The solution did not show its projects.", DesktopFixture.BuildLimit);
            desktop.Check(!desktop.HasBox($"document:{desktop.SecondPath}:close"), "A file of the folder before stayed open.");
            desktop.WaitFor(() => desktop.HasBox("solution:/Extra"), "The solution folder is missing.");
            desktop.Click($"project:{desktop.LibraryProject}");
            var library = $"project:{desktop.LibraryProject}/Greeting.cs";
            desktop.WaitFor(() => desktop.HasBox(library), "The project did not show its file.", DesktopFixture.BuildLimit);
            desktop.Check(desktop.HasBox($"project:{desktop.LibraryProject}/Lent.cs"), "The project did not show the file it has from elsewhere.");
            desktop.Click(library);
            desktop.WaitFor(() => desktop.Path.EndsWith("Greeting.cs", StringComparison.Ordinal), "The file did not open from the tree.");
            desktop.Click($"project:{desktop.AppProject}");
            desktop.WaitFor(() => desktop.HasBox($"project:{desktop.AppProject}/Dependencies"), "The project does not say what it depends on.");
            desktop.Click($"project:{desktop.AppProject}/Dependencies");
            desktop.WaitFor(() => desktop.HasBox($"project:{desktop.AppProject}/Dependencies/Projects"), "The reference to the library is missing.");

            desktop.WaitFor(() => !desktop.IsReadingProjects, "The projects were not read to the end.", DesktopFixture.BuildLimit);

            // A file made in the project is there at once, and is the project's own by the time it is evaluated.
            desktop.RightClick($"project:{desktop.LibraryProject}");
            desktop.WaitFor(() => desktop.HasBox("entry:explorer.newFile"), "The project has no menu.");
            desktop.Click("entry:explorer.newFile");
            desktop.WaitFor(() => desktop.HasBox("dialog-name"), "The new file has no name to give.");
            foreach (var letter in "Added.cs") desktop.Type(letter);
            desktop.Draw();
            desktop.Key(Key.Enter);
            desktop.WaitFor(() => desktop.HasBox($"project:{desktop.LibraryProject}/Added.cs"), "The new file is not in the project.");
            desktop.WaitFor(() => !desktop.IsReadingProjects, "The projects were not read again.", DesktopFixture.BuildLimit);
            desktop.Check(desktop.HasBox($"project:{desktop.LibraryProject}/Added.cs"), "The new file left the project again.");

            desktop.RightClick($"project:{desktop.AppProject}");
            desktop.WaitFor(() => desktop.HasBox("entry:project.startup"), "The project cannot be made the one that starts.");
            desktop.Click("entry:project.startup");
            desktop.RightClick($"project:{desktop.AppProject}");
            desktop.WaitFor(() => desktop.HasBox("entry:project.run"), "The project cannot be run.");
            desktop.Click("entry:project.run");
            desktop.WaitFor(() => desktop.Output.Contains("hello from the library"), "The project did not run.", DesktopFixture.BuildLimit);
            desktop.Check(desktop.SaveSession().StateOf(solution)?.Startup == desktop.AppProject, "The startup project is not kept for the solution.");
            desktop.WaitFor(() => !desktop.IsBuilding, "The run did not end.");

            // The solution, its files and its projects go when the folder comes back.
            desktop.Choose(desktop.WorkspacePath);
            desktop.WaitFor(() => desktop.HasBox($"project:{desktop.ProjectPath}"), "The project of the folder did not come back.", DesktopFixture.BuildLimit);
            desktop.Check(!desktop.HasBox($"project:{desktop.AppProject}") && !desktop.HasBox("solution:/Extra"), "The solution before is still shown.");
        }),
        ("a solution of a program, a library and tests is made without a terminal, builds, runs and passes", desktop =>
        {
            desktop.Run("view.panel");
            desktop.Run("file.newSolution");
            desktop.WaitFor(() => desktop.HasBox("newSolution:name"), "The page for a new solution did not open.");
            desktop.Fill("newSolution:name", "Store");
            desktop.Fill("newSolution:folder", desktop.WorkspacePath);
            desktop.Click("newSolution:centralPackages");
            desktop.WaitFor(() => desktop.CanRun("page.accept"), "The solution cannot be made.");
            desktop.Key(Key.Enter);
            var home = Path.Combine(desktop.WorkspacePath, "Store");
            desktop.WaitFor(() => desktop.HasBox("template:console"), "The templates are not listed after the solution was made.", DesktopFixture.BuildLimit);
            desktop.Check(File.Exists(Path.Combine(home, "Store.slnx")) && File.Exists(Path.Combine(home, ".gitignore")) && !File.Exists(Path.Combine(home, "global.json")), "The solution has not the files it was asked for.");
            // The version here is one that needs no network.
            var versions = Path.Combine(home, "Directory.Packages.props");
            File.WriteAllText(versions, File.ReadAllText(versions).Replace("</Project>", "  <ItemGroup>\n    <PackageVersion Include=\"MSTest\" Version=\"4.2.3\" />\n  </ItemGroup>\n\n</Project>").Replace("</PropertyGroup>", "  <NuGetAudit>false</NuGetAudit>\n  </PropertyGroup>"));

            var (app, library, tests) = (Make("console", "Store.App"), Make("classlib", "Store.Library"), Make("mstest", "Store.Tests"));
            desktop.WaitFor(() => !desktop.IsBuilding && !desktop.IsReadingProjects, "The projects were not read to the end.", DesktopFixture.BuildLimit);
            foreach (var project in (string[])[app, tests])
            {
                desktop.RightClick($"project:{project}");
                desktop.WaitFor(() => desktop.HasBox("entry:project.references"), "The project has no menu.");
                desktop.Click("entry:project.references");
                desktop.WaitFor(() => desktop.HasBox($"reference:{library}"), "The library cannot be referred to.");
                desktop.Click($"reference:{library}");
                desktop.WaitFor(() => desktop.CanRun("page.accept"), "The reference cannot be saved.");
                desktop.Run("page.accept");
                desktop.WaitFor(() => File.ReadAllText(project).Contains(@"<ProjectReference Include=""..\Store.Library\Store.Library.csproj"" />", StringComparison.Ordinal), "The reference was not written.");
                desktop.Run("file.close");
            }

            desktop.WaitFor(() => !desktop.IsBuilding && !desktop.IsReadingProjects, "The references were not taken in.", DesktopFixture.BuildLimit);
            // It goes round from the library, which is told and not offered.
            desktop.RightClick($"project:{library}");
            desktop.WaitFor(() => desktop.HasBox("entry:project.references"), "The library has no menu.");
            desktop.Click("entry:project.references");
            desktop.WaitFor(() => desktop.HasBox($"properties:{library}-accept"), "The page of the library did not open.");
            desktop.Turn(TimeSpan.FromSeconds(1));
            desktop.Check(!desktop.HasBox($"reference:{app}"), "A reference that closes a circle is offered.");
            desktop.Run("file.close");

            File.WriteAllText(Path.Combine(home, "Store.App", "Program.cs"), "System.Console.WriteLine($\"made of {typeof(Store.Library.Class1).Name}\");");
            desktop.WaitFor(() => desktop.CanRun("build.run"), "The program cannot be run.", DesktopFixture.BuildLimit);
            desktop.Run("build.run");
            desktop.WaitFor(() => desktop.Output.Contains("made of Class1"), "The program did not run.", DesktopFixture.BuildLimit);
            desktop.WaitFor(() => !desktop.IsBuilding, "The run did not end.", DesktopFixture.BuildLimit);
            desktop.Run("build.test");
            desktop.WaitFor(() => !desktop.IsBuilding, "The tests did not end.", DesktopFixture.BuildLimit);
            desktop.Check(desktop.Output.Any(line => line.Contains("Passed!", StringComparison.Ordinal)), $"No test passed: {string.Join(" | ", desktop.Output)}");

            string Make(string template, string name)
            {
                if (!desktop.HasBox("newProject:name")) desktop.Run("file.newProject");
                desktop.WaitFor(() => desktop.HasBox("newProject-search") && desktop.HasBox("newProject:name"), "The page for a new project did not open.", DesktopFixture.BuildLimit);
                desktop.Fill("newProject-search", template);
                desktop.WaitFor(() => desktop.HasBox($"template:{template}"), $"The template {template} is not listed.", DesktopFixture.BuildLimit);
                // The usual name is found while another one is typed, and may not take its place.
                using (new HeldThreads(leftFree: 0))
                {
                    desktop.Click($"template:{template}");
                    desktop.Draw();
                    desktop.Click("newProject:name");
                    desktop.Draw();
                    desktop.Key(Key.A, Mods.Control);
                    foreach (var letter in name) desktop.Type(letter);
                }

                Thread.Sleep(100);
                desktop.Settle();
                desktop.Check(desktop.HasNewProjectName(name), $"The typed name '{name}' was replaced.");
                desktop.WaitFor(() => desktop.CanRun("page.accept"), $"{name} cannot be made.");
                desktop.Key(Key.Enter);
                var path = Path.Combine(home, name, $"{name}.csproj");
                desktop.WaitFor(() => desktop.HasBox($"project:{path}") && !desktop.HasBox("newProject:name"), $"{name} is not in the solution.", DesktopFixture.BuildLimit);
                desktop.WaitFor(() => desktop.Path.StartsWith(Path.GetDirectoryName(path)!, StringComparison.OrdinalIgnoreCase), $"No file of {name} was opened.");
                desktop.Check(!File.ReadAllText(path).Contains("Version=", StringComparison.Ordinal), $"{name} says a version that the solution keeps.");
                return path;
            }
        }),
        ("projects get items, folders, names and properties from the tree, and move in it", desktop =>
        {
            var solution = desktop.WriteSolution();
            desktop.Choose(solution);
            var (app, library) = ($"project:{desktop.AppProject}", $"project:{desktop.LibraryProject}");
            desktop.WaitFor(() => desktop.HasBox(library) && desktop.HasLanguage && !desktop.IsReadingProjects, "The solution did not show its projects.", DesktopFixture.BuildLimit);

            Choose(library, "project.newItem");
            desktop.WaitFor(() => desktop.HasBox("choice:0"), "There is nothing to add.");
            desktop.Click("choice:0");
            Name("Price");
            desktop.WaitFor(() => desktop.Path.EndsWith("Price.cs", StringComparison.Ordinal), "The new class did not open.");
            desktop.Check(desktop.Text == "namespace Library;\n\npublic class Price\n{\n    \n}\n" && desktop.Position == (5, 5), $"The new class is {desktop.Text} with the caret at {desktop.Position}.");

            Choose("solution:", "solution.newFolder");
            Name("Parts");
            desktop.WaitFor(() => desktop.HasBox("solution:/Parts"), "The new folder is not shown.");
            desktop.Drag(library, "solution:/Parts");
            desktop.WaitFor(() => File.ReadAllText(solution).Contains("""<Folder Name="/Parts/">""", StringComparison.Ordinal) && !desktop.HasBox(library), "The project did not move into the folder.");
            desktop.Run("changes.undo");
            desktop.WaitFor(() => desktop.HasBox(library), "Moving the project was not undone.");
            desktop.Drag(library, "solution:/Parts");
            desktop.WaitFor(() => !desktop.HasBox(library), "The project did not move into the folder again.");
            desktop.Click("solution:/Parts");
            desktop.WaitFor(() => desktop.HasBox(library), "The project is not in its folder.");
            desktop.WaitFor(() => !desktop.IsReadingProjects, "The projects were not read to the end.", DesktopFixture.BuildLimit);

            Choose(library, "project.rename");
            Name("Core");
            var core = Path.Combine(Path.GetDirectoryName(solution)!, "Core", "Core.csproj");
            desktop.WaitFor(() => desktop.HasBox($"project:{core}"), "The project has not its new name.", DesktopFixture.BuildLimit);
            desktop.Check(File.Exists(core) && !Directory.Exists(Path.GetDirectoryName(desktop.LibraryProject)), "The folder did not follow the project's name.");
            desktop.Check(File.ReadAllText(desktop.AppProject).Contains("../Core/Core.csproj", StringComparison.Ordinal), "The reference did not follow the project's name.");
            desktop.WaitFor(() => desktop.Path == Path.Combine(Path.GetDirectoryName(core)!, "Price.cs"), "The open file did not follow the project.");

            // What is typed before the project was read stays.
            var page = $"properties:{desktop.AppProject}";
            using (new HeldThreads(leftFree: 0))
            {
                Choose(app, "project.properties");
                desktop.WaitFor(() => desktop.HasBox($"{page}:AssemblyName"), "The page of the project did not open.");
                desktop.TypeInto($"{page}:AssemblyName", "Shop");
            }

            Thread.Sleep(500);
            desktop.WaitFor(() => desktop.CanRun("page.accept"), "The property cannot be saved.");
            desktop.Key(Key.S, Mods.Control);
            desktop.WaitFor(() => File.ReadAllText(desktop.AppProject).Contains("<AssemblyName>Shop</AssemblyName>", StringComparison.Ordinal), "The property was not written.");
            desktop.WaitFor(() => !desktop.IsBuilding && !desktop.IsReadingProjects, "The projects were not read again.", DesktopFixture.BuildLimit);
            desktop.Run("build.run");
            desktop.WaitFor(() => desktop.Output.Contains("hello from the library"), "The renamed projects did not run.", DesktopFixture.BuildLimit);
            desktop.WaitFor(() => !desktop.IsBuilding, "The run did not end.", DesktopFixture.BuildLimit);

            Choose(app, "solution.removeProject");
            desktop.WaitFor(() => desktop.HasBox("solution.remove"), "Removing the project is not asked about.");
            desktop.Click("solution.remove");
            desktop.WaitFor(() => !desktop.HasBox(app), "The project is still in the solution.");
            desktop.Check(File.Exists(desktop.AppProject), "The files of the project are gone.");
            desktop.AddToSolution(desktop.AppProject, "Extra");
            desktop.WaitFor(() => File.ReadAllText(solution).Contains("App/App.csproj", StringComparison.Ordinal), "The project did not come back.");

            void Choose(string node, string command)
            {
                desktop.RightClick(node);
                desktop.WaitFor(() => desktop.HasBox($"entry:{command}"), $"{node} does not offer {command}.");
                desktop.Click($"entry:{command}");
            }

            void Name(string name)
            {
                desktop.WaitFor(() => desktop.HasBox("dialog-name"), $"No name is asked for {name}.");
                desktop.Key(Key.A, Mods.Control);
                foreach (var letter in name) desktop.Type(letter);
                desktop.Draw();
                desktop.Key(Key.Enter);
            }
        }),
        ("a package goes into projects with common versions and one without, is updated, made one and removed, each with one undo", desktop =>
        {
            var projects = desktop.WritePackageSolution(out var versions);
            var (one, two, tool) = (projects[0], projects[1], projects[2]);
            string[] files = [.. projects, versions];
            var untouched = Texts();
            desktop.Run("packages.manage");
            desktop.WaitFor(() => desktop.HasBox("packages:browse"), "The page of packages did not open.");
            desktop.Click("packages:browse");
            desktop.Fill("packages-search", "alp");
            desktop.WaitFor(() => desktop.HasBox("package:Alpha"), "The package was not found.");
            desktop.Key(Key.Down);
            desktop.WaitFor(() => desktop.HasBox($"package-user:{tool}") && desktop.HasBox("packages-version"), "The package does not show the projects.");
            PickVersion(2);
            Tick();
            Accept("Alpha was not installed.", () => Has(tool, "\"Alpha\" Version=\"1.0.0\"") && Has(versions, "\"Alpha\" Version=\"1.0.0\""));
            desktop.Check(Has(one, "<PackageReference Include=\"Alpha\" />") && Has(two, "<PackageReference Include=\"Alpha\" />"), "A project with common versions says one itself, or has not the package.");
            desktop.Check(!File.ReadAllText(one).Contains("Version=", StringComparison.Ordinal), "A project with common versions says one itself.");
            var installed = Texts();
            UndoTo(untouched, "Installing");

            Tick();
            PickVersion(2);
            Accept("Alpha was not installed again.", () => Texts() == installed);

            desktop.Click("packages:updates");
            desktop.WaitFor(() => desktop.HasBox("package:Alpha") && desktop.HasBox("packages-accept"), "The update is not offered.");
            desktop.Click("packages-accept");
            Settle("The packages were not updated.", () => Has(tool, "Version=\"1.1.0\"") && Has(versions, "Version=\"1.1.0\""));
            UndoTo(installed, "Updating");

            // One project gets another version than the others have.
            File.WriteAllText(tool, File.ReadAllText(tool).Replace("1.0.0", "1.1.0", StringComparison.Ordinal));
            desktop.Click("packages:several");
            desktop.WaitFor(() => desktop.HasBox("package:Alpha"), "The different versions were not noticed.", DesktopFixture.BuildLimit);
            desktop.Turn(TimeSpan.FromMilliseconds(200));
            desktop.WaitFor(() => !desktop.IsReadingProjects && desktop.HasQuietPackages, "The packages were not read again.", DesktopFixture.BuildLimit);
            desktop.Check(desktop.HasBox("package:Alpha"), "The different versions are told only until the last restore is read.");
            var different = Texts();
            desktop.Click("package:Alpha");
            desktop.WaitFor(() => desktop.CanRun("page.accept"), "The versions cannot be made one.");
            Accept("The versions were not made one.", () => Has(versions, "Version=\"1.1.0\""));
            UndoTo(different, "Making the versions one");

            desktop.Click("packages:installed");
            desktop.WaitFor(() => desktop.HasBox("package:Alpha"), "The package is not listed.");
            desktop.Click("package:Alpha");
            desktop.WaitFor(() => desktop.HasBox($"package-user:{tool}"), "The package does not show its projects.");
            Tick();
            Accept("The package was not removed.", () => files.All(file => !Has(file, "Alpha")));
            UndoTo(different, "Removing");

            // What it needs comes along, and the page says why.
            desktop.WaitFor(() => desktop.HasBox("package:Beta"), "What Alpha needs is not listed.", DesktopFixture.BuildLimit);

            void Tick()
            {
                desktop.WaitFor(() => projects.All(project => desktop.HasBox($"package-user:{project}")), "The package does not show all projects.");
                foreach (var project in projects) desktop.Click($"package-user:{project}");
            }

            string Texts() => string.Join('|', files.Select(Read));
            bool Has(string file, string text) => Read(file).Contains(text, StringComparison.Ordinal);

            // It may be being written just now.
            static string Read(string file)
            {
                try { return File.ReadAllText(file); }
                catch (IOException) { return string.Empty; }
            }

            void PickVersion(int index)
            {
                desktop.WaitFor(() => desktop.HasBox("packages-version"), "There is no choice of versions.");
                desktop.Click("packages-version");
                desktop.WaitFor(() => desktop.HasBox($"packages-version-item{index}"), "The version is not offered.");
                desktop.Click($"packages-version-item{index}");
            }

            void Accept(string error, Func<bool> isDone)
            {
                desktop.WaitFor(() => desktop.CanRun("page.accept"), $"{error} It cannot be accepted.");
                desktop.Key(Key.Enter);
                Settle(error, isDone);
            }

            void UndoTo(string texts, string what)
            {
                desktop.Run("changes.undo");
                Settle($"{what} was not undone.", () => Texts() == texts);
            }

            void Settle(string error, Func<bool> isDone)
            {
                desktop.WaitFor(isDone, error);
                // What follows the files begins a moment after they are written.
                desktop.Turn(TimeSpan.FromMilliseconds(200));
                desktop.WaitFor(() => !desktop.IsBuilding && !desktop.IsReadingProjects && desktop.HasQuietPackages, $"{error} It did not come to an end.", DesktopFixture.BuildLimit);
            }
        }),
        ("a package that the SDK brings is shown with its project, and is not offered for a change", desktop =>
        {
            var projects = desktop.WritePackageSolution(out _, own: """<ItemGroup><PackageReference Include="Alpha" Version="1.0.0" IsImplicitlyDefined="true" /></ItemGroup>""");
            var (one, tool) = (projects[0], projects[2]);
            desktop.Run("build.restore");
            desktop.WaitFor(() => !desktop.IsBuilding && !desktop.IsReadingProjects && desktop.HasQuietPackages, "The packages were not restored.", DesktopFixture.BuildLimit);
            foreach (var node in (string[])[$"project:{tool}", $"project:{tool}/Dependencies", $"project:{tool}/Dependencies/Packages"])
            {
                desktop.WaitFor(() => desktop.HasBox(node), $"{node} is not in the tree.");
                desktop.Click(node);
            }

            desktop.WaitFor(() => desktop.HasBox($"project:{tool}/Dependencies/Packages/Alpha (1.0.0)"), "The package is not in the tree.");
            desktop.Run("packages.manage");
            desktop.WaitFor(() => desktop.HasBox("package:Alpha"), "The package is not listed as installed.");
            desktop.Click("package:Alpha");
            desktop.WaitFor(() => desktop.HasBox($"package-user:{one}"), "The other projects cannot have the package.");
            desktop.Check(!desktop.HasBox($"package-user:{tool}"), "What the SDK brings can be taken out.");
            desktop.Click("packages:updates");
            desktop.Turn(TimeSpan.FromMilliseconds(500));
            desktop.WaitFor(() => desktop.HasQuietPackages, "The versions were not asked for.");
            desktop.Check(!desktop.HasBox("package:Alpha"), "What the SDK brings is offered in another version.");
        }),
        ("a project that is added while packages are restored has its own restored after that", desktop =>
        {
            var solution = desktop.WriteSolution();
            desktop.Choose(solution);
            desktop.WaitFor(() => desktop.HasLanguage && !desktop.IsReadingProjects, "The projects were not read.", DesktopFixture.BuildLimit);
            var late = Path.Combine(Path.GetDirectoryName(solution)!, "Late", "Late.csproj");
            Directory.CreateDirectory(Path.GetDirectoryName(late)!);
            File.Copy(desktop.LibraryProject, late);
            // The restore has read the solution, and is not over, when the project comes.
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(solution)!, "Directory.Solution.targets"), """
                <Project><Target Name="TakesLong" AfterTargets="Restore"><Message Importance="high" Text="Still at it" /><Exec Command="ping -n 7 127.0.0.1 &gt;nul" /></Target></Project>
                """);
            desktop.Run("build.restore");
            desktop.WaitFor(() => desktop.Output.Any(static line => line.Contains("Still at it", StringComparison.Ordinal)), "The restore did not begin.", DesktopFixture.BuildLimit);
            desktop.AddToSolution(late, string.Empty);
            desktop.WaitFor(() => File.ReadAllText(solution).Contains("Late/Late.csproj", StringComparison.Ordinal), "The project was not added.");
            desktop.Check(desktop.IsBuilding, "The restore was over before the project came.");
            desktop.Turn(TimeSpan.FromMilliseconds(200));
            desktop.WaitFor(() => !desktop.IsBuilding && !desktop.IsReadingProjects, "The projects were not read again.", DesktopFixture.BuildLimit);
            desktop.Check(File.Exists(Path.Combine(Path.GetDirectoryName(late)!, "obj", "project.assets.json")), "The packages of the project that came late were not restored.");
        }),
        ("a package that cannot be had is taken back, and what is missing or has a hole is told", desktop =>
        {
            using var server = desktop.ServePackages();
            var projects = desktop.WritePackageSolution(out var versions, server.Address, """<ItemGroup><PackageReference Include="Gamma" Version="1.0.0" /></ItemGroup>""");
            var tool = projects[2];
            desktop.Open(Path.Combine(Path.GetDirectoryName(tool)!, "Tool.cs"));
            desktop.WaitFor(() => desktop.HasBox("banner-help"), "Missing packages are not told.", DesktopFixture.BuildLimit);
            desktop.Click("banner-help");
            desktop.WaitFor(() => !desktop.HasBox("banner-help") && !desktop.IsBuilding && desktop.HasQuietPackages, "The packages were not restored.", DesktopFixture.BuildLimit);
            desktop.Click("panel:problems");
            desktop.WaitFor(() => desktop.HasBox("problem:0"), "The hole of a package is no problem.", DesktopFixture.BuildLimit);
            desktop.Check(!desktop.HasBox("problem:1"), "The hole of a package is told twice.");
            desktop.Click("problem:0");
            desktop.WaitFor(() => desktop.Path == tool && desktop.Text.Split('\n')[desktop.Position.Line - 1].Contains("Gamma", StringComparison.Ordinal), "The problem does not lead to the package.");

            desktop.Run("go.definition");
            desktop.WaitFor(() => desktop.HasBox("packages:browse") && desktop.HasBox($"package-user:{tool}"), "The page does not show the package at the caret.");
            var before = File.ReadAllText(tool);
            desktop.Click("packages:browse");
            desktop.Fill("packages-search", "delt");
            desktop.WaitFor(() => desktop.HasBox("package:Delta"), "The package was not found.");
            desktop.Click("package:Delta");
            desktop.WaitFor(() => desktop.HasBox($"package-user:{tool}"), "The package does not show the projects.");
            desktop.Click($"package-user:{tool}");
            desktop.WaitFor(() => desktop.CanRun("page.accept"), "The package cannot be installed.");
            // What will be written is worked out again whenever more is known. While it is the same, the button can be pressed.
            for (var turn = 0; turn < 2; turn++)
            {
                desktop.Click("packages-previews");
                for (var shown = Stopwatch.StartNew(); shown.Elapsed < TimeSpan.FromSeconds(1); Thread.Sleep(2))
                {
                    desktop.Draw();
                    desktop.Check(desktop.CanRun("page.accept"), "The button cannot be pressed for a moment, though nothing else will be written.");
                }
            }

            // More about the package comes in later, and may not push the button away from the pointer.
            var details = desktop.BoxOf("package-details");
            desktop.Check(desktop.BoxOf("packages-accept").Y >= details.Y + details.Height, "The button scrolls with what is told of the package.");
            desktop.Click("packages-accept");
            desktop.WaitFor(() => desktop.Output.Any(static line => line.Contains("could not be restored", StringComparison.Ordinal) && line.Contains("Missing", StringComparison.Ordinal)), "It was not told why the package cannot be had.", DesktopFixture.BuildLimit);
            desktop.WaitFor(() => File.ReadAllText(tool) == before && !desktop.IsBuilding && !desktop.IsReadingProjects, "The change was not taken back.", DesktopFixture.BuildLimit);

            // Without the network the rest goes on: what is asked is asked beside it.
            server.IsSilent = true;
            desktop.Fill("packages-search", "gam");
            desktop.Turn(TimeSpan.FromSeconds(1));
            var frame = Stopwatch.StartNew();
            desktop.Click("packages:installed");
            desktop.WaitFor(() => desktop.HasBox("package:Gamma"), "What is there is not shown while a source is silent.", TimeSpan.FromSeconds(2));
            desktop.Check(frame.Elapsed < TimeSpan.FromSeconds(2), "A silent source holds the page up.");
            desktop.Open(Path.Combine(Path.GetDirectoryName(tool)!, "Tool.cs"));
            desktop.Type('x');
            desktop.Check(desktop.Text.StartsWith('x'), "Nothing can be typed while a source is silent.");
        }),
        ("updates are offered though one of the sources is gone", desktop =>
        {
            var own = PackageFeed.PersonsOwn;
            desktop.Run("app.settings");
            desktop.WaitFor(() => desktop.HasBox("settings-search"), "The settings did not open.");
            desktop.Fill("settings-search", "package updates");
            desktop.WaitFor(() => desktop.HasBox("packages.lookForUpdates"), "Looking for newer packages cannot be switched on.");
            desktop.Click("packages.lookForUpdates");
            var tool = desktop.WritePackageSolution(out _, own: """<ItemGroup><PackageReference Include="Alpha" Version="1.0.0" /></ItemGroup>""", hasGone: true)[2];
            desktop.WaitFor(() => desktop.Output.Any(static line => line.Contains("updates available: 1", StringComparison.Ordinal)), "Newer packages are not told of.", DesktopFixture.BuildLimit);
            desktop.Run("packages.manage");
            desktop.WaitFor(() => desktop.HasBox("packages:updates"), "The page of packages did not open.");
            desktop.Click("packages:updates");
            desktop.WaitFor(() => desktop.HasBox("package:Alpha"), "The update is not offered.");
            desktop.Click("package:Alpha");
            desktop.WaitFor(() => desktop.HasBox("packages-version"), "There is no choice of versions.");

            // Enter where a version is looked for is about the version, and not about all of the page.
            desktop.Click("packages:browse");
            desktop.Fill("packages-search", "many");
            desktop.WaitFor(() => desktop.HasBox("package:Many"), "The package was not found.");
            desktop.Click("package:Many");
            desktop.WaitFor(() => desktop.HasBox($"package-user:{tool}"), "The package does not show the projects.");
            desktop.Click($"package-user:{tool}");
            desktop.WaitFor(() => desktop.CanRun("page.accept") && desktop.HasBox("packages-accept"), "The package cannot be installed.");
            var before = File.ReadAllText(tool);
            desktop.Turn(TimeSpan.FromSeconds(1));
            desktop.Click("packages-version");
            desktop.WaitFor(() => desktop.HasBox("packages-version-item1"), "The versions are not offered.");
            foreach (var letter in "1.3") desktop.Type(letter);
            desktop.Draw();
            desktop.Key(Key.Enter);
            desktop.Turn(TimeSpan.FromSeconds(1));
            desktop.Check(File.ReadAllText(tool) == before, "Enter in the list of versions changed the project.");

            var settings = Path.Combine(Path.GetDirectoryName(tool)!, "..", "nuget.config");
            desktop.Click("packages:sources");
            desktop.WaitFor(() => desktop.HasBox("package-source:Gone"), "The sources are not listed.");
            desktop.Fill("packages:sourceName", "Third");
            desktop.Fill("packages:sourceAddress", Path.GetDirectoryName(tool)!);
            desktop.Click("package-source-add");
            desktop.WaitFor(() => desktop.HasBox("package-source:Third") && File.ReadAllText(settings).Contains("Third", StringComparison.Ordinal), "The source was not added.");
            desktop.Click("source-remove:Gone");
            desktop.WaitFor(() => desktop.HasBox("packages.sourceRemove"), "Removing a source is not asked about.");
            desktop.Click("packages.sourceRemove");
            desktop.WaitFor(() => !desktop.HasBox("package-source:Gone") && !File.ReadAllText(settings).Contains("\"Gone\"", StringComparison.Ordinal), "The source was not removed.");
            desktop.Check(PackageFeed.PersonsOwn == own, "The settings of the person were changed.");
        }),
        ("names and versions of packages are offered in a project's file when they are asked for", desktop =>
        {
            var projects = desktop.WritePackageSolution(out var versions);
            desktop.Open(projects[2]);
            desktop.WaitFor(() => desktop.HasQuietPackages, "The packages were not read.", DesktopFixture.BuildLimit);
            var place = desktop.Text.IndexOf("</Project>", StringComparison.Ordinal);
            desktop.GoTo(desktop.Text[..place].Count(static letter => letter == '\n') + 1, 1);
            desktop.Insert("""<ItemGroup><PackageReference Include="alp""");
            desktop.Turn(TimeSpan.FromMilliseconds(400));
            desktop.Check(!desktop.HasOffers, "Packages are offered though nobody asked.");
            desktop.Run("code.complete");
            desktop.WaitFor(() => desktop.HasOffers, "No name is offered.");
            desktop.Key(Key.Enter);
            desktop.Check(desktop.Text.Contains("Include=\"Alpha", StringComparison.Ordinal), $"The name was not taken: {desktop.Text}");
            desktop.Insert("\" Version=\"1.");
            desktop.Run("code.complete");
            desktop.WaitFor(() => desktop.HasOffers, "No version is offered.");
            desktop.Key(Key.Enter);
            desktop.Check(desktop.Text.Contains("Version=\"1.1.0", StringComparison.Ordinal), $"The newest version is not the first: {desktop.Text}");
        }),
    ];
    RunAll([.. languageTests, .. StartTests.WithService, .. FluxionTests.WithService, .. FindTests.WithService], new ToolingPaths(Path.GetFullPath(args[0]), Path.GetFullPath(args[1])));
}
Console.WriteLine($"{testCount - failed}/{testCount} desktop integration checks passed.");
return failed == 0 ? 0 : 1;

internal sealed partial class DesktopFixture(Window window, GraphicsDevice graphics, EditorView editor, Workbench workbench,
    string workspaceFolder, string firstPath, string secondPath, string folderPath, string childPath)
{
    public const string InitialText = "class A { }";
    public static float Scale { get; set; } = 1;
    public const uint WindowWidth = 1440;
    public const uint WindowHeight = 900;
    private const int RgbaBytesPerPixel = 4;
    /// <summary>How far apart two shades are at least for one to be seen on the other.</summary>
    private const int SeenDifference = 24;
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(20);
    /// <summary>A build starts several programs, which a busy computer takes long for.</summary>
    public static readonly TimeSpan BuildLimit = TimeSpan.FromSeconds(120);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(10);

    /// <summary>A program that was just stopped holds the folder it ran in a little longer.</summary>
    private static void Remove(DirectoryInfo folder)
    {
        for (var waited = Stopwatch.StartNew(); ; Thread.Sleep(20))
            try
            {
                folder.Delete(recursive: true);
                return;
            }
            catch (IOException) when (waited.Elapsed < WaitLimit) { }
    }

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
            var pixels = (Width: (uint)(WindowWidth * Scale), Height: (uint)(WindowHeight * Scale));
            var window = context.CreateWindow(new WindowOptions
            {
                Title = "Fluxion Code Desktop Tests",
                Width = pixels.Width,
                Height = pixels.Height,
                Visible = false,
            });
            // Windows makes none larger than the screen unless it is told to.
            window.SetSizeLimits(0, 0, pixels.Width, pixels.Height);
            window.SetSize(pixels.Width, pixels.Height);
            var (width, height) = window.FramebufferSize;
            using var graphics = GraphicsDevice.ForWindow((nint)window.NativeHandle, width, height, capture: true);
            var user = System.IO.Path.Combine(workspace.FullName, "bin");
            Directory.CreateDirectory(user);
            // The shell that starts at once, and reads no profile.
            File.WriteAllText(System.IO.Path.Combine(user, "settings.json"), """{ "terminal.shell": "cmd.exe /q /k prompt $g" }""");
            var data = WorkbenchData.Load(userDirectory: user);
            using var fonts = data.LoadFonts();
            using var editor = new EditorView(graphics, fonts, EditorDocument.Open(firstPath));
            var clipboard = new KeptClipboard();
            // What is deleted here does not go to the bin of the person.
            var trash = Directory.CreateDirectory(System.IO.Path.Combine(user, "Trash")).FullName;
            using var workbench = new Workbench(context, window, graphics, editor, data, new WorkbenchOptions { WorkspaceRoot = workspace.FullName, Tooling = tooling is null ? null : tooling with { Memory = MemoryOf(user) }, Scale = Scale, Clipboard = clipboard, IsUnseen = true, Trash = path => File.Move(path, System.IO.Path.Combine(trash, System.IO.Path.GetFileName(path)), overwrite: true) });
            var desktop = new DesktopFixture(window, graphics, editor, workbench, workspace.FullName, firstPath, secondPath, folderPath, childPath) { Clipboard = clipboard };
            desktop.Draw();
            desktop.Draw();
            // The folder is read beside the window. With the C# service its project stands there instead of the files.
            if (tooling is null) desktop.WaitFor(() => desktop.HasBox(secondPath), "The explorer does not show the files.");
            test(desktop);
            desktop.Check(!workbench.MissingIcons.Any(), $"There is no picture for: {string.Join(", ", workbench.MissingIcons)}.");
        }
        finally
        {
            var temp = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(System.IO.Path.GetTempPath()));
            // Git's own files are read-only.
            foreach (var file in workspace.EnumerateFiles("*", SearchOption.AllDirectories)) file.Attributes = FileAttributes.Normal;
            if (string.Equals(workspace.Parent?.FullName, temp, StringComparison.OrdinalIgnoreCase) &&
                workspace.Name.StartsWith("fluxion-code-test-", StringComparison.Ordinal))
                Remove(workspace);
        }
    }

    private readonly UiColor _keyword = WorkbenchData.Load().Themes["Dark"].CodeColors["keyword"];

    private readonly UiColor _added = WorkbenchData.Load().Themes["Dark"].CodeColors["change.added"];

    public required KeptClipboard Clipboard { get; init; }
    public string FirstPath { get; } = firstPath;
    public string SecondPath { get; } = secondPath;
    public string ProjectPath => System.IO.Path.Combine(workspaceFolder, "Example.csproj");
    public string AppProject => System.IO.Path.Combine(workspaceFolder, "Shop", "App", "App.csproj");
    public string LibraryProject => System.IO.Path.Combine(workspaceFolder, "Shop", "Library", "Library.csproj");
    public bool IsReadingProjects => workbench.IsReadingProjects;
    public bool IsBuilding => workbench.IsBuilding;
    public IEnumerable<string> Output => workbench.OutputTail;

    private static string MemoryOf(string userFolder) => System.IO.Path.Combine(userFolder, "memory");


    /// <summary>A solution of a program and a library, which is in a solution folder.</summary>
    public string WriteSolution()
    {
        Write("Library/Library.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup><Compile Include="../Shared/Lent.cs" Link="Lent.cs" /></ItemGroup>
            </Project>
            """);
        Write("Shared/Lent.cs", "static class Lent { }");
        Write("Library/Greeting.cs", """public static class Greeting { public static string Text => "hello from the library"; }""");
        Write("App/App.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework><OutputType>Exe</OutputType></PropertyGroup>
              <ItemGroup><ProjectReference Include="../Library/Library.csproj" /></ItemGroup>
            </Project>
            """);
        Write("App/Program.cs", "System.Console.WriteLine(Greeting.Text);");
        return Write("Shop.slnx", """<Solution><Folder Name="/Extra/"><File Path="App/Program.cs" /></Folder><Project Path="App/App.csproj" /><Project Path="Library/Library.csproj" /></Solution>""");

        string Write(string name, string text)
        {
            var path = System.IO.Path.GetFullPath(System.IO.Path.Combine(workspaceFolder, "Shop", name));
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
            return path;
        }
    }

    /// <summary>Opens a solution of two projects that keep their versions together, and one that keeps its own.</summary>
    /// <param name="versions">The file with the versions of the two.</param>
    /// <param name="source">Where the packages are, or null for a folder.</param>
    /// <param name="hasGone">Whether there is a source beside it that nobody answers for.</param>
    /// <returns>The files of the projects, the one with its own versions last.</returns>
    public string[] WritePackageSolution(out string versions, string? source = null, string own = "", bool hasGone = false)
    {
        var root = System.IO.Path.Combine(workspaceFolder, "Packs");
        const string Properties = "<PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>";
        versions = Write("Common/Directory.Packages.props", """
            <Project>
              <PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally></PropertyGroup>
            </Project>
            """);
        string[] projects =
        [
            Write("Common/One/One.csproj", $"<Project Sdk=\"Microsoft.NET.Sdk\">\n  {Properties}\n</Project>\n"), Write("Common/Two/Two.csproj", $"<Project Sdk=\"Microsoft.NET.Sdk\">\n  {Properties}\n</Project>\n"),
            Write("Tool/Tool.csproj", $"<Project Sdk=\"Microsoft.NET.Sdk\">\n  {Properties}\n  {own}\n</Project>\n"),
        ];
        foreach (var project in projects) Write(System.IO.Path.ChangeExtension(project, ".cs"), $"class {System.IO.Path.GetFileNameWithoutExtension(project)} {{ }}");
        var solution = Write("Packs.slnx", """<Solution><Project Path="Common/One/One.csproj" /><Project Path="Common/Two/Two.csproj" /><Project Path="Tool/Tool.csproj" /></Solution>""");
        if (source is null) PackageFeed.Fill(FeedFolder);
        PackageFeed.Name(root, source is null ? string.Empty : $"<packageSourceCredentials><Own><add key=\"Username\" value=\"{User}\" /><add key=\"ClearTextPassword\" value=\"{Password}\" /></Own></packageSourceCredentials>", [("Own", source ?? FeedFolder), .. hasGone ? [("Gone", "http://localhost:9/index.json")] : Array.Empty<(string, string)>()]);
        Choose(solution);
        WaitFor(() => HasLanguage && !IsReadingProjects && HasQuietPackages, "The solution with packages was not read.", BuildLimit);
        return projects;

        string Write(string name, string text)
        {
            var path = System.IO.Path.GetFullPath(System.IO.Path.Combine(root, name));
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
            return path;
        }
    }

    private const string User = "tester", Password = "only-here";
    private string FeedFolder => System.IO.Path.Combine(workspaceFolder, "bin", "feed");

    /// <summary>Has the packages come from the web, for somebody who signs in.</summary>
    public PackageFeed.Server ServePackages()
    {
        PackageFeed.Fill(FeedFolder);
        return new PackageFeed.Server(FeedFolder, User, Password);
    }

    public bool HasOffers => workbench.HasOffers;

    /// <summary>Whether nothing about packages is being asked or changed.</summary>
    public bool HasQuietPackages => workbench.HasQuietPackages;

    public string WorkspacePath => workspaceFolder;
    public string FolderPath { get; } = folderPath;
    /// <summary>Where the program keeps the person's own files.</summary>
    public string UserFolder => System.IO.Path.Combine(workspaceFolder, "bin");

    /// <summary>Opens a file by its name.</summary>
    public void Open(string path)
    {
        Key(Fluxion.Platform.Key.P, Mods.Control);
        foreach (var letter in System.IO.Path.GetFileName(path)) Type(letter);
        WaitFor(() => HasBox($"quick-open-result:{path}"), "Quick Open did not find the file.");
        Key(Fluxion.Platform.Key.Enter);
        WaitFor(() => Path == path, "The file did not open.");
    }

    /// <summary>Has a project taken into the solution, as its dialog does.</summary>
    public void AddToSolution(string project, string folder) => workbench.AddToSolution(project, folder);

    /// <summary>Gives a field another text.</summary>
    public void Fill(string field, string text)
    {
        TypeInto(field, text);
        Draw();
    }

    /// <summary>Types into a field, and does not wait for it to be drawn.</summary>
    public void TypeInto(string field, string text)
    {
        Click(field);
        Draw();
        Key(Fluxion.Platform.Key.A, Mods.Control);
        foreach (var letter in text) Type(letter);
    }

    public bool HasNewProjectName(string name) => workbench.NewProjectName == name;

    /// <summary>Lets the program go on for a while.</summary>
    public void Turn(TimeSpan time)
    {
        for (var timer = Stopwatch.StartNew(); timer.Elapsed < time; Thread.Sleep(PollInterval)) Draw();
    }

    /// <summary>Pulls something onto something else.</summary>
    public void Drag(string from, string to)
    {
        var (start, end) = (CenterOf(from), CenterOf(to));
        SendMouseButton(KeyAction.Press, start.X, start.Y);
        Draw();
        for (var step = 1; step <= 4; step++)
        {
            MovePointer((start.X + (end.X - start.X) * step / 4, start.Y + (end.Y - start.Y) * step / 4));
            Draw();
        }

        SendMouseButton(KeyAction.Release, end.X, end.Y);
        Draw();
    }

    /// <summary>Opens what a dialog, the list of the last ones or a drop would give.</summary>
    public void Choose(string path) => workbench.RequestOpen(path);

    public string ChildPath { get; } = childPath;
    public string Path => editor.Document.Path;
    public string Text => editor.Document.Text;
    public bool IsModified => editor.Document.IsModified;

    /// <summary>Has the window draw another frame after the one that is due.</summary>
    public void KeepMoving() => workbench.KeepMoving();
    public bool IsFilled
    {
        get
        {
            const float LeastFilled = 0.95f;
            if (!editor.Interface.BoxOf("source"u8, out var box)) return false;
            var right = box.X + box.Width;
            return right > graphics.Width * LeastFilled && right <= graphics.Width;
        }
    }

    public void Turn() => workbench.Turn();

    /// <summary>Puts a letter where Windows puts what is typed.</summary>
    public void SendToSystem(char letter) => PostMessageW((nint)window.NativeHandle, CharacterMessage, letter, 0);

    private const uint CharacterMessage = 0x0102;

    [System.Runtime.InteropServices.DllImport("user32")]
    private static extern int PostMessageW(nint window, uint message, nint first, nint second);

    public void CloseWindow() => workbench.Handle(new Event { Kind = EventKind.Close, Window = window.Id });
    public bool HasLanguage => workbench.HasLanguage;
    public bool IsClosing => window.ShouldClose;

    // ---- The window's frame

    private const uint AskPart = 0x84;
    private struct Edges { public int Left, Top, Right, Bottom; }
    private struct Place { public int X, Y; }

    [DllImport("user32")] private static extern nint SendMessageW(nint window, uint message, nint first, nint second);
    [DllImport("user32")] private static extern int GetWindowRect(nint window, out Edges edges);
    [DllImport("user32")] private static extern int ClientToScreen(nint window, ref Place place);

    private nint Handle => (nint)window.NativeHandle;

    private Place OnDesktop(float x, float y)
    {
        var place = new Place { X = (int)x, Y = (int)y };
        _ = ClientToScreen(Handle, ref place);
        return place;
    }

    /// <summary>How much of the window is above what the program draws.</summary>
    public int TitleHeightOfSystem => GetWindowRect(Handle, out var edges) == 0 ? -1 : OnDesktop(0, 0).Y - edges.Top;

    /// <summary>What the system takes a pixel of the window for, by its numbers.</summary>
    public int PartAt(float x, float y)
    {
        var at = OnDesktop(x, y);
        return (int)SendMessageW(Handle, AskPart, 0, at.Y << 16 | at.X & 0xFFFF);
    }

    public int PartAt(string id)
    {
        var (x, y) = CenterOf(id);
        return PartAt(x, y);
    }

    /// <summary>The middle of the right edge of something.</summary>
    public (float X, float Y) EndOf(string id) => (CenterOf(id).X * 2 - PlaceOf(id).X, CenterOf(id).Y);

    /// <returns>Where what is drawn is then, and how large.</returns>
    public (int X, int Y, float Width, float Height) MoveWindow(int x, int y)
    {
        WindowFrame.Of(window).SetPosition(x, y);
        return (window.Position.X, window.Position.Y, window.FramebufferSize.Width, window.FramebufferSize.Height);
    }

    public string SettingsPath => System.IO.Path.Combine(workspaceFolder, "bin", "settings.json");

    public Session SaveSession()
    {
        workbench.SaveSession();
        return Session.Load(WorkbenchData.Load(userDirectory: System.IO.Path.Combine(workspaceFolder, "bin")));
    }

    public void Draw() => workbench.DrawPendingFrame();

    public int FirstLine => editor.Code.FirstLine;
    public (int Line, int Column) Position => editor.Document.PositionAt(editor.Document.Buffer.Caret);
    public (bool UsesTabs, int Width) Indentation => (editor.Code.Rules.UsesTabs, editor.Code.Rules.IndentationWidth);
    public string Selected => editor.Document.Buffer.SelectedText;

    /// <summary>The message beside the line of the caret, if there is one.</summary>
    public string LineNote => editor.Code.Note ?? string.Empty;

    public (int Line, string Name)[] Bookmarks => [.. workbench.Bookmarks];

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
        editor.Code.SetClassifications(editor.Document, [new SourceClassification(start, length, name)]);
        Refresh();
    }

    public void Scroll(float notches)
    {
        MovePointer(TextPoint(1, 1));
        workbench.Handle(new Event { Kind = EventKind.Scroll, Window = window.Id, Scroll = new ScrollData { Y = notches } });
    }

    /// <summary>Turns the wheel over something, by notches the way that is named.</summary>
    public void TurnWheel(string over, float down = 0, float right = 0, Mods mods = default)
    {
        MovePointer(CenterOf(over));
        Draw();
        workbench.Handle(new Event { Kind = EventKind.Scroll, Window = window.Id, Scroll = new ScrollData { X = right, Y = -down, Mods = mods } });
        Draw();
    }

    public (float X, float Y) PlaceOf(string id)
    {
        Check(editor.Interface.BoxOf(Encoding.UTF8.GetBytes(id), out var box), $"Missing UI element '{id}'.");
        return (box.X, box.Y);
    }

    public long FirstTerminalRow => editor.Terminal.FirstRowShown;

    public void ClickText(int line, int column, Mods mods = default) => DragText((line, column), (line, column), mods);

    public bool Run(string command)
    {
        var isDone = workbench.Run(command);
        Refresh();
        return isDone;
    }

    public bool CanRun(string command) => workbench.CanRun(command);
    public (float X, float Y) PointOf(int line, int column) => TextPoint(line, column);

    /// <summary>How much further down the text of a comparison goes than its own lines.</summary>
    public int RowsBeside => editor.Code.Partner is { } other ? other.RowCount - other.Document.LineCount : 0;

    /// <summary>Whether a line and the one it is compared with are at one height.</summary>
    public bool IsAligned(int line, int comparedLine) =>
        editor.Code.Partner is { } other && Math.Abs(editor.Code.PointAt(editor.Document.OffsetAt(line, 1)).Y - other.PointAt(other.Document.OffsetAt(comparedLine, 1)).Y) < 1;

    /// <summary>Presses the arrow beside a line.</summary>
    public void PressBeside(int line)
    {
        var (x, y) = TextPoint(line, 1);
        SendMouseButton(KeyAction.Press, x - 9, y + 4);
        SendMouseButton(KeyAction.Release, x - 9, y + 4);
    }

    public void DragText((int Line, int Column) from, (int Line, int Column) to, Mods mods = default)
    {
        var start = TextPoint(from.Line, from.Column);
        var end = TextPoint(to.Line, to.Column);
        if (mods.HasFlag(Mods.Shift)) editor.GoTo(from.Line, from.Column);
        SendMouseButton(KeyAction.Press, start.X, start.Y, mods: mods);
        Draw();
        if (start != end) MovePointer(end);
        SendMouseButton(KeyAction.Release, end.X, end.Y);
        Draw();
    }

    /// <summary>How many pixels of the code are in the keyword colour of the first theme.</summary>
    public int KeywordPixels() => PixelsOf(_keyword);

    public int PixelsOf(UiColor accent)
    {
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

    public void GoTo(int line, int column)
    {
        editor.GoTo(line, column);
        Refresh();
    }

    public bool ClassificationChangesPixels()
    {
        editor.Interface.ClearFocus();
        Refresh();
        var plain = graphics.ReadPixels();
        editor.Code.SetClassifications(editor.Document, [new SourceClassification(0, "class".Length, "keyword")]);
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

    /// <summary>Runs git in the workspace, and gives what it says.</summary>
    public string Git(params string[] arguments)
    {
        using var git = Process.Start(new ProcessStartInfo("git", arguments)
        {
            WorkingDirectory = workspaceFolder, RedirectStandardOutput = true, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8,
        })!;
        var said = git.StandardOutput.ReadToEnd().Trim();
        git.WaitForExit();
        Check(git.ExitCode == 0, $"git {arguments[0]} failed.");
        return said;
    }

    public bool CanCommit => workbench.CanRun("git.commit");

    /// <summary>How many pixels beside the code are in the colour of new lines.</summary>
    public int ChangePixels() => PixelsOf(_added);

    public string TerminalText
    {
        get
        {
            if (editor.Terminal.Session is not { Screen: var screen }) return string.Empty;
            lock (screen.Gate)
                return screen.TextBetween((screen.Dropped, 0), (screen.Dropped + screen.HistoryCount + screen.Rows - 1, screen.Columns)).TrimEnd('\n');
        }
    }

    public void Key(Key key, Mods mods = default, Key virtualKey = Fluxion.Platform.Key.Unknown) => workbench.Handle(new Event
    {
        Kind = EventKind.Key, Window = window.Id, Key = new KeyData { Key = key, VirtualKey = virtualKey, Mods = mods, Action = KeyAction.Press },
    });

    public void Release(Key key) => workbench.Handle(new Event { Kind = EventKind.Key, Window = window.Id, Key = new KeyData { Key = key, Action = KeyAction.Release } });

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

    /// <summary>What is on the screen in a part of the window, so far across and down in it.</summary>
    public (byte Red, byte Green, byte Blue) ColorIn(string id, float across, float down)
    {
        Draw();
        Check(editor.Interface.BoxOf(Encoding.UTF8.GetBytes(id), out var box), $"Missing UI element '{id}'.");
        var at = checked((int)((int)(box.Y + box.Height * down) * graphics.Width + (int)(box.X + box.Width * across)) * RgbaBytesPerPixel);
        var pixels = graphics.ReadPixels();
        return (pixels[at], pixels[at + 1], pixels[at + 2]);
    }

    /// <summary>Whether there is more to be seen in a part of the window than its ground.</summary>
    public bool HasPicture(string id)
    {
        Draw();
        Check(editor.Interface.BoxOf(Encoding.UTF8.GetBytes(id), out var box), $"Missing UI element '{id}'.");
        var (pixels, ground) = (graphics.ReadPixels(), ColorIn(id, 0.5f, 0.1f));
        for (var y = (int)(box.Y + box.Height * 0.2f); y < box.Y + box.Height * 0.8f; y++)
            for (var x = (int)(box.X + box.Width * 0.2f); x < box.X + box.Width * 0.8f; x++)
                if (Math.Abs(pixels[(y * (int)graphics.Width + x) * RgbaBytesPerPixel + 1] - ground.Green) > SeenDifference) return true;
        return false;
    }

    public void RightClick(string id)
    {
        var (x, y) = CenterOf(id);
        SendMouseButton(KeyAction.Press, x, y, MouseButton.Right);
        SendMouseButton(KeyAction.Release, x, y, MouseButton.Right);
    }

    private (float X, float Y) CenterOf(string id)
    {
        Check(editor.Interface.BoxOf(Encoding.UTF8.GetBytes(id), out var box), $"Missing UI element '{id}'.");
        return (box.X + box.Width / 2, box.Y + box.Height / 2);
    }

    public void Click(string id)
    {
        var (x, y) = CenterOf(id);
        SendMouseButton(KeyAction.Press, x, y);
        SendMouseButton(KeyAction.Release, x, y);
        workbench.Handle(new Event
        {
            Kind = EventKind.Cursor, Window = window.Id, Cursor = new CursorData { X = x, Y = y },
        });
    }

    private void SendMouseButton(KeyAction action, float x, float y, MouseButton button = MouseButton.Left, Mods mods = default) => workbench.Handle(new Event
    {
        Kind = EventKind.MouseButton,
        Window = window.Id,
        Button = new ButtonData { Button = button, Action = action, X = x, Y = y, Mods = mods },
    });

    public void WaitFor(Func<bool> ready, string error, TimeSpan? limit = null)
    {
        var timer = Stopwatch.StartNew();
        do
        {
            Draw();
            try { if (ready()) return; }
            // The program is writing the file that is looked at.
            catch (IOException) { }
            Thread.Sleep(PollInterval);
        } while (timer.Elapsed < (limit ?? WaitLimit));

        throw new InvalidOperationException($"{error} The program said: {string.Join(" | ", workbench.OutputTail)}{(TerminalText.Length > 0 ? $" The terminal showed: {TerminalText.ReplaceLineEndings(" | ")}" : null)}");
    }

    public void Check(bool condition, string error)
    {
        if (!condition) throw new InvalidOperationException(error);
    }
}

/// <summary>Leaves few of the threads that all background work shares, as a busy computer does: nothing may wait for more.</summary>
sealed class HeldThreads : IDisposable
{
    private readonly ManualResetEventSlim _released = new();
    private readonly Task[] _held;
    private readonly (int Workers, int Ports) _most;

    public HeldThreads(int leftFree = 2)
    {
        ThreadPool.GetMaxThreads(out _most.Workers, out _most.Ports);
        ThreadPool.SetMaxThreads(Environment.ProcessorCount, _most.Ports);
        using var started = new CountdownEvent(Math.Max(0, Environment.ProcessorCount - leftFree));
        _held = [.. Enumerable.Range(0, started.InitialCount).Select(_ => Task.Run(() =>
        {
            started.Signal();
            _released.Wait();
        }))];
        started.Wait();
    }

    public void Dispose()
    {
        _released.Set();
        Task.WaitAll(_held);
        ThreadPool.SetMaxThreads(_most.Workers, _most.Ports);
        _released.Dispose();
    }
}

/// <summary>A clipboard of the test alone: the person's stays as it is.</summary>
sealed class KeptClipboard : IClipboard
{
    public string Text { get; private set; } = string.Empty;
    public string? Html { get; private set; }

    public void Put(string text, string? html = null) => (Text, Html) = (text, html);
}
