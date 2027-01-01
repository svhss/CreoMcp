using System.Text.Json;
using CreoMcp.Core.Errors;
using CreoMcp.Host;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Protocol;

namespace CreoMcp.Tests;

public sealed class ToolRunnerTests
{
    private readonly ToolRunner _runner = new(NullLogger<ToolRunner>.Instance);

    private static JsonElement Body(CallToolResult r) =>
        JsonDocument.Parse(Assert.IsType<TextContentBlock>(r.Content[0]).Text).RootElement;

    [Fact]
    public async Task Ok_envelope_uses_snake_case()
    {
        var r = await _runner.RunAsync("t", () => Task.FromResult(new { WorkFolder = "C:\\w", OpenModelCount = 2 }));
        Assert.False(r.IsError);
        var body = Body(r);
        Assert.True(body.GetProperty("ok").GetBoolean());
        Assert.Equal("C:\\w", body.GetProperty("result").GetProperty("work_folder").GetString());
        Assert.Equal(2, body.GetProperty("result").GetProperty("open_model_count").GetInt32());
    }

    [Fact]
    public async Task CreoException_becomes_error_envelope()
    {
        var r = await _runner.RunAsync<int>("t", () =>
            throw new CreoException(ErrorCode.RegenFailed, "Feature EXTRUDE_2 (id 45) failed.", "Close the sketch.", 45));
        Assert.True(r.IsError);
        var body = Body(r);
        Assert.False(body.GetProperty("ok").GetBoolean());
        var error = body.GetProperty("error");
        Assert.Equal("REGEN_FAILED", error.GetProperty("code").GetString());
        Assert.Equal(45, error.GetProperty("feature_id").GetInt32());
        Assert.Equal("Close the sketch.", error.GetProperty("hint").GetString());
    }

    [Fact]
    public async Task Null_fields_are_omitted()
    {
        var r = await _runner.RunAsync<int>("t", () => throw new CreoException(ErrorCode.NotConnected, "no creo"));
        var error = Body(r).GetProperty("error");
        Assert.False(error.TryGetProperty("feature_id", out _));
        Assert.False(error.TryGetProperty("hint", out _));
    }

    [Fact]
    public async Task Unexpected_exception_becomes_creo_error()
    {
        var r = await _runner.RunAsync<int>("t", () => throw new InvalidOperationException("boom"));
        Assert.True(r.IsError);
        Assert.Equal("CREO_ERROR", Body(r).GetProperty("error").GetProperty("code").GetString());
    }

    [Theory]
    [InlineData(ErrorCode.NotConnected, "NOT_CONNECTED")]
    [InlineData(ErrorCode.NotSupportedByBackend, "NOT_SUPPORTED_BY_BACKEND")]
    [InlineData(ErrorCode.FileExists, "FILE_EXISTS")]
    public void Error_codes_serialize_as_upper_snake(ErrorCode code, string expected)
    {
        Assert.Equal($"\"{expected}\"", JsonSerializer.Serialize(code));
    }
}
