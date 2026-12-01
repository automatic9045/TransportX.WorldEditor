using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;

namespace TransportX.WorldEditor.Views.Controls;

/// <summary>
/// Reusable world pose editor combining chunk index (X, Z) and local 6-DOF pose (X, Y, Z, Rot X, Y, Z).
/// </summary>
public partial class WorldPoseEditor : UserControl
{
    public static readonly StyledProperty<string> ChunkLabelProperty =
        AvaloniaProperty.Register<WorldPoseEditor, string>(nameof(ChunkLabel), "チャンク (X, Z)");

    public static readonly StyledProperty<string> PositionLabelProperty =
        AvaloniaProperty.Register<WorldPoseEditor, string>(nameof(PositionLabel), "チャンク内座標 (X, Y, Z)");

    public static readonly StyledProperty<string> RotationLabelProperty =
        AvaloniaProperty.Register<WorldPoseEditor, string>(nameof(RotationLabel), "回転 (° X, Y, Z)");

    public static readonly StyledProperty<decimal?> ChunkXProperty =
        AvaloniaProperty.Register<WorldPoseEditor, decimal?>(nameof(ChunkX), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<decimal?> ChunkZProperty =
        AvaloniaProperty.Register<WorldPoseEditor, decimal?>(nameof(ChunkZ), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<decimal?> LocalXProperty =
        AvaloniaProperty.Register<WorldPoseEditor, decimal?>(nameof(LocalX), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<decimal?> LocalYProperty =
        AvaloniaProperty.Register<WorldPoseEditor, decimal?>(nameof(LocalY), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<decimal?> LocalZProperty =
        AvaloniaProperty.Register<WorldPoseEditor, decimal?>(nameof(LocalZ), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<decimal?> RotXProperty =
        AvaloniaProperty.Register<WorldPoseEditor, decimal?>(nameof(RotX), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<decimal?> RotYProperty =
        AvaloniaProperty.Register<WorldPoseEditor, decimal?>(nameof(RotY), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<decimal?> RotZProperty =
        AvaloniaProperty.Register<WorldPoseEditor, decimal?>(nameof(RotZ), defaultBindingMode: BindingMode.TwoWay);

    public WorldPoseEditor()
    {
        InitializeComponent();
    }

    public string ChunkLabel
    {
        get => GetValue(ChunkLabelProperty);
        set => SetValue(ChunkLabelProperty, value);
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

    public decimal? ChunkX
    {
        get => GetValue(ChunkXProperty);
        set => SetValue(ChunkXProperty, value);
    }

    public decimal? ChunkZ
    {
        get => GetValue(ChunkZProperty);
        set => SetValue(ChunkZProperty, value);
    }

    public decimal? LocalX
    {
        get => GetValue(LocalXProperty);
        set => SetValue(LocalXProperty, value);
    }

    public decimal? LocalY
    {
        get => GetValue(LocalYProperty);
        set => SetValue(LocalYProperty, value);
    }

    public decimal? LocalZ
    {
        get => GetValue(LocalZProperty);
        set => SetValue(LocalZProperty, value);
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
}
