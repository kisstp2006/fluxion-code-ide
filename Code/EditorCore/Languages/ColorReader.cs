// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Buffers;
using System.Globalization;
using System.Numerics;
using System.Text;
using Fluxion.Code.EditorCore.Commands;
using Fluxion.Code.EditorCore.Text;

namespace Fluxion.Code.EditorCore.Languages;

/// <summary>Finds the colours in code, and writes others in their place. A colour is red, green, blue and alpha from nought to one.</summary>
public sealed class ColorReader : IInsetSource
{
    /// <summary>The room of the square before a colour, in letters.</summary>
    private const float SquareColumns = 1.5f;
    private const int MostParts = 4, WholePart = 255;
    private const string ShortHexMark = "#", HexMark = "0x";
    private const char Alpha = 'a';

    /// <summary>A number of a colour, and where it is in it.</summary>
    private readonly record struct Part(int Start, int Length, double Value, bool IsWhole);

    private readonly ColorForm[] _forms;
    private readonly SearchValues<string> _starts;

    public ColorReader(ColorForm[] forms)
    {
        _forms = forms;
        _starts = SearchValues.Create([.. forms.Select(static form => form.Start)], StringComparison.Ordinal);
    }

    public void Read(ReadOnlySpan<char> text, int offset, List<Inset> into)
    {
        for (var at = 0; text[at..].IndexOfAny(_starts) is >= 0 and var next;)
        {
            at += next;
            if (At(text, at) is var (length, color, _))
            {
                into.Add(new Inset(offset + at, SquareColumns, Pack(color)));
                at += length;
            }
            else at++;
        }
    }

    /// <summary>The colour that starts at a place.</summary>
    public (int Length, Vector4 Color, bool HasAlpha)? At(ReadOnlySpan<char> text, int at)
    {
        foreach (var form in _forms)
            if (text[at..].StartsWith(form.Start) && text[..at].EndsWith(form.After) && HasWord(form, text[..at]) && Read(form, text[at..]) is var (length, color, hasAlpha))
                return (length, color, hasAlpha);
        return null;
    }

    /// <summary>A colour as another one is written.</summary>
    public string Write(string old, Vector4 color)
    {
        foreach (var form in _forms)
            if (old.StartsWith(form.Start, StringComparison.Ordinal) && Read(form, old) is not null) return IsHex(form) ? WriteHex(form, old, color) : WriteNumbers(form, old, color);
        return old;
    }

    private static bool IsHex(ColorForm form) => TakesShortHex(form) || form.Start.EndsWith(HexMark, StringComparison.Ordinal);

    /// <summary>Whether a digit may stand for two of its kind, which it does not in a number.</summary>
    private static bool TakesShortHex(ColorForm form) => form.Start.EndsWith(ShortHexMark, StringComparison.Ordinal);

    private static bool HasWord(ColorForm form, ReadOnlySpan<char> before)
    {
        if (form.Words.Length == 0) return true;
        var line = before[(before.LastIndexOf('\n') + 1)..];
        foreach (var word in form.Words)
            if (line.Contains(word, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static (int Length, Vector4 Color, bool HasAlpha)? Read(ColorForm form, ReadOnlySpan<char> text)
    {
        Span<Part> parts = stackalloc Part[MostParts];
        var (count, length) = IsHex(form) ? ReadHex(form, text, parts) : ReadNumbers(form, text, parts);
        if (count == 0) return null;
        var most = IsHex(form) ? WholePart : MostOf(form, parts[..count]);
        var color = Vector4.One;
        for (var index = 0; index < count; index++)
        {
            if (parts[index].Value > most) return null;
            color[Channel(form, count, index)] = (float)(parts[index].Value / most);
        }

        return (length, color, count == MostParts);
    }

    private static double MostOf(ColorForm form, ReadOnlySpan<Part> parts)
    {
        if (form.Most is { } most) return most;
        var isAbove = false;
        foreach (var part in parts)
        {
            if (!part.IsWhole) return 1;
            isAbove |= part.Value > 1;
        }

        return isAbove ? WholePart : 1;
    }

    /// <summary>Which of red, green, blue and alpha a part is.</summary>
    private static int Channel(ColorForm form, int count, int part)
    {
        if (count < MostParts && form.Parts.IndexOf(Alpha) <= part) part++;
        return "rgba".IndexOf(form.Parts[part]);
    }

    private static (int Count, int Length) ReadHex(ColorForm form, ReadOnlySpan<char> text, Span<Part> parts)
    {
        var start = form.Start.Length;
        var digits = 0;
        while (start + digits < text.Length && char.IsAsciiHexDigit(text[start + digits])) digits++;
        if (digits is not (3 or 4 or 6 or 8) || start + digits < text.Length && (char.IsLetterOrDigit(text[start + digits]) || text[start + digits] == '_')) return default;
        var each = digits > MostParts ? 2 : 1;
        if (each == 1 && !TakesShortHex(form)) return default;
        for (var part = 0; part < digits / each; part++)
        {
            var value = int.Parse(text.Slice(start + part * each, each), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
            parts[part] = new Part(start + part * each, each, each == 1 ? value * 0x11 : value, true);
        }

        return (digits / each, start + digits);
    }

    private static (int Count, int Length) ReadNumbers(ColorForm form, ReadOnlySpan<char> text, Span<Part> parts)
    {
        var closer = TypedPairs.CloserOf(form.Start[^1]);
        var at = form.Start.Length;
        for (var count = 0; count < MostParts;)
        {
            while (at < text.Length && text[at] == ' ') at++;
            var length = text[at..].IndexOfAny([',', ' ', '\n', closer]);
            if (length <= 0 || NumberIn(text.Slice(at, length)) is not var (value, isWhole)) return default;
            parts[count++] = new Part(at, length, value, isWhole);
            at += length;
            while (at < text.Length && text[at] == ' ') at++;
            if (at == text.Length) return default;
            if (text[at] == closer) return count >= MostParts - 1 ? (count, at + 1) : default;
            if (text[at++] != ',') return default;
        }

        return default;
    }

    private static (double Value, bool IsWhole)? NumberIn(ReadOnlySpan<char> text)
    {
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return uint.TryParse(text[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var bits) ? (bits, true) : null;
        var suffix = SuffixOf(text).Length;
        return double.TryParse(text[..^suffix], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) ? (value, suffix == 0 && !text.Contains('.')) : null;
    }

    private static ReadOnlySpan<char> SuffixOf(ReadOnlySpan<char> number) => number is [.., var last] && char.IsAsciiLetter(last) ? number[^1..] : [];

    private static string WriteHex(ColorForm form, string old, Vector4 color)
    {
        var digits = old.AsSpan(form.Start.Length);
        var each = digits.Length > MostParts ? 2 : 1;
        var count = digits.Length / each;
        Span<int> values = stackalloc int[count];
        for (var part = 0; part < count; part++)
        {
            values[part] = Whole(color[Channel(form, count, part)]);
            // A digit says as much as two of its kind.
            if (values[part] % 0x11 != 0) each = 2;
        }

        var style = digits.ContainsAnyInRange('a', 'f') ? 'x' : 'X';
        var written = new StringBuilder(form.Start);
        foreach (var value in values) written.Append((each == 1 ? value / 0x11 : value).ToString($"{style}{each}", CultureInfo.InvariantCulture));
        return written.ToString();
    }

    private static string WriteNumbers(ColorForm form, string old, Vector4 color)
    {
        Span<Part> parts = stackalloc Part[MostParts];
        var (count, _) = ReadNumbers(form, old, parts);
        var most = MostOf(form, parts[..count]);
        var written = new StringBuilder(old);
        for (var part = count - 1; part >= 0; part--)
        {
            var (start, length, _, _) = parts[part];
            var value = color[Channel(form, count, part)];
            var number = most == WholePart ? Whole(value).ToString(CultureInfo.InvariantCulture) : (value * most).ToString("0.###", CultureInfo.InvariantCulture);
            var suffix = SuffixOf(old.AsSpan(start, length));
            written.Remove(start, length).Insert(start, suffix.IsEmpty && number.Contains('.') ? number + form.Suffix : $"{number}{suffix}");
        }

        return written.ToString();
    }

    private static int Whole(float value) => (int)MathF.Round(Math.Clamp(value, 0, 1) * WholePart);

    /// <summary>Red, green, blue and alpha, eight bits each, from the lowest on.</summary>
    private static uint Pack(Vector4 color) => (uint)(Whole(color.X) | Whole(color.Y) << 8 | Whole(color.Z) << 16) | (uint)Whole(color.W) << 24;
}
