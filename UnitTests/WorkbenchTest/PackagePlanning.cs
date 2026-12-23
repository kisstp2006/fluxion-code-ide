// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.Tooling.Contracts;
using Fluxion.Code.Workbench.Workspace;

/// <summary>What changing packages comes to in the files, and which versions are newer than which.</summary>
internal static class PackagePlanning
{
    private const string
        Library = "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n    <PackageReference Include=\"Json\" Version=\"1.0.0\" /> <!-- the old one -->\n  </ItemGroup>\n</Project>\n",
        Central = "<Project>\n  <PropertyGroup>\n    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>\n  </PropertyGroup>\n  <ItemGroup>\n    <PackageVersion Include=\"Json\" Version=\"1.0.0\" />\n  </ItemGroup>\n</Project>\n",
        User = "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n    <PackageReference Include=\"Json\" />\n  </ItemGroup>\n</Project>\n",
        Bare = "<Project Sdk=\"Microsoft.NET.Sdk\">\n</Project>\n";

    public static void InUse()
    {
        ProjectInfo[] projects = [Of("net10.0", new PackageInfo("Json", "1.0.0")), Of("net11.0", new PackageInfo("json", "1.0.0"), new PackageInfo("Xml", "2.0.0"))];
        ProjectPackages[] restored =
        [
            new("App.csproj", "net10.0", true, [new UsedPackage("Json", "1.0.0", "1.0.3"), new UsedPackage("Xml", null, "1.9.0"), new UsedPackage("Text", null, "4.0.0")]),
            new("App.csproj", "net11.0", true, [new UsedPackage("Json", "1.0.0", "1.0.3"), new UsedPackage("Xml", "1.5.0", "1.5.0"), new UsedPackage("Text", null, "4.0.0")]),
        ];
        // The project says another version of Xml now than when it was restored.
        Equal("Json 1.0.0 is 1.0.3, Xml 2.0.0 is , Text  is 4.0.0", string.Join(", ", PackagePlans.InUse(projects, restored).Select(static entry => $"{entry.Package.Name} {entry.Package.Asked} is {entry.Package.Version}")));
        Equal(0, PackagePlans.InUse([], restored).Count());
        // Not restored yet, it is still known where it comes from.
        Equal(true, PackagePlans.InUse([Of("net10.0", new PackageInfo("Assets", "1.0.0") { IsFromSdk = true })], []).Single().Package.IsFromSdk);

        static ProjectInfo Of(string framework, params PackageInfo[] packages) => new("App", "App.csproj", framework, false, [], []) { Packages = packages };
    }

    /// <summary>The bar is where the caret is.</summary>
    public static void Places()
    {
        Equal("Json name 'Json'", At("<PackageReference Include=\"Js|on\" Version=\"1.0\" />"));
        Equal("Json version '1.0'", At("<PackageReference Include=\"Json\" Version=\"1.0|\" />"));
        Equal("Json version ''", At("<PackageVersion Version=\"|\" Include=\"Json\" />", "Json"));
        Equal("Json version '2'", At("<PackageReference Update='Json' VersionOverride='2|'>"));
        // The rest of the line, and of the file, is still to be written.
        Equal("Js name 'Js'", At("<ItemGroup>\n  <PackageReference Include=\"Js|\n</ItemGroup>"));
        Equal("Json version '1.'", At("<PackageReference Include=\"Json\" Version=\"1.|"));
        Equal("none", At("<ProjectReference Include=\"Js|on\" />"));
        Equal("none", At("<PackageReference Include=\"Json\" PrivateAssets=\"a|ll\" />"));
        Equal("none", At("<PackageReference Include=\"Json\" /> |"));
        Equal("none", At("|"));

        static string At(string text, string? package = null)
        {
            var caret = text.IndexOf('|');
            text = text.Remove(caret, 1);
            return PackagePlace.At(text, caret) is not { } place ? "none" : $"{(place.Package.Length > 0 ? place.Package : package)} {(place.IsVersion ? "version" : "name")} '{text.Substring(place.Start, place.Length)}'";
        }
    }

    public static void AreMadeInTheFiles()
    {
        var files = new Dictionary<string, string> { ["Library.csproj"] = Library, ["Directory.Packages.props"] = Central, ["App.csproj"] = User, ["Tests.csproj"] = User, ["New.csproj"] = Bare, ["Above.csproj"] = Bare, ["Both.csproj"] = Bare, ["Web.csproj"] = Bare };
        ProjectInfo[] projects =
        [
            Of("Library", null, "1.0.0"), Of("App", "Directory.Packages.props", "1.0.0"), Of("Tests", "Directory.Packages.props", "1.0.0"), Of("New", "Directory.Packages.props", null), Of("Above", null, "1.0.0"),
            // Only for its second framework, which is a matter of conditions.
            Of("Both", null, null), Of("Both", null, "1.0.0"),
            // The SDK has it ask for the package, whatever the others do.
            Of("Web", "Directory.Packages.props", null) with { Packages = [new PackageInfo("Json", "1.0.0") { IsFromSdk = true }] },
        ];

        // Where a project says its versions, they change there, and only they do.
        var plan = Make(new PackageStep("Library.csproj", "json", "2.0.0"));
        Equal(Library.Replace("1.0.0", "2.0.0"), After(plan, "Library.csproj"));
        Equal("Library.csproj|-<PackageReference Include=\"Json\" Version=\"1.0.0\" /> <!-- the old one -->|+<PackageReference Include=\"Json\" Version=\"2.0.0\" /> <!-- the old one -->", Said(plan));

        // Where they are kept for all, that is where they change, for all of them.
        plan = Make(new PackageStep("App.csproj", "Json", "2.0.0"));
        Equal("Directory.Packages.props", string.Join(',', plan.Changes.Select(static change => change.Path)));
        Equal("Tests", string.Join(',', plan.Others));

        // A new one is named in the project, and its version where the versions are.
        plan = Make(new PackageStep("New.csproj", "Xml", "3.1.0-beta"), new PackageStep("Library.csproj", "Xml", "3.1.0-beta"));
        Equal("Directory.Packages.props,Library.csproj,New.csproj", string.Join(',', plan.Changes.Select(static change => change.Path).Order(StringComparer.Ordinal)));
        True(After(plan, "New.csproj").Contains("<PackageReference Include=\"Xml\" />", StringComparison.Ordinal) && After(plan, "Library.csproj").Contains("<PackageReference Include=\"Xml\" Version=\"3.1.0-beta\" />", StringComparison.Ordinal));

        // The kept version goes with the last project that has the package, and not before.
        Equal("App.csproj", string.Join(',', Make(new PackageStep("App.csproj", "Json", null)).Changes.Select(static change => change.Path)));
        plan = Make(new PackageStep("App.csproj", "Json", null), new PackageStep("Tests.csproj", "Json", null));
        Equal("App.csproj,Directory.Packages.props,Tests.csproj", string.Join(',', plan.Changes.Select(static change => change.Path).Order(StringComparer.Ordinal)));
        True(!After(plan, "Directory.Packages.props").Contains("Json", StringComparison.Ordinal));

        // What another file gives to the project is told, and left alone.
        plan = Make(new PackageStep("Above.csproj", "Json", "2.0.0"));
        Equal((0, "Above"), (plan.Changes.Length, string.Join(',', plan.Elsewhere)));
        plan = Make(new PackageStep("Both.csproj", "Json", "2.0.0"));
        Equal((0, "Both"), (plan.Changes.Length, string.Join(',', plan.Elsewhere)));
        plan = Make(new PackageStep("Web.csproj", "Json", null));
        Equal((0, "Web"), (plan.Changes.Length, string.Join(',', plan.Elsewhere)));
        // A version of its own stays one.
        files["App.csproj"] = User.Replace("\"Json\"", "\"Json\" VersionOverride=\"0.9.0\"");
        Equal("App.csproj", string.Join(',', Make(new PackageStep("App.csproj", "Json", "2.0.0")).Changes.Select(static change => change.Path)));

        PackagePlan Make(params PackageStep[] steps) => PackagePlans.Make(steps, projects, files);
        string After(PackagePlan plan, string path) => ClosedFiles.Apply(files[path], plan.Changes.Single(change => change.Path == path).Edits);
        static string Said(PackagePlan plan) => string.Join('|', plan.Lines.Select(static line => line.Sign == ' ' ? line.Text : $"{line.Sign}{line.Text}"));
        static ProjectInfo Of(string name, string? central, string? version) => new(name, $"{name}.csproj", "net10.0", false, [], []) { CentralVersions = central, Packages = version is null ? [] : [new PackageInfo("Json", version)] };
    }

    public static void KnowWhatIsNewer()
    {
        string[] inOrder = ["1.0.0-alpha", "1.0.0-alpha.1", "1.0.0-alpha.beta", "1.0.0-beta", "1.0.0-beta.2", "1.0.0-beta.11", "1.0.0", "1.0.0.1", "1.0.9", "1.0.10", "1.2", "2.0.0-rc.1", "2.0.0"];
        for (var index = 1; index < inOrder.Length; index++) True(PackagePlans.Compare(inOrder[index - 1], inOrder[index]) < 0 && PackagePlans.Compare(inOrder[index], inOrder[index - 1]) > 0);
        Equal(0, PackagePlans.Compare("1.2", "1.2.0+build"));

        PackageVersion[] versions = [.. ((string[])["3.0.0-rc.1", "2.1.0", "1.4.0", "1.2.7", "1.2.3"]).Select(static version => new PackageVersion(version, version.Contains('-'), PackageRisk.None, null))];
        Equal("2.1.0", PackagePlans.NewerThan("1.2.3", versions, UpdateLevel.Newest, false));
        Equal("3.0.0-rc.1", PackagePlans.NewerThan("1.2.3", versions, UpdateLevel.Newest, true));
        Equal("1.4.0", PackagePlans.NewerThan("1.2.3", versions, UpdateLevel.SameMajor, false));
        Equal("1.2.7", PackagePlans.NewerThan("1.2.3", versions, UpdateLevel.Patch, false));
        Equal("3.0.0-rc.1", PackagePlans.NewerThan("3.0.0-beta", versions, UpdateLevel.Newest, false));
        Equal(null, PackagePlans.NewerThan("2.1.0", versions, UpdateLevel.Newest, false));
        Equal(null, PackagePlans.NewerThan(null, versions, UpdateLevel.Newest, false));
        Equal(("1.2.3", "1.0", (string?)null), (PackagePlans.LeastOf("[1.2.3]"), PackagePlans.LeastOf("[1.0, 2.0)"), PackagePlans.LeastOf(null)));
    }

    private static void True(bool isSo) => Equal(true, isSo);

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new InvalidOperationException($"Expected\n{expected}\nbut got\n{actual}");
    }
}
