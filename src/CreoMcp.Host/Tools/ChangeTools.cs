using System.ComponentModel;
using System.Text.Json;
using CreoMcp.Core;
using CreoMcp.Core.Dto;
using CreoMcp.Core.Errors;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace CreoMcp.Host.Tools;

/// <summary>Change tools: set_dimension, set_parameter, suppress/resume/delete_feature, save_model.</summary>
[McpServerToolType]
public sealed class ChangeTools(ICreoBackend backend, ToolRunner runner)
{
    private const string ModelArg = "File name of an open model, e.g. piston.prt. Leave empty for the active model.";

    private const string ChangeRules = """
        Only models in the work folder can be changed (in_work_folder in list_open_models). Nothing is saved: call
        save_model when the user wants to keep the change.
        The model is regenerated after the change. If regeneration fails, the change is undone and the call returns a
        REGEN_FAILED error with the failed feature's id; the model is then as it was before.
        Returns model, change (what changed, in words), old_value, new_value, regen (the regeneration result) and undo
        (the tool call that reverts the change). A change is refused while the model already has failed features.
        """;

    [McpServerTool(Name = "set_dimension", Title = "Set a dimension", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description($"""
        Changes the value of one dimension of a part or assembly and regenerates.
        dimension: the symbol from list_dimensions, e.g. d12 (or its id). feature_id: optional; when given, the dimension
        must belong to that feature, which protects against changing the wrong one. Always look the dimension up with
        list_dimensions first; never guess a symbol.
        value: the new value in model units (mm for lengths, degrees for angles). Diameters and radii must be positive.
        A negative linear value flips the direction of that dimension.
        Dimensions driven by a relation are refused.
        {ChangeRules}
        Check the result with export_image or model_info after larger changes.
        """)]
    public Task<CallToolResult> SetDimension(
        [Description("Dimension symbol from list_dimensions, e.g. d12.")] string dimension,
        [Description("New value in model units, e.g. 25.")] double value,
        [Description("Optional id of the feature that owns the dimension, as a safety check.")] int? feature_id = null,
        [Description(ModelArg)] string? model = null,
        CancellationToken ct = default)
        => runner.RunAsync("set_dimension", () => backend.SetDimensionAsync(model, feature_id, dimension, value, ct));

    [McpServerTool(Name = "set_parameter", Title = "Set a parameter", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description($"""
        Sets the value of a model parameter (for example DESCRIPTION, PART_NUMBER, MATERIAL) or, with feature_id, of a
        feature parameter. Names are not case-sensitive; see get_parameters.
        value: a JSON string, number or boolean. The parameter keeps its type: real takes a number, integer a whole
        number, boolean true/false, string any text. Parameters driven by a relation are refused.
        create: true adds the parameter when it does not exist (type from the value: text = string, number = real,
        true/false = boolean). Without create, a missing parameter is an error, so a typo does not add a new one.
        Parts and assemblies are regenerated (a parameter can drive dimensions through relations).
        {ChangeRules}
        A created parameter has no undo call.
        """)]
    public Task<CallToolResult> SetParameter(
        [Description("Parameter name, e.g. DESCRIPTION.")] string name,
        [Description("New value: a string, number or boolean.")] JsonElement value,
        [Description("True to add the parameter if it does not exist. Default false.")] bool create = false,
        [Description("Optional feature id for a feature parameter. Leave empty for a model parameter.")] int? feature_id = null,
        [Description(ModelArg)] string? model = null,
        CancellationToken ct = default)
        => runner.RunAsync("set_parameter", () => backend.SetParameterAsync(model, feature_id, name, ToInput(value), create, ct));

    private const string FeatureOpNote = """
        With the VB API backend this works only when Creo runs in resolve mode, which Creo 12 allows only with an
        authorization code from PTC; in Creo's default mode it returns NOT_SUPPORTED_BY_BACKEND. Then tell the user
        and do not retry.
        """;

    [McpServerTool(Name = "suppress_feature", Title = "Suppress a feature", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description($"""
        Suppresses a feature: it stays in the model tree but is not built. Its children are suppressed with it
        (affected_feature_ids lists them). Use it to try the model without a feature; resume_feature brings it back.
        feature_id: from list_features.
        {FeatureOpNote}
        {ChangeRules}
        """)]
    public Task<CallToolResult> SuppressFeature(
        [Description("Feature id from list_features.")] int feature_id,
        [Description(ModelArg)] string? model = null,
        CancellationToken ct = default)
        => runner.RunAsync("suppress_feature", () => backend.SuppressFeatureAsync(model, feature_id, ct));

    [McpServerTool(Name = "resume_feature", Title = "Resume a feature", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description($"""
        Resumes a suppressed feature, together with its suppressed parents. feature_id: from list_features (status
        suppressed).
        {FeatureOpNote}
        {ChangeRules}
        """)]
    public Task<CallToolResult> ResumeFeature(
        [Description("Feature id of a suppressed feature, from list_features.")] int feature_id,
        [Description(ModelArg)] string? model = null,
        CancellationToken ct = default)
        => runner.RunAsync("resume_feature", () => backend.ResumeFeatureAsync(model, feature_id, ct));

    [McpServerTool(Name = "delete_feature", Title = "Delete a feature", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description($"""
        Deletes a feature and its children from the model. There is no undo: only closing the model without saving
        brings it back. Prefer suppress_feature, and delete only when the user asked for it.
        feature_id: from list_features.
        {FeatureOpNote}
        {ChangeRules}
        """)]
    public Task<CallToolResult> DeleteFeature(
        [Description("Feature id from list_features.")] int feature_id,
        [Description(ModelArg)] string? model = null,
        CancellationToken ct = default)
        => runner.RunAsync("delete_feature", () => backend.DeleteFeatureAsync(model, feature_id, ct));

    [McpServerTool(Name = "save_model", Title = "Save a model", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("""
        Saves a model to disk. This is the only tool that writes models; call it only when the user wants to keep the
        changes.
        Without name: saves in place as a new Creo version (bracket.prt.3 next to bracket.prt.2; older versions stay).
        With name (no extension, e.g. bracket_v2): saves under the new name in the same folder, and the model in
        session takes that name (like Creo's Save As); the old file is not changed. An existing file with that name is
        refused unless overwrite is true (Creo then adds a new version of it). A name already open in Creo is refused.
        Only models in the work folder can be saved, never models in its templates folder, and never a model with failed
        features (regenerate and fix it first).
        Returns model (file name in session), path (the written file with its version, relative to the work folder),
        renamed_from and warnings.
        """)]
    public Task<CallToolResult> SaveModel(
        [Description(ModelArg)] string? model = null,
        [Description("Optional new model name without extension, e.g. bracket_v2. Leave empty to save in place.")] string? name = null,
        [Description("True to allow a name whose file already exists. Default false.")] bool overwrite = false,
        CancellationToken ct = default)
        => runner.RunAsync("save_model", () => backend.SaveModelAsync(model, string.IsNullOrWhiteSpace(name) ? null : name.Trim(), overwrite, ct));

    private static ParameterInput ToInput(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => new ParameterInput { Text = value.GetString() },
        JsonValueKind.Number => new ParameterInput { Number = value.GetDouble() },
        JsonValueKind.True => new ParameterInput { Flag = true },
        JsonValueKind.False => new ParameterInput { Flag = false },
        _ => throw new CreoException(ErrorCode.InvalidArgument, $"value must be a string, number or boolean, not {value.ValueKind}.",
            "Give for example \"Bracket\", 12.5 or true."),
    };
}
