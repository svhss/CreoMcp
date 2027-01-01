namespace CreoMcp.Core.Dto;

/// <summary>Result of creo_status.</summary>
public sealed record CreoStatus
{
    public required string Backend { get; init; }
    public required bool Connected { get; init; }
    /// <summary>The server's work folder (full path).</summary>
    public required string WorkFolder { get; init; }
    /// <summary>Creo's current working directory, as Creo reports it.</summary>
    public string? CreoWorkingDirectory { get; init; }
    public string? CreoVersion { get; init; }
    public string? CreoExecutable { get; init; }
    /// <summary>File name of the model in the active Creo window, if any.</summary>
    public string? ActiveModel { get; init; }
    public int? OpenModelCount { get; init; }
    /// <summary>True while an earlier call timed out and still runs inside Creo.</summary>
    public bool Busy { get; init; }
    public string? BusyWith { get; init; }
    public string? Hint { get; init; }
}
