using System;
using System.Text;
using TransportX.Scripting;
using TransportX.Scripting.Worlds;
using TransportX.WorldEditor.Core.Models;
using TransportX.WorldEditor.Serialization.Csx;
using CommonCommands = TransportX.Scripting.Commands;
using ScriptingCommands = TransportX.Scripting.Worlds.Commands;

namespace TransportX.WorldEditor.Serialization.Sidecar;

/// <summary>
/// Generates IDE completion stub <c>__Editor.csx</c> kept in sync with <c>World.manifest.xml</c>
/// and TransportX <c>Commander</c> globals (including <c>CrossSections</c>, <c>Sounds</c>, etc.).
/// </summary>
public static class EditorCsxGenerator
{
    public static string Generate(
        ScriptManifestModel manifest,
        string binPrefix = "../../../bin/Release/",
        string pluginsPrefix = "../../../bin/Release/Plugins/")
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(binPrefix);
        ArgumentNullException.ThrowIfNull(pluginsPrefix);

        StringBuilder sb = new StringBuilder();
        sb.AppendLine($"#r \"{binPrefix}TransportX.dll\"");
        sb.AppendLine($"#r \"{binPrefix}TransportX.Extensions.dll\"");
        sb.AppendLine($"#r \"{binPrefix}TransportX.Scripting.dll\"");

        bool hasRoadTraffic = false;
        foreach (string dependency in manifest.Dependencies)
        {
            string expanded = dependency
                .Replace("$(bin)", binPrefix, StringComparison.OrdinalIgnoreCase)
                .Replace("$(plugins)", pluginsPrefix, StringComparison.OrdinalIgnoreCase);

            sb.AppendLine($"#r \"{expanded}\"");

            if (dependency.Contains("TransportX.Domains.RoadTraffic", StringComparison.OrdinalIgnoreCase))
            {
                hasRoadTraffic = true;
            }
        }

        sb.AppendLine();
        sb.AppendLine("global using System;");
        sb.AppendLine("global using System.Collections.Generic;");
        sb.AppendLine("global using System.Linq;");
        sb.AppendLine("global using System.Numerics;");
        sb.AppendLine("global using System.Text;");
        sb.AppendLine("global using System.Threading.Tasks;");
        sb.AppendLine();
        sb.AppendLine("global using TransportX;");
        sb.AppendLine("global using TransportX.Scripting;");
        sb.AppendLine("global using TransportX.Scripting.Worlds;");
        sb.AppendLine("global using TransportX.Scripting.Worlds.Commands;");
        sb.AppendLine("global using TransportX.Scripting.Worlds.Commands.Extensions;");
        sb.AppendLine("global using TransportX.Scripting.Worlds.Components;");

        if (hasRoadTraffic)
        {
            sb.AppendLine("global using TransportX.Domains.RoadTraffic.Scripting;");
            sb.AppendLine("global using TransportX.Domains.RoadTraffic.Scripting.Commands;");
        }

        sb.AppendLine();
        sb.AppendLine($"{nameof(ScriptWorld)} {CsxApiSymbols.World} => null!;");
        sb.AppendLine();
        sb.AppendLine($"{nameof(ScriptingCommands.Avatar)} {CsxApiSymbols.Avatar} => null!;");
        sb.AppendLine($"{nameof(ScriptingCommands.Background)} {CsxApiSymbols.Background} => null!;");
        sb.AppendLine($"{nameof(ScriptingCommands.Camera)} {CsxApiSymbols.Camera} => null!;");
        sb.AppendLine($"{nameof(ScriptingCommands.Chunks)} {CsxApiSymbols.Chunks} => null!;");
        sb.AppendLine($"{nameof(ScriptingCommands.Components)} {CsxApiSymbols.Components} => null!;");
        sb.AppendLine($"{nameof(ScriptingCommands.CrossSections)} {CsxApiSymbols.CrossSections} => null!;");
        sb.AppendLine($"{nameof(ScriptingCommands.Debug)} {CsxApiSymbols.Debug} => null!;");
        sb.AppendLine($"{nameof(ScriptingCommands.DirectionalLight)} {CsxApiSymbols.DirectionalLight} => null!;");
        sb.AppendLine($"{nameof(ScriptingCommands.WorldEnvironment)} {CsxApiSymbols.Environment} => null!;");
        sb.AppendLine($"{nameof(ScriptingCommands.Input)} {CsxApiSymbols.Input} => null!;");
        sb.AppendLine($"{nameof(ScriptingCommands.Models)} {CsxApiSymbols.Models} => null!;");
        sb.AppendLine($"{nameof(ScriptingCommands.Network)} {CsxApiSymbols.Network} => null!;");
        sb.AppendLine($"{typeof(CommonCommands.Signals).FullName} {CsxApiSymbols.Signals} => null!;");
        sb.AppendLine($"{nameof(ScriptingCommands.Sounds)} {CsxApiSymbols.Sounds} => null!;");
        sb.AppendLine($"{nameof(ScriptingCommands.Triggers)} {CsxApiSymbols.Triggers} => null!;");
        sb.AppendLine();
        sb.AppendLine($"public T {CsxApiSymbols.Component}<T>() where T : class, {nameof(IWorldInstantiable<>)}<T>, {nameof(IComponentCommand)} => throw new InvalidOperationException();");

        return sb.ToString();
    }
}
