using System.Collections.Generic;
using TransportX.WorldEditor.Core.Models.Placement;
using TransportX.WorldEditor.Serialization.Diagnostics;

namespace TransportX.WorldEditor.Serialization.Csx;

/// <summary>
/// Parsed representation of <c>World.csx</c> including raw <c>#load</c> directives before
/// classification into Init / Template / Extra scripts by <see cref="Storage.WorldProjectStorage"/>.
/// </summary>
public sealed record ParsedWorldCsx(
    WorldPlacementDocument Document,
    IReadOnlyList<string> LoadDirectives);

/// <summary>
/// Public facade for parsing and generating canonical <c>World.csx</c> placement scripts,
/// delegating to <see cref="WorldCsxParser"/> and <see cref="WorldCsxEmitter"/>.
/// </summary>
public static class WorldCsxSerializer
{
    public static (ParsedWorldCsx? Result, IReadOnlyList<ParseDiagnostic> Diagnostics) Parse(
        string filePath,
        string sourceText,
        string relativePath = "World.csx")
    {
        return WorldCsxParser.Parse(filePath, sourceText, relativePath);
    }

    /// <summary>
    /// Best-effort extraction of camera, lighting, environment, background, and static chunk props
    /// from hand-written <c>World.csx</c> scripts without <c>&lt;editor-generated&gt;</c> markers.
    /// </summary>
    public static void PopulateFallback(string sourceText, string relativePath, WorldPlacementDocument doc)
    {
        WorldCsxParser.PopulateFallback(sourceText, relativePath, doc);
    }

    public static string Generate(
        WorldPlacementDocument document,
        IEnumerable<string> templateLoadPaths,
        string editorCsxLoadPath = "__Editor.csx",
        string initLoadPath = "Init.csx")
    {
        return WorldCsxEmitter.Generate(document, templateLoadPaths, editorCsxLoadPath, initLoadPath);
    }
}
