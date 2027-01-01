namespace CreoMcp.Core.Dto;

/// <summary>Kind of Creo model. Serialized lowercase: part, assembly, drawing, other.</summary>
public enum ModelKind
{
    Part,
    Assembly,
    Drawing,
    Other,
}

/// <summary>One model in the Creo session.</summary>
public sealed record ModelSummary
{
    /// <summary>File name with extension, e.g. "piston.prt". Use this to name the model in other tools.</summary>
    public required string FileName { get; init; }
    /// <summary>Creo model name, e.g. "PISTON".</summary>
    public required string Name { get; init; }
    public required ModelKind Type { get; init; }
    /// <summary>File location: relative to the work folder when inside it, else absolute. Null for a model not saved yet.</summary>
    public string? Path { get; init; }
    /// <summary>True when the model's file is inside the work folder. Only such models may be changed or saved.</summary>
    public required bool InWorkFolder { get; init; }
    public required bool IsModified { get; init; }
    /// <summary>True when the model is shown in a Creo window.</summary>
    public required bool Displayed { get; init; }
    /// <summary>True when the model is in the active Creo window.</summary>
    public required bool Active { get; init; }
    /// <summary>Unit system of a part or assembly, e.g. "millimeter Kilogram Sec (mmKs)".</summary>
    public string? Units { get; init; }
}

/// <summary>Result of open_model, activate_model and new_part_from_template.</summary>
public sealed record ModelResult
{
    public required ModelSummary Model { get; init; }
    /// <summary>Non-fatal problems, e.g. features that failed to regenerate on retrieval.</summary>
    public IReadOnlyList<string>? Warnings { get; init; }
}

/// <summary>Result of list_open_models.</summary>
public sealed record ModelList
{
    public required IReadOnlyList<ModelSummary> Models { get; init; }
    public string? ActiveModel { get; init; }
}

/// <summary>Result of close_model.</summary>
public sealed record CloseResult
{
    public required string FileName { get; init; }
    public required bool DiscardedChanges { get; init; }
}
