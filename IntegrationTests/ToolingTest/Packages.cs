// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Collections.Concurrent;
using System.Diagnostics;
using Fluxion.Code.Tooling.Client;
using Fluxion.Code.Tooling.Contracts;

/// <summary>Packages from a folder and from a server, and what the restore of a project left of them.</summary>
internal static class Packages
{
    public static async Task CheckAsync(string host, string logger, DirectoryInfo folder, CancellationToken stop)
    {
        var root = folder.FullName;
        await using var service = new LanguageHost(host, root, Console.Error.WriteLine);
        PackageFeed.Fill(Path.Combine(root, "feed"));
        // The password is made here and is good for this one server.
        var password = Guid.NewGuid().ToString("N");
        using var server = new PackageFeed.Server(Path.Combine(root, "feed"), "somebody", password);
        PackageFeed.Name(root, $"<packageSourceCredentials><Web><add key=\"Username\" value=\"somebody\" /><add key=\"ClearTextPassword\" value=\"{password}\" /></Web></packageSourceCredentials>", ("Folder", "feed"), ("Web", server.Address));
        var project = Path.Combine(root, "App", "App.csproj");
        Directory.CreateDirectory(Path.GetDirectoryName(project)!);
        await File.WriteAllTextAsync(project, """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Alpha" Version="1.0.0" />
                <PackageReference Include="Gamma" Version="1.0.0" />
                <PackageReference Include="Many" Version="1.3.0" IsImplicitlyDefined="true" />
              </ItemGroup>
            </Project>
            """, stop);
        await File.WriteAllTextAsync(Path.Combine(root, "App", "Program.cs"), "return;", stop);

        // ---- The sources, one like the other
        var sources = (await Ask(new PackageQuestion(PackageOperation.Sources))).Sources;
        Check(string.Join(',', sources.Select(static source => $"{source.Name} {source.IsEnabled}")) == "Folder True,Web True", "The sources are not the folder's.");
        foreach (var source in sources)
        {
            var answer = await Ask(new PackageQuestion(PackageOperation.Search) { Text = "alp", Source = source.Name });
            var found = answer.Found;
            Check(found is [{ Name: "Alpha", Version: "1.1.0", Authors: "Somebody", About: "The package Alpha." }], $"{source.Name} did not find the package: {Join([.. found, .. answer.Failures])}");
            found = (await Ask(new PackageQuestion(PackageOperation.Search) { Text = "alp", Source = source.Name, HasPreviews = true })).Found;
            Check(found is [{ Version: "2.0.0-beta.1" }], $"{source.Name} did not find the preview.");
            var names = (await Ask(new PackageQuestion(PackageOperation.Names) { Text = "Ga", Source = source.Name })).Names;
            Check(names is ["Gamma"], $"{source.Name} did not complete the name.");
            var details = (await Ask(new PackageQuestion(PackageOperation.Details) { Names = ["Alpha"], Version = "1.1.0", Source = source.Name })).Details;
            Check(details is { Name: "Alpha", License: "MIT", Website: "https://example.com/Alpha", Needs: [{ Framework: "net10.0", Packages: [{ Name: "Beta", Version: "1.0.0" }] }] } && details.Source == source.Name, $"{source.Name} did not describe the package.");
        }

        var both = await Ask(new PackageQuestion(PackageOperation.Search));
        Check(both.Failures.Length == 0 && string.Join(',', both.Found.Select(static found => found.Name).Order(StringComparer.Ordinal)) == "Alpha,Beta,Delta,Gamma,Many", "Both sources together do not find each package once.");
        var versions = (await Ask(new PackageQuestion(PackageOperation.Versions) { Names = ["Alpha", "Gamma"], Source = "Web" })).Versions;
        Check(string.Join(',', versions[0].Versions.Select(static version => $"{version.Version} {version.IsPreview}")) == "2.0.0-beta.1 True,1.1.0 False,1.0.0 False", "The versions are not all there, the newest first.");
        Check(versions[1].Versions is [{ Risk: PackageRisk.None, Withdrawn: null }, { Withdrawn: "Gamma is no more." }, { Risk: PackageRisk.High }], "Holes and withdrawn versions are not told.");
        var hole = (await Ask(new PackageQuestion(PackageOperation.Details) { Names = ["Gamma"], Version = "1.0.0", Source = "Web" })).Details;
        Check(hole is { Risk: PackageRisk.High, Advisories: ["https://example.com/hole"] }, "The hole of a version is not described.");
        Console.WriteLine("PASS packages of a folder and of a server with a sign-in are found and described");

        // ---- What a restore leaves
        var used = (await Ask(new PackageQuestion(PackageOperation.Used))).Projects;
        Check(used is [{ IsRestored: false, Packages: [{ Name: "Alpha", Asked: "1.0.0", Version: null, IsFromSdk: false }, _, { Name: "Many", IsFromSdk: true }] }], "A project that was never restored does not say so.");
        await Restore();
        used = (await Ask(new PackageQuestion(PackageOperation.Used))).Projects;
        Check(used is [{ IsRestored: true, Packages: [{ Name: "Alpha", Version: "1.0.0" }, { Name: "Gamma", Risk: PackageRisk.High, Code: "NU1903" }, { Name: "Many", Asked: null, Version: "1.3.0", IsFromSdk: true }, { Name: "Beta", Asked: null, Version: "1.0.0" }] }],
            $"The restored packages are not the ones used: {string.Join(", ", used.SelectMany(static project => project.Packages))}");
        var ways = (await Ask(new PackageQuestion(PackageOperation.Ways) { Names = ["beta"], Project = project })).Ways;
        Check(ways is [["App", "Alpha 1.0.0", "Beta 1.0.0"]], "The way to a package is not told.");
        await File.WriteAllTextAsync(project, (await File.ReadAllTextAsync(project, stop)).Replace("\"Alpha\" Version=\"1.0.0\"", "\"Alpha\" Version=\"1.1.0\"", StringComparison.Ordinal), stop);
        await service.RequestAsync(Asked(LanguageOperation.Refresh), stop);
        Check(await service.RequestAsync(Asked(LanguageOperation.Refresh), stop) is { IsUnchanged: true, Projects: [] }, "Projects that are as they were are told again.");
        Check(await service.RequestAsync(Asked(LanguageOperation.Refresh) with { HasMissed = true }, stop) is { IsUnchanged: false, Projects: [{ Packages: [{ Version: "1.1.0" }, ..] }] }, "Who missed an answer is not told the projects.");
        used = (await Ask(new PackageQuestion(PackageOperation.Used))).Projects;
        Check(used is [{ IsRestored: false, Packages: [{ Name: "Alpha", Asked: "1.1.0", Version: null }, { Name: "Gamma", Version: "1.0.0" }, ..] }],
            $"A project that asks for another version now is taken for restored: {string.Join(", ", used.SelectMany(static project => project.Packages))}");
        Console.WriteLine("PASS what a restore left is told, with holes, others' packages and the ways to them");

        // ---- Changing them
        var own = PackageFeed.PersonsOwn;
        var changed = (await Ask(new PackageQuestion(PackageOperation.ChangeSources) { Sources = [sources[1], new PackageSource("Third", Path.Combine(root, "third"), true), sources[0] with { IsEnabled = false }] })).Sources;
        Check(string.Join(',', changed.Select(static source => $"{source.Name} {source.IsEnabled}")) == "Web True,Third True,Folder False", $"The sources are not the changed ones: {string.Join(", ", changed.Select(static source => source.ToString()))}");
        Check(PackageFeed.PersonsOwn == own, "The settings of the person were changed.");
        Check((await Ask(new PackageQuestion(PackageOperation.Search) { Text = "alp", Source = "Web" })).Found.Length == 1, "The sign-in was lost with a change of the sources.");

        // ---- Those that give nothing
        PackageFeed.Name(root, string.Empty, ("Folder", "feed"), ("Web", server.Address), ("Gone", "http://localhost:1/index.json"));
        var clock = Stopwatch.StartNew();
        var some = await Ask(new PackageQuestion(PackageOperation.Search) { Text = "alp" });
        Check(clock.Elapsed < TimeSpan.FromSeconds(12), $"A source that is gone keeps the others waiting for {clock.Elapsed.TotalSeconds:0.0} s.");
        Check(some.Found.Length == 1 && some.Failures is [{ Source: "Gone", NeedsSignIn: false }, { Source: "Web", NeedsSignIn: true }], $"Sources that do not answer are not told: {string.Join(", ", some.Failures.Select(static failure => failure.ToString()))}");
        clock.Restart();
        Check((await Ask(new PackageQuestion(PackageOperation.Search) { Text = "gam" })).Failures.Length == 2 && clock.Elapsed < TimeSpan.FromSeconds(2), $"A source that is known to be gone is waited for again, for {clock.Elapsed.TotalSeconds:0.0} s.");
        Console.WriteLine("PASS sources are changed, and those that give nothing are told of");

        async Task<PackageAnswer> Ask(PackageQuestion question)
        {
            var reply = await service.RequestAsync(Asked(LanguageOperation.Packages) with { Packages = question }, stop);
            return reply.Packages ?? throw new InvalidOperationException(reply.Error ?? $"{question.Operation} was not answered.");
        }

        LanguageRequest Asked(LanguageOperation operation) => new(ToolingProtocol.Version, 0, operation, project, "Debug", null, null, 0, []);

        async Task Restore()
        {
            var sdk = await DotnetToolchain.ResolveAsync(root, stop);
            var output = new ConcurrentQueue<string>();
            var code = await DotnetBuild.RunAsync(sdk, new BuildRequest(BuildOperation.Restore, project, "Debug", null), logger, (line, _) => output.Enqueue(line), problem => output.Enqueue(problem.Message), stop);
            Check(code == 0, string.Join(Environment.NewLine, output));
            await service.RequestAsync(Asked(LanguageOperation.Refresh), stop);
        }
    }

    private static string Join(IEnumerable<object> items) => string.Join(", ", items);

    private static void Check(bool isRight, string error)
    {
        if (!isRight) throw new InvalidOperationException(error);
    }
}
