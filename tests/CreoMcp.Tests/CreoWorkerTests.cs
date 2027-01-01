using CreoMcp.Core.Errors;
using CreoMcp.Core.Threading;
using Microsoft.Extensions.Logging.Abstractions;

namespace CreoMcp.Tests;

public sealed class CreoWorkerTests : IDisposable
{
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(10);
    private readonly CreoWorker _worker = new(NullLogger<CreoWorker>.Instance, TimeSpan.FromMilliseconds(50));

    public void Dispose() => _worker.Dispose();

    [Fact]
    public async Task Runs_on_one_sta_thread()
    {
        var a = await _worker.RunAsync("a", () => (Environment.CurrentManagedThreadId, Thread.CurrentThread.GetApartmentState()), Long);
        var b = await _worker.RunAsync("b", () => Environment.CurrentManagedThreadId, Long);
        Assert.Equal(ApartmentState.STA, a.Item2);
        Assert.Equal(a.Item1, b);
        Assert.Equal(_worker.ManagedThreadId, b);
        Assert.NotEqual(Environment.CurrentManagedThreadId, b);
    }

    [Fact]
    public async Task Formats_numbers_with_a_decimal_point_whatever_the_locale()
    {
        var before = System.Globalization.CultureInfo.DefaultThreadCurrentCulture;
        System.Globalization.CultureInfo.DefaultThreadCurrentCulture = new System.Globalization.CultureInfo("hu-HU");
        try
        {
            using var worker = new CreoWorker(NullLogger<CreoWorker>.Instance, TimeSpan.FromMilliseconds(50));
            Assert.Equal("9.5", await worker.RunAsync("fmt", () => $"{9.5}", Long));
        }
        finally
        {
            System.Globalization.CultureInfo.DefaultThreadCurrentCulture = before;
        }
    }

    [Fact]
    public async Task Runs_calls_in_order_one_at_a_time()
    {
        var running = 0;
        var maxParallel = 0;
        var order = new List<int>();
        var tasks = Enumerable.Range(0, 20).Select(i => _worker.RunAsync($"op{i}", () =>
        {
            var now = Interlocked.Increment(ref running);
            maxParallel = Math.Max(maxParallel, now);
            Thread.Sleep(2);
            order.Add(i);
            Interlocked.Decrement(ref running);
            return i;
        }, Long)).ToArray();
        await Task.WhenAll(tasks);
        Assert.Equal(1, maxParallel);
        Assert.Equal(Enumerable.Range(0, 20), order);
    }

    [Fact]
    public async Task Propagates_exceptions_unchanged()
    {
        var ex = await Assert.ThrowsAsync<CreoException>(() =>
            _worker.RunAsync<int>("bad", () => throw new CreoException(ErrorCode.ModelNotFound, "nope"), Long));
        Assert.Equal(ErrorCode.ModelNotFound, ex.Error.Code);
        Assert.Equal(1, await _worker.RunAsync("after", () => 1, Long)); // worker still alive
    }

    [Fact]
    public async Task Timeout_marks_busy_then_recovers()
    {
        using var release = new ManualResetEventSlim();
        var hung = _worker.RunAsync("slow", () => { release.Wait(); return 1; }, TimeSpan.FromMilliseconds(100));

        var timeout = await Assert.ThrowsAsync<CreoException>(() => hung);
        Assert.Equal(ErrorCode.Timeout, timeout.Error.Code);
        Assert.True(_worker.IsBusy);
        Assert.Equal("slow", _worker.BusyWith);

        var busy = await Assert.ThrowsAsync<CreoException>(() => _worker.RunAsync("next", () => 2, Long));
        Assert.Equal(ErrorCode.Busy, busy.Error.Code);

        release.Set();
        await WaitUntil(() => !_worker.IsBusy);
        Assert.Equal(3, await _worker.RunAsync("later", () => 3, Long));
    }

    /// <summary>Calls that finish right at their timeout must never leave the worker busy for good.</summary>
    [Fact]
    public async Task Calls_finishing_at_the_timeout_never_leave_worker_busy()
    {
        for (var i = 0; i < 60; i++)
        {
            var timeout = TimeSpan.FromMilliseconds(15);
            try
            {
                await _worker.RunAsync($"edge{i}", () => { Thread.Sleep(15); return i; }, timeout);
            }
            catch (CreoException ex) when (ex.Error.Code is ErrorCode.Timeout)
            {
            }
            await WaitUntil(() => !_worker.IsBusy);
        }
    }

    [Fact]
    public async Task Queued_call_that_times_out_is_never_run()
    {
        using var release = new ManualResetEventSlim();
        var ran = false;
        var first = _worker.RunAsync("first", () => { release.Wait(); return 1; }, Long);
        var second = _worker.RunAsync("second", () => { ran = true; return 2; }, TimeSpan.FromMilliseconds(100));

        var ex = await Assert.ThrowsAsync<CreoException>(() => second);
        Assert.Equal(ErrorCode.Timeout, ex.Error.Code);
        Assert.False(_worker.IsBusy); // the queued call never started, so the worker is not hung

        release.Set();
        await first;
        await _worker.RunAsync("flush", () => 0, Long);
        Assert.False(ran);
    }

    [Fact]
    public async Task Idle_action_runs_on_worker_thread()
    {
        var tcs = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        _worker.IdleAction = () => tcs.TrySetResult(Environment.CurrentManagedThreadId);
        var id = await tcs.Task.WaitAsync(Long);
        Assert.Equal(_worker.ManagedThreadId, id);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition());
    }
}
