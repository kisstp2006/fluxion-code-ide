// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Fluxion.Code.Tooling.Host.Projects;

/// <summary>
/// Libraries, analyzers and source generators that somebody may build again while a solution is open. They are read whole,
/// as a file held open could not be written, and read again once there are others in their place. Packages and the SDK do
/// not change and are left to the compiler.
/// </summary>
internal static class BuiltFiles
{
    private const string Library = ".dll", Documentation = ".xml", PackagesVariable = "NUGET_PACKAGES";
    private static readonly string[] Lasting = [ProgramFolder(), Environment.GetEnvironmentVariable(PackagesVariable) is { Length: > 0 } set ? Path.TrimEndingDirectorySeparator(set)
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages")];
    private static readonly ConcurrentDictionary<string, (string Stamp, AnalyzerFileReference Reference)> Analyzers = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, (string Stamp, PortableExecutableReference Reference)> Libraries = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>An analyzer as it is on disk now. While it stays the same, so does what is returned.</summary>
    public static AnalyzerReference Of(AnalyzerReference reference)
    {
        if (reference is not AnalyzerFileReference { FullPath: { } path } || IsLasting(path)) return reference;
        return Analyzers.AddOrUpdate(path, static path => Read(path, StampOfAll(path)), static (path, old) => StampOfAll(path) is var stamp && stamp == old.Stamp ? old : Read(path, stamp)).Reference;

        static (string, AnalyzerFileReference) Read(string path, string stamp) => (stamp, new AnalyzerFileReference(path, new Loader(path)));
    }

    /// <summary>A library as it is on disk now, with what it says of its members.</summary>
    public static MetadataReference Of(MetadataReference reference)
    {
        if (reference is not PortableExecutableReference { FilePath: { } path } || IsLasting(path)) return reference;
        return Libraries.AddOrUpdate(path, static path => Read(path, StampOf(path)), static (path, old) => StampOf(path) is var stamp && stamp == old.Stamp ? old : Read(path, stamp)).Reference
            .WithProperties(reference.Properties);

        static (string, PortableExecutableReference) Read(string path, string stamp) => (stamp, MetadataReference.CreateFromImage(ReadWhole(path), filePath: path,
            documentation: Path.ChangeExtension(path, Documentation) is var words && File.Exists(words) ? XmlDocumentationProvider.CreateFromFile(words) : null));
    }

    /// <summary>Whether something that a project was made with is another one on disk by now, or gone.</summary>
    public static bool HaveChanged(Project project) =>
        project.AnalyzerReferences.Any(static reference => reference.FullPath is { } path && Analyzers.TryGetValue(path, out var known) && (known.Reference != reference || known.Stamp != StampOfAll(path))) ||
        project.MetadataReferences.Any(static reference => reference is PortableExecutableReference { FilePath: { } path } && Libraries.TryGetValue(path, out var known) && known.Stamp != StampOf(path));

    private static bool IsLasting(string path) => Array.Exists(Lasting, folder => path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));

    /// <summary>The folder that the SDKs and the running .NET are in: "shared/Microsoft.NETCore.App/version" goes up to it.</summary>
    private static string ProgramFolder() => Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", ".."));

    private static string StampOf(string path) => new FileInfo(path) is { Exists: true } file ? $"{file.LastWriteTimeUtc.Ticks} {file.Length}" : string.Empty;

    /// <summary>An analyzer is also another one where a library beside it is.</summary>
    private static string StampOfAll(string path) => !File.Exists(path) ? string.Empty
        : string.Join('|', new DirectoryInfo(Path.GetDirectoryName(path)!).EnumerateFiles("*" + Library).OrderBy(static file => file.Name, StringComparer.Ordinal).Select(static file => $"{file.Name} {file.LastWriteTimeUtc.Ticks} {file.Length}"));

    private static byte[] ReadWhole(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var bytes = new byte[file.Length];
        file.ReadExactly(bytes);
        return bytes;
    }

    /// <summary>Loads one analyzer and what lies beside it. What the service has itself, the compiler above all, is shared with it.</summary>
    private sealed class Loader(string path) : AssemblyLoadContext(path), IAnalyzerAssemblyLoader
    {
        private readonly string _folder = Path.GetDirectoryName(path)!;
        private readonly ConcurrentDictionary<string, Lazy<Assembly>> _loaded = new(StringComparer.OrdinalIgnoreCase);

        public void AddDependencyLocation(string fullPath) { }

        public Assembly LoadFromPath(string fullPath) => _loaded.GetOrAdd(fullPath, wanted => new Lazy<Assembly>(() =>
        {
            using var image = new MemoryStream(ReadWhole(wanted));
            return LoadFromStream(image);
        })).Value;

        protected override Assembly? Load(AssemblyName name)
        {
            try { return Default.LoadFromAssemblyName(name); }
            catch (IOException)
            {
                var beside = Path.Combine(_folder, name.Name + Library);
                return File.Exists(beside) ? LoadFromPath(beside) : null;
            }
        }
    }
}
