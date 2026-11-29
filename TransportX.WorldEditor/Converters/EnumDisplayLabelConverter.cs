using System;
using System.Globalization;
using Avalonia.Data.Converters;
using TransportX.WorldEditor.Core.Localization;

namespace TransportX.WorldEditor.Converters;

/// <summary>
/// Converts supported domain enum values into unified Japanese display strings via <see cref="EditorDisplayLabels"/>.
/// </summary>
public sealed class EnumDisplayLabelConverter : IValueConverter
{
    /// <inheritdoc/>
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return EditorDisplayLabels.FormatEnum(value);
    }

    /// <inheritdoc/>
    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}
