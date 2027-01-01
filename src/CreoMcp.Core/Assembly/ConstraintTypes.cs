using CreoMcp.Core.Dto;
using CreoMcp.Core.Errors;

namespace CreoMcp.Core.Assembly;

/// <summary>A constraint type the tools accept, with the VB API enum member name it maps to.</summary>
public sealed record ConstraintType(string Name, string PfcName, bool NeedsReferences, bool NeedsOffset, string Meaning);

/// <summary>The assemble_component constraint types and the checks that do not need Creo.</summary>
public static class ConstraintTypes
{
    /// <summary>Names for the AI → EpfcComponentConstraintType member names (no magic numbers).</summary>
    public static readonly IReadOnlyList<ConstraintType> All =
    [
        new("mate", "EpfcASM_CONSTRAINT_MATE", true, false, "two planes face each other, coincident"),
        new("mate_offset", "EpfcASM_CONSTRAINT_MATE_OFF", true, true, "two planes face each other at a distance"),
        new("align", "EpfcASM_CONSTRAINT_ALIGN", true, false, "two planes point the same way, coincident; or two axes in line"),
        new("align_offset", "EpfcASM_CONSTRAINT_ALIGN_OFF", true, true, "two planes point the same way at a distance"),
        new("insert", "EpfcASM_CONSTRAINT_INSERT", true, false, "two cylindrical surfaces on one axis"),
        new("orient", "EpfcASM_CONSTRAINT_ORIENT", true, false, "two planes parallel, facing the same way"),
        new("csys", "EpfcASM_CONSTRAINT_CSYS", true, false, "two coordinate systems on top of each other (fixes everything)"),
        new("tangent", "EpfcASM_CONSTRAINT_TANGENT", true, false, "two surfaces touch"),
        new("point_on_surface", "EpfcASM_CONSTRAINT_PNT_ON_SRF", true, false, "a datum point lies on a surface"),
        new("edge_on_surface", "EpfcASM_CONSTRAINT_EDGE_ON_SRF", true, false, "a straight edge lies on a plane"),
        new("point_on_line", "EpfcASM_CONSTRAINT_PNT_ON_LINE", true, false, "a datum point lies on an edge or axis"),
        new("default", "EpfcASM_CONSTRAINT_DEF_PLACEMENT", false, false, "the component's default csys on the assembly's (alone)"),
        new("fix", "EpfcASM_CONSTRAINT_FIX", false, false, "keeps the component where it is now (alone)"),
    ];

    public static string Names => string.Join(", ", All.Select(t => t.Name));

    /// <summary>Checks the list and returns the types in order. Throws INVALID_ARGUMENT naming the bad constraint.</summary>
    public static List<ConstraintType> Check(IReadOnlyList<ConstraintInput>? constraints)
    {
        if (constraints is null || constraints.Count == 0)
        {
            throw new CreoException(ErrorCode.InvalidArgument, "constraints is empty.",
                "Give at least one constraint, e.g. [{\"type\": \"default\"}] or three align constraints between datum planes.");
        }
        var result = new List<ConstraintType>();
        for (var i = 0; i < constraints.Count; i++)
        {
            var c = constraints[i];
            var label = $"constraints[{i}]";
            var t = All.FirstOrDefault(x => x.Name.Equals(c.Type?.Trim(), StringComparison.OrdinalIgnoreCase))
                ?? throw new CreoException(ErrorCode.InvalidArgument, $"{label}: unknown type '{c.Type}'.", $"Use one of: {Names}.");
            if (t.NeedsReferences && (string.IsNullOrWhiteSpace(c.AssemblyRef) || string.IsNullOrWhiteSpace(c.ComponentRef)))
            {
                throw new CreoException(ErrorCode.InvalidArgument, $"{label} ({t.Name}) needs assembly_ref and component_ref.",
                    "assembly_ref: a reference in the assembly (datum:ASM_TOP) or in a placed component (comp:40/datum:TOP); component_ref: one in the new component (datum:TOP).");
            }
            if (!t.NeedsReferences && (c.AssemblyRef is not null || c.ComponentRef is not null))
            {
                throw new CreoException(ErrorCode.InvalidArgument, $"{label} ({t.Name}) takes no references.", "Leave assembly_ref and component_ref out.");
            }
            if (t.NeedsOffset && c.Offset is null)
            {
                throw new CreoException(ErrorCode.InvalidArgument, $"{label} ({t.Name}) needs offset.", $"Give offset in model units, or use {t.Name.Replace("_offset", "")} for zero distance.");
            }
            if (!t.NeedsOffset && c.Offset is not null)
            {
                throw new CreoException(ErrorCode.InvalidArgument, $"{label} ({t.Name}) takes no offset.", "Use mate_offset or align_offset for a distance.");
            }
            if (c.Offset is double o && !double.IsFinite(o)) throw new CreoException(ErrorCode.InvalidArgument, $"{label}: offset is not a number.", "Give a number.");
            result.Add(t);
        }
        if (result.Count > 1 && result.Any(t => !t.NeedsReferences))
        {
            throw new CreoException(ErrorCode.InvalidArgument, "default and fix must be the only constraint.", "Use either one default (or fix) constraint, or constraints with references.");
        }
        return result;
    }
}
