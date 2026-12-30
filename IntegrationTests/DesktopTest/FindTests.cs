// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Platform;

/// <summary>Finding and going: the box for everything, the files in the order of use, and places that were left.</summary>
internal static class FindTests
{
    public static readonly (string Name, Action<DesktopFixture> Run)[] All =
    [
        ("one box finds files, text, commands and settings", desktop =>
        {
            var theme = desktop.AddFile("Themes.cs", "// The themes of the seasons\nclass Themes { }\n");
            desktop.Key(Key.T, Mods.Control);
            desktop.WaitFor(() => desktop.HasBox("quick-open"), "Ctrl+T shows no box.");
            desktop.TypeText("theme");
            desktop.WaitFor(() => desktop.HasBox($"quick-open-result:{theme}") && desktop.HasBox("command:view.theme") && desktop.HasBox("setting:appearance.theme") &&
                desktop.HasBox($"text:{theme}:1:8"), "Not all that has the word is shown.");
            // The kinds stand above what is of them, and cannot be picked themselves.
            desktop.Check(desktop.BoxOf("quick-title:files").Y < desktop.BoxOf($"quick-open-result:{theme}").Y, "The files have no title above them.");

            desktop.Click("setting:appearance.theme");
            desktop.WaitFor(() => desktop.HasBox("settings-list") && desktop.HasBox("appearance.theme") && !desktop.HasBox("editor.tabSize"), "The setting was not gone to.");

            desktop.Key(Key.T, Mods.Control);
            desktop.TypeText("seasons");
            desktop.WaitFor(() => desktop.HasBox($"text:{theme}:1:22"), "The text was not found.");
            desktop.Key(Key.Enter);
            desktop.WaitFor(() => desktop.Path == theme && desktop.Position == (1, 29), "Enter did not go to the text.");
        }),
        ("the picker is narrowed to one kind, by a click and by keys", desktop =>
        {
            var theme = desktop.AddFile("Themes.cs", "class Themes { }\n");
            desktop.Run("go.everywhere");
            desktop.TypeText("theme");
            desktop.WaitFor(() => desktop.HasBox($"quick-open-result:{theme}") && desktop.HasBox("command:view.theme"), "Files and commands are not shown together.");
            desktop.Click("quick-kind:commands");
            desktop.WaitFor(() => !desktop.HasBox($"quick-open-result:{theme}") && desktop.HasBox("command:view.theme"), "Not only the commands are left.");
            desktop.Key(Key.Right, Mods.Alt);
            desktop.WaitFor(() => desktop.HasBox("setting:appearance.theme") && !desktop.HasBox("command:view.theme"), "Alt+Right does not go on to the settings.");
            desktop.Key(Key.Right, Mods.Alt);
            desktop.WaitFor(() => desktop.HasBox("setting:appearance.theme") && desktop.HasBox("command:view.theme"), "After the last kind there is not everything again.");

            // The palette has the letter that stands for commands, and shows the same row of kinds.
            desktop.Key(Key.Escape);
            desktop.Run("view.palette");
            desktop.WaitFor(() => desktop.HasBox("quick-kind:commands") && desktop.HasBox("command:view.theme"), "The palette does not show the commands.");
        }),
        ("held Ctrl shows the tabs in the order of use, and letting go opens one", desktop =>
        {
            var (first, second, third) = (desktop.FirstPath, desktop.SecondPath, desktop.AddFile("C.cs"));
            desktop.Open(second);
            desktop.Open(third);
            // Pressed shortly, it goes back and forth between two.
            Step();
            desktop.Check(desktop.Path == second, $"The file used before was not opened, but {desktop.Path}.");
            Step();
            desktop.Check(desktop.Path == third, "It does not go back.");

            Hold();
            desktop.Check(desktop.HasBox("recent-tab:2"), "The tabs are not shown while Ctrl is held.");
            Hold();
            desktop.Release(Key.LeftControl);
            desktop.Draw();
            desktop.Check(desktop.Path == first && !desktop.HasBox("recent-tab:0"), "The third in the order was not opened.");
            Hold(Mods.Shift);
            desktop.Release(Key.LeftControl);
            desktop.Draw();
            desktop.Check(desktop.Path == second, "Shift does not go the other way round.");

            Hold();
            desktop.Key(Key.Escape, Mods.Control);
            desktop.Release(Key.LeftControl);
            desktop.Draw();
            desktop.Check(desktop.Path == second, "Escape did not keep the file.");
            desktop.Key(Key.PageDown, Mods.Control);
            desktop.Check(desktop.Path == third, "Ctrl+Page Down does not go to the tab beside it.");

            void Step()
            {
                Hold();
                desktop.Release(Key.LeftControl);
                desktop.Draw();
            }

            void Hold(Mods more = default)
            {
                desktop.Key(Key.Tab, Mods.Control | more);
                desktop.Draw();
            }
        }),
        ("the places that were left are offered with the lines around them", desktop =>
        {
            var lines = string.Concat(Enumerable.Range(1, 60).Select(static line => $"line {line}\n"));
            var path = desktop.AddFile("Long.txt", lines);
            desktop.Open(path);
            GoToLine(40);
            GoToLine(20);
            desktop.Insert("new ");
            // The place moves with the text above it.
            desktop.GoTo(1, 1);
            desktop.Insert("first\n");
            desktop.Open(desktop.SecondPath);
            desktop.Run("go.recentPlaces");
            desktop.WaitFor(() => desktop.HasBox($"place:{path}:41"), "The place that was left is not offered, or not where its text is now.");
            desktop.TypeText("new line");
            desktop.WaitFor(() => desktop.HasBox($"place:{path}:21") && !desktop.HasBox($"place:{path}:41"), "The places are not looked through by their lines.");
            desktop.Key(Key.Enter);
            desktop.WaitFor(() => desktop.Path == path && desktop.Position.Line == 21, "The place was not gone to.");

            void GoToLine(int line)
            {
                desktop.Run("go.line");
                desktop.TypeText(line.ToString());
                desktop.WaitFor(() => desktop.HasBox("quick-line"), "The line is not offered.");
                desktop.Key(Key.Enter);
                desktop.Draw();
            }
        }),
        ("whoever goes to another file finds the way back", desktop =>
        {
            var path = desktop.AddFile("Long.txt", string.Concat(Enumerable.Range(1, 60).Select(static line => $"line {line}\n")));
            desktop.Open(path);
            desktop.GoTo(40, 3);
            desktop.Open(desktop.SecondPath);
            desktop.Run("go.back");
            desktop.WaitFor(() => desktop.Path == path && desktop.Position == (40, 3), "It does not go back to the place in the file before.");
            desktop.Run("go.forward");
            desktop.WaitFor(() => desktop.Path == desktop.SecondPath, "It does not go forward again.");

            // The tab of an open file, picked with the keys, is no other way.
            desktop.Run("view.nextTab");
            var other = desktop.Path;
            desktop.Check(other != desktop.SecondPath, "There is no other tab.");
            desktop.Run("go.back");
            desktop.WaitFor(() => desktop.Path == desktop.SecondPath, "It does not go back to the tab before.");
            desktop.Run("go.recentPlaces");
            desktop.WaitFor(() => desktop.HasBox($"place:{path}:40"), "The place is not among the recent ones.");
        }),
        ("the keys go from member to member, and to what is around", desktop =>
        {
            var path = desktop.AddFile("Shop.cs", "namespace Toys;\nclass Shop\n{\n    int _count;\n\n    void Open()\n    {\n        int door = 1;\n        door++;\n    }\n\n    void Close()\n    {\n    }\n}\n");
            desktop.Open(path);
            desktop.GoTo(1, 1);
            Press(Key.Down, (2, 7), "the type");
            Press(Key.Down, (4, 9), "the field");
            Press(Key.Down, (6, 10), "the first method");
            Press(Key.Down, (12, 10), "the second method");
            Press(Key.Down, (12, 10), "nothing, as it is the last");
            Press(Key.Up, (6, 10), "the method before");
            desktop.GoTo(9, 11);
            Press(Key.Up, (6, 10), "the method the caret is in");
            desktop.GoTo(9, 11);
            desktop.Key(Key.Up, Mods.Control | Mods.Shift);
            desktop.Check(desktop.Position == (6, 10), $"The method around was not gone to, but {desktop.Position}.");
            desktop.Key(Key.Up, Mods.Control | Mods.Shift);
            desktop.Check(desktop.Position == (2, 7), $"The type around was not gone to, but {desktop.Position}.");

            // Without the language service they are what can be picked from.
            desktop.Run("go.symbol");
            desktop.WaitFor(() => desktop.HasBox("symbol:3"), "Not all symbols of the file are offered.");
            desktop.TypeText("clo");
            desktop.WaitFor(() => desktop.HasBox("symbol:0") && !desktop.HasBox("symbol:1"), "Its letters do not find the method.");
            desktop.Key(Key.Enter);
            desktop.WaitFor(() => desktop.Position == (12, 10), $"The symbol was not gone to, but {desktop.Position}.");

            void Press(Key key, (int, int) wanted, string what)
            {
                desktop.Key(key, Mods.Control);
                desktop.Check(desktop.Position == wanted, $"Ctrl+{key} did not go to {what}, but to {desktop.Position}.");
            }
        }),
        ("bookmarks have names and a list, move with the text, and are there again", desktop =>
        {
            var lines = string.Concat(Enumerable.Range(1, 30).Select(static line => $"line {line}\n"));
            var path = desktop.AddFile("Long.txt", lines);
            desktop.Open(path);
            desktop.GoTo(20, 3);
            desktop.Key(Key.F2, Mods.Control);
            desktop.GoTo(5, 1);
            desktop.Key(Key.F2, Mods.Control);
            desktop.Run("bookmark.name");
            desktop.WaitFor(() => desktop.HasBox("dialog-name"), "No name is asked for.");
            desktop.TypeText("Start");
            desktop.Key(Key.Enter);
            desktop.Draw();
            desktop.Run("view.bookmarks");
            desktop.WaitFor(() => desktop.HasBox($"bookmark:{path}:5") && desktop.HasBox($"bookmark:{path}:20"), "The bookmarks are not in their list.");
            desktop.Check(desktop.Bookmarks.SequenceEqual([(5, "Start"), (20, "")]), $"They are {string.Join(", ", desktop.Bookmarks)}.");

            desktop.GoTo(1, 1);
            desktop.Insert("first\nsecond\n");
            desktop.Check(desktop.Bookmarks.SequenceEqual([(7, "Start"), (22, "")]), $"They did not move with the text: {string.Join(", ", desktop.Bookmarks)}.");
            desktop.Key(Key.F2, Mods.Alt);
            desktop.Check(desktop.Position.Line == 7, "Alt+F2 does not go to the next one.");
            desktop.Key(Key.F2, Mods.Alt);
            desktop.Key(Key.F2, Mods.Alt);
            desktop.Check(desktop.Position.Line == 7, "After the last one it does not start over.");
            desktop.Key(Key.F2, Mods.Alt | Mods.Shift);
            desktop.Check(desktop.Position.Line == 22, "Shift+Alt+F2 does not go back.");

            // Closed and changed by another program, its line is still known by its text.
            desktop.Run("file.save");
            desktop.WaitFor(() => File.ReadAllText(path).StartsWith("first", StringComparison.Ordinal), "It was not saved.");
            desktop.Choose(desktop.FolderPath);
            desktop.WaitFor(() => desktop.HasBox(desktop.ChildPath), "The other folder was not opened.");
            desktop.Check(!desktop.HasBox($"bookmark:{path}:7") && desktop.Bookmarks.Length == 0, "The bookmarks of the closed workspace are still there.");
            File.WriteAllText(path, "zero\n" + File.ReadAllText(path));
            desktop.Choose(desktop.WorkspacePath);
            desktop.WaitFor(() => desktop.HasBox($"bookmark:{path}:7"), "The bookmarks are not there again.");
            desktop.Open(path);
            desktop.WaitFor(() => desktop.Bookmarks.SequenceEqual([(8, "Start"), (23, "")]), $"They are not on their lines: {string.Join(", ", desktop.Bookmarks)}.");
            // Lines that have changed places take their bookmarks along, and those stay in the order of the lines.
            var before = File.ReadAllText(path);
            File.WriteAllText(path, before.Replace("line 20\n", "line x\n").Replace("line 5\n", "line 20\n").Replace("line x\n", "line 5\n"));
            desktop.Run("file.reload");
            desktop.WaitFor(() => desktop.Bookmarks.SequenceEqual([(8, ""), (23, "Start")]), $"They did not change places: {string.Join(", ", desktop.Bookmarks)}.");
            File.WriteAllText(path, before);
            desktop.Run("file.reload");
            desktop.WaitFor(() => desktop.Bookmarks.SequenceEqual([(8, "Start"), (23, "")]), $"They did not change places again: {string.Join(", ", desktop.Bookmarks)}.");
            desktop.Draw();

            desktop.Click($"bookmark:{path}:23");
            desktop.WaitFor(() => desktop.Position.Line == 23, "A click does not go to it.");
            desktop.Key(Key.F2, Mods.Control);
            desktop.Check(desktop.Bookmarks.SequenceEqual([(8, "Start")]), "Ctrl+F2 does not take it away.");

            // It also keeps its line in an open file that is read again.
            File.WriteAllText(path, $"above\n{File.ReadAllText(path)}below\n");
            desktop.Run("file.reload");
            desktop.WaitFor(() => desktop.Text.StartsWith("above", StringComparison.Ordinal) && desktop.Bookmarks.SequenceEqual([(9, "Start")]), $"It is not on its line: {string.Join(", ", desktop.Bookmarks)}.");
        }),
        ("the caret goes along with each letter that is looked for", desktop =>
        {
            var path = desktop.AddFile("Words.txt", "one Toy\ntwo toys\nthree toy boxes\n");
            desktop.Open(path);
            desktop.GoTo(1, 1);
            desktop.Key(Key.I, Mods.Control);
            desktop.TypeText("to");
            desktop.Draw();
            desktop.Check(desktop.Position == (1, 7) && desktop.Selected == "To", $"It is not at the first place, but {desktop.Position}.");
            desktop.TypeText("ys");
            desktop.Check(desktop.Position == (2, 9) && desktop.Selected == "toys", $"It did not go on with the letters, but is at {desktop.Position}.");
            desktop.Check(desktop.HasBox("status:typedSearch"), "The status bar does not show what is looked for.");
            desktop.Key(Key.Backspace);
            desktop.Check(desktop.Selected == "Toy" && desktop.Position == (1, 8), "Backspace does not go back.");
            desktop.Key(Key.I, Mods.Control);
            desktop.Key(Key.I, Mods.Control);
            desktop.Check(desktop.Position == (3, 10), "Ctrl+I does not go to the next.");
            desktop.Key(Key.Escape);
            desktop.Draw();
            desktop.Check(desktop.Position == (1, 1) && !desktop.HasBox("status:typedSearch"), "Escape does not go back to where it began.");
            desktop.Check(desktop.Text == File.ReadAllText(path), "What was looked for was typed into the text.");

            desktop.Key(Key.I, Mods.Control);
            desktop.TypeText("box");
            desktop.Key(Key.Right);
            desktop.TypeText("!");
            desktop.Check(desktop.Text.Contains("toy box!es", StringComparison.Ordinal), "Another key does not end it where it is.");
            desktop.Key(Key.I, Mods.Control);
            desktop.TypeText("box");
            desktop.ClickText(1, 2);
            desktop.TypeText("?");
            desktop.Check(desktop.Text.StartsWith("o?ne", StringComparison.Ordinal), "A click does not end it.");
            desktop.Run("text.undo");
            // Once more it looks for what it did last.
            desktop.GoTo(1, 1);
            desktop.Key(Key.I, Mods.Control);
            desktop.Key(Key.I, Mods.Control);
            desktop.Check(desktop.Selected == "box", "The last text is not looked for again.");
        }),
        ("only changed files are searched, and what is found can be edited as a text", desktop =>
        {
            desktop.Git("init", "-q");
            var old = desktop.AddFile("Old.cs", "class Old\n{\n    int balloon;\n}\n");
            var other = desktop.AddFile("Other.cs", "// one\n// balloon A\n// three\n// four\n// balloon B\n// six\n");
            desktop.Git("add", "Old.cs");
            desktop.Git("-c", "user.name=Test", "-c", "user.email=test@example.com", "commit", "-q", "-m", "First");
            desktop.Run("find.inFiles");
            desktop.WaitFor(() => desktop.HasBox("search-text"), "The search is not shown.");
            desktop.Fill("search-text", "balloon");
            desktop.WaitFor(() => desktop.HasBox("search-result:4"), "Not both files were found.");
            desktop.WaitFor(() => desktop.HasBox("search:search.changedOnly"), "The changed files cannot be picked.");
            desktop.Click("search:search.changedOnly");
            desktop.WaitFor(() => desktop.HasBox("search-result:2") && !desktop.HasBox("search-result:3"), "Not only the changed file is searched.");
            File.AppendAllText(old, "// changed\n");
            desktop.Run("git.refresh");
            desktop.WaitFor(() => desktop.HasBox("search-result:4"), "A file that was changed since is not searched.");
            File.WriteAllText(old, "class Old\n{\n    int balloon;\n}\n");
            desktop.Run("git.refresh");
            desktop.WaitFor(() => desktop.HasBox("search-result:2") && !desktop.HasBox("search-result:3"), "A file that is as it was committed is still searched.");
            desktop.Click("search:search.changedOnly");
            desktop.WaitFor(() => desktop.HasBox("search-result:4"), "Not all files are searched again.");

            desktop.Run("search.toDocument");
            desktop.WaitFor(() => desktop.Text.Contains("Other.cs", StringComparison.Ordinal) && desktop.Text.Contains("    2: // balloon A\n    3  // three", StringComparison.Ordinal),
                $"The results are not a document with the lines around them: {desktop.Text}");
            var at = desktop.Text.IndexOf("balloon A", StringComparison.Ordinal);
            var line = desktop.Text.AsSpan(0, at).Count('\n') + 1;
            desktop.GoTo(line, 11);
            desktop.Insert("red ");
            desktop.GoTo(line + 1, 11);
            desktop.Insert("line ");
            desktop.Check(File.ReadAllText(other).Contains("// balloon A", StringComparison.Ordinal), "It was written before it was saved.");
            desktop.Key(Key.S, Mods.Control);
            desktop.WaitFor(() => File.ReadAllText(other) == "// one\n// red balloon A\n// line three\n// four\n// balloon B\n// six\n", $"The lines were not written: {File.ReadAllText(other)}");
            desktop.WaitFor(() => !desktop.IsModified, "It is still told to be unsaved.");

            // A line that another program changed meanwhile stays as that has it.
            File.WriteAllText(old, "class Old\n{\n    long balloon;\n}\n");
            at = desktop.Text.IndexOf("int balloon", StringComparison.Ordinal);
            desktop.GoTo(desktop.Text.AsSpan(0, at).Count('\n') + 1, 12);
            desktop.Insert("new ");
            desktop.Key(Key.S, Mods.Control);
            desktop.WaitFor(() => desktop.Output.Any(static text => text.Contains("Old.cs", StringComparison.Ordinal)), "It is not told that a file was kept.");
            desktop.Check(File.ReadAllText(old).Contains("long balloon", StringComparison.Ordinal) && desktop.IsModified, "The other program's text was written over.");
        }),
    ];

    /// <summary>Those that need the language service.</summary>
    public static readonly (string Name, Action<DesktopFixture> Run)[] WithService =
    [
        ("a symbol of any project is found by its letters, and tests by their type", desktop =>
        {
            var solution = desktop.WriteSolution();
            var library = Path.GetDirectoryName(desktop.LibraryProject)!;
            var greeting = Path.Combine(library, "Greeting.cs");
            var tests = Path.Combine(library, "GreetingTests.cs");
            File.WriteAllText(tests, "public class GreetingTests { string Says() => Greeting.Text; }");
            desktop.Choose(solution);
            desktop.WaitFor(() => desktop.HasBox($"project:{desktop.LibraryProject}") && desktop.HasLanguage, "The solution did not open.", DesktopFixture.BuildLimit);
            desktop.Run("go.workspaceSymbol");
            desktop.TypeText("greeting.te");
            desktop.WaitFor(() => desktop.HasBox($"symbol:{greeting}:1:53"), "The member was not found.", DesktopFixture.BuildLimit);
            desktop.Key(Key.Enter);
            desktop.WaitFor(() => desktop.Path == greeting && desktop.Position == (1, 53), $"The member was not gone to, but {desktop.Position}.");
        }),
        ("the errors of a file are stepped through, each with its message beside the line", desktop =>
        {
            var path = Path.Combine(Path.GetDirectoryName(desktop.ProjectPath)!, "Broken.cs");
            File.WriteAllText(path, "class Broken\n{\n    int _one = \"1\";\n    int _two;\n    string _three = 3;\n}\n");
            desktop.WaitFor(() => desktop.HasLanguage, "The project did not load.", DesktopFixture.BuildLimit);
            desktop.Open(path);
            desktop.GoTo(1, 1);
            desktop.WaitFor(() => desktop.HasBox("problem:1"), "The errors were not found.", DesktopFixture.BuildLimit);
            desktop.Key(Key.F8);
            desktop.Check(desktop.Position == (3, 16) && desktop.LineNote.Contains("CS0029", StringComparison.Ordinal), $"F8 went to {desktop.Position} with \"{desktop.LineNote}\".");
            desktop.Draw();
            desktop.Key(Key.Down);
            desktop.Draw();
            desktop.Check(desktop.LineNote.Length == 0, "The message stays though the caret left its line.");
            desktop.WaitFor(() =>
            {
                desktop.Key(Key.F8);
                return desktop.Position == (5, 21) && desktop.LineNote.Contains("CS0029", StringComparison.Ordinal);
            }, "The last error is never gone to.");
            desktop.Key(Key.F8, Mods.Shift);
            desktop.Check(desktop.Position.Line is 3 or 4, "Shift+F8 does not go back.");
        }),
        ("a type and its tests are one key apart", desktop =>
        {
            var solution = desktop.WriteSolution();
            var root = Path.GetDirectoryName(solution)!;
            var greeting = Path.Combine(root, "Library", "Greeting.cs");
            var tests = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "Library.Tests")).FullName, "GreetingTests.cs");
            File.WriteAllText(tests, "public class GreetingTests { string Says() => Greeting.Text; }");
            File.WriteAllText(Path.Combine(root, "Library.Tests", "Library.Tests.csproj"), """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <ItemGroup><ProjectReference Include="../Library/Library.csproj" /></ItemGroup>
                </Project>
                """);
            File.WriteAllText(solution, File.ReadAllText(solution).Replace("</Solution>", """<Project Path="Library.Tests/Library.Tests.csproj" /></Solution>""", StringComparison.Ordinal));
            desktop.Choose(solution);
            desktop.WaitFor(() => desktop.HasBox($"project:{desktop.LibraryProject}") && desktop.HasLanguage, "The solution did not open.", DesktopFixture.BuildLimit);
            desktop.Open(greeting);
            desktop.GoTo(1, 25);
            desktop.Run("go.test");
            desktop.WaitFor(() => desktop.Path == tests, "The test was not gone to.", DesktopFixture.BuildLimit);
            desktop.Run("go.test");
            desktop.WaitFor(() => desktop.Path == greeting, "It does not go back to what is tested.", DesktopFixture.BuildLimit);
        }),
    ];
}
