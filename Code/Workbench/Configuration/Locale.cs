// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Globalization;

namespace Fluxion.Code.Workbench.Configuration;

/// <summary>The program's words in one language. A word it lacks is taken from the default language.</summary>
public sealed class Locale(Dictionary<string, string> words, Dictionary<string, string> fallback)
{
    public string Name => this["name"];

    public string this[string id] => Find(id) ?? id;

    public string? Find(string id) => words.GetValueOrDefault(id) ?? fallback.GetValueOrDefault(id);

    public string Format(string id, params ReadOnlySpan<object?> values) => string.Format(CultureInfo.CurrentCulture, this[id], values);
}
