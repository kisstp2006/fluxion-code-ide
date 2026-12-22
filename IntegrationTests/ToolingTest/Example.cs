// SPDX-License-Identifier: MIT OR Apache-2.0

/// <summary>A program and a library, as the checks begin with.</summary>
internal sealed record Example(string Solution, string LibraryProject, string LibraryFile, string AppProject, string AppFile)
{
    public const string LibraryText = "namespace Example; public static class Counter { public static string Read() => \"hello\"; }";
    public const string AppText = "System.Console.WriteLine(Example.Counter.Read());";

    public static Example WriteIn(DirectoryInfo folder)
    {
        var library = folder.CreateSubdirectory("Library");
        var app = folder.CreateSubdirectory("App");
        var libraryProject = Path.Combine(library.FullName, "Library.csproj");
        var libraryFile = Path.Combine(library.FullName, "Counter.cs");
        var appProject = Path.Combine(app.FullName, "App.csproj");
        var appFile = Path.Combine(app.FullName, "Program.cs");
        var solution = Path.Combine(folder.FullName, "Example.slnx");
        File.WriteAllText(libraryFile, LibraryText);
        File.WriteAllText(appFile, AppText);
        File.WriteAllText(libraryProject, """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
            </Project>
            """);
        File.WriteAllText(appProject, """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework><OutputType>Exe</OutputType></PropertyGroup>
              <ItemGroup><ProjectReference Include="../Library/Library.csproj" /></ItemGroup>
            </Project>
            """);
        File.WriteAllText(solution, """
            <Solution><Project Path="Library/Library.csproj" /><Project Path="App/App.csproj" /></Solution>
            """);
        return new Example(solution, libraryProject, libraryFile, appProject, appFile);
    }
}
