// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.Workbench.Workspace;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

/// <summary>What is offered where the open folder is a project of the Fluxion engine.</summary>
public sealed partial class Workbench
{
    private const string EditorSetting = "fluxion.editor", ProgramFolders = "PATH";
    /// <summary>The folder of the engine's project, or null where none is open.</summary>
    private string? _fluxionProject;
    private (string? Path, string? Scene) _sceneOfTarget;

    private void AddFluxionCommands()
    {
        _commands.Add("fluxion.openEditor", () => OpenFluxionEditor(null), isShown: () => _fluxionProject is not null);
        _commands.Add("fluxion.openScene", () => OpenFluxionEditor(TargetScene), isShown: () => TargetScene is not null);
    }

    /// <summary>The scene that a command works on. Its name is only made once for each file.</summary>
    private string? TargetScene
    {
        get
        {
            if (_fluxionProject is not { } project || TargetPath is not { } path) return null;
            if (_sceneOfTarget.Path != path) _sceneOfTarget = (path, FluxionProject.SceneIn(project, path));
            return _sceneOfTarget.Scene;
        }
    }

    private void FindFluxionProject()
    {
        var root = _tree!.Root.Path;
        InBackground(() => FluxionProject.Around(root), found =>
        {
            if (_tree?.Root.Path == root) (_fluxionProject, _sceneOfTarget) = (found, default);
        });
    }

    private void OpenFluxionEditor(string? scene)
    {
        var (project, chosen) = (_fluxionProject!, _settings.Text(EditorSetting));
        InBackground(() =>
        {
            // A second one would be in the way of the first.
            if (FluxionProject.IsOpenInEditor(project)) return (IsOpen: true, Editor: null);
            var editor = FluxionProject.FindEditor(chosen, _layout.FluxionEditors, Environment.GetEnvironmentVariable(ProgramFolders) ?? string.Empty);
            if (editor is not null) FluxionProject.OpenEditor(editor, project, scene);
            return (IsOpen: false, Editor: editor);
        }, found =>
        {
            if (found.IsOpen) Notify(Tones.Warning, "note.openInFluxionEditor", WorkspaceTree.NameOf(project));
            else if (found.Editor is null) Notify(Tones.Bad, "note.noFluxionEditor");
            else Log("note.fluxionEditor", scene ?? project);
        });
    }
}
