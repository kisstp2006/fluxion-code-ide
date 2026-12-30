// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.Tooling.Client;
using Fluxion.Code.Tooling.Contracts;

/// <summary>Renaming what the scenes of a game name, which are read by the names that things had before.</summary>
internal static class FormerNames
{
    /// <summary>What the rename looks for of the engine.</summary>
    private const string Engine = """
        namespace Fluxion.Core.Scripting
        {
            public abstract class Script { }
            public sealed class ConnectableAttribute : System.Attribute { }
            public sealed class FormerNameAttribute(params string[] names) : System.Attribute { public string[] Names => names; }
        }
        namespace Fluxion.Core.Messages { public sealed class MessageAttribute : System.Attribute { } }
        namespace Fluxion.Ecs { public sealed class ComponentAttribute : System.Attribute { } }
        """;
    private static readonly string Door = """
        using Fluxion.Core.Scripting;

        namespace Game;

        /// <summary>A door.</summary>
        public sealed class Door : Script
        {
            public float Speed = 1;
            public System.Collections.Generic.List<Look> Looks = [];
            private int _count;
            [FormerName("Width")] public int Size { get; set; }

            [Connectable]
            public void Open() => _count++;
            public void Close() => _count--;
        }

        public enum Look
        {
            Plain,
            Fancy,
        }

        public enum Unsaved { One }

        """.ReplaceLineEndings("\n");
    private static readonly string Wind = """
        namespace Game;

        [Fluxion.Ecs.Component]
        public struct Wind { public float Force; }

        public static class Helper { public static float Of(Door door) => door.Speed; }

        """.ReplaceLineEndings("\n");

    public static async Task CheckAsync(string hostPath, DirectoryInfo root, CancellationToken stop)
    {
        var project = Write("Game.csproj", """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>""");
        Write("Engine.cs", Engine);
        var (door, wind) = (Write("Door.cs", Door), Write("Wind.cs", Wind));
        await using var host = new LanguageHost(hostPath, root.FullName, Console.Error.WriteLine);

        await CheckRename(door, Door, "Door :", "Gate", "/// <summary>A door.</summary>\n[FormerName(\"Game.Door\")]\npublic sealed class Gate : Script", "Game.Door");
        await CheckRename(door, Door, "Speed", "Pace", "\n    [FormerName(\"Speed\")] public float Pace = 1;", "Speed");
        await CheckRename(door, Door, "Size", "Girth", "\n    [FormerName(\"Size\", \"Width\")] public int Girth {", "Size");
        await CheckRename(door, Door, "Size", "Width", "\n    [FormerName(\"Size\")] public int Width {", "Size");
        await CheckRename(door, Door, "Open", "Unlock", "\n    [FormerName(\"Open\")]\n    [Connectable]\n    public void Unlock()", "Open");
        await CheckRename(door, Door, "Fancy", "Rich", "\n    [FormerName(\"Fancy\")] Rich,", "Fancy");
        // The namespace of the attribute is not imported there.
        await CheckRename(wind, Wind, "Force", "Power", "{ [Fluxion.Core.Scripting.FormerName(\"Force\")] public float Power; }", "Force");
        await CheckRename(door, Door, "Game;", "Play", "[FormerName(\"Game.Door\")]\npublic sealed class Door", "Game.Door", "Game.Wind");
        Console.WriteLine("PASS what scenes name keeps its former name");

        await CheckRename(door, Door, "_count", "_opened", "private int _opened;");
        await CheckRename(door, Door, "Close", "Shut", "\n    public void Shut()");
        await CheckRename(door, Door, "One", "Two", "{ Two }");
        await CheckRename(wind, Wind, "Helper", "Weather", "\npublic static class Weather");
        var plain = await RenameAsync(door, Door, "Speed", "Pace", isKept: false);
        Check(plain.FormerNames.Length == 0 && Refactoring.Apply(plain, door, Door).Contains("\n    public float Pace = 1;", StringComparison.Ordinal), "A former name was kept though nobody wants it.");
        Console.WriteLine("PASS what scenes do not name is only renamed");

        async Task CheckRename(string path, string text, string at, string name, string expected, params string[] former)
        {
            var reply = await RenameAsync(path, text, at, name, isKept: true);
            var after = Refactoring.Apply(reply, path, text);
            Check(after.Contains(expected, StringComparison.Ordinal), $"{at} became {name} in:\n{after}");
            Check(reply.NewErrors == 0, $"{at} as {name} makes {reply.NewErrors} errors in:\n{after}");
            Check(reply.FormerNames.Order(StringComparer.Ordinal).SequenceEqual(former), $"The former names kept for {at} are {string.Join(", ", reply.FormerNames)}.");
        }

        async Task<LanguageReply> RenameAsync(string path, string text, string at, string name, bool isKept)
        {
            var reply = await host.RequestAsync(new LanguageRequest(ToolingProtocol.Version, 0, LanguageOperation.Rename, project, "Debug", null, path, text.IndexOf(at, StringComparison.Ordinal), [])
            {
                Name = name, KeepsFormerNames = isKept,
            }, stop);
            return reply.Error is { } error ? throw new InvalidOperationException(error) : reply;
        }

        string Write(string name, string text)
        {
            var path = Path.Combine(root.FullName, name);
            File.WriteAllText(path, text);
            return path;
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
