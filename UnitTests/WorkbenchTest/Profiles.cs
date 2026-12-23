// SPDX-License-Identifier: MIT OR Apache-2.0
using System.IO.Compression;
using Fluxion.Code.Workbench.Configuration;

/// <summary>What a person set up, kept under names.</summary>
internal static class Profiles
{
    private static readonly SavedLayout Plain = new(), Wide = new() { SideWidth = 400, PanelShown = false };

    public static void AreSwitched() => WithFolder(root =>
    {
        var store = new ProfileStore(root);
        Equal("Default", store.Active);
        Equal("Default", string.Join('|', store.Names()));
        Write(root, "settings.json", """{ "a": 1 }""");
        Write(root, "Templates/One.cs", "one");
        Write(root, "session.json", "{}");
        store.Create("Work", Plain);
        Equal("Work", store.Active);
        Equal("Default|Work", string.Join('|', store.Names()));

        // What is changed from then on is the new one's, and what was before is the other's.
        Write(root, "settings.json", """{ "a": 2 }""");
        Write(root, "keymap.json", "{}");
        File.Delete(Path.Combine(root, "Templates", "One.cs"));
        File.WriteAllBytes(Path.Combine(root, "Templates", "Two.bin"), [0xff, 0x00, 0xfe]);
        Equal(Plain, store.Switch("Default", Wide));
        Equal("""{ "a": 1 }|one|False|False""", $"{Read(root, "settings.json")}|{Read(root, "Templates/One.cs")}|{Has(root, "keymap.json")}|{Has(root, "Templates/Two.bin")}");
        Equal(Wide, store.Switch("work", Plain));
        Equal("""{ "a": 2 }|{}|False""", $"{Read(root, "settings.json")}|{Read(root, "keymap.json")}|{Has(root, "Templates/One.cs")}");
        Equal("FF00FE", Convert.ToHexString(File.ReadAllBytes(Path.Combine(root, "Templates", "Two.bin"))));
        Equal("Work", store.Active);
        // What is open is no part of it.
        Equal("{}", Read(root, "session.json"));
    });

    public static void AreTakenElsewhere() => WithFolder(root => WithFolder(other =>
    {
        var (here, there) = (new ProfileStore(root), new ProfileStore(other));
        var file = Path.Combine(root, "Given.zip");
        Write(root, "settings.json", """{ "a": 1 }""");
        here.Export(file, Wide);
        Equal("Given", there.Import(file));
        Equal("Given 2", there.Import(file));
        // It is there, and not in use yet.
        Equal("Default|False", $"{there.Active}|{Has(other, "settings.json")}");
        Equal(Wide, there.Switch("Given", Plain));
        Equal("""{ "a": 1 }""", Read(other, "settings.json"));
    }));

    public static void AreRefused() => WithFolder(root =>
    {
        var store = new ProfileStore(root);
        Write(root, "settings.json", "{}");
        foreach (var entry in (string[])["../outside.txt", "Templates/../../outside.txt", "Templates/deep/a.cs", "C:/outside.txt", "session.json", "Templates/a.cs:hidden"])
            Refused($"{entry} was taken", "layout.json", entry);
        Refused("One with no layout was taken", "settings.json");
        Write(root, "text.zip", "no archive");
        True(Fails(() => store.Import(Path.Combine(root, "text.zip"))), "A text was taken.");
        Equal("Default", string.Join('|', store.Names()));
        // One that cannot be read leaves all as it is.
        True(Fails(() => store.Switch("Nowhere", Plain)), "One that is not there was taken.");
        Equal("Default|{}", $"{store.Active}|{Read(root, "settings.json")}");

        void Refused(string error, params string[] entries)
        {
            var file = Path.Combine(root, "Bad.zip");
            using (var archive = new ZipArchive(File.Create(file), ZipArchiveMode.Create))
                foreach (var entry in entries)
                    using (var text = new StreamWriter(archive.CreateEntry(entry).Open())) text.Write("{}");
            True(Fails(() => store.Import(file)), error);
        }

        static bool Fails(Action action)
        {
            try { action(); return false; }
            catch (Exception error) when (error is InvalidDataException or IOException) { return true; }
        }
    });

    private static void WithFolder(Action<string> check)
    {
        var folder = Directory.CreateTempSubdirectory("fluxion-code-profiles-");
        try { check(folder.FullName); }
        finally { folder.Delete(recursive: true); }
    }

    private static void Write(string root, string name, string text)
    {
        var path = Path.Combine(root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static string Read(string root, string name) => File.ReadAllText(Path.Combine(root, name));
    private static bool Has(string root, string name) => File.Exists(Path.Combine(root, name));

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new InvalidOperationException($"Expected '{expected}', got '{actual}'.");
    }

    private static void True(bool isTrue, string error)
    {
        if (!isTrue) throw new InvalidOperationException(error);
    }
}
