namespace CreoMcp.Core.Dto;

/// <summary>A property, method or enum value of a VB API type.</summary>
public sealed record ApiMemberInfo
{
    public required string Name { get; init; }
    /// <summary>property, method or value (enum).</summary>
    public required string Kind { get; init; }
    /// <summary>Property type, return type, or the enum value's number.</summary>
    public string? Type { get; init; }
    /// <summary>"Type Name" per parameter (methods and indexed properties).</summary>
    public IReadOnlyList<string>? Parameters { get; init; }
    public bool? Settable { get; init; }
    /// <summary>For vbapi_get: allowed, review (waits for a person) or blocked.</summary>
    public string? Access { get; init; }
}

public sealed record ApiTypeInfo
{
    /// <summary>The type, e.g. IpfcModel; null for a search.</summary>
    public string? Type { get; init; }
    /// <summary>interface, class, enum or search.</summary>
    public required string Kind { get; init; }
    public IReadOnlyList<ApiMemberInfo>? Members { get; init; }
    /// <summary>Interfaces a class implements (describe those for the members).</summary>
    public IReadOnlyList<string>? Implements { get; init; }
    /// <summary>Search hits: type names and Type.Member names.</summary>
    public IReadOnlyList<string>? Matches { get; init; }
    public IReadOnlyList<string>? Warnings { get; init; }
}

/// <summary>Result of vbapi_get: a value, an object summary, or a page of a list.</summary>
public sealed record ApiGetResult
{
    public required string Path { get; init; }
    /// <summary>Declared type of the result, e.g. IpfcFeature, String, CpfcFeatures.</summary>
    public string? Type { get; init; }
    /// <summary>A number, text, true/false, an enum name, null, or an object summary (its type and simple properties).</summary>
    public object? Value { get; init; }
    /// <summary>For a list: number of items, the page's offset, the items (values or summaries), more beyond this page.</summary>
    public int? Count { get; init; }
    public int? Offset { get; init; }
    public IReadOnlyList<object?>? Items { get; init; }
    public bool? Truncated { get; init; }
    public IReadOnlyList<string>? Warnings { get; init; }
}

/// <summary>Result of vbapi_call (test mode).</summary>
public sealed record ApiCallResult
{
    public required string Path { get; init; }
    /// <summary>The model the changed object belongs to (its file is in the test folder).</summary>
    public required string Model { get; init; }
    /// <summary>What the call returned, like vbapi_get (null for void methods and property sets).</summary>
    public string? Type { get; init; }
    public object? Value { get; init; }
    public int? Count { get; init; }
    public IReadOnlyList<object?>? Items { get; init; }
    /// <summary>The model's modified flag after the call.</summary>
    public bool Modified { get; init; }
    /// <summary>Features the call added (delete_feature on the first one is the undo).</summary>
    public IReadOnlyList<int>? NewFeatureIds { get; init; }
    public UndoCall? Undo { get; init; }
    public IReadOnlyList<string>? Warnings { get; init; }
}
