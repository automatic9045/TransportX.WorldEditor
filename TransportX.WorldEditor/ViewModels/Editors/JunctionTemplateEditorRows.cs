namespace TransportX.WorldEditor.ViewModels.Editors;

public sealed record JunctionPortRow(int Index, string Key, string LayoutKey, string Summary);

public sealed record JunctionRelayRow(int Index, string InputKey, string OutputKey, string LayoutKey, string Summary);

public sealed record JunctionPathRow(int Index, string Key, string Summary);

public sealed record JunctionSegmentRow(int Index, string Summary);

public sealed record JunctionWidthRow(int Index, string Summary);

public sealed record JunctionCurveRow(int Index, string Key, string Summary);

public sealed record JunctionRulePropRow(int Index, string Summary);

public sealed record JunctionRuleExtrusionRow(int Index, string Summary);

public sealed record JunctionStaticPropRow(int Index, string Summary);

public readonly record struct JunctionWirePinSelection(
    string PortKey,
    int PinIndex,
    Core.Models.Network.LaneFlowDirections Directions,
    int RelayIndex = -1);
