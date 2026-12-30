// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.Workbench.Workspace;

/// <summary>What is known of the engine's projects without the engine.</summary>
internal static class FluxionProjects
{
    public static void Find(string root)
    {
        var project = Path.Combine(root, "Games", "Mine");
        var inside = Directory.CreateDirectory(Path.Combine(project, "Game", "Things")).FullName;
        Require(FluxionProject.Around(inside) is null, "A project is found where there is none.");
        File.WriteAllText(Path.Combine(project, FluxionProject.FileName), "{}");
        Require(FluxionProject.Around(inside) == project && FluxionProject.Around(project) == project && FluxionProject.Around(root) is null, "The project around a folder is not found.");

        Require(FluxionProject.SceneIn(project, Path.Combine(project, "scenes", "cave", "deep.json")) == "scenes/cave/deep.json", "A scene of the usual folder is none.");
        Require(FluxionProject.SceneIn(project, Path.Combine(project, "Assets", "door.scene")) == "Assets/door.scene", "A scene is not known by its ending.");
        Require(FluxionProject.SceneIn(project, Path.Combine(project, "Game", "settings.json")) is null, "Any file of values is a scene.");
        Require(FluxionProject.SceneIn(project, Path.Combine(root, "scenes", "other.json")) is null, "A scene of another place is one of the project.");

        // The editor holds this for as long as it has the project open. The name is the engine's.
        Require(FluxionProject.SignOf(@"C:\Games\Mine\") == "fluxion-play-280d8f102689dff1", "An editor that has the project open is looked for by a wrong name.");
        Require(!FluxionProject.IsOpenInEditor(project), "A project counts as open that is not.");
        using (new Mutex(false, FluxionProject.SignOf(project))) Require(FluxionProject.IsOpenInEditor(project), "An editor that has the project open is not seen.");

        var tools = Directory.CreateDirectory(Path.Combine(root, "tools")).FullName;
        var editor = Path.Combine(tools, "SomeEditor.exe");
        File.WriteAllText(editor, string.Empty);
        Environment.SetEnvironmentVariable("SOME_TOOLS", tools);
        string[] usual = ["NotThere.exe", @"%SOME_TOOLS%\SomeEditor.exe"];
        Require(FluxionProject.FindEditor(string.Empty, usual, string.Empty) == editor, "The editor is not found in a usual place.");
        Require(FluxionProject.FindEditor(string.Empty, ["SomeEditor.exe"], $"C:\\Nothing;\"{tools}\"") == editor, "The editor is not found where programs are looked for.");
        Require(FluxionProject.FindEditor(editor, [], string.Empty) == editor && FluxionProject.FindEditor(tools, usual, string.Empty) is null, "What the person set is not taken as it is.");
        Require(FluxionProject.FindEditor(string.Empty, ["NotThere.exe"], tools) is null, "An editor is found that is not there.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
