// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Fluxion.Code.EditorCore.Search;
using Fluxion.Code.Tooling.Contracts;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Fluxion.Code.Tooling.Host.Language;

/// <summary>What a name stands for, in the words that the theme's colors know.</summary>
internal enum DeclaredKind : byte { Class, Struct, Interface, Enum, Delegate, Method, Property, Event, Field, Constant, EnumMember }

/// <param name="Container">The type it is in, with those around it. For a type that is in none, its namespace.</param>
internal readonly record struct DeclaredName(string Name, DeclaredKind Kind, string Container, int Line, int Column)
{
    [JsonIgnore]
    public bool IsType => Kind <= DeclaredKind.Delegate;
}

/// <summary>What a source file declares, and the state of the file it was read in.</summary>
/// <param name="Rules">Told apart from what other symbols of the preprocessor would leave of it.</param>
internal sealed record SourceNames(string Path, string Project, long Written, long Size, string Rules, DeclaredName[] Names);

/// <summary>
/// The names of all that the source of the open projects declares. They are read without compiling anything, and kept for
/// the next time, when only the files that are others since are read again.
/// </summary>
internal sealed class SymbolIndex(ToolingMemory memory)
{
    private const string Kept = "symbols of ";
    private const int MostFound = 200;
    /// <summary>Something that every solution has, in a type and in a member.</summary>
    private const string FirstSearch = "e.e";
    private const int RulesLength = 8;
    /// <summary>Where builds put the source they make.</summary>
    private static readonly string BuildFolder = $"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}";
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    /// <summary>The compiler and the editor have work to do as well while a solution is opened.</summary>
    private static readonly ParallelOptions HalfOfTheProcessors = new() { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) };

    private readonly Lock _gate = new();
    private (string Target, string Configuration) _identity;
    private Dictionary<string, Source> _sources = new(Paths);
    private Task<Dictionary<string, SourceNames>> _reading = Task.FromResult(new Dictionary<string, SourceNames>(Paths));

    private readonly record struct Source(string Project, CSharpParseOptions Options, string Rules);
    private readonly record struct Found(int Order, string Path, DeclaredName Name);

    /// <summary>Takes over the files of a solution, and reads those it does not know yet.</summary>
    public void Read((string Target, string Configuration) identity, Solution solution)
    {
        var sources = new Dictionary<string, Source>(Paths);
        foreach (var project in solution.Projects)
        {
            if (project.ParseOptions is not CSharpParseOptions options) continue;
            var symbols = Encoding.UTF8.GetBytes(string.Join(';', options.PreprocessorSymbolNames.Order(StringComparer.Ordinal)));
            var source = new Source(project.Name, options.WithDocumentationMode(DocumentationMode.None), Convert.ToHexString(SHA256.HashData(symbols))[..RulesLength]);
            foreach (var document in project.Documents)
                if (document.FilePath is { } path && !path.Contains(BuildFolder, StringComparison.OrdinalIgnoreCase)) sources.TryAdd(path, source);
        }

        bool isOther;
        lock (_gate)
        {
            isOther = _identity != identity;
            (_identity, _sources) = (identity, sources);
            var before = _reading;
            _reading = Task.Run(async () =>
            {
                var known = await before.ConfigureAwait(false);
                if (isOther && memory.Recall(identity.Target, Kept + identity.Configuration, SymbolJson.Default.SourceNamesArray) is { } kept)
                    known = kept.DistinctBy(static file => file.Path, Paths).ToDictionary(static file => file.Path, Paths);
                var files = Read(sources, sources.Keys, known);
                if (files.Count != known.Count || files.Values.Any(file => !ReferenceEquals(known.GetValueOrDefault(file.Path), file)))
                    memory.Keep(identity.Target, Kept + identity.Configuration, [.. files.Values], SymbolJson.Default.SourceNamesArray);
                return files;
            });
        }

        // The first search compiles the code of all others, and nobody is to wait for that.
        if (isOther) _ = FindAsync(FirstSearch, [], CancellationToken.None);
    }

    /// <summary>Reads files again that were written since.</summary>
    public void Read(IEnumerable<string> paths)
    {
        lock (_gate)
        {
            var (before, sources) = (_reading, _sources);
            var wanted = paths.Where(sources.ContainsKey).ToArray();
            if (wanted.Length == 0) return;
            _reading = Task.Run(async () =>
            {
                var files = new Dictionary<string, SourceNames>(await before.ConfigureAwait(false), Paths);
                var read = Read(sources, wanted, files);
                foreach (var path in wanted)
                    if (read.TryGetValue(path, out var file)) files[path] = file;
                    else files.Remove(path);
                return files;
            });
        }
    }

    /// <summary>The symbols that fit a name or a part of one, the closest first. "Type.Member" looks in the types that fit.</summary>
    /// <param name="open">The documents whose texts count, and not what is on the disk.</param>
    public async Task<CodeSymbol[]> FindAsync(string query, IEnumerable<Document> open, CancellationToken stop)
    {
        var dot = query.LastIndexOf('.');
        var (container, name) = dot < 0 ? (string.Empty, query) : (query[..dot], query[(dot + 1)..]);
        if (container.Length + name.Length == 0) return [];
        return await FindAsync(open, declared =>
        {
            if (container.Length > 0 && (declared.IsType && dot == query.Length - 1 || RankOfContainer(declared.Container, container) > NameRank.StartsWords)) return null;
            var rank = NameMatch.Of(declared.Name, name);
            // Letters that are only somewhere in it would fit too many.
            return rank >= NameRank.InOrder ? null : ((int)rank * 2 + (declared.IsType ? 0 : 1)) * short.MaxValue + Math.Min(declared.Name.Length, short.MaxValue - 1);
        }, _ => true, stop).ConfigureAwait(false);
    }

    /// <summary>The types that have one of the names, in the projects that are wanted.</summary>
    public Task<CodeSymbol[]> TypesAsync(string[] names, IEnumerable<Document> open, Func<string, bool> isWanted, CancellationToken stop) => FindAsync(open,
        declared => declared.IsType && Array.IndexOf(names, declared.Name) is >= 0 and var order ? order : null, isWanted, stop);

    /// <summary>How well the types a member is in fit, from the outermost or from one inside it on.</summary>
    private static NameRank RankOfContainer(string container, string query)
    {
        var best = NameRank.None;
        for (var start = 0; ; start = container.IndexOf('.', start) + 1)
        {
            var rank = NameMatch.Of(container.AsSpan(start), query);
            if (rank < best) best = rank;
            if (container.IndexOf('.', start) < 0) return best;
        }
    }

    private async Task<CodeSymbol[]> FindAsync(IEnumerable<Document> open, Func<DeclaredName, int?> orderOf, Func<string, bool> isWanted, CancellationToken stop)
    {
        Task<Dictionary<string, SourceNames>> reading;
        lock (_gate) reading = _reading;
        var files = await reading.WaitAsync(stop).ConfigureAwait(false);
        var found = new List<Found>();
        var typed = new HashSet<string>(Paths);
        foreach (var document in open)
        {
            if (!isWanted(document.Project.Name) || !typed.Add(document.FilePath!) || await document.GetSyntaxRootAsync(stop).ConfigureAwait(false) is not CompilationUnitSyntax root) continue;
            Add(document.FilePath!, NamesOf(root, await document.GetTextAsync(stop).ConfigureAwait(false)));
        }

        foreach (var file in files.Values)
            if (isWanted(file.Project) && !typed.Contains(file.Path)) Add(file.Path, file.Names);
        stop.ThrowIfCancellationRequested();
        found.Sort(static (left, right) => left.Order != right.Order ? left.Order.CompareTo(right.Order)
            : string.CompareOrdinal(left.Name.Name, right.Name.Name) is not 0 and var names ? names
            : string.CompareOrdinal(left.Name.Container, right.Name.Container) is not 0 and var containers ? containers
            : left.Path.Length != right.Path.Length ? left.Path.Length.CompareTo(right.Path.Length)
            : string.CompareOrdinal(left.Path, right.Path) is not 0 and var paths ? paths : left.Name.Line.CompareTo(right.Name.Line));
        // A partial type is told once, with the file that is closest to being called as it is.
        return [.. found.DistinctBy(static item => item.Name.IsType ? (item.Name.Name, item.Name.Container, string.Empty, 0) : (item.Name.Name, item.Name.Container, item.Path, item.Name.Line)).Take(MostFound)
            .Select(static item => new CodeSymbol(item.Name.Name, item.Name.Kind.ToString(), new SourceLocation(item.Path, item.Name.Line, item.Name.Column)) { Container = item.Name.Container })];

        void Add(string path, DeclaredName[] names)
        {
            foreach (var name in names)
                if (orderOf(name) is { } order) found.Add(new Found(order, path, name));
        }
    }

    // ---- What files declare

    private static Dictionary<string, SourceNames> Read(Dictionary<string, Source> sources, IReadOnlyCollection<string> paths, Dictionary<string, SourceNames> known)
    {
        var read = new ConcurrentBag<SourceNames>();
        Parallel.ForEach(paths, HalfOfTheProcessors, path =>
        {
            var source = sources[path];
            try
            {
                var file = new FileInfo(path);
                if (!file.Exists) return;
                var (written, size) = (file.LastWriteTimeUtc.Ticks, file.Length);
                if (known.TryGetValue(path, out var before) && before.Written == written && before.Size == size && before.Rules == source.Rules && before.Project == source.Project) read.Add(before);
                else
                {
                    using var stream = file.OpenRead();
                    var text = SourceText.From(stream);
                    read.Add(new SourceNames(path, source.Project, written, size, source.Rules, NamesOf((CompilationUnitSyntax)CSharpSyntaxTree.ParseText(text, source.Options, path).GetRoot(), text)));
                }
            }
            catch (Exception failed) when (failed is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                // It is told of again when it was written, and has no names until then.
            }
        });
        return read.ToDictionary(static file => file.Path, Paths);
    }

    private static DeclaredName[] NamesOf(CompilationUnitSyntax root, SourceText text)
    {
        var names = new List<DeclaredName>();
        Collect(root.Members, string.Empty, string.Empty);
        return [.. names];

        void Collect(SyntaxList<MemberDeclarationSyntax> members, string space, string outer)
        {
            foreach (var member in members)
                switch (member)
                {
                    case BaseNamespaceDeclarationSyntax inner: Collect(inner.Members, Join(space, inner.Name.ToString()), outer); break;
                    case TypeDeclarationSyntax type:
                        // A block of extensions has no name, and its members are of the class around it.
                        var own = type.Identifier.ValueText.Length == 0 ? outer : Join(outer, type.Identifier.ValueText);
                        Add(type.Identifier, type.Kind() switch
                        {
                            SyntaxKind.InterfaceDeclaration => DeclaredKind.Interface,
                            SyntaxKind.StructDeclaration or SyntaxKind.RecordStructDeclaration => DeclaredKind.Struct,
                            _ => DeclaredKind.Class,
                        }, outer.Length > 0 ? outer : space);
                        if (type is RecordDeclarationSyntax { ParameterList: { } parameters })
                            foreach (var parameter in parameters.Parameters) Add(parameter.Identifier, DeclaredKind.Property, own);
                        Collect(type.Members, space, own);
                        break;
                    case EnumDeclarationSyntax type:
                        Add(type.Identifier, DeclaredKind.Enum, outer.Length > 0 ? outer : space);
                        foreach (var value in type.Members) Add(value.Identifier, DeclaredKind.EnumMember, Join(outer, type.Identifier.ValueText));
                        break;
                    case DelegateDeclarationSyntax type: Add(type.Identifier, DeclaredKind.Delegate, outer.Length > 0 ? outer : space); break;
                    case MethodDeclarationSyntax method: Add(method.Identifier, DeclaredKind.Method, outer); break;
                    case PropertyDeclarationSyntax property: Add(property.Identifier, DeclaredKind.Property, outer); break;
                    case EventDeclarationSyntax happening: Add(happening.Identifier, DeclaredKind.Event, outer); break;
                    case BaseFieldDeclarationSyntax field:
                        var kind = field is EventFieldDeclarationSyntax ? DeclaredKind.Event : field.Modifiers.Any(SyntaxKind.ConstKeyword) ? DeclaredKind.Constant : DeclaredKind.Field;
                        foreach (var variable in field.Declaration.Variables) Add(variable.Identifier, kind, outer);
                        break;
                }
        }

        void Add(SyntaxToken name, DeclaredKind kind, string container)
        {
            if (name.ValueText.Length == 0) return;
            var place = text.Lines.GetLinePosition(name.SpanStart);
            names.Add(new DeclaredName(name.ValueText, kind, container, place.Line + 1, place.Character + 1));
        }

        static string Join(string outer, string inner) => outer.Length == 0 ? inner : $"{outer}.{inner}";
    }
}

[JsonSerializable(typeof(SourceNames[]))]
internal sealed partial class SymbolJson : JsonSerializerContext;
