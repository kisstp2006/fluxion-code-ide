// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Globalization;
using System.Text;
using Fluxion.Code.EditorCore.Languages;
using Fluxion.Code.Tooling.Contracts;
using Fluxion.Code.Workbench.Configuration;
using Fluxion.Code.Workbench.Workspace;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

/// <summary>New files made of templates, and scratch files, which belong to no project and keep themselves.</summary>
public sealed partial class Workbench
{
    private const string ScratchFolder = "Scratches", ScratchName = "scratch-";
    /// <summary>How far into a scratch file its first words are looked for, and how much of them is shown.</summary>
    private const int LinesToRead = 20, LettersToShow = 80;

    private void AddTemplateCommands()
    {
        var hasFolder = () => _data.UserDirectory is not null;
        _commands.Add("project.newItem", PickItem, () => _tree is not null);
        _commands.Add("template.save", SaveAsTemplate, () => hasFolder() && ActiveTab is { Document.IsReadOnly: false });
        _commands.Add("template.edit", PickTemplateToEdit, hasFolder);
        _commands.Add("scratch.new", PickScratchLanguage, hasFolder);
        _commands.Add("scratch.open", PickScratch, hasFolder);
        _commands.Add("scratch.delete", DeleteTarget, () => TargetPath is { } path && IsScratch(path));
    }

    /// <summary>What a template is called: a given one by its words, a person's own by its file.</summary>
    private string NameOf(ItemTemplate item) => item.IsOwn ? Path.GetFileNameWithoutExtension(item.Text) : Word($"item.{item.Id}");

    private void PickItem()
    {
        var path = TargetPath;
        var project = OwnerOf(path);
        var folder = project is null ? TargetFolder! : Directory.Exists(path) ? path : Path.GetDirectoryName(path)!;
        var given = _data.Projects.Items.Where(item => item.Needs is null || project is not null && project.Packages.Any(package => item.Needs.Contains(package.Name, StringComparer.OrdinalIgnoreCase)));
        InBackground(_data.OwnTemplates, own => PickFrom("quick.items", [.. given, .. own], item => (NameOf(item), item.IsOwn ? Path.GetExtension(item.Text) : string.Empty), static _ => false, item =>
        {
            var ending = Path.GetExtension(item.Text);
            AskForText(NameOf(item), _locale.Format("dialog.nameHint", folder), item.Name, "dialog.create", name => CheckName(folder, FileOf(name), string.Empty), name => AddItem(item, Path.Combine(folder, FileOf(name))));

            string FileOf(string name) => name.Trim() is var trimmed && trimmed.EndsWith(ending, StringComparison.OrdinalIgnoreCase) ? trimmed : trimmed + ending;
        }));
    }

    private void AddItem(ItemTemplate item, string path)
    {
        // Where there is no project the folder that is open stands for one.
        var (root, home) = OwnerOf(path) is { } project ? (project.Namespace.Length > 0 ? project.Namespace : ProjectPlans.NameOf(project.Name), Path.GetDirectoryName(project.Path)!)
            : (ProjectPlans.NameOf(_tree!.Root.Name), _tree.Root.Path);
        var values = new Dictionary<string, string>
        {
            [ProjectPlans.NameValue] = ProjectPlans.NameOf(Path.GetFileNameWithoutExtension(path)),
            [ProjectPlans.NamespaceValue] = ProjectPlans.NamespaceOf(root, home, Path.GetDirectoryName(path)!),
        };
        InBackground(() =>
        {
            const string Caret = "$caret$";
            var text = ProjectPlans.Fill(_data.Template(item.Text), values);
            var before = text.AsSpan(0, Math.Max(0, text.IndexOf(Caret, StringComparison.Ordinal)));
            ClosedFiles.Make(path, text.Replace(Caret, string.Empty, StringComparison.Ordinal));
            return new SourceLocation(path, before.Count('\n') + 1, before.Length - before.LastIndexOf('\n'));
        }, place =>
        {
            _filesAreFresh = false;
            MoveInTree(null, path);
            if (_watcher is null) RefreshProjects();
            if (_tree?.Find(Path.GetDirectoryName(path)!) is { IsLoaded: true } folder) LoadFolder(folder);
            NavigateTo(place);
        }, error => Notify(Tones.Bad, "note.failed", error.Message));
    }

    private void SaveAsTemplate()
    {
        var document = ActiveTab!.Document;
        var (text, name, ending) = (document.Text, Path.GetFileNameWithoutExtension(document.Path), Path.GetExtension(document.Path));
        var folder = _data.UserFile(WorkbenchData.TemplateFolder)!;
        AskForText(Word("template.save"), Word("template.saveHint"), name, "dialog.save", typed => CheckName(folder, typed.Trim() + ending, string.Empty), typed => InBackground(() =>
        {
            ClosedFiles.Make(Path.Combine(folder, typed + ending), ProjectPlans.AsTemplate(text, name));
            return typed;
        }, kept => Notify(Tones.Good, "note.templateKept", kept)));
    }

    /// <summary>Opens a template to be changed. Of a given one the person gets a copy, which goes before it from then on.</summary>
    private void PickTemplateToEdit() => InBackground(_data.OwnTemplates, own =>
        PickFrom("quick.templates", [.. own, .. _data.Projects.Items], item => (NameOf(item), item.Text), static _ => false, item => InBackground(() =>
        {
            var path = _data.UserFile(Path.Combine(WorkbenchData.TemplateFolder, item.Text))!;
            if (!File.Exists(path)) ClosedFiles.Make(path, _data.Template(item.Text));
            return path;
        }, path => RequestDocumentOpen(path))));

    // ---- Scratch files

    private bool IsScratch(string path) => _data.UserFile(ScratchFolder) is { } folder && IsWithin(path, folder);

    /// <summary>Asks for a language, that of the open file first, and opens an empty file with its colors.</summary>
    private void PickScratchLanguage()
    {
        var active = ActiveTab?.Language;
        PickFrom("quick.languages", _data.Languages.Where(static language => language.Extensions.Length > 0).OrderBy(language => language != active),
            static language => (language.Name, language.Extensions[0]), static _ => false, MakeScratch);
    }

    private void MakeScratch(LanguageDefinition language)
    {
        var folder = _data.UserFile(ScratchFolder)!;
        InBackground(() =>
        {
            Directory.CreateDirectory(folder);
            var taken = Directory.GetFiles(folder).Select(Path.GetFileNameWithoutExtension).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var number = 1;
            while (taken.Contains(NumberedName(number))) number++;
            var path = Path.Combine(folder, NumberedName(number) + language.Extensions[0]);
            ClosedFiles.Make(path, string.Empty);
            return path;
        }, path => RequestDocumentOpen(path));

        static string NumberedName(int number) => ScratchName + number.ToString(CultureInfo.InvariantCulture);
    }

    private void PickScratch()
    {
        var folder = _data.UserFile(ScratchFolder)!;
        InBackground(() => !Directory.Exists(folder) ? [] : new DirectoryInfo(folder).GetFiles().OrderByDescending(static file => file.LastWriteTimeUtc)
            .Select(static file => (file.FullName, file.Name, Beginning: BeginningOf(file.FullName))).ToArray(), files =>
        {
            if (files.Length == 0) Notify(Tones.Plain, "note.noScratches");
            else PickFrom("quick.scratches", files, static file => (file.Name, file.Beginning), static _ => false, file => RequestDocumentOpen(file.FullName));
        });

        // What is in it tells more than its name does.
        static string BeginningOf(string path) => File.ReadLines(path, Encoding.UTF8).Take(LinesToRead).Select(static line => line.Trim()).FirstOrDefault(static line => line.Length > 0) is { } line
            ? line[..Math.Min(line.Length, LettersToShow)] : string.Empty;
    }
}
