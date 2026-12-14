namespace ATCX.Speech;

/// <summary>
/// Coordinates cancellation and disposal for one asynchronous operation.
/// Disposal waits for any cancellation callbacks already in flight.
/// </summary>
internal sealed class AsyncCancellationScope : IAsyncDisposable
{
    private readonly object _gate = new();
    private readonly CancellationTokenSource _source;
    private readonly CancellationToken _token;
    private Task? _cancelTask;
    private Task? _completionTask;
    private bool _completed;

    public AsyncCancellationScope(CancellationToken cancellationToken = default)
    {
        _source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _token = _source.Token;
    }

    public CancellationToken Token => _token;

    public Task CancelAsync()
    {
        lock (_gate)
        {
            if (_completed) return Task.CompletedTask;
            return _cancelTask ??= _source.CancelAsync();
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_completionTask is not null) return new ValueTask(_completionTask);
            _completed = true;
            _completionTask = DisposeAfterCancellationAsync(_cancelTask);
            return new ValueTask(_completionTask);
        }
    }

    private async Task DisposeAfterCancellationAsync(Task? cancellation)
    {
        try
        {
            if (cancellation is not null) await cancellation.ConfigureAwait(false);
        }
        finally
        {
            _source.Dispose();
        }
    }
}
