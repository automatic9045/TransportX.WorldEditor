using System;
using System.Collections.Generic;
using System.Globalization;

namespace TransportX.WorldEditor.Core.Validation;

/// <summary>
/// Centralizes sequential unique key, identifier, variable, and file-name generation.
/// </summary>
public static class UniqueKeyUtilities
{
    /// <summary>
    /// Generates a numbered key <c>{prefix}{n}</c> (optionally formatted via <paramref name="numberFormat"/>)
    /// that does not collide with any non-empty key in <paramref name="existingKeys"/>.
    /// </summary>
    public static string GenerateNumberedKey(
        string prefix,
        IEnumerable<string?> existingKeys,
        int startIndex = 1,
        string? numberFormat = null,
        StringComparer? comparer = null)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        ArgumentNullException.ThrowIfNull(existingKeys);

        HashSet<string> used = new(comparer ?? StringComparer.Ordinal);
        foreach (string? key in existingKeys)
        {
            if (!string.IsNullOrWhiteSpace(key))
            {
                used.Add(key.Trim());
            }
        }

        int n = startIndex;
        while (true)
        {
            string suffix = string.IsNullOrEmpty(numberFormat)
                ? n.ToString(CultureInfo.InvariantCulture)
                : n.ToString(numberFormat, CultureInfo.InvariantCulture);
            string candidate = $"{prefix}{suffix}";
            if (!used.Contains(candidate))
            {
                return candidate;
            }

            n++;
        }
    }

    /// <summary>
    /// Allocates and registers a unique name in <paramref name="usedNames"/>, trying
    /// <paramref name="baseName"/> first and then <c>{baseName}{separator}{n}</c>.
    /// </summary>
    public static string AllocateUniqueName(
        string baseName,
        HashSet<string> usedNames,
        string separator = "_",
        int startSuffix = 2)
    {
        ArgumentNullException.ThrowIfNull(baseName);
        ArgumentNullException.ThrowIfNull(usedNames);

        string candidate = baseName;
        int suffix = startSuffix;
        while (!usedNames.Add(candidate))
        {
            candidate = $"{baseName}{separator}{suffix}";
            suffix++;
        }

        return candidate;
    }

    /// <summary>
    /// Generates a unique file name <c>{baseName}{extension}</c>, then <c>{baseName}{n}{extension}</c>
    /// until <paramref name="exists"/> returns <see langword="false"/>.
    /// </summary>
    public static string BuildUniqueFileName(
        string baseName,
        string extension,
        Func<string, bool> exists,
        int startSuffix = 2)
    {
        ArgumentNullException.ThrowIfNull(baseName);
        ArgumentNullException.ThrowIfNull(extension);
        ArgumentNullException.ThrowIfNull(exists);

        string candidate = $"{baseName}{extension}";
        int n = startSuffix;
        while (exists(candidate))
        {
            candidate = $"{baseName}{n}{extension}";
            n++;
        }

        return candidate;
    }
}
