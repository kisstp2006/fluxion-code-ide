// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.Tooling.Client;
using Fluxion.Code.Tooling.Contracts;

/// <summary>What changes code: references, names, layout and fixes over a solution of two projects.</summary>
internal static class Refactoring
{
    private const string Library = "namespace Example;\r\n\r\npublic static class Counter\r\n{\r\n    public static string Read() => \"hello\";\r\n    public static string Name() => Read();\r\n}\r\n";
    private const string App = "using Example;\n\nSystem.Console.WriteLine(Counter.Read());\n";
    private const string Untidy = "class Untidy\r\n{\r\n        int first=1;\r\n  int   Sum( int a ,int b ){return a+b+first ;}\r\n}\r\n";
    private const string Broken = "class Broken\n{\n    List<int> numbers = new();\n    int Sum(int a, int b)\n    {\n        return a + b * 2 + numbers.Count;\n    }\n}\n";

    public static async Task CheckAsync(string hostPath, DirectoryInfo root, CancellationToken stop)
    {
        var library = root.CreateSubdirectory("Library").FullName;
        var app = root.CreateSubdirectory("App").FullName;
        var solution = Path.Combine(root.FullName, "Example.slnx");
        var counter = Write(library, "Counter.cs", Library);
        var untidy = Write(library, "Untidy.cs", Untidy);
        var broken = Write(library, "Broken.cs", Broken);
        var program = Write(app, "Program.cs", App);
        Write(root.FullName, ".editorconfig", "root = true\n[*.cs]\nindent_style = space\nindent_size = 2\n");
        Write(library, "Library.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");
        Write(app, "App.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework><OutputType>Exe</OutputType></PropertyGroup>
              <ItemGroup><ProjectReference Include="../Library/Library.csproj" /></ItemGroup>
            </Project>
            """);
        Write(root.FullName, "Example.slnx", "<Solution><Project Path=\"Library/Library.csproj\" /><Project Path=\"App/App.csproj\" /></Solution>");
        await using var host = new LanguageHost(hostPath, root.FullName, Console.Error.WriteLine);

        var used = App.IndexOf("Read", StringComparison.Ordinal);
        var references = (await Ask(LanguageOperation.References, program, used)).References;
        Check(references.Length == 3 && references.Count(item => item.IsDefinition) == 1 && references[0].Location.Path == program &&
            references[0].Line == "System.Console.WriteLine(Counter.Read());" && references[0].Length == "Read".Length, $"The references are not all of them: {string.Join(", ", references.AsEnumerable())}.");
        Console.WriteLine("PASS references over projects");

        // One of the files is open and has unsaved text before the name.
        var unsaved = new DocumentSnapshot(program, 1, "// Not saved.\n" + App);
        var renamed = await Ask(LanguageOperation.Rename, program, used + unsaved.Text.Length - App.Length, request => request with { Name = "ReadAll", Documents = [unsaved] });
        Check(renamed is { Changes.Length: 2, NewErrors: 0 }, $"The name was changed in {renamed.Changes.Length} files with {renamed.NewErrors} new errors.");
        Check(Apply(renamed, program, unsaved.Text) == unsaved.Text.Replace("Read", "ReadAll", StringComparison.Ordinal), "The caller was not renamed.");
        Check(Apply(renamed, counter, Plain(Library)) == Plain(Library).Replace("Read", "ReadAll", StringComparison.Ordinal), "The definition was not renamed.");
        var clash = await Ask(LanguageOperation.Rename, program, used, request => request with { Name = "Name" });
        Check(clash.NewErrors > 0, "A name that is taken was called harmless.");
        var refused = await host.RequestAsync(Asked(LanguageOperation.Rename, program, used) with { Name = "not a name" }, stop);
        Check(refused.Error is not null, "Something that is no name was taken for one.");
        Check(File.ReadAllText(counter) == Library, "The service wrote a file by itself.");
        Console.WriteLine("PASS rename over projects, unsaved text and clashes");

        var tidy = await Ask(LanguageOperation.Format, untidy, 0);
        Check(Apply(tidy, untidy, Plain(Untidy)) == "class Untidy\n{\n  int first = 1;\n  int Sum(int a, int b) { return a + b + first; }\n}\n",
            $"The file was laid out as '{Apply(tidy, untidy, Plain(Untidy))}'.");
        var line = Plain(Untidy).IndexOf("        int first", StringComparison.Ordinal);
        var part = await Ask(LanguageOperation.Format, untidy, line, request => request with { Length = "        int first=1;".Length });
        Check(Apply(part, untidy, Plain(Untidy)) is { } partly && partly.Contains("  int first = 1;", StringComparison.Ordinal) && partly.Contains("int   Sum(", StringComparison.Ordinal),
            "Only the selection should have been laid out.");
        Check((await Ask(LanguageOperation.Format, broken, 0)).Changes is [{ Before: not null }], "Two spaces were not taken from .editorconfig.");
        Console.WriteLine("PASS format of a file and of a selection by .editorconfig");

        var fixes = await Ask(LanguageOperation.Fixes, broken, Broken.IndexOf("List", StringComparison.Ordinal));
        var import = Array.FindIndex(fixes.Fixes, title => title.Contains("using System.Collections.Generic;", StringComparison.Ordinal));
        Check(import == 0, $"The missing namespace is not the first of the fixes: {string.Join(", ", fixes.Fixes)}.");
        var made = await Pick(fixes, import);
        Check(Apply(made, broken, Broken).StartsWith("using System.Collections.Generic;", StringComparison.Ordinal), "The fix did not import the namespace.");
        const string Term = "a + b * 2";
        fixes = await Ask(LanguageOperation.Fixes, broken, Broken.IndexOf(Term, StringComparison.Ordinal), request => request with { Length = Term.Length });
        var extract = Array.FindIndex(fixes.Fixes, title => title.Contains("method", StringComparison.OrdinalIgnoreCase));
        Check(extract >= 0, $"A method cannot be made of the selection: {string.Join(", ", fixes.Fixes)}.");
        Check(Apply(await Pick(fixes, extract), broken, Broken).Contains("NewMethod(", StringComparison.Ordinal), "The refactoring made no method.");
        Check((await Pick(new LanguageReply(ToolingProtocol.Version, 0), 0)).Changes.Length == 0, "A list that is long gone was picked from.");
        Console.WriteLine("PASS fixes and refactorings");

        Task<LanguageReply> Pick(LanguageReply list, int item) => Ask(LanguageOperation.Fix, broken, 0, request => request with { Subject = list.Id, Item = item });

        LanguageRequest Asked(LanguageOperation operation, string path, int position) => new(ToolingProtocol.Version, 0, operation, solution, "Debug", null, path, position, []);

        async Task<LanguageReply> Ask(LanguageOperation operation, string path, int position, Func<LanguageRequest, LanguageRequest>? change = null)
        {
            var reply = await host.RequestAsync(change is null ? Asked(operation, path, position) : change(Asked(operation, path, position)), stop);
            return reply.Error is { } error ? throw new InvalidOperationException($"{operation}: {error}") : reply;
        }
    }

    internal static string Apply(LanguageReply reply, string path, string text)
    {
        var change = reply.Changes.Single(file => file.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
        Check(change.Before == FileChange.Fingerprint(text), $"The edits of {Path.GetFileName(path)} are for another text.");
        return change.Edits.OrderByDescending(edit => edit.Start).Aggregate(text, (made, edit) => made.Remove(edit.Start, edit.Length).Insert(edit.Start, edit.Text));
    }

    private static string Plain(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

    private static string Write(string folder, string name, string text)
    {
        var path = Path.Combine(folder, name);
        File.WriteAllText(path, text);
        return path;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
