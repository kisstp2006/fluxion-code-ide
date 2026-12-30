// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Collections.Concurrent;
using Fluxion.Code.Tooling.Client;
using Fluxion.Code.Tooling.Contracts;

/// <summary>What is asked of a build: that it runs, stops, tells its errors, tests, and goes through all target frameworks.</summary>
internal static class Builds
{
    public static async Task CheckOperationsAsync(string logger, DirectoryInfo folder, CancellationToken stop)
    {
        var example = Example.WriteIn(folder);
        var (solution, appProject, appFile) = (example.Solution, example.AppProject, example.AppFile);
        var sdk = await DotnetToolchain.ResolveAsync(folder.FullName, stop);
        var problems = new ConcurrentQueue<CodeProblem>();
        var output = new ConcurrentQueue<string>();
        var status = await DotnetBuild.RunAsync(sdk, new BuildRequest(BuildOperation.Run, appProject, "Debug", null),
            logger, (line, _) => output.Enqueue(line), problems.Enqueue, stop);
        Check(status == 0 && output.Contains("hello"), "Run did not produce the application's output.");

        File.WriteAllText(appFile, "System.Console.WriteLine($\"{System.Environment.GetEnvironmentVariable(\"GREETING\")} {string.Join(',', args)}\");");
        var profiles = Path.Combine(Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(appProject)!, "Properties")).FullName, LaunchProfiles.FileName);
        File.WriteAllText(profiles, """
            {
              // Only those that start the project are told.
              "profiles": {
                "Usual": { "commandName": "Project", "environmentVariables": { "GREETING": "usual" } },
                "Of the web": { "commandName": "IISExpress" },
                "With \"words\"": { "commandName": "Project", "commandLineArgs": "one two", "environmentVariables": { "GREETING": "other" } },
              }
            }
            """);
        var names = LaunchProfiles.NamesOf(appProject);
        Check(names is ["Usual", "With \"words\""], $"The launch profiles are {string.Join(", ", names)}.");
        status = await DotnetBuild.RunAsync(sdk, new BuildRequest(BuildOperation.Run, appProject, "Debug", null, names[1]),
            logger, (line, _) => output.Enqueue(line), problems.Enqueue, stop);
        Check(status == 0 && output.Contains("other one,two"), $"The program was not run with its profile. {string.Join(Environment.NewLine, output)}");
        File.WriteAllText(profiles, "{ this is no JSON");
        Check(LaunchProfiles.NamesOf(appProject).Length == 0, "A file that cannot be read has profiles.");
        File.Delete(profiles);
        Check(LaunchProfiles.NamesOf(appProject).Length == 0, "A project without a file has profiles.");

        foreach (var operation in new[] { BuildOperation.Clean, BuildOperation.Restore, BuildOperation.Rebuild })
        {
            status = await DotnetBuild.RunAsync(sdk, new BuildRequest(operation, solution, "Debug", null),
                logger, (line, _) => output.Enqueue(line), problems.Enqueue, stop);
            Check(status == 0, $"{operation} failed.");
        }

        File.WriteAllText(appFile, "System.Console.WriteLine(\"ready to stop\"); System.Threading.Thread.Sleep(System.Threading.Timeout.Infinite);");
        using (var ending = CancellationTokenSource.CreateLinkedTokenSource(stop))
        {
            var started = false;
            try
            {
                await DotnetBuild.RunAsync(sdk, new BuildRequest(BuildOperation.Run, appProject, "Debug", null),
                    logger, (line, _) =>
                    {
                        if (line != "ready to stop") return;
                        started = true;
                        ending.Cancel();
                    }, problems.Enqueue, ending.Token);
                throw new InvalidOperationException("Run did not observe cancellation.");
            }
            catch (OperationCanceledException) when (started) { }
        }
        Console.WriteLine("PASS clean, restore, rebuild and cancellation of a running program");

        File.WriteAllText(appFile, "System.Console.WriteLine(Example.Counter.DoesNotExist());");
        status = await DotnetBuild.RunAsync(sdk, new BuildRequest(BuildOperation.Build, solution, "Debug", null),
            logger, (line, _) => output.Enqueue(line), problems.Enqueue, stop);
        Check(status != 0 && problems.Any(item => item.Code == "CS0117" && item.Location?.Path == appFile && item.Location.Line == 1),
            "The build did not deliver a structured error and location. " + string.Join(Environment.NewLine, output));
        Console.WriteLine("PASS run output and structured build errors");
    }

    /// <summary>A helper that starts too slowly is replaced by its build. It may not stay then, and hold the folder.</summary>
    public static async Task CheckHelpersAsync(DirectoryInfo folder, CancellationToken stop)
    {
        var sdk = await DotnetToolchain.ResolveAsync(folder.FullName, stop);
        var start = DotnetToolchain.CreateProcess(sdk.Executable, folder.FullName, [Path.Combine(sdk.SdkDirectory, "MSBuild.dll"), "/noautoresponse", "/nologo", "/nodemode:1", "/nodeReuse:false"]);
        using var helper = System.Diagnostics.Process.Start(start)!;
        try { await helper.WaitForExitAsync(stop).WaitAsync(TimeSpan.FromSeconds(90), stop); }
        catch (TimeoutException) { throw new InvalidOperationException("A helper that no build speaks to does not end."); }
        finally { DotnetToolchain.Stop(helper); }

        Console.WriteLine("PASS a build's helper that nobody speaks to ends");
    }

    public static async Task CheckTestsAsync(string logger, DirectoryInfo folder, CancellationToken stop)
    {
        var sdk = await DotnetToolchain.ResolveAsync(folder.FullName, stop);
        var test = folder.CreateSubdirectory("Tests");
        var testProject = Path.Combine(test.FullName, "Tests.csproj");
        File.WriteAllText(testProject, """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework><IsTestProject>true</IsTestProject><NuGetAudit>false</NuGetAudit></PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Microsoft.NET.Test.Sdk" Version="18.3.0" />
                <PackageReference Include="MSTest.TestAdapter" Version="4.2.3" />
                <PackageReference Include="MSTest.TestFramework" Version="4.2.3" />
              </ItemGroup>
            </Project>
            """);
        File.WriteAllText(Path.Combine(test.FullName, "ArithmeticTests.cs"), """
            using Microsoft.VisualStudio.TestTools.UnitTesting;
            [TestClass]
            public sealed class ArithmeticTests
            {
                [TestMethod] public void Addition() => Assert.AreEqual(4, 2 + 2);
            }
            """);
        var output = new ConcurrentQueue<string>();
        var status = await DotnetBuild.RunAsync(sdk, new BuildRequest(BuildOperation.Test, testProject, "Debug", null),
            logger, (line, _) => output.Enqueue(line), _ => { }, stop);
        Check(status == 0 && output.Any(line => line.Contains("Passed:", StringComparison.OrdinalIgnoreCase)),
            $"The test command did not run MSTest, exit code {status}. " + string.Join(Environment.NewLine, output));
        Console.WriteLine("PASS test command ran an MSTest test");
    }

    public static async Task CheckFrameworksAsync(string service, string logger, DirectoryInfo folder, CancellationToken stop)
    {
        var sdk = await DotnetToolchain.ResolveAsync(folder.FullName, stop);
        var multi = folder.CreateSubdirectory("Multi");
        var multiProject = Path.Combine(multi.FullName, "Multi.csproj");
        File.WriteAllText(multiProject, """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFrameworks>net10.0;net11.0</TargetFrameworks></PropertyGroup>
            </Project>
            """);
        File.WriteAllText(Path.Combine(multi.FullName, "Multi.cs"), "public sealed class Multi { }");
        var status = await DotnetBuild.RunAsync(sdk, new BuildRequest(BuildOperation.Build, multiProject, "Debug", null),
            logger, (_, _) => { }, _ => { }, stop);
        Check(status == 0, "The multi-target project did not build.");
        await using var host = new LanguageHost(service, folder.FullName, Console.Error.WriteLine);
        var multiTarget = await host.RequestAsync(new LanguageRequest(ToolingProtocol.Version, 0,
            LanguageOperation.Open, multiProject, "Debug", null, null, 0, []), stop);
        Check(multiTarget.Projects.Any(project => project.Framework == "net10.0") &&
            multiTarget.Projects.Any(project => project.Framework == "net11.0"), multiTarget.Error ?? "Both target frameworks were not evaluated.");
        Console.WriteLine("PASS evaluated .csproj with net10.0 and net11.0 contexts");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
