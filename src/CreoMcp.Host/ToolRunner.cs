using System.Text.Json;
using System.Text.Json.Serialization;
using CreoMcp.Core.Errors;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;

namespace CreoMcp.Host;

/// <summary>
/// Runs a tool body and wraps the outcome in the result envelope:
/// <c>{"ok": true, "result": ...}</c> or <c>{"ok": false, "error": {"code", "message", "feature_id", "hint"}}</c>.
/// Errors are returned with isError = true so the AI sees them as a failed call it can react to.
/// </summary>
public sealed class ToolRunner(ILogger<ToolRunner> log)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DictionaryKeyPolicy = null,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        // Converters in options win over [JsonConverter] on a type, so the error-code converter goes first.
        Converters = { new ErrorCodeJsonConverter(), new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
        WriteIndented = false,
    };

    public async Task<CallToolResult> RunAsync<T>(string tool, Func<Task<T>> body, IEnumerable<ContentBlock>? extraContent = null)
    {
        try
        {
            var result = await body().ConfigureAwait(false);
            return Ok(result, extraContent);
        }
        catch (CreoException ex)
        {
            log.LogInformation("Tool {Tool} returned {Code}: {Message}", tool, ex.Error.Code, ex.Error.Message);
            return Error(ex.Error);
        }
        catch (Exception ex)
        {
            log.LogError(ex, "Tool {Tool} failed unexpectedly", tool);
            return Error(new CreoError(ErrorCode.CreoError, $"{tool} failed: {ex.Message}",
                "This is an unexpected server error. Retry once; if it fails again, report it."));
        }
    }

    public static CallToolResult Ok<T>(T result, IEnumerable<ContentBlock>? extraContent = null)
    {
        var content = new List<ContentBlock> { new TextContentBlock { Text = Serialize(new OkEnvelope<T>(result)) } };
        if (extraContent is not null) content.AddRange(extraContent);
        return new CallToolResult { Content = content, IsError = false };
    }

    public static CallToolResult Error(CreoError error) => new()
    {
        Content = [new TextContentBlock { Text = Serialize(new ErrorEnvelope(error)) }],
        IsError = true,
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Json);

    private sealed record OkEnvelope<T>(T Result)
    {
        public bool Ok => true;
    }

    private sealed record ErrorEnvelope(CreoError Error)
    {
        public bool Ok => false;
    }
}
