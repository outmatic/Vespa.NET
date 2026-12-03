using System.Diagnostics;

namespace Vespa.Benchmarks;

internal sealed class BenchmarkRun : IDisposable
{
    private readonly CancellationTokenSource _cancellation;
    private readonly Lock _gate = new();
    private bool _disposed;

    internal BenchmarkRun(TimeSpan timeout)
    {
        _cancellation = new CancellationTokenSource(timeout);
        Console.CancelKeyPress += Cancel;
    }

    internal CancellationToken Token => _cancellation.Token;

    internal async Task WaitUntilAsync(Func<Task<bool>> ready, string description)
    {
        var started = Stopwatch.GetTimestamp();
        while (!await ready())
        {
            if (Stopwatch.GetElapsedTime(started) >= TimeSpan.FromMinutes(5))
                throw new TimeoutException($"Timed out waiting for {description}.");
            await Task.Delay(500, Token);
        }
    }

    private void Cancel(object? sender, ConsoleCancelEventArgs args)
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            args.Cancel = true;
            _cancellation.Cancel();
        }
    }

    public void Dispose()
    {
        Console.CancelKeyPress -= Cancel;
        // A console callback may already be in flight when it is unsubscribed.
        lock (_gate)
        {
            _disposed = true;
            _cancellation.Dispose();
        }
    }
}
