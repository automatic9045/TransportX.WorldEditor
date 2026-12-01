using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;

namespace TransportX.WorldEditor.Views.Controls;

/// <summary>
/// Reusable compact 3-axis numeric editor (X, Y, Z) with deferred LostFocus/Enter commit.
/// </summary>
public partial class Vector3Editor : UserControl
{
    public static readonly StyledProperty<decimal?> XProperty =
        AvaloniaProperty.Register<Vector3Editor, decimal?>(nameof(X), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<decimal?> YProperty =
        AvaloniaProperty.Register<Vector3Editor, decimal?>(nameof(Y), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<decimal?> ZProperty =
        AvaloniaProperty.Register<Vector3Editor, decimal?>(nameof(Z), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<decimal> IncrementProperty =
        AvaloniaProperty.Register<Vector3Editor, decimal>(nameof(Increment), 0.5m);

    public static readonly StyledProperty<decimal> YIncrementProperty =
        AvaloniaProperty.Register<Vector3Editor, decimal>(nameof(YIncrement), 0.5m);

    public static readonly StyledProperty<string> FormatStringProperty =
        AvaloniaProperty.Register<Vector3Editor, string>(nameof(FormatString), "0.###");

    public static readonly StyledProperty<double> ColumnSpacingProperty =
        AvaloniaProperty.Register<Vector3Editor, double>(nameof(ColumnSpacing), 6.0);

    public static readonly StyledProperty<string?> WatermarkXProperty =
        AvaloniaProperty.Register<Vector3Editor, string?>(nameof(WatermarkX));

    public static readonly StyledProperty<string?> WatermarkYProperty =
        AvaloniaProperty.Register<Vector3Editor, string?>(nameof(WatermarkY));

    public static readonly StyledProperty<string?> WatermarkZProperty =
        AvaloniaProperty.Register<Vector3Editor, string?>(nameof(WatermarkZ));

    public Vector3Editor()
    {
        InitializeComponent();
    }

    public decimal? X
    {
        get => GetValue(XProperty);
        set => SetValue(XProperty, value);
    }

    public decimal? Y
    {
        get => GetValue(YProperty);
        set => SetValue(YProperty, value);
    }

    public decimal? Z
    {
        get => GetValue(ZProperty);
        set => SetValue(ZProperty, value);
    }

    public decimal Increment
    {
        get => GetValue(IncrementProperty);
        set => SetValue(IncrementProperty, value);
    }

    public decimal YIncrement
    {
        get => GetValue(YIncrementProperty);
        set => SetValue(YIncrementProperty, value);
    }

    public string FormatString
    {
        get => GetValue(FormatStringProperty);
        set => SetValue(FormatStringProperty, value);
    }

    public double ColumnSpacing
    {
        get => GetValue(ColumnSpacingProperty);
        set => SetValue(ColumnSpacingProperty, value);
    }

    public string? WatermarkX
    {
        get => GetValue(WatermarkXProperty);
        set => SetValue(WatermarkXProperty, value);
    }

    public string? WatermarkY
    {
        get => GetValue(WatermarkYProperty);
        set => SetValue(WatermarkYProperty, value);
    }

    public string? WatermarkZ
    {
        get => GetValue(WatermarkZProperty);
        set => SetValue(WatermarkZProperty, value);
    }
}
