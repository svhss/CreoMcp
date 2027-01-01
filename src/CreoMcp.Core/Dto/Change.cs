using System.Globalization;
using CreoMcp.Core.Errors;

namespace CreoMcp.Core.Dto;

/// <summary>Result of every change tool (set_dimension, set_parameter, suppress/resume/delete_feature).</summary>
public sealed record ChangeResult
{
    public required string Model { get; init; }
    /// <summary>What changed, in words, e.g. "d9 of OVAL_CUT (id 50): 18 -> 25".</summary>
    public required string Change { get; init; }
    public object? OldValue { get; init; }
    public object? NewValue { get; init; }
    /// <summary>Features whose status changed (suppress/resume/delete): the target and its children or parents.</summary>
    public IReadOnlyList<int>? AffectedFeatureIds { get; init; }
    /// <summary>The regeneration after the change (every change tool returns it).</summary>
    public RegenResult? Regen { get; init; }
    /// <summary>The call that reverts this change, when there is one.</summary>
    public UndoCall? Undo { get; init; }
    public IReadOnlyList<string>? Warnings { get; init; }
}

/// <summary>A tool call that undoes a change.</summary>
public sealed record UndoCall(string Tool, IReadOnlyDictionary<string, object?> Arguments);

/// <summary>Result of save_model.</summary>
public sealed record SaveResult
{
    /// <summary>File name of the model in session after saving, e.g. bracket.prt.</summary>
    public required string Model { get; init; }
    /// <summary>The written file, relative to the work folder, with its Creo version, e.g. parts/bracket.prt.3.</summary>
    public required string Path { get; init; }
    /// <summary>The model's previous file name when it was saved under a new name.</summary>
    public string? RenamedFrom { get; init; }
    public IReadOnlyList<string>? Warnings { get; init; }
}

/// <summary>A parameter value from the AI: a JSON string, number or boolean.</summary>
public sealed record ParameterInput
{
    public string? Text { get; init; }
    public double? Number { get; init; }
    public bool? Flag { get; init; }

    public override string ToString() =>
        Text is not null ? $"\"{Text}\"" : Number?.ToString(CultureInfo.InvariantCulture) ?? Flag?.ToString().ToLowerInvariant() ?? "null";

    /// <summary>
    /// Converts the input to a parameter of type string, real, integer or boolean (the names get_parameters uses).
    /// Returns string, double, int or bool. Throws INVALID_ARGUMENT when the value does not fit the type.
    /// </summary>
    public object ConvertTo(string type, string parameterName)
    {
        switch (type)
        {
            case "string":
                return Text ?? (Number is double n ? n.ToString(CultureInfo.InvariantCulture) : Flag?.ToString().ToLowerInvariant())
                    ?? throw Bad(parameterName, type);
            case "real":
                if (Number is double d) return d;
                if (Text is not null && double.TryParse(Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var pd)) return pd;
                throw Bad(parameterName, type);
            case "integer":
                var asDouble = Number ?? (Text is not null && double.TryParse(Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var pi) ? pi : (double?)null);
                if (asDouble is double i && Math.Abs(i - Math.Round(i)) < 1e-9 && Math.Abs(i) <= int.MaxValue) return (int)Math.Round(i);
                throw Bad(parameterName, type);
            case "boolean":
                if (Flag is bool b) return b;
                switch (Text?.Trim().ToLowerInvariant())
                {
                    case "true" or "yes" or "y" or "1": return true;
                    case "false" or "no" or "n" or "0": return false;
                }
                throw Bad(parameterName, type);
            default:
                throw new CreoException(ErrorCode.InvalidArgument, $"Parameter {parameterName} has type {type}, which cannot be set.",
                    "Only string, real, integer and boolean parameters can be set.");
        }
    }

    /// <summary>The parameter type for a new parameter: string, real (any number) or boolean.</summary>
    public string NewParameterType => Text is not null ? "string" : Number is not null ? "real" : "boolean";

    private CreoException Bad(string name, string type) => new(ErrorCode.InvalidArgument,
        $"Value {this} does not fit parameter {name} of type {type}.",
        type switch
        {
            "real" => "Give a number, e.g. 12.5.",
            "integer" => "Give a whole number, e.g. 3.",
            "boolean" => "Give true or false.",
            _ => "Give a text value.",
        });
}
