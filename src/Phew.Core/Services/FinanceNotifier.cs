namespace Phew.Core.Services;

/// <summary>
/// Thread-safe in-memory notification service for real-time synchronization of
/// household finance expenses across active WASM clients via SSE.
/// </summary>
public sealed class FinanceNotifier
{
    private long _version;

    public long Version => Interlocked.Read(ref _version);

    public event Action<long>? OnChanged;

    public long NotifyChanged(Action<Exception>? onSubscriberError = null)
    {
        var newVersion = Interlocked.Increment(ref _version);
        var handlers = OnChanged;
        if (handlers != null)
        {
            foreach (var handler in handlers.GetInvocationList().Cast<Action<long>>())
            {
                try
                {
                    handler(newVersion);
                }
                catch (ObjectDisposedException)
                {
                    // Ignore if a subscriber is currently disposing.
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Trace.TraceWarning($"FinanceNotifier subscriber failed: {ex}");
                    onSubscriberError?.Invoke(ex);
                }
            }
        }

        return newVersion;
    }
}
