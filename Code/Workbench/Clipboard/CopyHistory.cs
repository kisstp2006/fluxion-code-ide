// SPDX-License-Identifier: MIT OR Apache-2.0
namespace Fluxion.Code.Workbench.Clipboard;

/// <summary>What was copied in the program, the latest first. It is never written anywhere.</summary>
public sealed class CopyHistory(int mostEntries = 50, int mostCharacters = 4_000_000)
{
    private readonly List<string> _entries = [];
    private string _written = string.Empty;
    private int _characters;

    public IReadOnlyList<string> Entries => _entries;

    /// <param name="text">What was copied, as it is in its file.</param>
    /// <param name="written">What other programs were given of it.</param>
    public void Add(string text, string written)
    {
        if (text.Length == 0) return;
        if (_entries.Remove(text)) _characters -= text.Length;
        _entries.Insert(0, text);
        _characters += text.Length;
        _written = written;
        while (_entries.Count > mostEntries || _entries.Count > 1 && _characters > mostCharacters)
        {
            _characters -= _entries[^1].Length;
            _entries.RemoveAt(_entries.Count - 1);
        }
    }

    /// <summary>What to paste for what the clipboard has: the last text copied here goes in as it was.</summary>
    public string Meant(string clipboard) => _entries.Count > 0 && clipboard.ReplaceLineEndings("\n") == _written ? _entries[0] : clipboard;
}
