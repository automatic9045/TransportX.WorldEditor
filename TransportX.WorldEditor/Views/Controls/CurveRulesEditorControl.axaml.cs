using Avalonia.Controls;

namespace TransportX.WorldEditor.Views.Controls;

/// <summary>
/// Reusable editor control for curve-attached <c>PutExtrusion</c> and <c>PutProp</c> rule lists,
/// bound to <see cref="ViewModels.Editors.CurveRulesEditorViewModel"/>.
/// </summary>
public partial class CurveRulesEditorControl : UserControl
{
    public CurveRulesEditorControl()
    {
        InitializeComponent();
    }
}
