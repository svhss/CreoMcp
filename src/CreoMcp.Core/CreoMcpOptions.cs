namespace CreoMcp.Core;

/// <summary>Server settings. Set from the command line (--workdir=...) or environment (CREOMCP_WORKDIR=...).</summary>
public sealed class CreoMcpOptions
{
    public const string DefaultWorkDir = @"C:\CreoMcpWork";

    /// <summary>The only folder the server opens models from and writes files to.</summary>
    public string WorkDir { get; set; } = DefaultWorkDir;

    /// <summary>"vbapi" (default) or "fake" (no Creo, for tests).</summary>
    public string Backend { get; set; } = "vbapi";

    /// <summary>Folder for log files. Default: "logs" next to the executable.</summary>
    public string? LogDir { get; set; }

    /// <summary>Timeout for one Creo call, in seconds.</summary>
    public int CallTimeoutSeconds { get; set; } = 60;

    /// <summary>Timeout passed to the VB API connect call, in seconds.</summary>
    public int ConnectTimeoutSeconds { get; set; } = 10;

    /// <summary>
    /// No connect while Creo's process is younger than this, in seconds: a connect during Creo's startup is suspected to
    /// make Creo refuse every later connect (XToolkitCantModify) until it restarts. 0 = off.
    /// </summary>
    public int CreoStartupGraceSeconds { get; set; } = 60;

    /// <summary>
    /// Read-only folders with template parts, searched after "templates" inside the work folder.
    /// Separate several folders with ';'. Default: the templates folder of the Creo 12.4 installation.
    /// </summary>
    public string TemplateDirs { get; set; } = @"C:\Program Files\PTC\Creo 12.4.0.0\Common Files\templates";

    /// <summary>
    /// Template used by new_part_from_template when the call gives none (name without extension). The default is one of
    /// PTC's own templates, so that every Creo installation has it.
    /// </summary>
    public string DefaultTemplate { get; set; } = "solid_part_mmks_abs";

    /// <summary>Template used by new_assembly_from_template when the call gives none (searched like part templates).</summary>
    public string DefaultAssemblyTemplate { get; set; } = "mmks_asm_design_abs";

    /// <summary>
    /// Drawing template used by new_drawing_from_template when the call gives none (searched like part templates).
    /// Your own templates need their folder in TemplateDirs (tools/publish.ps1 sets it).
    /// </summary>
    public string DefaultDrawingTemplate { get; set; } = "a4_drawing";

    /// <summary>
    /// Test mode: vbapi_call may change models whose files are in <see cref="TestFolder"/>. Off by
    /// default; the user turns it on (CREOMCP_TESTMODE=true) for work on test files only.
    /// </summary>
    public bool TestMode { get; set; }

    /// <summary>The one folder test-mode writes may touch, relative to the work folder (it must be inside it).</summary>
    public string TestFolder { get; set; } = "test";

    /// <summary>Database of the drawing library, read-only for the server. Default: library\drawings.db in the work folder.</summary>
    public string? Library { get; set; }

    public string LibraryFile => Library ?? Path.Combine(WorkDir, "library", "drawings.db");

    public TimeSpan CallTimeout => TimeSpan.FromSeconds(CallTimeoutSeconds);

    /// <summary>Template search order: work folder "templates", then <see cref="TemplateDirs"/>.</summary>
    public IReadOnlyList<string> TemplateSearchPath(string workFolderRoot) =>
        [Path.Combine(workFolderRoot, "templates"),
         .. TemplateDirs.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
}
