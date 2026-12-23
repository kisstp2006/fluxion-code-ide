// SPDX-License-Identifier: MIT OR Apache-2.0
using System.IO.Compression;
using System.Text.Json;
using Fluxion.Code.Workbench.Commands;

namespace Fluxion.Code.Workbench.Configuration;

/// <summary>What a person set up, under names: the settings, keys, macros and templates, and where the bars are. The files of the one in use lie open; each other one is an archive of them, which can be taken elsewhere.</summary>
/// <remarks>All of it waits for the disk, and is not for the window's thread.</remarks>
public sealed class ProfileStore(string userDirectory)
{
    /// <summary>The one there always is.</summary>
    public const string Default = "Default";
    public const string Extension = ".zip";
    private const string LayoutEntry = "layout.json", ActiveFile = "active.txt", TemplateStart = WorkbenchData.TemplateFolder + "/";
    /// <summary>More than anybody sets up. What is larger was not made here.</summary>
    private const long MostBytes = 16 << 20;
    private static readonly string[] SingleFiles = [Settings.FileName, Keymap.FileName, MacroList.FileName];
    private readonly string _folder = Path.Combine(userDirectory, "Profiles");

    /// <summary>The name of the one in use.</summary>
    public string Active
    {
        get
        {
            var path = Path.Combine(_folder, ActiveFile);
            return File.Exists(path) && File.ReadAllText(path).Trim() is { Length: > 0 } name && IsPlain(name) ? name : Default;
        }
    }

    public string FileOf(string name) => Path.Combine(_folder, name + Extension);

    /// <summary>All there are: the one there always is first, and the others by their names.</summary>
    public string[] Names()
    {
        var kept = Directory.Exists(_folder) ? Directory.GetFiles(_folder, "*" + Extension).Select(static path => Path.GetFileNameWithoutExtension(path)) : [];
        return [Default, .. kept.Append(Active).Distinct(StringComparer.OrdinalIgnoreCase).Where(static name => !IsDefault(name)).Order(StringComparer.CurrentCultureIgnoreCase)];
    }

    public static bool IsDefault(string name) => name.Equals(Default, StringComparison.OrdinalIgnoreCase);

    /// <summary>Goes on under a new name with all as it is now.</summary>
    /// <param name="layout">Where the bars are now.</param>
    public void Create(string name, SavedLayout layout)
    {
        if (File.Exists(FileOf(name))) throw new IOException($"{name} is there already.");
        Keep(FileOf(Active), layout);
        Keep(FileOf(name), layout);
        SetActive(name);
    }

    /// <summary>Keeps the one in use as it is now, and puts another in its place.</summary>
    /// <returns>Where the bars are in that one.</returns>
    public SavedLayout Switch(string name, SavedLayout layout)
    {
        var active = Active;
        // It is read whole before anything is changed.
        var (files, fresh) = IsDefault(name) && !File.Exists(FileOf(name)) ? ([], new SavedLayout()) : Read(FileOf(name));
        Keep(FileOf(active), layout);
        try { Put(files); }
        catch
        {
            Put(Read(FileOf(active)).Files);
            throw;
        }

        SetActive(Path.GetFileNameWithoutExtension(Directory.GetFiles(_folder, name + Extension).FirstOrDefault(name)));
        return fresh;
    }

    /// <summary>Writes the one in use as it is now to a file.</summary>
    public void Export(string path, SavedLayout layout) => Keep(path, layout);

    /// <summary>Takes one in from a file, without using it yet.</summary>
    /// <returns>Its name: that of the file, with a number where there is one of that name.</returns>
    /// <exception cref="InvalidDataException">The file holds something else.</exception>
    public string Import(string path)
    {
        _ = Read(path);
        var (wanted, taken) = (Path.GetFileNameWithoutExtension(path), Names());
        var name = wanted;
        for (var number = 2; taken.Contains(name, StringComparer.OrdinalIgnoreCase); number++) name = $"{wanted} {number}";
        Directory.CreateDirectory(_folder);
        File.Copy(path, FileOf(name));
        return name;
    }

    private void SetActive(string name) => File.WriteAllText(Path.Combine(_folder, ActiveFile), name);

    /// <summary>The files that belong to a profile and are there, by their names in an archive.</summary>
    private IEnumerable<string> Present()
    {
        var templates = Path.Combine(userDirectory, WorkbenchData.TemplateFolder);
        return SingleFiles.Where(name => File.Exists(Path.Combine(userDirectory, name)))
            .Concat(Directory.Exists(templates) ? Directory.GetFiles(templates).Select(static path => TemplateStart + Path.GetFileName(path)) : []);
    }

    private void Keep(string path, SavedLayout layout)
    {
        UserFile.Write(path, file =>
        {
            using var archive = new ZipArchive(file, ZipArchiveMode.Create);
            foreach (var name in Present()) archive.CreateEntryFromFile(Path.Combine(userDirectory, name), name);
            using var entry = archive.CreateEntry(LayoutEntry).Open();
            JsonSerializer.Serialize(entry, layout, DataJson.Default.SavedLayout);
        });
    }

    private void Put(Dictionary<string, byte[]> files)
    {
        foreach (var name in Present().Where(name => !files.ContainsKey(name)).ToArray()) File.Delete(Path.Combine(userDirectory, name));
        foreach (var (name, bytes) in files) UserFile.Write(Path.Combine(userDirectory, name), file => file.Write(bytes));
    }

    /// <summary>Reads an archive. One from elsewhere may name any file on the disk: only those of a profile are taken.</summary>
    private static (Dictionary<string, byte[]> Files, SavedLayout Layout) Read(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        SavedLayout? layout = null;
        var left = MostBytes;
        foreach (var entry in archive.Entries)
        {
            var isLayout = entry.FullName == LayoutEntry;
            if (!isLayout && !IsOurs(entry.FullName)) throw new InvalidDataException($"{entry.FullName} is no part of a profile.");
            using var content = entry.Open();
            var bytes = ReadUpTo(content, ref left);
            if (!isLayout) files[entry.FullName] = bytes;
            else
            {
                try { layout = JsonSerializer.Deserialize(bytes, DataJson.Default.SavedLayout); }
                catch (JsonException error) { throw new InvalidDataException(error.Message, error); }
            }
        }

        return (files, layout ?? throw new InvalidDataException($"It has no {LayoutEntry}."));
    }

    // What an archive says of its sizes need not be so.
    private static byte[] ReadUpTo(Stream content, ref long left)
    {
        using var bytes = new MemoryStream();
        var part = new byte[1 << 16];
        for (int count; (count = content.Read(part)) > 0; bytes.Write(part, 0, count))
            if ((left -= count) < 0) throw new InvalidDataException("It is too large.");
        return bytes.ToArray();
    }

    private static bool IsOurs(string name) => SingleFiles.Contains(name) || name.StartsWith(TemplateStart, StringComparison.Ordinal) && IsPlain(name[TemplateStart.Length..]);

    /// <summary>Whether it is the name of a file and nothing more: no way to another folder.</summary>
    private static bool IsPlain(string name) => name.Length > 0 && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !name.EndsWith('.');
}
