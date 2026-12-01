using System;
using System.Collections.Generic;
using System.Linq;
using TransportX.WorldEditor.Core.Models.Assets;

namespace TransportX.WorldEditor.Core.Models;

/// <summary>
/// Provides consistent, deduplicated resource-key catalog queries over a <see cref="WorldProject"/>.
/// </summary>
public static class WorldProjectCatalogExtensions
{
    /// <summary>Collects distinct non-empty model keys across all loaded model lists.</summary>
    public static List<string> CollectModelKeys(this WorldProject project, bool sort = false)
    {
        ArgumentNullException.ThrowIfNull(project);

        List<string> keys = new();
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (ModelListDocument list in project.ModelLists.Values)
        {
            foreach (ModelListEntry entry in list.Entries)
            {
                if (!string.IsNullOrWhiteSpace(entry.Key) && seen.Add(entry.Key))
                {
                    keys.Add(entry.Key);
                }
            }
        }

        if (sort)
        {
            keys.Sort(StringComparer.OrdinalIgnoreCase);
        }

        return keys;
    }

    /// <summary>Collects cross-section keys sorted case-insensitively.</summary>
    public static List<string> CollectCrossSectionKeys(this WorldProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        return project.CrossSections.Keys
            .OrderBy(static k => k, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Collects lane-layout keys sorted case-insensitively.</summary>
    public static List<string> CollectLaneLayoutKeys(this WorldProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        return project.LaneLayouts.Keys
            .OrderBy(static k => k, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Collects spline-template keys sorted case-insensitively.</summary>
    public static List<string> CollectSplineTemplateKeys(this WorldProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        return project.SplineTemplates.Keys
            .OrderBy(static k => k, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Collects junction-template keys sorted case-insensitively.</summary>
    public static List<string> CollectJunctionTemplateKeys(this WorldProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        return project.JunctionTemplates.Keys
            .OrderBy(static k => k, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Collects distinct non-empty lane traffic group keys (including single-type keys registered via <c>AddType</c>).
    /// </summary>
    public static List<string> CollectTrafficGroupKeys(this WorldProject project)
    {
        ArgumentNullException.ThrowIfNull(project);

        List<string> keys = new();
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (Network.LaneTrafficTypeDefinition typeDef in project.Init.LaneTraffic.Types)
        {
            if (!string.IsNullOrWhiteSpace(typeDef.Key) && seen.Add(typeDef.Key))
            {
                keys.Add(typeDef.Key);
            }
        }

        foreach (Network.LaneTrafficGroupDefinition groupDef in project.Init.LaneTraffic.Groups)
        {
            if (!string.IsNullOrWhiteSpace(groupDef.Key) && seen.Add(groupDef.Key))
            {
                keys.Add(groupDef.Key);
            }
        }

        return keys;
    }
}
