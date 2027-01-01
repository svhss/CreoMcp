namespace CreoMcp.Core.Errors;

/// <summary>
/// The error object returned to the AI. Messages are short and specific; the hint says how to fix the problem.
/// </summary>
public sealed record CreoError(ErrorCode Code, string Message, string? Hint = null, int? FeatureId = null);

/// <summary>
/// Thrown by backends and Core helpers to report an error that goes back to the AI unchanged.
/// Any other exception that reaches the tool layer is reported as <see cref="ErrorCode.CreoError"/>.
/// </summary>
public sealed class CreoException : Exception
{
    public CreoError Error { get; }

    public CreoException(CreoError error, Exception? inner = null) : base(error.Message, inner) => Error = error;

    public CreoException(ErrorCode code, string message, string? hint = null, int? featureId = null, Exception? inner = null)
        : this(new CreoError(code, message, hint, featureId), inner) { }
}
