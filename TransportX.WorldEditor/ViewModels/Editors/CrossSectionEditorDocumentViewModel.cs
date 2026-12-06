using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using R3;
using TransportX.WorldEditor.Core.Commands;
using TransportX.WorldEditor.Core.Models;
using TransportX.WorldEditor.Core.Models.Network;
using TransportX.WorldEditor.Core.Validation;
using TransportX.WorldEditor.Services;
using TransportX.WorldEditor.ViewModels.Dock;

namespace TransportX.WorldEditor.ViewModels.Editors;

/// <summary>
/// Document ViewModel for the interactive 2D <c>CrossSection</c> editor with real-time single-ColliderMaterial validation.
/// </summary>
public sealed partial class CrossSectionEditorDocumentViewModel : EditorDocumentBase
{
    private readonly WorldWorkspaceService Workspace;
    private readonly IFileDialogService DialogService;
    private bool IsSyncing;
    private bool IsUpdatingList;
    private bool IsCommitting;

    public string CrossSectionKey { get; }
    public BindableReactiveProperty<string> EditableCrossSectionKey { get; }
    public IReadOnlyList<TextureSampleModeModel> SampleModes { get; } = Enum.GetValues<TextureSampleModeModel>();

    public BindableReactiveProperty<bool> HasColliderConflictError { get; }
    public BindableReactiveProperty<string> ValidationBannerText { get; }
    public BindableReactiveProperty<bool> HasValidationBanner { get; }

    public BindableReactiveProperty<int> PreviewVersion { get; }
    public BindableReactiveProperty<bool> Is3DPreviewMode { get; }
    public BindableReactiveProperty<bool> UseCurvedPreview { get; }
    public BindableReactiveProperty<bool> Show3DColliderOverlay { get; }

    public ReactiveCommand<Unit> SwitchTo2DPreviewCommand { get; }
    public ReactiveCommand<Unit> SwitchTo3DPreviewCommand { get; }
    public ReactiveCommand<Unit> Reset3DPreviewCameraCommand { get; }
    public ReactiveCommand<Unit> RenameCrossSectionCommand { get; }
    public event Action? Reset3DCameraRequested;

    public ObservableCollection<CrossSectionVertexRow> Vertices { get; } = new();
    public ObservableCollection<CrossSectionSurfaceRow> Surfaces { get; } = new();
    public ObservableCollection<CrossSectionMaterialModel> Materials { get; } = new();
    public ObservableCollection<CrossSectionColliderMaterialModel> ColliderMaterials { get; } = new();
    public ObservableCollection<string> AvailableMaterialNames { get; } = new();
    public ObservableCollection<string> AvailableColliderMaterialOptions { get; } = new();
    public ObservableCollection<string> AvailableVertexKeys { get; } = new();
    // Selected Vertex state
    public BindableReactiveProperty<CrossSectionVertexRow?> SelectedVertex { get; }
    public BindableReactiveProperty<bool> HasSelectedVertex { get; }
    public BindableReactiveProperty<string> VertexKey { get; }
    public BindableReactiveProperty<decimal?> VertexX { get; }
    public BindableReactiveProperty<decimal?> VertexY { get; }
    public BindableReactiveProperty<decimal?> NormalX { get; }
    public BindableReactiveProperty<decimal?> NormalY { get; }
    public BindableReactiveProperty<decimal?> VertexU { get; }
    public BindableReactiveProperty<string> VertexColorHex { get; }

    // Selected Surface state
    public BindableReactiveProperty<CrossSectionSurfaceRow?> SelectedSurface { get; }
    public BindableReactiveProperty<bool> HasSelectedSurface { get; }
    public BindableReactiveProperty<decimal?> SurfaceVInterval { get; }
    public BindableReactiveProperty<decimal?> SurfaceVOffset { get; }
    public BindableReactiveProperty<string> SurfaceMaterialName { get; }
    public BindableReactiveProperty<string> SurfaceColliderOption { get; }
    public ObservableCollection<string> SelectedSurfaceVertexKeys { get; } = new();
    public BindableReactiveProperty<int> SelectedSurfaceVertexIndex { get; }
    public BindableReactiveProperty<string> VertexKeyToAdd { get; }

    // Selected Material state
    public BindableReactiveProperty<CrossSectionMaterialModel?> SelectedMaterial { get; }
    public BindableReactiveProperty<bool> HasSelectedMaterial { get; }
    public BindableReactiveProperty<string> MaterialName { get; }
    public BindableReactiveProperty<string> MaterialBaseColorHex { get; }
    public BindableReactiveProperty<double> MaterialMetallic { get; }
    public BindableReactiveProperty<decimal?> MaterialMetallicNumeric { get; }
    public BindableReactiveProperty<double> MaterialRoughness { get; }
    public BindableReactiveProperty<decimal?> MaterialRoughnessNumeric { get; }
    public BindableReactiveProperty<string> MaterialEmissiveHex { get; }
    public BindableReactiveProperty<decimal?> MaterialEmissiveStrength { get; }
    public BindableReactiveProperty<string> BaseColorTexPath { get; }
    public BindableReactiveProperty<string> NormalTexPath { get; }
    public BindableReactiveProperty<string> OcclusionTexPath { get; }
    public BindableReactiveProperty<string> RoughnessTexPath { get; }
    public BindableReactiveProperty<string> MetallicTexPath { get; }
    public BindableReactiveProperty<string> EmissiveTexPath { get; }
    public BindableReactiveProperty<TextureSampleModeModel> BaseColorTexMode { get; }
    public BindableReactiveProperty<TextureSampleModeModel> EmissiveTexMode { get; }

    // Selected ColliderMaterial state
    public BindableReactiveProperty<CrossSectionColliderMaterialModel?> SelectedColliderMaterial { get; }
    public BindableReactiveProperty<bool> HasSelectedColliderMaterial { get; }
    public BindableReactiveProperty<string> ColliderName { get; }
    public BindableReactiveProperty<decimal?> ColliderFriction { get; }
    public BindableReactiveProperty<decimal?> ColliderMaxRecovery { get; }
    public BindableReactiveProperty<decimal?> ColliderSpringFreq { get; }
    public BindableReactiveProperty<decimal?> ColliderSpringDamping { get; }

    public ReactiveCommand<Unit> AddVertexCommand { get; }
    public ReactiveCommand<Unit> RemoveVertexCommand { get; }
    public ReactiveCommand<Unit> MoveVertexUpCommand { get; }
    public ReactiveCommand<Unit> MoveVertexDownCommand { get; }
    public ReactiveCommand<Unit> NormalizeVertexNormalCommand { get; }

    public ReactiveCommand<Unit> AddSurfaceCommand { get; }
    public ReactiveCommand<Unit> RemoveSurfaceCommand { get; }
    public ReactiveCommand<Unit> MoveSurfaceUpCommand { get; }
    public ReactiveCommand<Unit> MoveSurfaceDownCommand { get; }
    public ReactiveCommand<Unit> AddVertexRefToSurfaceCommand { get; }
    public ReactiveCommand<Unit> RemoveVertexRefFromSurfaceCommand { get; }

    public ReactiveCommand<Unit> AddMaterialCommand { get; }
    public ReactiveCommand<Unit> RemoveMaterialCommand { get; }
    public ReactiveCommand<Unit> MoveMaterialUpCommand { get; }
    public ReactiveCommand<Unit> MoveMaterialDownCommand { get; }
    public ReactiveCommand<string> BrowseTextureCommand { get; }

    public ReactiveCommand<Unit> AddColliderMaterialCommand { get; }
    public ReactiveCommand<Unit> RemoveColliderMaterialCommand { get; }
    public ReactiveCommand<Unit> MoveColliderMaterialUpCommand { get; }
    public ReactiveCommand<Unit> MoveColliderMaterialDownCommand { get; }

    public CrossSectionEditorDocumentViewModel(
        WorldWorkspaceService workspace,
        IFileDialogService dialogService,
        string crossSectionKey)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(dialogService);
        ArgumentNullException.ThrowIfNull(crossSectionKey);

        Workspace = workspace;
        DialogService = dialogService;
        CrossSectionKey = crossSectionKey;
        EditableCrossSectionKey = new BindableReactiveProperty<string>(crossSectionKey).AddTo(Disposables);
        Id = $"Doc_CrossSection_{crossSectionKey}";
        Title = $"断面: {crossSectionKey}";

        HasColliderConflictError = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        ValidationBannerText = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        HasValidationBanner = new BindableReactiveProperty<bool>(false).AddTo(Disposables);

        PreviewVersion = new BindableReactiveProperty<int>(0).AddTo(Disposables);
        Is3DPreviewMode = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        UseCurvedPreview = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        Show3DColliderOverlay = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        SwitchTo2DPreviewCommand = new ReactiveCommand<Unit>(_ => Is3DPreviewMode.Value = false).AddTo(Disposables);
        SwitchTo3DPreviewCommand = new ReactiveCommand<Unit>(_ => Is3DPreviewMode.Value = true).AddTo(Disposables);
        Reset3DPreviewCameraCommand = new ReactiveCommand<Unit>(_ => Reset3DCameraRequested?.Invoke()).AddTo(Disposables);
        RenameCrossSectionCommand = new ReactiveCommand<Unit>(_ => Workspace.RenameCrossSection(CrossSectionKey, EditableCrossSectionKey.Value)).AddTo(Disposables);

        SelectedVertex = new BindableReactiveProperty<CrossSectionVertexRow?>(null).AddTo(Disposables);
        HasSelectedVertex = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        VertexKey = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        VertexX = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        VertexY = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        NormalX = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        NormalY = new BindableReactiveProperty<decimal?>(1m).AddTo(Disposables);
        VertexU = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        VertexColorHex = new BindableReactiveProperty<string>("#FFFFFF").AddTo(Disposables);

        SelectedSurface = new BindableReactiveProperty<CrossSectionSurfaceRow?>(null).AddTo(Disposables);
        HasSelectedSurface = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        SurfaceVInterval = new BindableReactiveProperty<decimal?>(1m).AddTo(Disposables);
        SurfaceVOffset = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        SurfaceMaterialName = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        SurfaceColliderOption = new BindableReactiveProperty<string>("(None)").AddTo(Disposables);
        SelectedSurfaceVertexIndex = new BindableReactiveProperty<int>(-1).AddTo(Disposables);
        VertexKeyToAdd = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);

        SelectedMaterial = new BindableReactiveProperty<CrossSectionMaterialModel?>(null).AddTo(Disposables);
        HasSelectedMaterial = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        MaterialName = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        MaterialBaseColorHex = new BindableReactiveProperty<string>("#FFFFFF").AddTo(Disposables);
        MaterialMetallic = new BindableReactiveProperty<double>(0.0).AddTo(Disposables);
        MaterialMetallicNumeric = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        MaterialRoughness = new BindableReactiveProperty<double>(1.0).AddTo(Disposables);
        MaterialRoughnessNumeric = new BindableReactiveProperty<decimal?>(1m).AddTo(Disposables);
        MaterialEmissiveHex = new BindableReactiveProperty<string>("#FFFFFF").AddTo(Disposables);
        MaterialEmissiveStrength = new BindableReactiveProperty<decimal?>(1m).AddTo(Disposables);
        BaseColorTexPath = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        NormalTexPath = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        OcclusionTexPath = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        RoughnessTexPath = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        MetallicTexPath = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        EmissiveTexPath = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        BaseColorTexMode = new BindableReactiveProperty<TextureSampleModeModel>(TextureSampleModeModel.Texture).AddTo(Disposables);
        EmissiveTexMode = new BindableReactiveProperty<TextureSampleModeModel>(TextureSampleModeModel.Texture).AddTo(Disposables);

        SelectedColliderMaterial = new BindableReactiveProperty<CrossSectionColliderMaterialModel?>(null).AddTo(Disposables);
        HasSelectedColliderMaterial = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        ColliderName = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        ColliderFriction = new BindableReactiveProperty<decimal?>(1m).AddTo(Disposables);
        ColliderMaxRecovery = new BindableReactiveProperty<decimal?>(5m).AddTo(Disposables);
        ColliderSpringFreq = new BindableReactiveProperty<decimal?>(30m).AddTo(Disposables);
        ColliderSpringDamping = new BindableReactiveProperty<decimal?>(1m).AddTo(Disposables);

        SelectedVertex.Subscribe(_ => { if (!IsUpdatingList) SyncVertexInspector(); }).AddTo(Disposables);
        SelectedSurface.Subscribe(_ => { if (!IsUpdatingList) SyncSurfaceInspector(); }).AddTo(Disposables);
        SelectedMaterial.Subscribe(_ => { if (!IsUpdatingList) SyncMaterialInspector(); }).AddTo(Disposables);
        SelectedColliderMaterial.Subscribe(_ => { if (!IsUpdatingList) SyncColliderInspector(); }).AddTo(Disposables);

        HookCommit(VertexKey, CommitVertexEdit);
        HookCommit(VertexX, CommitVertexEdit);
        HookCommit(VertexY, CommitVertexEdit);
        HookCommit(NormalX, CommitVertexEdit);
        HookCommit(NormalY, CommitVertexEdit);
        HookCommit(VertexU, CommitVertexEdit);
        HookCommit(VertexColorHex, CommitVertexEdit);

        HookCommit(SurfaceVInterval, CommitSurfaceEdit);
        HookCommit(SurfaceVOffset, CommitSurfaceEdit);
        HookCommit(SurfaceMaterialName, CommitSurfaceEdit);
        HookCommit(SurfaceColliderOption, CommitSurfaceEdit);

        HookCommit(MaterialName, CommitMaterialEdit);
        HookCommit(MaterialBaseColorHex, CommitMaterialEdit);
        HookNormalizedMaterialRange(MaterialMetallic, MaterialMetallicNumeric);
        HookNormalizedMaterialRange(MaterialRoughness, MaterialRoughnessNumeric);
        HookCommit(MaterialEmissiveHex, CommitMaterialEdit);
        HookCommit(MaterialEmissiveStrength, CommitMaterialEdit);
        HookCommit(BaseColorTexPath, CommitMaterialEdit);
        HookCommit(NormalTexPath, CommitMaterialEdit);
        HookCommit(OcclusionTexPath, CommitMaterialEdit);
        HookCommit(RoughnessTexPath, CommitMaterialEdit);
        HookCommit(MetallicTexPath, CommitMaterialEdit);
        HookCommit(EmissiveTexPath, CommitMaterialEdit);
        HookCommit(BaseColorTexMode, CommitMaterialEdit);
        HookCommit(EmissiveTexMode, CommitMaterialEdit);

        HookCommit(ColliderName, CommitColliderEdit);
        HookCommit(ColliderFriction, CommitColliderEdit);
        HookCommit(ColliderMaxRecovery, CommitColliderEdit);
        HookCommit(ColliderSpringFreq, CommitColliderEdit);
        HookCommit(ColliderSpringDamping, CommitColliderEdit);

        AddVertexCommand = new ReactiveCommand<Unit>(_ => AddVertex()).AddTo(Disposables);
        RemoveVertexCommand = new ReactiveCommand<Unit>(_ => RemoveSelectedVertex()).AddTo(Disposables);
        MoveVertexUpCommand = new ReactiveCommand<Unit>(_ => MoveSelectedVertex(-1)).AddTo(Disposables);
        MoveVertexDownCommand = new ReactiveCommand<Unit>(_ => MoveSelectedVertex(1)).AddTo(Disposables);
        NormalizeVertexNormalCommand = new ReactiveCommand<Unit>(_ => NormalizeSelectedVertexNormal()).AddTo(Disposables);

        AddSurfaceCommand = new ReactiveCommand<Unit>(_ => AddSurface()).AddTo(Disposables);
        RemoveSurfaceCommand = new ReactiveCommand<Unit>(_ => RemoveSelectedSurface()).AddTo(Disposables);
        MoveSurfaceUpCommand = new ReactiveCommand<Unit>(_ => MoveSelectedSurface(-1)).AddTo(Disposables);
        MoveSurfaceDownCommand = new ReactiveCommand<Unit>(_ => MoveSelectedSurface(1)).AddTo(Disposables);
        AddVertexRefToSurfaceCommand = new ReactiveCommand<Unit>(_ => AddVertexRefToSelectedSurface()).AddTo(Disposables);
        RemoveVertexRefFromSurfaceCommand = new ReactiveCommand<Unit>(_ => RemoveSelectedVertexRefFromSurface()).AddTo(Disposables);

        AddMaterialCommand = new ReactiveCommand<Unit>(_ => AddMaterial()).AddTo(Disposables);
        RemoveMaterialCommand = new ReactiveCommand<Unit>(_ => RemoveSelectedMaterial()).AddTo(Disposables);
        MoveMaterialUpCommand = new ReactiveCommand<Unit>(_ => MoveSelectedMaterial(-1)).AddTo(Disposables);
        MoveMaterialDownCommand = new ReactiveCommand<Unit>(_ => MoveSelectedMaterial(1)).AddTo(Disposables);
        BrowseTextureCommand = new ReactiveCommand<string>(slotName => { _ = BrowseTextureAsync(slotName); }).AddTo(Disposables);

        AddColliderMaterialCommand = new ReactiveCommand<Unit>(_ => AddColliderMaterial()).AddTo(Disposables);
        RemoveColliderMaterialCommand = new ReactiveCommand<Unit>(_ => RemoveSelectedColliderMaterial()).AddTo(Disposables);
        MoveColliderMaterialUpCommand = new ReactiveCommand<Unit>(_ => MoveSelectedColliderMaterial(-1)).AddTo(Disposables);
        MoveColliderMaterialDownCommand = new ReactiveCommand<Unit>(_ => MoveSelectedColliderMaterial(1)).AddTo(Disposables);

        Workspace.ProjectRevision.Subscribe(_ => SyncFromModel()).AddTo(Disposables);
        SyncFromModel();
        BindDirtyTitle(
            Workspace,
            $"断面: {CrossSectionKey}",
            (_, target) =>
            {
                if (target.Kind != WorldFileKind.CrossSectionXml)
                {
                    return false;
                }

                CrossSectionDocument? doc = GetDocument();
                return doc is not null && string.Equals(
                    WorldProject.NormalizeRelativePath(target.RelativePath),
                    WorldProject.NormalizeRelativePath(doc.RelativePath),
                    StringComparison.OrdinalIgnoreCase);
            });
    }

    private void HookCommit<T>(BindableReactiveProperty<T> prop, Action commitAction)
    {
        prop.Skip(1).Subscribe(_ =>
        {
            if (!IsSyncing)
            {
                commitAction();
            }
        }).AddTo(Disposables);
    }

    private bool MoveDocListItem<T>(IList<T> list, int oldIndex, int delta, string description)
    {
        CrossSectionDocument? doc = GetDocument();
        int newIndex = oldIndex + delta;
        if (doc is null || oldIndex < 0 || list.Count <= oldIndex || newIndex < 0 || list.Count <= newIndex)
        {
            return false;
        }

        T item = list[oldIndex];
        WorldFileTarget target = new(WorldFileKind.CrossSectionXml, WorldProject.NormalizeRelativePath(doc.RelativePath));
        Workspace.Execute(new DelegateEditorCommand(
            description,
            InvalidationScope.TemplateDependents,
            target,
            () =>
            {
                list.RemoveAt(oldIndex);
                list.Insert(newIndex, item);
            },
            () =>
            {
                list.RemoveAt(newIndex);
                list.Insert(oldIndex, item);
            }));

        return true;
    }


    private void HookNormalizedMaterialRange(
        BindableReactiveProperty<double> sliderProp,
        BindableReactiveProperty<decimal?> numericProp)
    {
        sliderProp.Skip(1).Subscribe(v =>
        {
            if (IsSyncing)
            {
                return;
            }

            double clamped = double.Clamp(v, 0.0, 1.0);
            bool prevSync = IsSyncing;
            IsSyncing = true;
            try
            {
                numericProp.Value = (decimal)double.Round(clamped, 3);
            }
            finally
            {
                IsSyncing = prevSync;
            }

            CommitMaterialEdit();
        }).AddTo(Disposables);

        numericProp.Skip(1).Subscribe(v =>
        {
            if (IsSyncing || !v.HasValue)
            {
                return;
            }

            double clamped = double.Clamp((double)v.Value, 0.0, 1.0);
            bool prevSync = IsSyncing;
            IsSyncing = true;
            try
            {
                sliderProp.Value = clamped;
            }
            finally
            {
                IsSyncing = prevSync;
            }

            CommitMaterialEdit();
        }).AddTo(Disposables);
    }

    public CrossSectionDocument? GetDocument()
    {
        WorldProject? project = Workspace.CurrentProject.Value;
        return project is not null && project.CrossSections.TryGetValue(CrossSectionKey, out CrossSectionDocument? doc) ? doc : null;
    }

    public void SelectVertexIndex(int index)
    {
        SelectedVertex.Value = 0 <= index && index < Vertices.Count ? Vertices[index] : null;
    }

    public void MoveVertexFromCanvas(int vertexIndex, float newX, float newY)
    {
        CrossSectionDocument? doc = GetDocument();
        if (doc is null || vertexIndex < 0 || doc.Vertices.Count <= vertexIndex)
        {
            return;
        }

        CrossSectionVertexModel vertex = doc.Vertices[vertexIndex];
        float rx = float.Round(newX, 3);
        float ry = float.Round(newY, 3);
        float oldX = vertex.X;
        float oldY = vertex.Y;
        if (float.Abs(oldX - rx) < 1e-4f && float.Abs(oldY - ry) < 1e-4f)
        {
            return;
        }

        WorldFileTarget target = new(WorldFileKind.CrossSectionXml, WorldProject.NormalizeRelativePath(doc.RelativePath));
        Workspace.Execute(new MergeableValueCommand<System.Numerics.Vector2>(
            $"頂点 '{vertex.Key}' を移動",
            $"CS.{CrossSectionKey}.VPos.{vertexIndex}",
            InvalidationScope.TemplateDependents,
            target,
            new System.Numerics.Vector2(oldX, oldY),
            new System.Numerics.Vector2(rx, ry),
            pos =>
            {
                vertex.X = pos.X;
                vertex.Y = pos.Y;
            }));
    }

    public void SetVertexNormalFromCanvas(int vertexIndex, float rawNx, float rawNy)
    {
        CrossSectionDocument? doc = GetDocument();
        if (doc is null || vertexIndex < 0 || doc.Vertices.Count <= vertexIndex)
        {
            return;
        }

        float lenSq = rawNx * rawNx + rawNy * rawNy;
        if (lenSq < 1e-6f)
        {
            return;
        }

        float len = float.Sqrt(lenSq);
        float nx = float.Round(rawNx / len, 3);
        float ny = float.Round(rawNy / len, 3);

        CrossSectionVertexModel vertex = doc.Vertices[vertexIndex];
        float oldNx = vertex.NormalX;
        float oldNy = vertex.NormalY;

        WorldFileTarget target = new(WorldFileKind.CrossSectionXml, WorldProject.NormalizeRelativePath(doc.RelativePath));
        Workspace.Execute(new MergeableValueCommand<System.Numerics.Vector2>(
            $"頂点 '{vertex.Key}' の法線を調整",
            $"CS.{CrossSectionKey}.VNorm.{vertexIndex}",
            InvalidationScope.TemplateDependents,
            target,
            new System.Numerics.Vector2(oldNx, oldNy),
            new System.Numerics.Vector2(nx, ny),
            n =>
            {
                vertex.NormalX = n.X;
                vertex.NormalY = n.Y;
            }));
    }


    private static bool HaveSameVertexModels(ObservableCollection<CrossSectionVertexRow> rows, List<CrossSectionVertexModel> models)
    {
        if (rows.Count != models.Count)
        {
            return false;
        }

        for (int i = 0; i < models.Count; i++)
        {
            if (!ReferenceEquals(rows[i].Model, models[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool HaveSameSurfaceModels(ObservableCollection<CrossSectionSurfaceRow> rows, List<CrossSectionSurfaceModel> models)
    {
        if (rows.Count != models.Count)
        {
            return false;
        }

        for (int i = 0; i < models.Count; i++)
        {
            if (!ReferenceEquals(rows[i].Model, models[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool HaveSameReferenceItems<T>(ObservableCollection<T> current, List<T> target) where T : class
    {
        if (current.Count != target.Count)
        {
            return false;
        }

        for (int i = 0; i < target.Count; i++)
        {
            if (!ReferenceEquals(current[i], target[i]))
            {
                return false;
            }
        }

        return true;
    }

    private void SyncFromModel()
    {
        CrossSectionVertexModel? prevVertex = SelectedVertex.Value?.Model;
        CrossSectionSurfaceModel? prevSurface = SelectedSurface.Value?.Model;
        CrossSectionMaterialModel? prevMaterial = SelectedMaterial.Value;
        CrossSectionColliderMaterialModel? prevCollider = SelectedColliderMaterial.Value;

        CrossSectionDocument? doc = GetDocument();

        List<string> nextVertexKeys = new();
        List<string> nextMaterialNames = new();
        List<string> nextColliderOptions = new() { "(None)" };
        if (doc is not null)
        {
            foreach (CrossSectionVertexModel v in doc.Vertices)
            {
                if (!string.IsNullOrEmpty(v.Key))
                {
                    nextVertexKeys.Add(v.Key);
                }
            }

            foreach (CrossSectionMaterialModel m in doc.Materials)
            {
                if (!string.IsNullOrEmpty(m.Name))
                {
                    nextMaterialNames.Add(m.Name);
                }
            }

            foreach (CrossSectionColliderMaterialModel cm in doc.ColliderMaterials)
            {
                if (!string.IsNullOrEmpty(cm.Name))
                {
                    nextColliderOptions.Add(cm.Name);
                }
            }
        }

        IsUpdatingList = true;
        IsSyncing = true;
        try
        {
            ObservableCollectionSync.SyncStrings(AvailableVertexKeys, nextVertexKeys, deferOnUiThread: IsCommitting);
            ObservableCollectionSync.SyncStrings(AvailableMaterialNames, nextMaterialNames, deferOnUiThread: IsCommitting);
            ObservableCollectionSync.SyncStrings(AvailableColliderMaterialOptions, nextColliderOptions, deferOnUiThread: IsCommitting);

            if (doc is null)
            {
                Vertices.Clear();
                Surfaces.Clear();
                Materials.Clear();
                ColliderMaterials.Clear();
                SelectedVertex.Value = null;
                SelectedSurface.Value = null;
                SelectedMaterial.Value = null;
                SelectedColliderMaterial.Value = null;
            }
            else
            {
                if (HaveSameVertexModels(Vertices, doc.Vertices))
                {
                    for (int i = 0; i < Vertices.Count; i++)
                    {
                        Vertices[i].UpdateIndex(i);
                    }
                }
                else
                {
                    Vertices.Clear();
                    for (int i = 0; i < doc.Vertices.Count; i++)
                    {
                        Vertices.Add(new CrossSectionVertexRow(i, doc.Vertices[i]));
                    }
                }

                if (HaveSameSurfaceModels(Surfaces, doc.Surfaces))
                {
                    for (int i = 0; i < Surfaces.Count; i++)
                    {
                        Surfaces[i].UpdateIndex(i);
                    }
                }
                else
                {
                    Surfaces.Clear();
                    for (int i = 0; i < doc.Surfaces.Count; i++)
                    {
                        Surfaces.Add(new CrossSectionSurfaceRow(i, doc.Surfaces[i]));
                    }
                }

                if (!HaveSameReferenceItems(Materials, doc.Materials))
                {
                    Materials.Clear();
                    foreach (CrossSectionMaterialModel m in doc.Materials)
                    {
                        Materials.Add(m);
                    }
                }

                if (!HaveSameReferenceItems(ColliderMaterials, doc.ColliderMaterials))
                {
                    ColliderMaterials.Clear();
                    foreach (CrossSectionColliderMaterialModel cm in doc.ColliderMaterials)
                    {
                        ColliderMaterials.Add(cm);
                    }
                }

                if (string.IsNullOrEmpty(VertexKeyToAdd.Value) && 0 < AvailableVertexKeys.Count)
                {
                    VertexKeyToAdd.Value = AvailableVertexKeys[0];
                }

                SelectedVertex.Value = prevVertex is not null
                    ? Vertices.FirstOrDefault(r => ReferenceEquals(r.Model, prevVertex))
                    : Vertices.FirstOrDefault();
                SelectedSurface.Value = prevSurface is not null
                    ? Surfaces.FirstOrDefault(r => ReferenceEquals(r.Model, prevSurface))
                    : Surfaces.FirstOrDefault();
                SelectedMaterial.Value = prevMaterial is not null && Materials.Contains(prevMaterial)
                    ? prevMaterial
                    : Materials.FirstOrDefault();
                SelectedColliderMaterial.Value = prevCollider is not null && ColliderMaterials.Contains(prevCollider)
                    ? prevCollider
                    : ColliderMaterials.FirstOrDefault();
            }

            List<ValidationIssue> docIssues = doc is null
                ? new List<ValidationIssue>()
                : Workspace.ValidationIssues.Value
                    .Where(i => string.Equals(i.SourcePath, doc.RelativePath, StringComparison.OrdinalIgnoreCase))
                    .ToList();

            HasColliderConflictError.Value = docIssues.Any(i => i.Code == "CROSS_SECTION_MIXED_COLLIDER_MATERIALS");
            HasValidationBanner.Value = 0 < docIssues.Count;
            ValidationBannerText.Value = string.Join("\n", docIssues.Select(i => $"[{i.Severity}] {i.Message}"));
        }
        finally
        {
            IsSyncing = false;
            IsUpdatingList = false;
        }

        if (!IsCommitting)
        {
            SyncVertexInspector();
            SyncSurfaceInspector();
            SyncMaterialInspector();
            SyncColliderInspector();
        }

        PreviewVersion.Value++;
    }

    public WorldProject? GetProject() => Workspace.CurrentProject.Value;
    public WorldWorkspaceService GetWorkspace() => Workspace;

    private void SyncVertexInspector()
    {
        IsSyncing = true;
        try
        {
            CrossSectionVertexRow? row = SelectedVertex.Value;
            if (row is null)
            {
                HasSelectedVertex.Value = false;
                return;
            }

            HasSelectedVertex.Value = true;
            CrossSectionVertexModel v = row.Model;
            VertexKey.Value = v.Key;
            VertexX.Value = (decimal)v.X;
            VertexY.Value = (decimal)v.Y;
            NormalX.Value = (decimal)v.NormalX;
            NormalY.Value = (decimal)v.NormalY;
            VertexU.Value = (decimal)v.U;
            VertexColorHex.Value = v.ColorHex;
        }
        finally
        {
            IsSyncing = false;
        }
    }

    private void SyncSurfaceInspector()
    {
        IsSyncing = true;
        try
        {
            CrossSectionSurfaceRow? row = SelectedSurface.Value;
            SelectedSurfaceVertexKeys.Clear();
            if (row is null)
            {
                HasSelectedSurface.Value = false;
                return;
            }

            HasSelectedSurface.Value = true;
            CrossSectionSurfaceModel s = row.Model;
            SurfaceVInterval.Value = (decimal)s.VInterval;
            SurfaceVOffset.Value = (decimal)s.VOffset;
            SurfaceMaterialName.Value = s.MaterialName;
            SurfaceColliderOption.Value = string.IsNullOrEmpty(s.ColliderMaterialName) ? "(None)" : s.ColliderMaterialName;
            foreach (string vk in s.VertexKeys)
            {
                SelectedSurfaceVertexKeys.Add(vk);
            }
        }
        finally
        {
            IsSyncing = false;
        }
    }

    private void SyncMaterialInspector()
    {
        IsSyncing = true;
        try
        {
            CrossSectionMaterialModel? m = SelectedMaterial.Value;
            if (m is null)
            {
                HasSelectedMaterial.Value = false;
                return;
            }

            HasSelectedMaterial.Value = true;
            MaterialName.Value = m.Name;
            MaterialBaseColorHex.Value = m.BaseColorHex;
            MaterialMetallic.Value = m.Metallic;
            MaterialMetallicNumeric.Value = (decimal)double.Round(m.Metallic, 3);
            MaterialRoughness.Value = m.Roughness;
            MaterialRoughnessNumeric.Value = (decimal)double.Round(m.Roughness, 3);
            MaterialEmissiveHex.Value = m.EmissiveHex;
            MaterialEmissiveStrength.Value = (decimal)m.EmissiveStrength;
            BaseColorTexPath.Value = m.BaseColorTexture.Path ?? string.Empty;
            NormalTexPath.Value = m.NormalTexture.Path ?? string.Empty;
            OcclusionTexPath.Value = m.OcclusionTexture.Path ?? string.Empty;
            RoughnessTexPath.Value = m.RoughnessTexture.Path ?? string.Empty;
            MetallicTexPath.Value = m.MetallicTexture.Path ?? string.Empty;
            EmissiveTexPath.Value = m.EmissiveTexture.Path ?? string.Empty;
            BaseColorTexMode.Value = m.BaseColorTexture.SampleMode;
            EmissiveTexMode.Value = m.EmissiveTexture.SampleMode;
        }
        finally
        {
            IsSyncing = false;
        }
    }

    private void SyncColliderInspector()
    {
        IsSyncing = true;
        try
        {
            CrossSectionColliderMaterialModel? cm = SelectedColliderMaterial.Value;
            if (cm is null)
            {
                HasSelectedColliderMaterial.Value = false;
                return;
            }

            HasSelectedColliderMaterial.Value = true;
            ColliderName.Value = cm.Name;
            ColliderFriction.Value = (decimal)cm.FrictionCoefficient;
            ColliderMaxRecovery.Value = (decimal)(float.MaxValue * 0.5f < cm.MaxRecoveryVelocity ? 999999m : (decimal)cm.MaxRecoveryVelocity);
            ColliderSpringFreq.Value = (decimal)cm.SpringFrequency;
            ColliderSpringDamping.Value = (decimal)cm.SpringDampingRatio;
        }
        finally
        {
            IsSyncing = false;
        }
    }
}
