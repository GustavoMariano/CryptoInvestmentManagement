namespace CryptoInvestmentManagement.Mobile.Services;

internal sealed class ForegroundCycle(Func<CancellationToken, Task> run, Action<Exception>? reportFailure = null) : IAsyncDisposable
{
    private readonly object _gate = new();
    private CancellationTokenSource? _active;
    private Task _tail = Task.CompletedTask;
    private bool _disposed;

    public void Start()
    {
        lock (_gate)
        {
            if (_disposed || _active is not null)
                return;

            var preceding = _tail;
            var next = new CancellationTokenSource();
            _active = next;
            _tail = Task.Run(async () =>
            {
                try
                {
                    await preceding.ConfigureAwait(false);
                    next.Token.ThrowIfCancellationRequested();
                    await run(next.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (next.IsCancellationRequested)
                {
                }
                catch (Exception error)
                {
                    reportFailure?.Invoke(error);
                }
                finally
                {
                    lock (_gate)
                    {
                        if (ReferenceEquals(_active, next))
                            _active = null;
                        next.Dispose();
                    }
                }
            });
        }
    }

    public void Stop()
    {
        lock (_gate)
            CancelActive();
    }

    public ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            _disposed = true;
            CancelActive();
            return new ValueTask(_tail);
        }
    }

    private void CancelActive()
    {
        _active?.Cancel();
        _active = null;
    }
}
