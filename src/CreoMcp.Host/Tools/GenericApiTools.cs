using System.ComponentModel;
using CreoMcp.Core;
using CreoMcp.Core.Errors;
using CreoMcp.Core.Generic;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace CreoMcp.Host.Tools;

/// <summary>
/// The generic VB API layer: vbapi_describe and vbapi_get read; vbapi_call (writes) only in test
/// mode. Separate tools so Claude Desktop can allow reads always and ask for writes.
/// </summary>
[McpServerToolType]
public sealed class GenericApiTools(ICreoBackend backend, ToolRunner runner)
{
    [McpServerTool(Name = "vbapi_describe", Title = "Describe a VB API type", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("""
        Lists the properties and methods of a Creo VB API type, from the API's own metadata (works without Creo).
        Use it before vbapi_get, to find the exact member names and arguments, instead of guessing.
        type: e.g. IpfcModel, IpfcSolid, IpfcFeature, IpfcSheetOwner, IpfcView2D, EpfcModelItemType (an enum); the
        Ipfc prefix may be left out (Model, Solid). search: a part of a name, e.g. Sheet or Param, lists the types
        and Type.Member names that contain it (use it when you do not know the type).
        Returns type, kind (interface, class, enum), members (name, kind, type, parameters, settable, access:
        allowed / review / blocked for vbapi_get), implements, matches (search), warnings.
        Only the type's own members are listed: the API has no inheritance, so a part's model members are under
        IpfcModel, its features under IpfcSolid. Prefer the curated tools (list_features, list_dimensions, ...) when
        one fits; this is for questions they do not cover.
        """)]
    public Task<CallToolResult> Describe(
        [Description("Type name, e.g. IpfcModel or Solid. Leave empty when you search.")] string? type = null,
        [Description("Part of a type or member name to search for, e.g. Sheet. Leave empty to describe type.")] string? search = null,
        CancellationToken ct = default)
        => runner.RunAsync("vbapi_describe", () => backend.DescribeApiAsync(type, search, ct));

    [McpServerTool(Name = "vbapi_get", Title = "Read through the VB API", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("""
        Reads values from the Creo session through the VB API, along a path of read-only members. Use it for
        questions the curated tools do not answer (after vbapi_describe showed the member names).
        path: starts at model (the model argument, or the active model) or session, then .Member or .Method(args),
        and [n] for the n-th item of a list (from 0). Arguments: numbers, "text", true/false, null, enum names
        (EpfcITEM_DIMENSION), or model; a missing object argument is passed as null. Examples:
          model.FileName
          model.ListParams()                          (a list: a page of items)
          model.GetParam("DESCRIPTION").Value.StringValue
          model.ListItems(EpfcITEM_FEATURE)[3].FeatTypeName   (a model item; FeatTypeName is found on IpfcFeature)
          model.ListItems(EpfcITEM_DIMENSION)[0].Symbol
          model.GetSheetScale(1)                           (a drawing)
          session.GetConfigOption("pro_unit_length")
        Only members in the reviewed allowlist are called (getters and Get/List/Is... methods without side
        effects); others are refused with NOT_ALLOWED. Nothing is changed or saved. No object is kept between calls:
        each call walks the path again.
        Returns path, type (declared type of the result), value (number, text, bool, enum name, or an object as its
        type and simple properties), or for a list: count, offset, items, truncated (use offset/limit for more).
        """)]
    public Task<CallToolResult> Get(
        [Description("The path, e.g. model.ListParams() or session.ConnectionId.")] string path,
        [Description("File name of an open model, e.g. piston.prt. Leave empty for the active model.")] string? model = null,
        [Description("First list item to return (for lists). Default 0.")] int offset = 0,
        [Description("Most list items to return, 1-200. Default 50.")] int limit = 50,
        CancellationToken ct = default)
        => runner.RunAsync("vbapi_get", () => backend.ApiGetAsync(model, path, offset, limit, ct));

    [McpServerTool(Name = "vbapi_call", Title = "Change through the VB API (test mode)", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("""
        Calls any VB API method, or sets a property, on an object of a model whose file is in the test folder. Works
        only when the user has turned test mode on (otherwise NOT_ALLOWED); for real work use the curated tools.
        path: like vbapi_get; the steps before the last are reads, the last step is the call, e.g.
          model.ListItems(EpfcITEM_DIMENSION)[0].Value    with value 12   (sets a property)
          model.ListItems(EpfcITEM_FEATURE)[5].SetName("BASE")               (calls a method)
        value: only to set a property (the path ends with the property name): a number, "text", true/false or an
        enum name. Arguments can be numbers, text, true/false, null, enum names or model; objects cannot be built.
        Always blocked, also in test mode: deleting or erasing models, Backup, purge, closing windows, changing the
        working directory or config, macros; paths outside the test folder; models not in the test folder.
        Relative file names (Save, Copy, exports) land in the test folder. It does not regenerate (call
        regenerate) and has no automatic undo except deleting new features.
        Returns path, model, the call's result like vbapi_get (type, value, count, items), modified, new_feature_ids,
        undo (delete_feature when features were added), warnings.
        """)]
    public Task<CallToolResult> Call(
        [Description("The path, ending with the method call or the property to set.")] string path,
        [Description("Value to set when the path ends with a property: 12, \"text\", true or an enum name. Omit for a method call.")] string? value = null,
        [Description("File name of an open model in the test folder. Leave empty for the active model.")] string? model = null,
        CancellationToken ct = default)
        => runner.RunAsync("vbapi_call", () => backend.ApiCallAsync(model, path, ParseValue(value), ct));

    /// <summary>A value in the path grammar's argument syntax (12, "text", true, EpfcX, null).</summary>
    internal static ApiArg? ParseValue(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var parsed = ApiPath.Parse($"model.X({value})");
        if (parsed.Steps[0].Args is not { Count: 1 } args)
            throw new CreoException(ErrorCode.InvalidArgument, $"value '{value}' is not one value.", "Give one number, \"text\", true/false or an enum name.");
        return args[0];
    }
}
