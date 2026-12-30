// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Collections.Concurrent;

if (args.Length < 2)
{
    Console.Error.WriteLine("Pass the paths of the language host and the build logger. \"--only WORD\" runs the checks that have the word in their name, and \"--workspace FILE\" evaluates a solution.");
    return 2;
}

var (service, logger) = (Path.GetFullPath(args[0]), Path.GetFullPath(args[1]));
var only = args is [_, _, "--only", var word] ? word : string.Empty;
using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(8));
var stop = limit.Token;
(string Name, Func<DirectoryInfo, Task> Run)[] checks = args is [_, _, "--workspace", var target]
    ? [("workspace", _ => Language.CheckWorkspaceAsync(service, logger, target, stop))]
    :
    [
        ("language", folder => Language.CheckAsync(service, logger, folder, stop)),
        ("typing", folder => Typing.CheckAsync(service, logger, folder, stop)),
        ("refactoring", folder => Refactoring.CheckAsync(service, folder, stop)),
        ("former names", folder => FormerNames.CheckAsync(service, folder, stop)),
        ("symbols and tests", folder => Names.CheckAsync(service, folder, stop)),
        ("solutions", folder => Solutions.CheckReadingAsync(service, folder, stop)),
        ("solution changes", folder => Solutions.CheckChangesAsync(service, folder, stop)),
        ("solution of new projects", folder => Solutions.CheckNewProjectsAsync(service, logger, folder, stop)),
        ("solution platforms", folder => Solutions.CheckPlatformsAsync(service, logger, folder, stop)),
        ("packages", folder => Packages.CheckAsync(service, logger, folder, stop)),
        ("build operations", folder => Builds.CheckOperationsAsync(logger, folder, stop)),
        ("build helpers", folder => Builds.CheckHelpersAsync(folder, stop)),
        ("build tests", folder => Builds.CheckTestsAsync(logger, folder, stop)),
        ("build frameworks", folder => Builds.CheckFrameworksAsync(service, logger, folder, stop)),
    ];

// None needs what another one makes, so they run side by side.
var failed = new ConcurrentQueue<string>();
await Task.WhenAll(checks.Where(check => check.Name.Contains(only, StringComparison.Ordinal)).Select(async check =>
{
    var folder = Directory.CreateTempSubdirectory("fluxion-tooling-test-");
    try { await check.Run(folder); }
    catch (Exception error)
    {
        failed.Enqueue(check.Name);
        Console.Error.WriteLine($"FAIL {check.Name}: {error}");
    }
    finally { await RemoveAsync(folder); }
}));
return failed.IsEmpty ? 0 : 1;

// A program that was just stopped holds the folder it ran in a little longer.
static async Task RemoveAsync(DirectoryInfo folder)
{
    for (var tries = 100; ; await Task.Delay(200))
        try
        {
            folder.Delete(recursive: true);
            return;
        }
        catch (IOException) when (--tries > 0) { }
}
