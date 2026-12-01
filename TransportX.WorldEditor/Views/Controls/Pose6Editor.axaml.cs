using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Media;

namespace TransportX.WorldEditor.Views.Controls;

/// <summary>
/// Reusable 6-DOF pose editor (position X/Y/Z and rotation ° X/Y/Z).
/// </summary>
public partial class Pose6Editor : UserControl
{
    public static readonly StyledProperty<string> PositionLabelProperty =
        AvaloniaProperty.Register<Pose6Editor, string>(nameof(PositionLabel), "位置 (X, Y, Z)");

    public static readonly StyledProperty<string> RotationLabelProperty =
        AvaloniaProperty.Register<Pose6Editor, string>(nameof(RotationLabel), "回転 (° X, Y, Z)");

    public static readonly StyledProperty<bool> ShowLabelsProperty =
        AvaloniaProperty.Register<Pose6Editor, bool>(nameof(ShowLabels), true);

    public static readonly StyledProperty<FontWeight> LabelFontWeightProperty =
        AvaloniaProperty.Register<Pose6Editor, FontWeight>(nameof(LabelFontWeight), FontWeight.Normal);

    public static readonly StyledProperty<double> SectionSpacingProperty =
        AvaloniaProperty.Register<Pose6Editor, double>(nameof(SectionSpacing), 6.0);

    public static readonly StyledProperty<double> ColumnSpacingProperty =
        AvaloniaProperty.Register<Pose6Editor, double>(nameof(ColumnSpacing), 4.0);

    public static readonly StyledProperty<bool> IsPositionEnabledProperty =
        AvaloniaProperty.Register<Pose6Editor, bool>(nameof(IsPositionEnabled), true);

    public static readonly StyledProperty<bool> IsRotationEnabledProperty =
        AvaloniaProperty.Register<Pose6Editor, bool>(nameof(IsRotationEnabled), true);

    public static readonly StyledProperty<decimal?> PosXProperty =
        AvaloniaProperty.Register<Pose6Editor, decimal?>(nameof(PosX), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<decimal?> PosYProperty =
        AvaloniaProperty.Register<Pose6Editor, decimal?>(nameof(PosY), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<decimal?> PosZProperty =
        AvaloniaProperty.Register<Pose6Editor, decimal?>(nameof(PosZ), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<decimal?> RotXProperty =
        AvaloniaProperty.Register<Pose6Editor, decimal?>(nameof(RotX), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<decimal?> RotYProperty =
        AvaloniaProperty.Register<Pose6Editor, decimal?>(nameof(RotY), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<decimal?> RotZProperty =
        AvaloniaProperty.Register<Pose6Editor, decimal?>(nameof(RotZ), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<decimal> PositionIncrementProperty =
        AvaloniaProperty.Register<Pose6Editor, decimal>(nameof(PositionIncrement), 0.5m);

    public static readonly StyledProperty<decimal> RotationIncrementProperty =
        AvaloniaProperty.Register<Pose6Editor, decimal>(nameof(RotationIncrement), 5m);

    public static readonly StyledProperty<decimal> RotationYIncrementProperty =
        AvaloniaProperty.Register<Pose6Editor, decimal>(nameof(RotationYIncrement), 15m);

    public static readonly StyledProperty<string> PositionFormatStringProperty =
        AvaloniaProperty.Register<Pose6Editor, string>(nameof(PositionFormatString), "0.###");

    public static readonly StyledProperty<string> RotationFormatStringProperty =
        AvaloniaProperty.Register<Pose6Editor, string>(nameof(RotationFormatString), "0.##");

    public static readonly StyledProperty<string?> PositionWatermarkXProperty =
        AvaloniaProperty.Register<Pose6Editor, string?>(nameof(PositionWatermarkX));

    public static readonly StyledProperty<string?> PositionWatermarkYProperty =
        AvaloniaProperty.Register<Pose6Editor, string?>(nameof(PositionWatermarkY));

    public static readonly StyledProperty<string?> PositionWatermarkZProperty =
        AvaloniaProperty.Register<Pose6Editor, string?>(nameof(PositionWatermarkZ));

    public static readonly StyledProperty<string?> RotationWatermarkXProperty =
        AvaloniaProperty.Register<Pose6Editor, string?>(nameof(RotationWatermarkX));

    public static readonly StyledProperty<string?> RotationWatermarkYProperty =
        AvaloniaProperty.Register<Pose6Editor, string?>(nameof(RotationWatermarkY));

    public static readonly StyledProperty<string?> RotationWatermarkZProperty =
        AvaloniaProperty.Register<Pose6Editor, string?>(nameof(RotationWatermarkZ));

    public Pose6Editor()
    {
        InitializeComponent();
    }

    public string PositionLabel
    {
        get => GetValue(PositionLabelProperty);
        set => SetValue(PositionLabelProperty, value);
    }

    public string RotationLabel
    {
        get => GetValue(RotationLabelProperty);
        set => SetValue(RotationLabelProperty, value);
    }

    public bool ShowLabels
    {
        get => GetValue(ShowLabelsProperty);
        set => SetValue(ShowLabelsProperty, value);
    }

    public FontWeight LabelFontWeight
    {
        get => GetValue(LabelFontWeightProperty);
        set => SetValue(LabelFontWeightProperty, value);
    }

    public double SectionSpacing
    {
        get => GetValue(SectionSpacingProperty);
        set => SetValue(SectionSpacingProperty, value);
    }

    public double ColumnSpacing
    {
        get => GetValue(ColumnSpacingProperty);
        set => SetValue(ColumnSpacingProperty, value);
    }

    public bool IsPositionEnabled
    {
        get => GetValue(IsPositionEnabledProperty);
        set => SetValue(IsPositionEnabledProperty, value);
    }

    public bool IsRotationEnabled
    {
        get => GetValue(IsRotationEnabledProperty);
        set => SetValue(IsRotationEnabledProperty, value);
    }

    public decimal? PosX
    {
        get => GetValue(PosXProperty);
        set => SetValue(PosXProperty, value);
    }

    public decimal? PosY
    {
        get => GetValue(PosYProperty);
        set => SetValue(PosYProperty, value);
    }

    public decimal? PosZ
    {
        get => GetValue(PosZProperty);
        set => SetValue(PosZProperty, value);
    }

    public decimal? RotX
    {
        get => GetValue(RotXProperty);
        set => SetValue(RotXProperty, value);
    }

    public decimal? RotY
    {
        get => GetValue(RotYProperty);
        set => SetValue(RotYProperty, value);
    }

    public decimal? RotZ
    {
        get => GetValue(RotZProperty);
        set => SetValue(RotZProperty, value);
    }

    public decimal PositionIncrement
    {
        get => GetValue(PositionIncrementProperty);
        set => SetValue(PositionIncrementProperty, value);
    }

    public decimal RotationIncrement
    {
        get => GetValue(RotationIncrementProperty);
        set => SetValue(RotationIncrementProperty, value);
    }

    public decimal RotationYIncrement
    {
        get => GetValue(RotationYIncrementProperty);
        set => SetValue(RotationYIncrementProperty, value);
    }

    public string PositionFormatString
    {
        get => GetValue(PositionFormatStringProperty);
        set => SetValue(PositionFormatStringProperty, value);
    }

    public string RotationFormatString
    {
        get => GetValue(RotationFormatStringProperty);
        set => SetValue(RotationFormatStringProperty, value);
    }

    public string? PositionWatermarkX
    {
        get => GetValue(PositionWatermarkXProperty);
        set => SetValue(PositionWatermarkXProperty, value);
    }

    public string? PositionWatermarkY
    {
        get => GetValue(PositionWatermarkYProperty);
        set => SetValue(PositionWatermarkYProperty, value);
    }

    public string? PositionWatermarkZ
    {
        get => GetValue(PositionWatermarkZProperty);
        set => SetValue(PositionWatermarkZProperty, value);
    }

    public string? RotationWatermarkX
    {
        get => GetValue(RotationWatermarkXProperty);
        set => SetValue(RotationWatermarkXProperty, value);
    }

    public string? RotationWatermarkY
    {
        get => GetValue(RotationWatermarkYProperty);
        set => SetValue(RotationWatermarkYProperty, value);
    }

    public string? RotationWatermarkZ
    {
        get => GetValue(RotationWatermarkZProperty);
        set => SetValue(RotationWatermarkZProperty, value);
    }
}
