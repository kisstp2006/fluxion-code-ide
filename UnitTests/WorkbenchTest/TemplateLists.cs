// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text;
using Fluxion.Code.Tooling.Client;

/// <summary>What is read from the SDK's list of templates.</summary>
internal static class TemplateLists
{
    public static void Read()
    {
        var templates = TemplateList.Read(Encoding.UTF8.GetBytes($$"""
            { "Version": "1.0", "TemplateInfo": [
              {{Entry("Console App", "console", "Common.Console", "C#", "project", "net10.0", 100, """{ "Name": "Aot", "DataType": "bool", "DefaultValue": "false", "DisplayName": "_Native", "Description": "Ahead of time." }""")}},
              {{Entry("Console App", "console", "Common.Console", "C#", "project", "net11.0", 110, """{ "Name": "Aot", "DataType": "bool", "DefaultValue": "false", "DisplayName": "Native" }, { "Name": "Kind", "DataType": "choice", "DefaultValue": "a", "Choices": { "a": { "Description": "The first." }, "b": { "DisplayName": "Second" } } }, { "Name": "Secret", "DataType": "text" }""")}},
              {{Entry("Console App", "console", "Common.Console", "F#", "project", "net11.0", 110, "")}},
              {{Entry("Class", "class", "Common.Class", "C#", "item", "net11.0", 110, "")}},
              {{Entry("Another", "another", "Common.Another", "C#", "project", null, 1, "")}}
            ] }
            """));
        Equal("another, console", string.Join(", ", templates.Select(template => template.ShortName)));
        var console = templates[1];
        Equal("Console App by Somebody: About it. [Common/Console]", $"{console.Name} by {console.Author}: {console.About} [{string.Join('/', console.Classes)}]");
        Equal("net11.0, net10.0", string.Join(", ", console.Frameworks));
        // Each framework has its own options. One that is hidden is not told, nor is what is asked for anyway.
        Equal("Native: --native Toggle false ()", Said(console, "net10.0"));
        Equal("Native: --native Toggle false (), Kind: --Kind Choice a (a a, b Second)", Said(console, "net11.0"));
        Equal(0, templates[0].Frameworks.Length);
        Equal(string.Empty, Said(templates[0], null));

        Equal("new console --language C# --name App --output C:\\Shop\\App --framework net11.0 --no-restore --native true --Kind b",
            string.Join(' ', DotnetTemplates.ArgumentsOf(new NewProject(console, "App", @"C:\Shop\App", "net11.0", new() { ["--native"] = "true", ["--Kind"] = "b" }))));
        // What is as it is anyway need not be said.
        Equal("new console --language C# --name App --output C:\\Shop\\App --framework net11.0 --no-restore",
            string.Join(' ', DotnetTemplates.ArgumentsOf(new NewProject(console, "App", @"C:\Shop\App", "net11.0", new() { ["--native"] = "false" }))));

        static string Said(ProjectTemplate template, string? framework) => string.Join(", ", template.OptionsFor(framework).Select(option =>
            $"{option.Name}: {option.Argument} {option.Kind} {option.Default} ({string.Join(", ", option.Choices.Select(choice => $"{choice.Value} {choice.Name}"))})"));
    }

    public static void Central()
    {
        const string project = "<Project>\n  <ItemGroup>\n    <PackageReference Include=\"First\" Version=\"1.0.0\" />\n    <PackageReference Include=\"Second\" Version=\"2.0.0\" />\n    <PackageReference Include=\"Third\" />\n  </ItemGroup>\n</Project>\n";
        const string versions = "<Project>\n  <ItemGroup>\n    <PackageVersion Include=\"first\" Version=\"1.5.0\" />\n  </ItemGroup>\n</Project>\n";
        var (own, central) = (new ProjectText(project), new ProjectText(versions));
        CentralVersions.Move(own, central);
        Equal(project.Replace(" Version=\"1.0.0\"", "").Replace(" Version=\"2.0.0\"", ""), own.Text);
        // The version that the others have already is this one's too.
        Equal(versions.Replace("\"1.5.0\" />\n", "\"1.5.0\" />\n    <PackageVersion Include=\"Second\" Version=\"2.0.0\" />\n"), central.Text);
    }

    private static string Entry(string name, string shortName, string group, string language, string type, string? framework, int precedence, string more)
    {
        const string host = """{\"symbolInfo\":{\"Aot\":{\"longName\":\"native\"},\"Secret\":{\"isHidden\":\"true\"},\"skipRestore\":{\"longName\":\"no-restore\"}}}""";
        List<string> parameters = ["""{ "Name": "name", "DataType": "string", "IsName": true }""", """{ "Name": "language", "DataType": "choice", "Choices": {} }""", """{ "Name": "type", "DataType": "choice", "Choices": {} }"""];
        if (framework is not null)
            parameters.AddRange(["""{ "Name": "Framework", "DataType": "choice", "Choices": { "?": {} } }""".Replace("?", framework), """{ "Name": "skipRestore", "DataType": "bool", "DefaultValue": "false" }"""]);
        if (more.Length > 0) parameters.Add(more);
        return $$"""
            { "Name": "{{name}}", "ShortNameList": ["{{shortName}}"], "Author": "Somebody", "Description": "About it.", "Classifications": ["Common", "Console"],
              "GroupIdentity": "{{group}}", "Identity": "{{group}}.{{language}}.{{framework}}", "Precedence": {{precedence}}, "TagsCollection": { "language": "{{language}}", "type": "{{type}}" },
              "HostData": "{{host}}", "Parameters": [ {{string.Join(", ", parameters)}} ] }
            """;
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new InvalidOperationException($"Expected\n{expected}\nbut got\n{actual}");
    }
}
