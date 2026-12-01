using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TransportX.WorldEditor.Core.Models.Assets;
using TransportX.WorldEditor.Core.Models.Init;
using TransportX.WorldEditor.Core.Models.Network;

namespace TransportX.WorldEditor.Serialization.Csx;

/// <summary>
/// Unified AST parser for TransportX <c>Init.csx</c> resource/traffic registrations shared across
/// <see cref="InitCsxSerializer"/>, <see cref="Import.CsxScriptImportEngine"/>, and
/// <see cref="Storage.WorldProjectStorage"/> nearby-context loading.
/// </summary>
internal static class InitCsxCodec
{
    public static bool TryParseInvocation(
        InvocationExpressionSyntax invocation,
        ICsxValueResolver resolver,
        InitDocument targetInit,
        Func<string, string>? resolveAssetPath = null,
        IList<CrossSectionListEntry>? legacyCrossSections = null)
    {
        ArgumentNullException.ThrowIfNull(invocation);
        ArgumentNullException.ThrowIfNull(resolver);
        ArgumentNullException.ThrowIfNull(targetInit);

        if (invocation.Expression is not MemberAccessExpressionSyntax ma
            || !RoslynCsxHelpers.TryBuildMemberAccessPath(ma.Expression, out string receiverPath))
        {
            return false;
        }

        string methodName = ma.Name.Identifier.ValueText;
        SeparatedSyntaxList<ArgumentSyntax> args = invocation.ArgumentList.Arguments;
        Func<string, string> normalizePath = resolveAssetPath ?? (static p => p);

        if ((receiverPath == CsxApiSymbols.Models || receiverPath == CsxApiSymbols.Sounds)
            && methodName == CsxApiSymbols.LoadList)
        {
            string? bundleKey = null;
            string path;
            if (args.Count == 1 && resolver.TryGetString(args[0].Expression, out string p1))
            {
                path = normalizePath(p1);
            }
            else if (args.Count == 2
                && resolver.TryGetString(args[0].Expression, out string k)
                && resolver.TryGetString(args[1].Expression, out string p2))
            {
                bundleKey = k;
                path = normalizePath(p2);
            }
            else
            {
                return false;
            }

            if (receiverPath == CsxApiSymbols.Models)
            {
                targetInit.ModelLists.Add(new AssetListLoadReference(bundleKey, path));
            }
            else
            {
                targetInit.SoundLists.Add(new AssetListLoadReference(bundleKey, path));
            }

            return true;
        }

        if (receiverPath == CsxApiSymbols.CrossSections && methodName == CsxApiSymbols.LoadList && args.Count == 1
            && resolver.TryGetString(args[0].Expression, out string csListPath))
        {
            targetInit.CrossSectionLists.Add(normalizePath(csListPath));
            return true;
        }

        if (legacyCrossSections is not null
            && receiverPath == CsxApiSymbols.CrossSections && methodName == CsxApiSymbols.Load && args.Count == 2
            && resolver.TryGetString(args[0].Expression, out string csKey)
            && resolver.TryGetString(args[1].Expression, out string csPath))
        {
            legacyCrossSections.Add(new CrossSectionListEntry(csKey, normalizePath(csPath)));
            return true;
        }

        if (receiverPath == CsxApiSymbols.NetworkLaneLayoutsPath && methodName == CsxApiSymbols.Load && args.Count == 2
            && resolver.TryGetString(args[0].Expression, out string llKey)
            && resolver.TryGetString(args[1].Expression, out string llPath))
        {
            targetInit.LaneLayouts.Add(new ResourceLoadReference(llKey, normalizePath(llPath)));
            return true;
        }

        if (receiverPath == CsxApiSymbols.NetworkLaneLayoutsPath && methodName == CsxApiSymbols.AddOpposition && args.Count == 2
            && resolver.TryGetString(args[0].Expression, out string oppKey)
            && resolver.TryGetString(args[1].Expression, out string baseKey))
        {
            targetInit.LaneLayoutOppositions.Add(new LaneLayoutOppositionReference(oppKey, baseKey));
            return true;
        }

        if (receiverPath == CsxApiSymbols.NetworkLaneTrafficPath && methodName == CsxApiSymbols.AddType && args.Count == 3
            && resolver.TryGetString(args[0].Expression, out string tKey)
            && resolver.TryGetString(args[1].Expression, out string tName)
            && resolver.TryGetString(args[2].Expression, out string tColor))
        {
            targetInit.LaneTraffic.Types.Add(new LaneTrafficTypeDefinition(tKey, tName, tColor));
            return true;
        }

        if (receiverPath == CsxApiSymbols.NetworkLaneTrafficPath && methodName == CsxApiSymbols.AddGroup && args.Count == 3
            && resolver.TryGetString(args[0].Expression, out string gKey)
            && resolver.TryGetString(args[1].Expression, out string gTypes)
            && resolver.TryGetString(args[2].Expression, out string gColor))
        {
            List<string> typeKeys = gTypes
                .Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList();
            targetInit.LaneTraffic.Groups.Add(new LaneTrafficGroupDefinition(gKey, typeKeys, gColor));
            return true;
        }

        return false;
    }
}
