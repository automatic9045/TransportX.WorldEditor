using System.ComponentModel;
using TransportX.WorldEditor.Core.Models.Network;

namespace TransportX.WorldEditor.ViewModels.Editors;

/// <summary>
/// Row wrapper for a <see cref="CrossSectionVertexModel"/>.
/// </summary>
public sealed class CrossSectionVertexRow : INotifyPropertyChanged
{
    private int IndexValue;

    public event PropertyChangedEventHandler? PropertyChanged;

    public int Index => IndexValue;
    public CrossSectionVertexModel Model { get; }
    public string Summary => $"{Model.Key} ({Model.X:0.###}, {Model.Y:0.###}) N=({Model.NormalX:0.##}, {Model.NormalY:0.##}) U={Model.U:0.###}";

    public CrossSectionVertexRow(int index, CrossSectionVertexModel model)
    {
        IndexValue = index;
        Model = model;
    }

    public void UpdateIndex(int index)
    {
        IndexValue = index;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }
}

/// <summary>
/// Row wrapper for a <see cref="CrossSectionSurfaceModel"/>.
/// </summary>
public sealed class CrossSectionSurfaceRow : INotifyPropertyChanged
{
    private int IndexValue;

    public event PropertyChangedEventHandler? PropertyChanged;

    public int Index => IndexValue;
    public CrossSectionSurfaceModel Model { get; }
    public string Summary => $"[{IndexValue}] {Model.MaterialName} ({Model.VertexKeys.Count}頂点 / 物理材質:{Model.ColliderMaterialName ?? "なし"})";

    public CrossSectionSurfaceRow(int index, CrossSectionSurfaceModel model)
    {
        IndexValue = index;
        Model = model;
    }

    public void UpdateIndex(int index)
    {
        IndexValue = index;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }
}
