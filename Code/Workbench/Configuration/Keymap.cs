// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Platform;

namespace Fluxion.Code.Workbench.Configuration;

/// <summary>A key with what is held down beside it.</summary>
public readonly record struct Chord(Key Key, Mods Mods)
{
    private const Mods Counted = Mods.Shift | Mods.Control | Mods.Alt;

    /// <summary>The chord of a key press, or null while AltGr writes a character. A letter is the one on the key, wherever its layout has it.</summary>
    public static Chord? Of(in KeyData pressed)
    {
        if ((pressed.Mods & Mods.AltGraph) != 0) return null;
        return new Chord(pressed.VirtualKey is >= Key.A and <= Key.Z ? pressed.VirtualKey : pressed.Key, pressed.Mods & Counted);
    }

    /// <summary>Reads "Ctrl+Shift+P".</summary>
    public static bool TryParse(string text, out Chord chord)
    {
        chord = default;
        var parts = text.Split('+', StringSplitOptions.TrimEntries);
        var mods = Mods.None;
        foreach (var part in parts[..^1])
        {
            var held = part switch { "Ctrl" => Mods.Control, "Shift" => Mods.Shift, "Alt" => Mods.Alt, _ => Mods.None };
            if (held == Mods.None) return false;
            mods |= held;
        }

        if (!Enum.TryParse<Key>(parts[^1], out var key) || !Enum.IsDefined(key)) return false;
        chord = new Chord(key, mods);
        return true;
    }

    public string Describe(Locale locale)
    {
        var parts = new List<string>(4);
        if ((Mods & Mods.Control) != 0) parts.Add(locale["key.Ctrl"]);
        if ((Mods & Mods.Shift) != 0) parts.Add(locale["key.Shift"]);
        if ((Mods & Mods.Alt) != 0) parts.Add(locale["key.Alt"]);
        parts.Add(locale.Find($"key.{Key}") ?? Key.ToString());
        return string.Join('+', parts);
    }
}

/// <summary>Which command a chord means in each place: the code, a list, a field, or anywhere (global).</summary>
public sealed class Keymap
{
    public const string FileName = "keymap.json";
    private readonly Dictionary<(string Context, Chord Chord), string> _commands = [];
    private readonly Dictionary<string, Chord> _firstChord = [];

    /// <summary>The person's keys go over the program's; an empty command takes a key away.</summary>
    public Keymap(WorkbenchData data)
    {
        Add(data.Keys);
        if (data.UserFile(FileName) is not { } path || !File.Exists(path)) return;
        try
        {
            Add(WorkbenchData.Read(path, DataJson.Default.DictionaryStringDictionaryStringString));
        }
        catch (DataException error)
        {
            Problem = error.InnerException!.Message;
        }
    }

    public string? Problem { get; private set; }

    /// <summary>What was written as keys and is not.</summary>
    public List<string> Unknown { get; } = [];

    public IEnumerable<string> CommandIds => _commands.Values;

    public string? CommandFor(string context, Chord chord) => _commands.GetValueOrDefault((context, chord));

    public Chord? ChordOf(string command) => _firstChord.TryGetValue(command, out var chord) ? chord : null;

    private void Add(Dictionary<string, Dictionary<string, string>> contexts)
    {
        foreach (var (context, keys) in contexts)
        foreach (var (text, command) in keys)
        {
            if (!Chord.TryParse(text, out var chord))
            {
                Unknown.Add(text);
                continue;
            }

            if (_commands.Remove((context, chord), out var before) && _firstChord.TryGetValue(before, out var shown) && shown == chord)
            {
                _firstChord.Remove(before);
                foreach (var other in _commands.Where(pair => pair.Value == before)) _firstChord.TryAdd(before, other.Key.Chord);
            }

            if (command.Length == 0) continue;
            _commands[(context, chord)] = command;
            _firstChord.TryAdd(command, chord);
        }
    }
}
