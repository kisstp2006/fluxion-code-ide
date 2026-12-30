// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.Workbench.Workspace;
using Fluxion.Platform;

/// <summary>A game of the Fluxion engine in the explorer.</summary>
internal static class FluxionTests
{
    public static readonly (string Name, Action<DesktopFixture> Run)[] All =
    [
        ("the Fluxion editor opens the project and a scene of it", desktop =>
        {
            var root = Path.GetDirectoryName(desktop.FirstPath)!;
            var scene = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "scenes")).FullName, "two.json");
            File.WriteAllText(scene, "{}");
            desktop.Run("explorer.refresh");
            desktop.WaitFor(() => desktop.HasBox(Path.GetDirectoryName(scene)!), "The folder of scenes is not shown.");
            desktop.RightClick(desktop.SecondPath);
            desktop.Settle();
            desktop.Check(!desktop.HasBox("tool:fluxion.openEditor") && !desktop.HasBox("entry:fluxion.openEditor") && !desktop.CanRun("fluxion.openEditor"), "The editor is offered for any folder.");
            desktop.Key(Key.Escape);

            File.WriteAllText(Path.Combine(root, "project.fluxion"), "{}");
            desktop.Run("explorer.refresh");
            desktop.WaitFor(() => desktop.CanRun("fluxion.openEditor") && desktop.HasBox("tool:fluxion.openEditor"), "The editor is not offered for a project.");

            // It is told where the editor is once it is not found.
            var missing = Path.Combine(root, "none.exe");
            desktop.Settings.Set("fluxion.editor", missing);
            desktop.Run("fluxion.openEditor");
            desktop.WaitFor(() => desktop.Output.Any(static line => line.Contains("Fluxion Editor", StringComparison.Ordinal)), "Nothing is said of an editor that is not there.");

            var (editor, started) = (Path.Combine(root, "editor.cmd"), Path.Combine(root, "started.txt"));
            File.WriteAllText(editor, "@echo %*> \"%~dp0started.txt\"\r\n");
            desktop.Settings.Set("fluxion.editor", editor);
            desktop.Click("tool:fluxion.openEditor");
            desktop.WaitFor(() => File.Exists(started) && File.ReadAllText(started).Trim() == root, "The editor was not started with the project.");
            File.Delete(started);

            // An editor that has it open is not joined by a second one.
            using (new Mutex(false, FluxionProject.SignOf(root)))
            {
                desktop.Run("fluxion.openEditor");
                desktop.WaitFor(() => desktop.Output.Any(static line => line.Contains("already open", StringComparison.Ordinal)), "It is not told that an editor has the project open.");
                desktop.Turn(TimeSpan.FromSeconds(1));
                desktop.Check(!File.Exists(started), "A second editor was started.");
            }

            desktop.Click(Path.GetDirectoryName(scene)!);
            desktop.WaitFor(() => desktop.HasBox(scene), "The folder does not open.");
            desktop.RightClick(scene);
            desktop.WaitFor(() => desktop.HasBox("entry:fluxion.openScene"), "A scene is not offered to the editor.");
            desktop.Click("entry:fluxion.openScene");
            desktop.WaitFor(() => File.Exists(started) && File.ReadAllText(started).Trim() == $"{root} --scene scenes/two.json", "The editor was not started with the scene.");
        }),
        ("what belongs to an asset is under it, and is renamed and deleted with it", desktop =>
        {
            var root = Path.GetDirectoryName(desktop.FirstPath)!;
            var (hero, giant) = (Path.Combine(root, "hero.txt"), Path.Combine(root, "giant.txt"));
            foreach (var ending in (string[])["", ".uid", ".import"]) File.WriteAllText(hero + ending, "of the hero");
            desktop.Run("explorer.refresh");
            desktop.WaitFor(() => desktop.HasBox(hero), "The asset is not shown.");
            desktop.Settle();
            desktop.Check(!desktop.HasBox(hero + ".uid") && !desktop.HasBox(hero + ".import"), "What belongs to the asset stands beside it.");
            desktop.Run("go.file");
            desktop.TypeText("hero");
            desktop.WaitFor(() => desktop.HasBox($"quick-open-result:{hero}"), "The asset is not found.");
            desktop.Check(!desktop.HasBox($"quick-open-result:{hero}.uid"), "What belongs to the asset is offered as well.");
            desktop.Key(Key.Escape);

            // Nothing is written over, and nothing is torn apart.
            File.WriteAllText(giant + ".uid", "of a giant that is gone");
            Rename("giant.txt");
            desktop.WaitFor(() => desktop.Output.Any(static line => line.Contains("giant.txt.uid", StringComparison.Ordinal)), "It was not told what is in the way.");
            desktop.Check(File.Exists(hero) && File.Exists(hero + ".import") && File.ReadAllText(giant + ".uid") == "of a giant that is gone", "The asset was torn apart.");
            File.Delete(giant + ".uid");
            Rename("giant.txt");
            desktop.WaitFor(() => File.Exists(giant) && desktop.HasBox(giant), "The asset was not renamed.");
            desktop.Check(File.Exists(giant + ".uid") && File.Exists(giant + ".import") && !File.Exists(hero + ".uid"), "What belongs to the asset did not come along.");

            desktop.RightClick(giant);
            desktop.WaitFor(() => desktop.HasBox("entry:explorer.delete"), "The explorer has no menu.");
            desktop.Click("entry:explorer.delete");
            desktop.WaitFor(() => desktop.HasBox("dialog.delete"), "Deleting is not asked about.");
            desktop.Click("dialog.delete");
            desktop.WaitFor(() => !File.Exists(giant), "The asset was not deleted.");
            desktop.WaitFor(() => !File.Exists(giant + ".uid") && !File.Exists(giant + ".import"), "What belongs to the asset stayed behind.");

            void Rename(string name)
            {
                desktop.RightClick(hero);
                desktop.WaitFor(() => desktop.HasBox("entry:explorer.rename"), "The explorer has no menu.");
                desktop.Click("entry:explorer.rename");
                desktop.Draw();
                desktop.Key(Key.A, Mods.Control);
                desktop.TypeText(name);
                desktop.Key(Key.Enter);
                desktop.Settle();
            }
        }),
    ];

    /// <summary>Those that need the language service.</summary>
    public static readonly (string Name, Action<DesktopFixture> Run)[] WithService =
    [
        ("renaming a script notes its former name for the scenes", desktop =>
        {
            var solution = desktop.WriteSolution();
            var file = Path.Combine(Path.GetDirectoryName(solution)!, "Library", "Greeting.cs");
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(file)!, "Engine.cs"), """
                namespace Fluxion.Core.Scripting;
                public abstract class Script { }
                public sealed class FormerNameAttribute(params string[] names) : System.Attribute { public string[] Names => names; }
                """);
            File.WriteAllText(file, "using Fluxion.Core.Scripting;\npublic sealed class Door : Script\n{\n    public int Size;\n}\n");
            desktop.Choose(solution);
            desktop.WaitFor(() => desktop.HasBox($"project:{desktop.LibraryProject}") && desktop.HasLanguage, "The solution did not open.", DesktopFixture.BuildLimit);
            desktop.Open(file);
            Rename((2, 22), "Gate");
            desktop.WaitFor(() => desktop.Text.Contains("[FormerName(\"Door\")]\npublic sealed class Gate : Script", StringComparison.Ordinal), "The former name was not noted.", DesktopFixture.BuildLimit);
            desktop.WaitFor(() => desktop.Output.Any(static line => line.Contains("Former name", StringComparison.Ordinal) && line.Contains("Door", StringComparison.Ordinal)), "It was not told that the former name was noted.");

            desktop.Settings.Set("fluxion.keepFormerNames", false);
            Rename((5, 17), "Width");
            desktop.WaitFor(() => desktop.Text.Contains("\n    public int Width;", StringComparison.Ordinal), "A former name is noted though it is turned off.", DesktopFixture.BuildLimit);

            void Rename((int Line, int Column) at, string name)
            {
                desktop.GoTo(at.Line, at.Column);
                desktop.Key(Key.F2);
                desktop.WaitFor(() => desktop.HasBox("dialog-name"), "F2 did not ask for a name.");
                desktop.Draw();
                desktop.TypeText(name);
                desktop.Key(Key.Enter);
            }
        }),
        ("an asset beside the projects of a game is taken into them at once", desktop =>
        {
            var solution = desktop.WriteSolution();
            var root = Path.GetDirectoryName(solution)!;
            File.WriteAllText(Path.Combine(root, "project.fluxion"), "{}");
            File.WriteAllText(desktop.AppProject, File.ReadAllText(desktop.AppProject).Replace("</Project>",
                """<ItemGroup><AdditionalFiles Include="../Assets/**/*.uid" Link="%(Filename)%(Extension)" /></ItemGroup></Project>""", StringComparison.Ordinal));
            var assets = Directory.CreateDirectory(Path.Combine(root, "Assets")).FullName;
            desktop.Choose(solution);
            desktop.WaitFor(() => desktop.HasBox($"project:{desktop.AppProject}") && desktop.HasLanguage, "The solution did not open.", DesktopFixture.BuildLimit);
            desktop.Click($"project:{desktop.AppProject}");
            desktop.WaitFor(() => desktop.HasBox($"project:{desktop.AppProject}/Dependencies"), "The project does not open.");
            desktop.Check(!desktop.HasBox($"project:{desktop.AppProject}/one.txt.uid"), "There is an asset already.");

            File.WriteAllText(Path.Combine(assets, "one.txt.uid"), "uid://1");
            desktop.WaitFor(() => desktop.HasBox($"project:{desktop.AppProject}/one.txt.uid"), "A new asset is not taken into the project.", DesktopFixture.BuildLimit);

            // A folder that is moved here says nothing of what is in it.
            var away = Directory.CreateTempSubdirectory("fluxion-code-assets-").FullName;
            File.WriteAllText(Path.Combine(away, "two.txt.uid"), "uid://2");
            Directory.Move(away, Path.Combine(assets, "more"));
            desktop.WaitFor(() => desktop.HasBox($"project:{desktop.AppProject}/two.txt.uid"), "The assets of a new folder are not taken into the project.", DesktopFixture.BuildLimit);

            Directory.Delete(Path.Combine(assets, "more"), recursive: true);
            desktop.WaitFor(() => !desktop.HasBox($"project:{desktop.AppProject}/two.txt.uid"), "The assets of a deleted folder stay in the project.", DesktopFixture.BuildLimit);
        }),
    ];
}
