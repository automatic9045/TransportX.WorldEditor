using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace TransportX.WorldEditor.Core.Validation;

/// <summary>
/// Cross-platform filename sanitization utilities including Windows reserved device names.
/// </summary>
public static class FileNameUtilities
{
    private static readonly HashSet<string> WindowsReservedFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    public static string SanitizeFileName(string? raw, string fallback = "Template")
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return fallback;
        }

        string trimmed = raw.Trim();
        ReadOnlySpan<char> invalidChars = Path.GetInvalidFileNameChars();
        StringBuilder sb = new(trimmed.Length);
        foreach (char c in trimmed)
        {
            if (char.IsControl(c)
                || c == '/'
                || c == '\\'
                || c == ':'
                || c == '*'
                || c == '?'
                || c == '"'
                || c == '<'
                || c == '>'
                || c == '|'
                || 0 <= invalidChars.IndexOf(c))
            {
                sb.Append('_');
            }
            else
            {
                sb.Append(c);
            }
        }

        string cleaned = sb.ToString().TrimEnd('.', ' ');
        if (string.IsNullOrEmpty(cleaned) || cleaned == "." || cleaned == "..")
        {
            return fallback;
        }

        if (WindowsReservedFileNames.Contains(cleaned))
        {
            return $"{cleaned}_";
        }

        return cleaned;
    }
}
