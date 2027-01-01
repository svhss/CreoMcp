using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using CreoMcp.Core.Errors;
using Microsoft.Extensions.Logging;

namespace CreoMcp.Core.Threading;

/// <summary>
/// The single thread that talks to Creo.
/// All COM objects are created and used on this STA thread only; callers get plain DTOs back.
/// </summary>
/// <remarks>
/// A call to the out-of-process COM server cannot be cancelled. When a call runs past its timeout the caller
/// gets <see cref="ErrorCode.Timeout"/> at once, and the worker is marked busy: new calls fail fast with
/// <see cref="ErrorCode.Busy"/> until the hung call returns.
/// </remarks>
public sealed class CreoWorker : IDisposable
{
    private static readonly JsonSerializerOptions ArgsJson = new() { WriteIndented = false };

    private readonly BlockingCollection<WorkItem> _queue = new();
    private readonly ILogger _log;
    private readonly Thread _thread;
    private readonly TimeSpan _idleInterval;
    private WorkItem? _running;
    private WorkItem? _hung; // set/cleared with Interlocked; read with Volatile.Read
    private bool _disposed;

    public CreoWorker(ILogger<CreoWorker> log, TimeSpan? idleInterval = null)
    {
        _log = log;
        _idleInterval = idleInterval ?? TimeSpan.FromSeconds(1);
        _thread = new Thread(Loop) { IsBackground = true, Name = "creo-worker" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    /// <summary>Runs on the worker thread when no work arrived for the idle interval (for example EventProcess).</summary>
    public Action? IdleAction { get; set; }

    /// <summary>True while a call that timed out is still running inside Creo.</summary>
    public bool IsBusy => Volatile.Read(ref _hung) is not null;

    /// <summary>Name of the hung call, if any.</summary>
    public string? BusyWith => Volatile.Read(ref _hung)?.Operation;

    public int ManagedThreadId => _thread.ManagedThreadId;

    public Task RunAsync(string operation, Action work, TimeSpan timeout, CancellationToken ct = default, object? args = null)
        => RunAsync<object?>(operation, () => { work(); return null; }, timeout, ct, args);

    public async Task<T> RunAsync<T>(string operation, Func<T> work, TimeSpan timeout, CancellationToken ct = default, object? args = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var hung = Volatile.Read(ref _hung);
        if (hung is not null)
        {
            throw new CreoException(ErrorCode.Busy,
                $"Creo is still busy with an earlier call ({hung.Operation}) that timed out.",
                "Check the Creo window for an open dialog or a long regeneration and ask the user to finish it. " +
                "Then call creo_status: busy is false when Creo is free. Reconnecting does not help while busy.");
        }

        var item = new WorkItem(operation, () => work(), FormatArgs(args));
        _queue.Add(item, ct);
        try
        {
            var result = await item.Completion.Task.WaitAsync(timeout, ct).ConfigureAwait(false);
            return (T)result!;
        }
        catch (TimeoutException)
        {
            if (item.TryAbandonBeforeStart())
            {
                throw new CreoException(ErrorCode.Timeout,
                    $"{operation} did not start within {timeout.TotalSeconds:0.#} s because Creo was busy.",
                    "Retry the call.");
            }
            Interlocked.Exchange(ref _hung, item);
            // The call may have finished between the timeout and the line above; the worker's finally then
            // missed the busy mark, so clear it here (otherwise the worker would stay busy forever).
            if (item.Completion.Task.IsCompleted) Interlocked.CompareExchange(ref _hung, null, item);
            _log.LogWarning("Creo call {Operation} timed out after {Timeout} s; worker marked busy", operation, timeout.TotalSeconds);
            throw new CreoException(ErrorCode.Timeout,
                $"{operation} did not finish within {timeout.TotalSeconds:0.#} s.",
                "Creo may show a dialog or be doing a long regeneration. Check the Creo window, then call creo_status " +
                "(busy is false when Creo is free) and retry.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            item.TryAbandonBeforeStart();
            throw;
        }
    }

    private void Loop()
    {
        // Tool messages are read by the AI: invariant number formatting on the thread that builds most of them.
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        System.Globalization.CultureInfo.CurrentUICulture = System.Globalization.CultureInfo.InvariantCulture;
        while (!_queue.IsCompleted)
        {
            WorkItem? item;
            try
            {
                if (!_queue.TryTake(out item, _idleInterval))
                {
                    RunIdle();
                    continue;
                }
            }
            catch (InvalidOperationException)
            {
                break; // CompleteAdding was called
            }

            if (!item.TryStart())
            {
                continue; // abandoned while queued
            }

            _running = item;
            var sw = Stopwatch.StartNew();
            _log.LogDebug("Creo call {Operation} start {Args}", item.Operation, item.Args);
            try
            {
                var result = item.Work();
                sw.Stop();
                _log.LogInformation("Creo call {Operation} ok in {Ms} ms {Args}", item.Operation, sw.ElapsedMilliseconds, item.Args);
                item.Completion.TrySetResult(result);
            }
            catch (Exception ex)
            {
                sw.Stop();
                _log.LogWarning(ex, "Creo call {Operation} failed in {Ms} ms {Args}", item.Operation, sw.ElapsedMilliseconds, item.Args);
                item.Completion.TrySetException(ex);
            }
            finally
            {
                _running = null;
                if (ReferenceEquals(Interlocked.CompareExchange(ref _hung, null, item), item))
                {
                    _log.LogWarning("Hung Creo call {Operation} returned after {Ms} ms; worker no longer busy", item.Operation, sw.ElapsedMilliseconds);
                }
            }
        }
    }

    private void RunIdle()
    {
        var idle = IdleAction;
        if (idle is null) return;
        try
        {
            idle();
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "Idle action failed");
        }
    }

    private static string FormatArgs(object? args)
    {
        if (args is null) return "{}";
        try
        {
            return JsonSerializer.Serialize(args, ArgsJson);
        }
        catch (Exception)
        {
            return args.ToString() ?? "";
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _queue.CompleteAdding();
        if (!_thread.Join(TimeSpan.FromSeconds(5)))
        {
            _log.LogWarning("Creo worker did not stop within 5 s (running: {Operation})", _running?.Operation);
        }
    }

    private sealed class WorkItem(string operation, Func<object?> work, string args)
    {
        private const int Pending = 0, Running = 1, Abandoned = 2;
        private int _state;

        public string Operation { get; } = operation;
        public Func<object?> Work { get; } = work;
        public string Args { get; } = args;
        public TaskCompletionSource<object?> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool TryStart() => Interlocked.CompareExchange(ref _state, Running, Pending) == Pending;

        public bool TryAbandonBeforeStart() => Interlocked.CompareExchange(ref _state, Abandoned, Pending) == Pending;
    }
}
