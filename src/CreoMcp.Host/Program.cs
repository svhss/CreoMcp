using CreoMcp.Core;
using System.Globalization;
using CreoMcp.Core.Paths;
using CreoMcp.Core.Profile;
using CreoMcp.Core.Threading;
using CreoMcp.Host;
using CreoMcp.Host.Fake;
using CreoMcp.VbApi;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;
using Serilog;
using Serilog.Events;

// Messages are read by the AI: numbers always with a decimal point, whatever the Windows locale (a Hungarian
// locale printed "9,5" in a tool message, seen live in M8).
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;

// Stdout is reserved for MCP frames. All logging goes to a file and stderr.
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
});
builder.Configuration.AddEnvironmentVariables("CREOMCP_");

var options = new CreoMcpOptions();
builder.Configuration.Bind(options);
// Short aliases: --workdir, --backend, --logdir, --timeout
options.WorkDir = builder.Configuration["workdir"] ?? options.WorkDir;
options.Backend = builder.Configuration["backend"] ?? options.Backend;
options.LogDir = builder.Configuration["logdir"] ?? options.LogDir;
if (int.TryParse(builder.Configuration["timeout"], out var timeout)) options.CallTimeoutSeconds = timeout;
if (options.CallTimeoutSeconds < 5 || options.ConnectTimeoutSeconds < 1 || options.ConnectTimeoutSeconds >= options.CallTimeoutSeconds)
{
    Console.Error.WriteLine($"Invalid timeouts: call {options.CallTimeoutSeconds} s (min 5), connect {options.ConnectTimeoutSeconds} s " +
                            "(min 1, and less than the call timeout).");
    return 2;
}

var logDir = options.LogDir ?? Path.Combine(AppContext.BaseDirectory, "logs");
Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Debug()
    .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
    .MinimumLevel.Override("ModelContextProtocol", LogEventLevel.Information)
    .WriteTo.File(Path.Combine(logDir, "creomcp-.log"), rollingInterval: RollingInterval.Day, retainedFileCountLimit: 14,
        outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}")
    .WriteTo.Console(standardErrorFromLevel: LogEventLevel.Verbose, restrictedToMinimumLevel: LogEventLevel.Information)
    .CreateLogger();

builder.Logging.ClearProviders();
builder.Services.AddSerilog();

builder.Services.AddSingleton(options);
builder.Services.AddSingleton(_ => new WorkFolder(options.WorkDir));
builder.Services.AddSingleton(sp => new UserProfile(Path.Combine(sp.GetRequiredService<WorkFolder>().Root, UserProfile.FileName)));
builder.Services.AddSingleton<ProfileText>();
builder.Services.AddSingleton<CreoWorker>();
builder.Services.AddSingleton<ToolRunner>();
switch (options.Backend.ToLowerInvariant())
{
    case "fake":
        builder.Services.AddSingleton<ICreoBackend, FakeCreoBackend>();
        break;
    case "vbapi":
        builder.Services.AddSingleton<ICreoBackend, VbApiBackend>();
        break;
    default:
        Console.Error.WriteLine($"Unknown backend '{options.Backend}'. Use vbapi or fake.");
        return 2;
}

builder.Services
    .AddMcpServer(o => o.ServerInfo = new() { Name = "creo-mcp", Version = ServerInfo.Version })
    .WithStdioServerTransport()
    // Tool input names come from the C# parameter names; use snake_case parameter names (feature_id) where needed.
    .WithToolsFromAssembly(typeof(Program).Assembly);
// Sent once, when the client connects. A client may ignore it and it goes stale, so creo_status sends the profile too.
builder.Services.AddOptions<McpServerOptions>().Configure<ProfileText>((o, profile) => o.ServerInstructions = profile.Instructions());

try
{
    var app = builder.Build();
    var log = app.Services.GetRequiredService<ILogger<Program>>();
    log.LogInformation("creo-mcp {Version} starting: backend={Backend} workdir={WorkDir} logdir={LogDir}",
        ServerInfo.Version, options.Backend, options.WorkDir, logDir);
    app.Services.GetRequiredService<WorkFolder>().EnsureExists();
    app.Services.GetRequiredService<ProfileText>().EnsureExists();
    await app.RunAsync();
    return 0;
}
catch (Exception ex)
{
    Log.Fatal(ex, "creo-mcp stopped with an error");
    return 1;
}
finally
{
    await Log.CloseAndFlushAsync();
}
