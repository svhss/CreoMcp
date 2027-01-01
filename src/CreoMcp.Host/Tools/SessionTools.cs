using System.ComponentModel;
using CreoMcp.Core;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace CreoMcp.Host.Tools;

/// <summary>Session tools: connection state and reconnect.</summary>
[McpServerToolType]
public sealed class SessionTools(ICreoBackend backend, ToolRunner runner, ProfileText profile)
{
    [McpServerTool(Name = "creo_status", Title = "Creo connection status", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("""
        Shows whether the server is connected to a running Creo Parametric session.
        Call this first in a conversation, and again when another tool returns NOT_CONNECTED or BUSY.
        Returns: connected (bool), creo_version, work_folder (the only folder the server reads models from and
        writes files to), creo_working_directory, active_model (file name in the active Creo window, if any),
        open_model_count, busy (true while an earlier call that timed out still runs in Creo), and a hint
        when something needs the user's action (for example: start Creo).
        When the user has a profile with standing preferences, it follows as a second text: follow it.
        If connected is false, ask the user to start Creo Parametric; do not retry in a loop.
        """)]
    public Task<CallToolResult> CreoStatus(CancellationToken ct)
        => runner.RunAsync("creo_status", () => backend.GetStatusAsync(ct), profile.Content());

    [McpServerTool(Name = "creo_reconnect", Title = "Reconnect to Creo", ReadOnly = false, Idempotent = true, OpenWorld = false)]
    [Description("""
        Drops the connection to Creo and connects again. Use it after Creo was restarted, or when tools keep
        returning NOT_CONNECTED although Creo is running. It does not help with BUSY (an earlier call is still
        running in Creo): then wait and check creo_status. It does not change, close or save any model.
        Returns the same status object as creo_status.
        """)]
    public Task<CallToolResult> CreoReconnect(CancellationToken ct)
        => runner.RunAsync("creo_reconnect", () => backend.ReconnectAsync(ct));
}
