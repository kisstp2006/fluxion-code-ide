// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text.Json;
using Fluxion.Code.Tooling.Contracts;
using Fluxion.Code.Workbench.Configuration;
using Fluxion.Code.Workbench.Workspace;

/// <summary>What making and changing projects comes to, before anything is written.</summary>
internal static class ProjectPlanning
{
    private const string Root = @"C:\Shop";

    private static string At(string name) => $@"{Root}\{name}\{name}.csproj";

    public static void Circles()
    {
        ProjectInfo[] projects = [Refers("App", "Library", "Data"), Refers("Library", "Data"), Refers("Data"), Refers("Tests", "App")];
        Equal(null, Circle("Tests", "Data"));
        Equal(null, Circle("Data", "Unknown"));
        Equal("Data", Circle("Data", "Data"));
        Equal("Library > Data", Circle("Data", "Library"));
        // The shortest way round is the one to tell.
        Equal("Tests > App > Data", Circle("Data", "Tests"));

        string? Circle(string from, string to) => ProjectPlans.CircleOf(At(from), At(to), projects) is { } names ? string.Join(" > ", names) : null;
        static ProjectInfo Refers(string name, params string[] others) => new(name, At(name), "net10.0", false, [], [.. others.Select(At)]);
    }

    public static void Namespaces()
    {
        Equal("Shop.App", ProjectPlans.NamespaceOf("Shop.App", $@"{Root}\App", $@"{Root}\App"));
        Equal("Shop.App.Pages.Home_Page._2D", ProjectPlans.NamespaceOf("Shop.App", $@"{Root}\App", $@"{Root}\App\Pages\Home Page\2D"));
        Equal("Pages", ProjectPlans.NamespaceOf("", $@"{Root}\App", $@"{Root}\App\Pages"));
        // A folder from elsewhere has nothing to add.
        Equal("Shop.App", ProjectPlans.NamespaceOf("Shop.App", $@"{Root}\App", $@"{Root}\Other"));
    }

    public static void Templates()
    {
        Equal("using App;\n\nnamespace $namespace$;\n\nclass $name$ : IHome { $name$(HomePage page) { } }\n", ProjectPlans.AsTemplate("using App;\n\nnamespace Shop.App.Pages;\n\nclass Home : IHome { Home(HomePage page) { } }\n", "Home"));
        Equal("# Home page\n", ProjectPlans.AsTemplate("# Home page\n", string.Empty));
        // What is filled in again is what it was.
        Equal("namespace A.B\n{\n}", ProjectPlans.Fill(ProjectPlans.AsTemplate("namespace A.B\n{\n}", "x"), new Dictionary<string, string> { [ProjectPlans.NamespaceValue] = "A.B" }));
        var root = Directory.CreateTempSubdirectory("fluxion-code-templates-").FullName;
        try
        {
            var data = WorkbenchData.Load(userDirectory: root);
            Equal(0, data.OwnTemplates().Length);
            ClosedFiles.Make(Path.Combine(root, WorkbenchData.TemplateFolder, "View model.cs"), "own\n");
            ClosedFiles.Make(Path.Combine(root, WorkbenchData.TemplateFolder, "Class.cs"), "mine\n");
            // One that goes before a given template is no other one.
            Equal("View model|View model.cs", string.Join('|', data.OwnTemplates().Select(static item => $"{item.Name}|{item.Text}")));
            Equal("mine\nown\n", data.Template("Class.cs") + data.Template("View model.cs"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    public static void Renamed()
    {
        const string text = "<Project>\n  <ItemGroup>\n    <ProjectReference Include=\"..\\Library\\Library.csproj\" />\n    <ProjectReference Include=\"../Data/Data.csproj\" />\n  </ItemGroup>\n</Project>\n";
        var changes = ProjectPlans.Rename(At("Library"), $@"{Root}\Core\Core.csproj", [(At("App"), text), (At("Data"), "<Project />")]);
        Equal(1, changes.Length);
        Equal((At("App"), text.Replace(@"Library\Library", @"Core\Core")), (changes[0].Path, ClosedFiles.Apply(text, changes[0].Edits)));
        changes = ProjectPlans.Rename(At("Data"), $@"{Root}\Data\Store.csproj", [(At("App"), text)]);
        Equal(text.Replace("../Data/Data", "../Data/Store"), ClosedFiles.Apply(text, changes[0].Edits));
    }

    public static void NewSolutions()
    {
        var files = ProjectPlans.NewSolution($@"{Root}\Shop.slnx", [("Shop.slnx", "<Solution />\n"), ("global.json", "{ \"version\": \"$sdk$\" }\n"), ("read.me", "$name$ $$ $other$\n")], new Dictionary<string, string> { ["sdk"] = "11.0.101", ["name"] = "Shop" });
        Equal($"{Root}\\Shop.slnx=<Solution />|{Root}\\global.json={{ \"version\": \"11.0.101\" }}|{Root}\\read.me=Shop $$ $other$",
            string.Join('|', files.Select(file => $"{file.Path}={file.Edits[0].Text.TrimEnd('\n')}")));
        Equal(true, files.All(file => file.Before is null));
        Equal("<Solution>\n  <Project Path=\"App/App.csproj\" />\n  <Project Path=\"R&amp;D/R&amp;D.csproj\" />\n</Solution>\n", ProjectPlans.SolutionOf($@"{Root}\Shop.slnx", [At("App"), At("R&D")]));
        var folder = Directory.CreateTempSubdirectory("fluxion-code-plans-");
        try
        {
            var file = Path.Combine(folder.FullName, "One.txt");
            ClosedFiles.MakeAll([FileChange.Made(file, "one\n")]);
            // Where one is taken none is made.
            var isRefused = false;
            try { ClosedFiles.MakeAll([FileChange.Made(Path.Combine(folder.FullName, "Two.txt"), "two\n"), FileChange.Made(file, "other\n")]); }
            catch (IOException) { isRefused = true; }
            Equal((true, 1, "one"), (isRefused, folder.GetFiles().Length, File.ReadAllText(file).Trim()));
        }
        finally { folder.Delete(recursive: true); }
    }

    public static void Forms()
    {
        var form = new Form([Field("name", SettingKind.Text, "\"App\""), Field("git", SettingKind.Toggle, "true")]);
        var changed = new List<string>();
        form.Changed += changed.Add;
        Equal(("App", true, true), (form.Text("name"), form.IsOn("git"), form.IsDefault("name")));
        form.Set("name", "App");
        Equal(0, changed.Count);
        form.Set("name", "Shop");
        form.Set("git", false);
        Equal(("Shop", false, false), (form.Text("name"), form.IsOn("git"), form.IsDefault("name")));
        // What is written stays written, also where it is what would be anyway.
        form.Set("name", "App");
        Equal(("App", false), (form.Text("name"), form.IsDefault("name")));
        form.Suggest("name", "Other");
        Equal("App", form.Text("name"));
        form.Reset("name");
        Equal(("Other", true), (form.Text("name"), form.IsDefault("name")));
        Equal("name,git,name,name", string.Join(',', changed));

        static SettingDefinition Field(string id, SettingKind kind, string value) => new() { Id = id, Group = string.Empty, Kind = kind, Default = JsonDocument.Parse(value).RootElement };
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new InvalidOperationException($"Expected\n{expected}\nbut got\n{actual}");
    }
}
