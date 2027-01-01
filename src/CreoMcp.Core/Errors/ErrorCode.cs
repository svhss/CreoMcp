using System.Text.Json;
using System.Text.Json.Serialization;

namespace CreoMcp.Core.Errors;

/// <summary>
/// Error codes returned to the AI. Serialized as UPPER_SNAKE_CASE, e.g. NOT_CONNECTED.
/// </summary>
[JsonConverter(typeof(ErrorCodeJsonConverter))]
public enum ErrorCode
{
    NotConnected,
    ModelNotFound,
    NoActiveModel,
    InvalidArgument,
    ReferenceNotFound,
    RegenFailed,
    Timeout,
    /// <summary>A previous Creo call timed out and is still running inside Creo.</summary>
    Busy,
    /// <summary>The target file exists and the call did not pass overwrite: true.</summary>
    FileExists,
    NotSupportedByBackend,
    /// <summary>The generic API layer refuses the member (not in the allowlist, or blocked in test mode).</summary>
    NotAllowed,
    /// <summary>The drawing library cannot be used: no database yet, or one of another version.</summary>
    LibraryNotAvailable,
    CreoError,
}

public sealed class ErrorCodeJsonConverter() : JsonStringEnumConverter<ErrorCode>(JsonNamingPolicy.SnakeCaseUpper, allowIntegerValues: false);
