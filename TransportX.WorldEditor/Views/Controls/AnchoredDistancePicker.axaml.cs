using System.Collections;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;

namespace TransportX.WorldEditor.Views.Controls;

/// <summary>
/// Reusable 3-part <c>AnchoredDistance</c> picker (mode selector, anchor ID selector, offset numeric input,
/// optional null toggle, and resolved-distance hint).
/// </summary>
public partial class AnchoredDistancePicker : UserControl
{
    public static readonly StyledProperty<string> TitleProperty =
        AvaloniaProperty.Register<AnchoredDistancePicker, string>(nameof(Title), "位置");

    public static readonly StyledProperty<bool> CanToggleNullProperty =
        AvaloniaProperty.Register<AnchoredDistancePicker, bool>(nameof(CanToggleNull), false);

    public static readonly StyledProperty<bool> HasDistanceProperty =
        AvaloniaProperty.Register<AnchoredDistancePicker, bool>(nameof(HasDistance), true, defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<IEnumerable?> ModeLabelsProperty =
        AvaloniaProperty.Register<AnchoredDistancePicker, IEnumerable?>(nameof(ModeLabels));

    public static readonly StyledProperty<int> ModeIndexProperty =
        AvaloniaProperty.Register<AnchoredDistancePicker, int>(nameof(ModeIndex), 0, defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<bool> IsRelativeProperty =
        AvaloniaProperty.Register<AnchoredDistancePicker, bool>(nameof(IsRelative), false);

    public static readonly StyledProperty<IEnumerable?> AvailableAnchorNamesProperty =
        AvaloniaProperty.Register<AnchoredDistancePicker, IEnumerable?>(nameof(AvailableAnchorNames));

    public static readonly StyledProperty<string?> AnchorIdProperty =
        AvaloniaProperty.Register<AnchoredDistancePicker, string?>(nameof(AnchorId), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<decimal?> OffsetProperty =
        AvaloniaProperty.Register<AnchoredDistancePicker, decimal?>(nameof(Offset), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<string?> ResolvedHintProperty =
        AvaloniaProperty.Register<AnchoredDistancePicker, string?>(nameof(ResolvedHint));

    public AnchoredDistancePicker()
    {
        InitializeComponent();
    }

    public string Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public bool CanToggleNull
    {
        get => GetValue(CanToggleNullProperty);
        set => SetValue(CanToggleNullProperty, value);
    }

    public bool HasDistance
    {
        get => GetValue(HasDistanceProperty);
        set => SetValue(HasDistanceProperty, value);
    }

    public IEnumerable? ModeLabels
    {
        get => GetValue(ModeLabelsProperty);
        set => SetValue(ModeLabelsProperty, value);
    }

    public int ModeIndex
    {
        get => GetValue(ModeIndexProperty);
        set => SetValue(ModeIndexProperty, value);
    }

    public bool IsRelative
    {
        get => GetValue(IsRelativeProperty);
        set => SetValue(IsRelativeProperty, value);
    }

    public IEnumerable? AvailableAnchorNames
    {
        get => GetValue(AvailableAnchorNamesProperty);
        set => SetValue(AvailableAnchorNamesProperty, value);
    }

    public string? AnchorId
    {
        get => GetValue(AnchorIdProperty);
        set => SetValue(AnchorIdProperty, value);
    }

    public decimal? Offset
    {
        get => GetValue(OffsetProperty);
        set => SetValue(OffsetProperty, value);
    }

    public string? ResolvedHint
    {
        get => GetValue(ResolvedHintProperty);
        set => SetValue(ResolvedHintProperty, value);
    }
}
