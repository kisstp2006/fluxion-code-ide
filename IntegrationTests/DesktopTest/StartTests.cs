// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.Tooling.Contracts;
using Fluxion.Platform;

/// <summary>What a program that is started later has shown here, and what is run in which way.</summary>
internal static class StartTests
{
    public static readonly (string Name, Action<DesktopFixture> Run)[] All =
    [
        ("a file is shown at the place that a later start names", desktop =>
        {
            File.WriteAllText(desktop.SecondPath, "one\ntwo\nthree\nfour\n");
            desktop.ShowFromOutside(new SourceLocation(desktop.SecondPath, 3, 2));
            desktop.WaitFor(() => desktop.Path == desktop.SecondPath && desktop.Position == (3, 2), "The file is not shown at its place.");
            // Without a line it stays where it was.
            desktop.ShowFromOutside(new SourceLocation(desktop.FirstPath, 0, 0));
            desktop.WaitFor(() => desktop.Path == desktop.FirstPath, "The other file is not shown.");
            desktop.ShowFromOutside(new SourceLocation(desktop.SecondPath, 0, 0));
            desktop.WaitFor(() => desktop.Path == desktop.SecondPath && desktop.Position == (3, 2), "The file was not left where it was.");
            desktop.ShowFromOutside(null);
            var missing = Path.Combine(Path.GetDirectoryName(desktop.FirstPath)!, "missing.cs");
            desktop.ShowFromOutside(new SourceLocation(missing, 1, 1));
            desktop.WaitFor(() => desktop.Output.Any(line => line.Contains(missing, StringComparison.Ordinal)), "Nothing is said of a file that is not there.");
            desktop.Check(desktop.Path == desktop.SecondPath, "The open file went away.");
        }),
    ];

    public static readonly (string Name, Action<DesktopFixture> Run)[] WithService =
    [
        ("a program runs with the launch profile that is picked", desktop =>
        {
            var solution = desktop.WriteSolution();
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(desktop.AppProject)!, "Program.cs"), "System.Console.WriteLine($\"with {System.Environment.GetEnvironmentVariable(\"WAY\")}\");");
            var profiles = Path.Combine(Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(desktop.AppProject)!, "Properties")).FullName, "launchSettings.json");
            File.WriteAllText(profiles, """
                { "profiles": {
                  "Alone": { "commandName": "Project", "environmentVariables": { "WAY": "nobody" } },
                  "Together": { "commandName": "Project", "environmentVariables": { "WAY": "the editor" } }
                } }
                """);
            desktop.Choose(solution);
            desktop.WaitFor(() => !desktop.IsReadingProjects && desktop.CanRun("build.run") && desktop.StartName == "App (Alone)", "The first profile is not the usual one.", DesktopFixture.BuildLimit);
            desktop.Run("build.startup");
            foreach (var letter in "together") desktop.Type(letter);
            desktop.Key(Key.Enter);
            desktop.WaitFor(() => desktop.StartName == "App (Together)", "The other profile was not picked.");
            desktop.Run("build.run");
            desktop.WaitFor(() => desktop.Output.Contains("with the editor"), "The program was not run with the profile.", DesktopFixture.BuildLimit);
            desktop.WaitFor(() => !desktop.IsBuilding, "The run did not end.", DesktopFixture.BuildLimit);

            // A profile that is gone gives way to the first one, and one alone is not told.
            File.WriteAllText(profiles, """{ "profiles": { "Alone": { "commandName": "Project" } } }""");
            desktop.WaitFor(() => desktop.StartName == "App", "The change of the file was not seen.");
        }),
    ];
}

/// <summary>What the checks of starting need of the window.</summary>
internal sealed partial class DesktopFixture
{
    public string? StartName => workbench.StartName;

    public void ShowFromOutside(SourceLocation? place)
    {
        // It comes from the thread that hears of other programs.
        Task.Run(() => workbench.ShowFromOutside(place)).Wait();
        Draw();
    }
}
