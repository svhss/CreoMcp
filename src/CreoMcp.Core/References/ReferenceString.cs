using System.Globalization;
using CreoMcp.Core.Errors;

namespace CreoMcp.Core.References;

/// <summary>What a reference string names.</summary>
public enum ReferenceKind
{
    /// <summary>datum:NAME — a datum plane, axis or point by name.</summary>
    Datum,
    /// <summary>csys:NAME — a coordinate system by name.</summary>
    Csys,
    /// <summary>geom:surface:ID — a surface (solid face or datum plane surface) by id.</summary>
    Surface,
    /// <summary>geom:edge:ID — an edge by id.</summary>
    Edge,
    /// <summary>geom:axis:ID — an axis by id.</summary>
    Axis,
}

/// <summary>
/// A parsed reference string: datum:NAME, csys:NAME, geom:surface:ID, geom:edge:ID, geom:axis:ID,
/// optionally prefixed by component feature ids for geometry inside a placed assembly component:
/// comp:40/datum:TOP or comp:12/comp:7/geom:surface:271.
/// </summary>
public sealed record ReferenceString(IReadOnlyList<int> ComponentPath, ReferenceKind Kind, string? Name, int? Id, string Text)
{
    public bool InComponent => ComponentPath.Count > 0;

    public override string ToString() => Text;

    public static ReferenceString Parse(string? text, string argumentName = "reference")
    {
        if (string.IsNullOrWhiteSpace(text)) throw Bad(text ?? "", argumentName, "is empty");
        var t = text.Trim();
        var path = new List<int>();
        var rest = t;
        while (rest.StartsWith("comp:", StringComparison.OrdinalIgnoreCase))
        {
            var slash = rest.IndexOf('/');
            if (slash < 0) throw Bad(t, argumentName, "names a component but no reference inside it");
            var idText = rest[5..slash];
            if (!int.TryParse(idText, NumberStyles.None, CultureInfo.InvariantCulture, out var compId) || compId <= 0)
            {
                throw Bad(t, argumentName, $"has '{idText}' where a component feature id is expected");
            }
            path.Add(compId);
            rest = rest[(slash + 1)..];
        }

        var colon = rest.IndexOf(':');
        if (colon <= 0) throw Bad(t, argumentName, "has no kind prefix");
        var prefix = rest[..colon].ToLowerInvariant();
        var value = rest[(colon + 1)..];
        switch (prefix)
        {
            case "datum":
            case "csys":
                if (value.Length == 0 || value.Any(char.IsWhiteSpace)) throw Bad(t, argumentName, "has no valid name");
                return new ReferenceString(path, prefix == "datum" ? ReferenceKind.Datum : ReferenceKind.Csys, value, null, t);
            case "geom":
                var parts = value.Split(':');
                if (parts.Length == 2 && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0)
                {
                    ReferenceKind? kind = parts[0].ToLowerInvariant() switch
                    {
                        "surface" => ReferenceKind.Surface,
                        "edge" => ReferenceKind.Edge,
                        "axis" => ReferenceKind.Axis,
                        _ => null,
                    };
                    if (kind is not null) return new ReferenceString(path, kind.Value, null, id, t);
                }
                throw Bad(t, argumentName, "is not geom:surface:ID, geom:edge:ID or geom:axis:ID");
            case "feature":
                throw new CreoException(ErrorCode.InvalidArgument,
                    $"{argumentName} '{t}': feature surface roles are not supported yet.",
                    "Use the geom:surface:ID of the face from list_references instead.");
            default:
                throw Bad(t, argumentName, $"has the unknown kind '{prefix}'");
        }
    }

    private static CreoException Bad(string text, string argumentName, string why) => new(ErrorCode.InvalidArgument,
        $"{argumentName} '{text}' {why}.",
        "Use a reference from list_references: datum:NAME (datum plane, axis or point), csys:NAME, geom:surface:ID, " +
        "geom:edge:ID or geom:axis:ID. In an assembly, prefix a placed component's feature id: comp:40/datum:TOP.");
}
