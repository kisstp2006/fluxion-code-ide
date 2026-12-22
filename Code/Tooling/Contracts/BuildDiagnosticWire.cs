// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Globalization;
using System.Text;

namespace Fluxion.Code.Tooling.Contracts;

public static class BuildDiagnosticWire
{
    private const string Prefix = "Fluxion.Build.Diagnostic/";
    private const char Separator = '|';

    public static string Write(bool error, string? code, string? message, string? file, int line, int column, string? project) =>
        string.Join(Separator, Prefix, error ? "error" : "warning", Encode(code), Encode(message),
            Encode(file), line.ToString(CultureInfo.InvariantCulture), column.ToString(CultureInfo.InvariantCulture), Encode(project));

    public static bool TryRead(string value, out (bool Error, string Code, string Message, string File, int Line, int Column, string Project) diagnostic)
    {
        diagnostic = default;
        if (!value.StartsWith(Prefix, StringComparison.Ordinal)) return false;
        var fields = value.Split(Separator);
        if (fields.Length != 8 || fields[1] is not ("error" or "warning") ||
            !int.TryParse(fields[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out var line) ||
            !int.TryParse(fields[6], NumberStyles.Integer, CultureInfo.InvariantCulture, out var column)) return false;
        try
        {
            diagnostic = (fields[1] == "error", Decode(fields[2]), Decode(fields[3]), Decode(fields[4]), line, column, Decode(fields[7]));
            return true;
        }
        catch (FormatException) { return false; }
    }

    private static string Encode(string? value) => Convert.ToBase64String(Encoding.UTF8.GetBytes(value ?? string.Empty));
    private static string Decode(string value) => Encoding.UTF8.GetString(Convert.FromBase64String(value));
}
