namespace CreoMcp.Core.Errors;

/// <summary>Errors that more than one backend reports with the same words.</summary>
public static class KnownErrors
{
    /// <summary>
    /// The VB API runs suppress/resume/delete only when Creo runs with regen_failure_handling = resolve_mode; Creo's
    /// default is no_resolve_mode. The option cannot be changed from the API while Creo runs, and since Creo 7 it is a
    /// deprecated option that Creo blocks without a PTC authorization code (allow_deprecated_config).
    /// </summary>
    public static CreoError FeatureOpsNeedResolveMode(string tool) => new(ErrorCode.NotSupportedByBackend,
        $"{tool} is not available: the VB API can suppress, resume or delete features only when Creo runs in resolve mode, and this Creo session runs in no-resolve mode (its default).",
        "Tell the user. Instead, change dimensions with set_dimension. The user can suppress or delete the feature in Creo. Resolve mode needs an authorization code from PTC support (PTC article CS260154); do not suggest editing config.pro without it.");
}
