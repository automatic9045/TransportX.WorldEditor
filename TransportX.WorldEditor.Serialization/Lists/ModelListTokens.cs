using System;
using TransportX.WorldEditor.Core.Models.Assets;

namespace TransportX.WorldEditor.Serialization.Lists;

/// <summary>
/// Centralized token table for TransportX <c>Models.txt</c> directive commands
/// (aligned with <c>TransportX.Scripting.Commands.ModelListSignatures</c>).
/// </summary>
public static class ModelListTokens
{
    public const string NoneModelPath = "NONE";
    public const char DirectivePrefix = '$';

    public const string LeftHanded = "LH";
    public const string NonCollision = "NonCollision";
    public const string BoundingBox = "BoundingBox";
    public const string ConvexHull = "ConvexHull";
    public const string ClosedModel = "ClosedModel";
    public const string OpenModel = "OpenModel";
    public const string Box = "Box";
    public const string Cylinder = "Cylinder";
    public const string Sphere = "Sphere";

    public const string LeftHandedDirective = "$LH";

    public static string GetDirectiveName(ModelColliderKind kind)
    {
        return kind switch
        {
            ModelColliderKind.NonCollision => NonCollision,
            ModelColliderKind.BoundingBox => BoundingBox,
            ModelColliderKind.ConvexHull => ConvexHull,
            ModelColliderKind.ClosedModel => ClosedModel,
            ModelColliderKind.OpenModel => OpenModel,
            ModelColliderKind.Box => Box,
            ModelColliderKind.Cylinder => Cylinder,
            ModelColliderKind.Sphere => Sphere,
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "未対応の物理モデル種別です。"),
        };
    }

    public static string FormatDirective(ModelColliderKind kind)
    {
        return $"{DirectivePrefix}{GetDirectiveName(kind)}";
    }

    public static bool TryParseColliderKind(string directiveName, out ModelColliderKind kind)
    {
        if (string.Equals(directiveName, NonCollision, StringComparison.OrdinalIgnoreCase))
        {
            kind = ModelColliderKind.NonCollision;
            return true;
        }

        if (string.Equals(directiveName, BoundingBox, StringComparison.OrdinalIgnoreCase))
        {
            kind = ModelColliderKind.BoundingBox;
            return true;
        }

        if (string.Equals(directiveName, ConvexHull, StringComparison.OrdinalIgnoreCase))
        {
            kind = ModelColliderKind.ConvexHull;
            return true;
        }

        if (string.Equals(directiveName, ClosedModel, StringComparison.OrdinalIgnoreCase))
        {
            kind = ModelColliderKind.ClosedModel;
            return true;
        }

        if (string.Equals(directiveName, OpenModel, StringComparison.OrdinalIgnoreCase))
        {
            kind = ModelColliderKind.OpenModel;
            return true;
        }

        if (string.Equals(directiveName, Box, StringComparison.OrdinalIgnoreCase))
        {
            kind = ModelColliderKind.Box;
            return true;
        }

        if (string.Equals(directiveName, Cylinder, StringComparison.OrdinalIgnoreCase))
        {
            kind = ModelColliderKind.Cylinder;
            return true;
        }

        if (string.Equals(directiveName, Sphere, StringComparison.OrdinalIgnoreCase))
        {
            kind = ModelColliderKind.Sphere;
            return true;
        }

        kind = default;
        return false;
    }
}
