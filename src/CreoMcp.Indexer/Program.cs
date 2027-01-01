using System.Globalization;
using CreoMcp.Core;
using CreoMcp.Core.Errors;
using CreoMcp.Core.Paths;
using CreoMcp.Core.Threading;
using CreoMcp.Indexer;
using CreoMcp.Library;
using CreoMcp.VbApi;
using Microsoft.Extensions.Logging;
using Serilog;

// Batch program of the drawing library. Exit codes: 0 finished, 1 error, 2 wrong arguments,
// 3 the run stopped early (run it again to go on).

const string Usage = """
    creomcp-index scan    --config <file>                              list the drawings, no Creo needed
    creomcp-index run     --config <file> [--limit N] [--retry-failed] read new and changed drawings with Creo
                          [--workdir <folder>] [--timeout <seconds>]
    creomcp-index derive  --config <file> [--all]                      calculate the conclusions again, no Creo needed
    creomcp-index report  --config <file>                              what is in the library
    creomcp-index remove  --config <file> --list <file>                take out the drawings in the list (one path per line);
                          removed drawings that are not in the list come back
    """;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
Console.OutputEncoding = System.Text.Encoding.UTF8;

string? configFile = null, workDir = null, listFile = null;
int? limit = null;
// The part's reading time grows with its faces: some need more than the 60 s of the server.
var timeout = 300;
bool retryFailed = false, all = false;
var command = args.FirstOrDefault();
for (var i = 1; i < args.Length; i++)
{
    string? Value() => i + 1 < args.Length ? args[++i] : null;
    var ok = args[i] switch
    {
        "--config" => (configFile = Value()) is not null,
        "--workdir" when command == "run" => (workDir = Value()) is not null,
        "--limit" when command == "run" => int.TryParse(Value(), out var n) && (limit = n) > 0,
        "--timeout" when command == "run" => int.TryParse(Value(), out timeout) && timeout >= 30,
        "--retry-failed" when command == "run" => retryFailed = true,
        "--list" when command == "remove" => (listFile = Value()) is not null,
        "--all" when command == "derive" => all = true,
        _ => false,
    };
    if (!ok) return Wrong($"Wrong argument: {args[i]}");
}
if (command is not ("scan" or "run" or "derive" or "report" or "remove")) return Wrong(null);
if (configFile is null) return Wrong("--config is missing.");
if (command == "remove" && listFile is null) return Wrong("--list is missing.");

try
{
    var config = IndexConfig.Load(configFile);
    switch (command)
    {
        case "scan":
        {
            using var store = File.Exists(config.Database) ? LibraryStore.OpenForReading(config.Database) : null;
            foreach (var line in Reports.Scan(config, store)) Console.WriteLine(line);
            return 0;
        }
        case "derive":
        {
            if (!File.Exists(config.Database)) throw new UserException($"There is no database {config.Database} yet: run first.");
            using var store = LibraryStore.OpenForWriting(config.Database);
            Console.WriteLine($"{store.DeriveAgain(all)} drawing(s) calculated again.");
            return 0;
        }
        case "remove":
        {
            if (!File.Exists(config.Database)) throw new UserException($"There is no database {config.Database} yet: run first.");
            if (!File.Exists(listFile)) throw new UserException($"There is no file {listFile}.");
            using var store = LibraryStore.OpenForWriting(config.Database);
            var (removed, restored, unknown) = store.SetRemoved(File.ReadLines(listFile).Select(l => l.Trim()).Where(l => l.Length > 0));
            if (unknown.Count > 0) throw new UserException($"Nothing was changed. Not in the library as read drawings: {string.Join(", ", unknown.Take(10))}{(unknown.Count > 10 ? $" and {unknown.Count - 10} more" : "")}");
            Console.WriteLine($"{removed} drawing(s) taken out, {restored} back in.");
            return 0;
        }
        case "report":
        {
            using var store = LibraryStore.OpenForReading(config.Database);
            foreach (var line in Reports.Report(config, store)) Console.WriteLine(line);
            return 0;
        }
        default:
            return await RunAsync(config);
    }
}
catch (UserException ex)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}
catch (CreoException ex)
{
    Console.Error.WriteLine($"{ex.Error.Message} {ex.Error.Hint}");
    return 1;
}

async Task<int> RunAsync(IndexConfig config)
{
    Console.WriteLine("Do not use Creo and do not use the MCP server (Claude Desktop) until this ends: both change Creo's working folder.");
    Console.WriteLine("Ctrl+C stops after the current drawing.");
    // Beside the database: the log names customer files too.
    using var file = new LoggerConfiguration().MinimumLevel.Debug()
        .WriteTo.File(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(config.Database))!, "logs", "index-.log"), rollingInterval: RollingInterval.Day, retainedFileCountLimit: 14)
        .CreateLogger();
    using var logs = LoggerFactory.Create(b => b.SetMinimumLevel(LogLevel.Debug).AddSerilog(file));
    var log = logs.CreateLogger("creomcp-index");

    var options = new CreoMcpOptions { CallTimeoutSeconds = timeout };
    if (workDir is not null) options.WorkDir = workDir;
    var work = new WorkFolder(options.WorkDir);
    using var stop = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) =>
    {
        if (stop.IsCancellationRequested) return; // the second time ends at once
        e.Cancel = true;
        stop.Cancel();
        Console.WriteLine("Stopping after this drawing...");
    };

    using var store = LibraryStore.OpenForWriting(config.Database);
    using var worker = new CreoWorker(logs.CreateLogger<CreoWorker>());
    using var backend = new VbApiBackend(worker, options, work, logs.CreateLogger<VbApiBackend>());
    void Print(string line)
    {
        Console.WriteLine(line);
        log.LogInformation("{Line}", line);
    }
    var result = await new IndexRun(config, store, backend, work.Root, Print).RunAsync(new RunOptions { Limit = limit, RetryFailed = retryFailed }, stop.Token);
    Print($"{result.Done} done, {result.Failed} failed, {result.Skipped} skipped, {result.Unchanged} not changed since the last run.");
    if (result.StoppedBecause is null) return 0;
    Print("STOPPED: " + result.StoppedBecause);
    return 3;
}

static int Wrong(string? message)
{
    if (message is not null) Console.Error.WriteLine(message);
    Console.Error.WriteLine(Usage);
    return 2;
}
