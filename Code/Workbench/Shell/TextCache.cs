// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text;
using Fluxion.Code.Workbench.Configuration;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Shell;

/// <summary>The interface's words and ids as bytes that never move, made once: a frame then makes none.</summary>
internal sealed class TextCache
{
    private const int MostTexts = 20_000;
    private readonly Dictionary<string, byte[]> _texts = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Place, string Name), byte[]> _ids = [];
    private readonly Dictionary<(string Group, string Name), string> _names = [];
    private readonly Dictionary<string, List<byte[]>> _rows = [];

    public byte[] this[string text]
    {
        get
        {
            if (!_texts.TryGetValue(text, out var bytes)) _texts[text] = bytes = Pin(text);
            return bytes;
        }
    }

    public Str Of(string text) => Str.Of(this[text]);

    /// <summary>The id "place:name".</summary>
    public byte[] Id(string place, string name)
    {
        if (!_ids.TryGetValue((place, name), out var bytes)) _ids[(place, name)] = bytes = Pin($"{place}:{name}");
        return bytes;
    }

    /// <summary>The name "group.name", as commands and words have them.</summary>
    public string Name(string group, string name)
    {
        if (!_names.TryGetValue((group, name), out var made)) _names[(group, name)] = made = $"{group}.{name}";
        return made;
    }

    /// <summary>The id of a list's row, "list:7".</summary>
    public byte[] Row(string list, int index)
    {
        if (!_rows.TryGetValue(list, out var ids)) _rows[list] = ids = [];
        while (ids.Count <= index) ids.Add(Pin($"{list}:{ids.Count}"));
        return ids[index];
    }

    /// <summary>Lets go of old words. Only between frames.</summary>
    public void Trim()
    {
        if (_texts.Count > MostTexts) _texts.Clear();
        if (_ids.Count > MostTexts) _ids.Clear();
    }

    private static byte[] Pin(string text)
    {
        var bytes = GC.AllocateUninitializedArray<byte>(Encoding.UTF8.GetByteCount(text), pinned: true);
        Encoding.UTF8.GetBytes(text, bytes);
        return bytes;
    }
}

/// <summary>Words made of values that seldom change: made again only when one does.</summary>
internal sealed class Label<T> where T : IEquatable<T>
{
    private T? _values;
    private string? _text;

    public string Of(T values, Locale locale, Func<Locale, T, string> make)
    {
        if (_text is not null && values.Equals(_values)) return _text;
        _values = values;
        return _text = make(locale, values);
    }

    public void Forget() => _text = null;
}
