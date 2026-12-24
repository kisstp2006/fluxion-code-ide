// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text.Json;
using Fluxion.Code.Tooling.Client;
using Fluxion.Code.Tooling.Contracts;
using Fluxion.Code.Workbench.Configuration;
using Fluxion.Code.Workbench.Workspace;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

/// <summary>The pages that make solutions and projects.</summary>
public sealed partial class Workbench
{
    private const string NewSolutionPage = "newSolution", NewProjectPage = "newProject";
    private const string NameRow = "name", FolderRow = "folder", OwnFolderRow = "ownFolder", FormatRow = "format", RepositoryRow = "repository", TargetRow = "target",
        SolutionNameRow = "solutionName", SolutionFolderRow = "solutionFolder", FrameworkRow = "framework", OpenTarget = "open", TemplateGroup = "template";
    private const string NewFormat = "slnx";
    private static readonly string[] MainFiles = ["Program.cs", "App.axaml.cs", "MauiProgram.cs", "Worker.cs", "Class1.cs"];
    private ProjectTemplate[] _templates = [];
    private ProjectTemplate? _template;

    private void AddNewProjectCommands()
    {
        _commands.Add("file.newSolution", ShowNewSolution);
        _commands.Add("file.newProject", () => ShowNewProject(string.Empty), () => _options.Tooling is not null);
        _commands.Add("solution.newProject", () => ShowNewProject(TargetSolutionFolder), () => _options.Tooling is not null && HasSolution);
        // Where a package is still to be picked, the first one is.
        _commands.Add("page.accept", () => { if (IsPickingPackage) StepPackage(1); else AcceptPage(); }, () => FrontPage is { CanAccept: true } || IsPickingPackage);
    }

    /// <summary>Where somebody's projects are most likely to be: beside the last one.</summary>
    private string UsualPlace => _session.RecentWorkspaces.FirstOrDefault() is { } last && Path.GetDirectoryName(ProjectTarget.IsSupported(last) ? Path.GetDirectoryName(last) : last) is { } beside
        ? beside : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "source", "repos");

    // ---- A new solution

    private void ShowNewSolution()
    {
        if (PageOf(NewSolutionPage) is not { } page)
        {
            var form = new Form(_data.Projects.NewSolution);
            form.Suggest(FolderRow, UsualPlace);
            page = new Page(NewSolutionPage, "solution", NewSolutionPage, form)
            {
                Definitions = _data.Projects.NewSolution, Group = _data.Projects.NewSolution[0].Group, Answer = new PageAnswer("newSolution.create", () => CreateSolution(form)),
            };
            form.Changed += _ => CheckNewSolution(form);
        }

        ShowPage(page);
        CheckNewSolution((Form)page.Values);
    }

    private static string SolutionFileOf(Form form)
    {
        var name = form.Text(NameRow).Trim();
        return Path.GetFullPath(Path.Combine(form.Text(FolderRow).Trim(), form.IsOn(OwnFolderRow) ? name : string.Empty, $"{name}.{form.Text(FormatRow)}"));
    }

    private void CheckNewSolution(Form form)
    {
        if (PageOf(NewSolutionPage) is { } page) CheckPlace(page, form, () => SolutionFileOf(form) is var file ? [file, .. FilesOf(form).Select(extra => Path.Combine(Path.GetDirectoryName(file)!, extra.Name))] : []);
    }

    private IEnumerable<(string Id, string Name)> FilesOf(Form form) => _data.Projects.SolutionFiles.Where(file => form.IsOn(file.Key)).Select(static file => (file.Key, file.Value));

    /// <summary>Tells why a page cannot be accepted: its name, its folder, or what is there already.</summary>
    /// <param name="made">What it would make, the first being what to tell of.</param>
    private void CheckPlace(Page page, Form form, Func<string[]> made, params ReadOnlySpan<string> names)
    {
        var turn = ++page.Turn;
        page.Problem = IsBadName(form.Text(NameRow)) ? Word("dialog.badName") : Path.IsPathFullyQualified(form.Text(FolderRow).Trim()) ? null : Word("dialog.noFolder");
        foreach (var name in names)
            if (page.Problem is null && IsBadName(name)) page.Problem = Word("dialog.badName");
        page.Note = string.Empty;
        if (page.Problem is not null) return;
        var paths = made();
        page.Note = _locale.Format("page.makes", paths[0]);
        InBackground(() => Array.Find(paths, static path => File.Exists(path) || Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any()), taken =>
        {
            if (turn == page.Turn && taken is not null) page.Problem = _locale.Format("page.taken", taken);
        });
    }

    private static bool IsBadName(string name) => name.Trim() is var trimmed && (trimmed.Length == 0 || trimmed.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || trimmed.EndsWith('.'));

    private void CreateSolution(Form form)
    {
        var (page, file, extras) = (PageOf(NewSolutionPage)!, SolutionFileOf(form), FilesOf(form).ToArray());
        var (name, hasRepository) = (form.Text(NameRow).Trim(), form.IsOn(RepositoryRow));
        AskToSave(Unsaved, () => Work(page, async stop =>
        {
            var values = new Dictionary<string, string> { ["name"] = name };
            (string, string)[] texts = [(Path.GetFileName(file), _data.Template($"Solution{Path.GetExtension(file)}")), .. extras.Select(extra => (extra.Name, _data.Template($"{extra.Id}.txt")))];
            if (texts.Any(static text => text.Item2.Contains("$sdk$", StringComparison.Ordinal)))
                values["sdk"] = (await DotnetToolchain.ResolveAsync(Path.GetPathRoot(file)!, stop).ConfigureAwait(false)).Version;
            ClosedFiles.MakeAll(ProjectPlans.NewSolution(file, texts, values));
            if (hasRepository) GitRepository.Create(Path.GetDirectoryName(file)!, stop);
            return file;
        }, made =>
        {
            ClosePage(page);
            RequestOpen(made);
            Notify(Tones.Good, "newSolution.made", name);
            // One without projects is of no use yet.
            if (_options.Tooling is not null) ShowNewProject(string.Empty);
        }));
    }

    /// <summary>Does what a page was accepted for away from the window's thread. The page waits meanwhile, and stays where it fails.</summary>
    private void Work<T>(Page page, Func<CancellationToken, Task<T>> work, Action<T> done)
    {
        var activity = Word("status.creating");
        BeginActivity(activity);
        page.IsBusy = true;
        var stop = _stop.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                var result = await work(stop).ConfigureAwait(false);
                Post(() => End(() => done(result)));
            }
            catch (Exception error)
            {
                Post(() => End(() => Notify(Tones.Bad, "note.failed", error.Message)));
            }
        }, CancellationToken.None);

        void End(Action then)
        {
            EndActivity(activity);
            page.IsBusy = false;
            then();
        }
    }

    // ---- A new project

    /// <summary>Whether there is a solution to change. A filter of one is not.</summary>
    private bool HasSolution => _workspaceProject is { } path && ProjectTarget.IsWholeSolution(path);

    private void ShowNewProject(string solutionFolder)
    {
        if (PageOf(NewProjectPage) is not { } page)
        {
            var form = new Form(_data.Projects.NewProject);
            page = new Page(NewProjectPage, "project", NewProjectPage, form)
            {
                Group = _data.Projects.NewProject[0].Group, Answer = new PageAnswer("newProject.create", () => CreateProject(form)), Side = DrawTemplates, IsOfWorkspace = true,
            };
            form.Changed += id =>
            {
                if (id is TargetRow or FrameworkRow) PutProjectRows();
                CheckNewProject();
            };
            form.Suggest(FolderRow, HasSolution ? Path.GetDirectoryName(_workspaceProject)! : UsualPlace);
            form.Suggest(TargetRow, HasSolution ? OpenTarget : "new");
        }

        if (HasSolution) ((Form)page.Values).Set(SolutionFolderRow, solutionFolder);
        ShowPage(page);
        PutProjectRows();
        if (_templates.Length > 0)
        {
            PickTemplate(_template ?? _templates[0]);
            return;
        }

        var root = _tree?.Root.Path ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Work(page, async stop => await DotnetTemplates.ListAsync(await DotnetToolchain.ResolveAsync(root, stop).ConfigureAwait(false), stop).ConfigureAwait(false), templates =>
        {
            _templates = [.. templates.OrderBy(template => Array.IndexOf(_data.Projects.UsualTemplates, template.ShortName) is >= 0 and var place ? place : int.MaxValue)];
            if (templates.Length > 0) PickTemplate(_templates[0]);
        });
    }

    private void PickTemplate(ProjectTemplate template)
    {
        if (PageOf(NewProjectPage) is not { Values: Form form } page) return;
        if (IsInFront(page)) ReadPage(page);
        // What was chosen for another template is not an answer to this one's questions.
        if (_template != template)
            foreach (var option in page.Definitions.Where(static definition => definition.Group == TemplateGroup)) form.Reset(option.Id);
        _template = template;
        form.Suggest(FrameworkRow, template.Frameworks.FirstOrDefault() ?? string.Empty);
        if (!template.Frameworks.Contains(form.Text(FrameworkRow))) form.Reset(FrameworkRow);
        form.Suggest(NameRow, template.DefaultName);
        PutProjectRows();
        SuggestName(page, form, template);
        CheckNewProject();
    }

    internal string? NewProjectName => PageOf(NewProjectPage) is { Values: Form form } ? form.Text(NameRow) : null;

    /// <summary>A project's usual name gets the first number that is free.</summary>
    private void SuggestName(Page page, Form form, ProjectTemplate template)
    {
        if (!form.IsDefault(NameRow)) return;
        var (folder, stem) = (form.Text(FolderRow).Trim(), template.DefaultName.TrimEnd([.. "0123456789"]));
        InBackground(() => Enumerable.Range(1, int.MaxValue).Select(number => $"{stem}{number}").First(name => !Path.Exists(Path.Combine(folder, name))), free =>
        {
            if (_template == template) SuggestValues(page, form, [(NameRow, free)], CheckNewProject);
        });
    }

    /// <summary>Shows the rows that make a difference to what is chosen now.</summary>
    private void PutProjectRows()
    {
        if (PageOf(NewProjectPage) is not { Values: Form form } page) return;
        var isOpen = form.Text(TargetRow) == OpenTarget;
        string[] folders = [string.Empty, .. (_solution?.Folders ?? []).Select(static folder => folder.Path)];
        var frameworks = _template?.Frameworks ?? [];
        var rows = _data.Projects.NewProject.Where(row => row.Id switch
        {
            TargetRow => HasSolution,
            SolutionNameRow => !isOpen,
            SolutionFolderRow => isOpen && folders.Length > 1,
            FrameworkRow => frameworks.Length > 0,
            _ => true,
        }).Select(row => row.Id switch
        {
            SolutionFolderRow => row with { Options = folders, OptionNames = [Word("newProject.noFolder"), .. folders.Skip(1)] },
            FrameworkRow => row with { Options = frameworks },
            _ => row,
        });
        var options = _template?.OptionsFor(form.Text(FrameworkRow)) ?? [];
        foreach (var option in options) form.Suggest(option.Argument, option.Default);
        page.Definitions = [.. rows, .. options.Select(RowOf)];
        RenewFields(page);
        FillFields(page);
    }

    private static SettingDefinition RowOf(TemplateOption option) => new()
    {
        Id = option.Argument, Group = TemplateGroup, Name = option.Name, About = option.About, Default = JsonSerializer.SerializeToElement(option.Default, DataJson.Default.String),
        Kind = option.Kind switch { TemplateOptionKind.Toggle => SettingKind.Toggle, TemplateOptionKind.Choice => SettingKind.Choice, _ => SettingKind.Text },
        Options = [.. option.Choices.Select(static choice => choice.Value)], OptionNames = [.. option.Choices.Select(static choice => choice.Name)],
    };

    private string NewProjectFolder(Form form) => Path.GetFullPath(Path.Combine(form.Text(FolderRow).Trim(), form.Text(TargetRow) == OpenTarget ? string.Empty : SolutionNameOf(form), form.Text(NameRow).Trim()));

    private static string SolutionNameOf(Form form) => form.Text(SolutionNameRow).Trim() is { Length: > 0 } name ? name : form.Text(NameRow).Trim();

    private void CheckNewProject()
    {
        if (PageOf(NewProjectPage) is not { Values: Form form } page) return;
        CheckPlace(page, form, () => form.Text(TargetRow) == OpenTarget ? [NewProjectFolder(form)] : [NewProjectFolder(form), $"{Path.GetDirectoryName(NewProjectFolder(form))}{Path.DirectorySeparatorChar}{SolutionNameOf(form)}.{NewFormat}"], SolutionNameOf(form));
        if (_template is null) page.Problem ??= Word("newProject.noTemplate");
    }

    private void CreateProject(Form form)
    {
        var (page, template) = (PageOf(NewProjectPage)!, _template!);
        var folder = NewProjectFolder(form);
        var project = new NewProject(template, form.Text(NameRow).Trim(), folder, form.Text(FrameworkRow), new Dictionary<string, string>(form.Own));
        if (form.Text(TargetRow) != OpenTarget)
        {
            var file = Path.Combine(Path.GetDirectoryName(folder)!, $"{SolutionNameOf(form)}.{NewFormat}");
            AskToSave(Unsaved, () => Work(page, async stop =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(folder)!);
                var made = await DotnetTemplates.CreateAsync(await DotnetToolchain.ResolveAsync(Path.GetDirectoryName(folder)!, stop).ConfigureAwait(false), project, stop).ConfigureAwait(false);
                ClosedFiles.MakeAll([FileChange.Made(file, ProjectPlans.SolutionOf(file, made))]);
                return made;
            }, made =>
            {
                ClosePage(page);
                RequestOpen(file);
                ReadSolutionAgain(restores: true);
                OpenMainFile(made);
            }));
            return;
        }

        var (solutionFolder, open) = (form.Text(SolutionFolderRow), OpenTexts);
        WithSavedProjects(() => Work(page, async stop =>
        {
            var made = await DotnetTemplates.CreateAsync(await DotnetToolchain.ResolveAsync(_tree!.Root.Path, stop).ConfigureAwait(false), project, stop).ConfigureAwait(false);
            return (made, Changes: ProjectPlans.MoveVersions(made, open));
        }, result =>
        {
            ClosePage(page);
            ChangeSolution([.. result.made.Select(path => new SolutionChange(SolutionChangeKind.AddProject, path, solutionFolder))], result.Changes, restores: true, then: () => OpenMainFile(result.made));
        }));
    }

    /// <summary>Opens what is most likely worked on first in a new project.</summary>
    private void OpenMainFile(string[] projects)
    {
        if (projects.Length == 0) return;
        var folder = Path.GetDirectoryName(projects[0])!;
        InBackground(() => MainFiles.Select(name => Path.Combine(folder, name)).FirstOrDefault(File.Exists) ?? Directory.EnumerateFiles(folder, "*.cs").FirstOrDefault(), file =>
        {
            if (file is not null) RequestDocumentOpen(file);
        });
    }

    // ---- The list of templates

    private void DrawTemplates(Ui ui)
    {
        var page = PageOf(NewProjectPage)!;
        ui.Open(new Declaration { Width = Sizing.Fixed(_metrics.TemplateListWidth), Height = Sizing.Grow(), Direction = Direction.TopToBottom, Gap = ui.Sizes.Normal });
        ui.SearchField(_text[page.Search], _text[Word("newProject.search")], 0);
        ui.ScrollArea("template-list"u8, new ScrollAreaOptions { Look = Look.Max, Gap = ui.Sizes.Hair });
        var query = page.Query;
        foreach (var template in _templates)
        {
            if (query.Length > 0 && !template.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) && !template.ShortName.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !Array.Exists(template.Classes, name => name.Contains(query, StringComparison.OrdinalIgnoreCase))) continue;
            DrawTemplate(ui, template);
        }

        ui.Close();
        ui.Close();
    }

    private void DrawTemplate(Ui ui, ProjectTemplate template)
    {
        var id = _text.Id("template", template.ShortName);
        BeginRow(ui, id, template == _template, _metrics.QuickRowHeight);
        DrawIcon(ui, "project");
        SayFitting(ui, template.Name, ui.Ink((byte)(template == _template ? Inks.Text : Inks.DimText)));
        if (EndControl(ui, id, tip: template.About)) LaterPick(template);
    }

    private void LaterPick(ProjectTemplate template) => Later(() => PickTemplate(template));
}
