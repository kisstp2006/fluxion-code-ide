// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.Tooling.Client;
using Fluxion.Code.Tooling.Contracts;

/// <summary>The index of what is declared in a solution, and the way between code and its tests.</summary>
internal static class Names
{
    private const string Library = """
        namespace Shop
        {
            /// <summary>Keeps coins.</summary>
            public sealed class CoinBox
            {
                public const int Most = 10;
                private int _count, _spare;
                public int Count => _count + _spare;
                public event System.Action? Emptied;
                public CoinBox() => Emptied?.Invoke();
                public void PutCoin(int value) { void Local() { } Local(); }
                public enum Metal { Copper, Silver }
            }

            public interface ICoin;
            public record struct Purse(int Size);
            public delegate void Paid(int value);
        }
        """;
    private const string App = "using Shop;\n\nvar box = new CoinBox();\nbox.PutCoin(1);\n\nfile sealed class Till;\n";
    private const string Tests = "using Shop;\n\npublic class CoinBoxTests\n{\n    public void Puts() => new CoinBox().PutCoin(2);\n}\n\npublic class Everything\n{\n    public void All() => new CoinBox().PutCoin(3);\n    public void Pays() => _ = default(Paid);\n}\n";

    public static async Task CheckAsync(string hostPath, DirectoryInfo root, CancellationToken stop)
    {
        var solution = Path.Combine(root.FullName, "Example.slnx");
        var library = Write("Library/Coins.cs", Library);
        var program = Write("App/Program.cs", App);
        var tests = Write("Shop.Tests/CoinTests.cs", Tests);
        Write("Library/Library.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFrameworks>net10.0;net9.0</TargetFrameworks></PropertyGroup></Project>");
        foreach (var (name, properties) in ((string, string)[])[("App/App.csproj", "<OutputType>Exe</OutputType>"), ("Shop.Tests/Shop.Tests.csproj", "<ImplicitUsings>enable</ImplicitUsings>")])
            Write(name, $"<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework>{properties}</PropertyGroup><ItemGroup><ProjectReference Include=\"../Library/Library.csproj\" /></ItemGroup></Project>");
        Write("Example.slnx", "<Solution><Project Path=\"Library/Library.csproj\" /><Project Path=\"App/App.csproj\" /><Project Path=\"Shop.Tests/Shop.Tests.csproj\" /></Solution>");
        var memory = Path.Combine(root.FullName, "memory");

        await using (var host = new LanguageHost(hostPath, root.FullName, Console.Error.WriteLine, memory))
        {
            // Each is told once, though the library is compiled twice.
            await Finds(host, "coinbox", "CoinBox CoinBoxTests");
            await Finds(host, "cb", "CoinBox CoinBoxTests");
            await Finds(host, "coin", "CoinBox CoinBoxTests ICoin PutCoin");
            await Finds(host, "_", "_count _spare");
            await Finds(host, "coinbox.c", "Count Copper _count PutCoin");
            await Finds(host, "metal.", "Copper Silver");
            await Finds(host, "purse", "Purse");
            await Finds(host, "local", "");
            await Finds(host, "", "");
            var box = (await Ask(host, "coinbox"))[0];
            Check(box == new CodeSymbol("CoinBox", "Class", new SourceLocation(library, 4, 25)) { Container = "Shop" }, $"The class was told as {box}.");
            var kinds = string.Join(' ', (await Task.WhenAll(((string[])["most", "_count", "count", "emptied", "putcoin", "metal", "copper", "icoin", "purse", "paid"]).Select(name => Ask(host, name)))).Select(found => found[0].Kind));
            Check(kinds == "Constant Field Property Event Method Enum EnumMember Interface Struct Delegate", $"The kinds are {kinds}.");
            Check((await Ask(host, "copper"))[0].Container == "CoinBox.Metal", "The enum is not told with the type it is in.");

            // What is typed counts before it is saved, and what was saved after it is closed again.
            var unsaved = new DocumentSnapshot(program, 1, "\n" + App.Replace("Till", "Drawer", StringComparison.Ordinal));
            await Finds(host, "drawer", "Drawer", unsaved);
            await Finds(host, "till", "", unsaved);
            await Finds(host, "till", "Till");
            Console.WriteLine("PASS symbols of the workspace, by parts of their names and of their types");

            File.WriteAllText(library, Library.Replace("Purse", "Wallet", StringComparison.Ordinal));
            await Send(host, LanguageOperation.Reread, request => request with { Files = [library] });
            await Finds(host, "wallet", "Wallet");
            await Finds(host, "purse", "");
            Console.WriteLine("PASS symbols follow files that are written elsewhere");
        }

        File.WriteAllText(library, Library.Replace("Purse", "Pocket", StringComparison.Ordinal));
        await using (var host = new LanguageHost(hostPath, root.FullName, Console.Error.WriteLine, memory))
        {
            await Finds(host, "pocket", "Pocket");
            await Finds(host, "wallet", "");
            await Finds(host, "till", "Till");
            Console.WriteLine("PASS remembered symbols, but for the files that are others since");

            Check(await Ways(host, library, "PutCoin") == "CoinBoxTests Everything", $"The tests of a class are {await Ways(host, library, "PutCoin")}.");
            Check(await Ways(host, library, "Paid(") == "Everything", $"The tests of a delegate are {await Ways(host, library, "Paid(")}.");
            Check(await Ways(host, tests, "Puts") == "CoinBox", $"What a test class is of is {await Ways(host, tests, "Puts")}.");
            // Without a name that fits, the types it uses are told, the most used first.
            Check(await Ways(host, tests, "All()") == "CoinBox Paid", $"What a class of tests uses is {await Ways(host, tests, "All()")}.");
            Console.WriteLine("PASS from code to its tests and back");
        }

        async Task<string> Ways(LanguageHost host, string path, string at)
        {
            var reply = await Send(host, LanguageOperation.Tests, request => request with
            {
                Path = path, Position = File.ReadAllText(path).ReplaceLineEndings("\n").IndexOf(at, StringComparison.Ordinal), Names = ["{0}Tests", "{0}Test", "Test{0}"],
            });
            return string.Join(' ', reply.Symbols.Select(symbol => symbol.Name));
        }

        async Task Finds(LanguageHost host, string query, string expected, DocumentSnapshot? unsaved = null)
        {
            var found = string.Join(' ', (await Ask(host, query, unsaved)).Select(symbol => symbol.Name));
            Check(found == expected, $"'{query}' found '{found}' and not '{expected}'.");
        }

        async Task<CodeSymbol[]> Ask(LanguageHost host, string query, DocumentSnapshot? unsaved = null) =>
            (await Send(host, LanguageOperation.Symbols, request => request with { Name = query, Documents = unsaved is null ? [] : [unsaved] })).Symbols;

        async Task<LanguageReply> Send(LanguageHost host, LanguageOperation operation, Func<LanguageRequest, LanguageRequest> change)
        {
            var reply = await host.RequestAsync(change(new LanguageRequest(ToolingProtocol.Version, 0, operation, solution, "Debug", null, null, 0, [])), stop);
            return reply.Error is { } error ? throw new InvalidOperationException($"{operation}: {error}") : reply;
        }

        string Write(string name, string text)
        {
            var path = Path.GetFullPath(Path.Combine(root.FullName, name));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
            return path;
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
