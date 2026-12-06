using Microsoft.JSInterop;

namespace Phew.Client.Services;

/// <summary>
/// Subscribes to the stateless SSE endpoint (/api/v1/events/stream) via phewRealtime.js
/// and notifies interested WASM modules when server state changes.
/// </summary>
public sealed class RealtimeEventService : IAsyncDisposable
{
    private readonly IJSRuntime _jsRuntime;
    private readonly ConnectivityService _connectivity;
    private DotNetObjectReference<RealtimeEventService>? _dotNetRef;
    private bool _started;
    private bool _disposed;

    public RealtimeEventService(IJSRuntime jsRuntime, ConnectivityService connectivity)
    {
        _jsRuntime = jsRuntime;
        _connectivity = connectivity;
    }

    public event Action<string, long>? OnModuleChanged;
    public event Action? OnReconnected;

    public async Task StartAsync()
    {
        if (_started || _disposed)
        {
            return;
        }

        _started = true;
        _dotNetRef = DotNetObjectReference.Create(this);
        try
        {
            await _jsRuntime.InvokeVoidAsync("phewRealtime.init", _dotNetRef);
        }
        catch (Exception ex) when (ex is JSException or TaskCanceledException or ObjectDisposedException or InvalidOperationException)
        {
            // Ignore in test hosts without JS runtime
        }
    }

    [JSInvokable]
    public void OnBrowserOnlineChanged(bool online)
    {
        if (!_disposed)
        {
            _connectivity.UpdateBrowserOnline(online);
        }
    }

    [JSInvokable]
    public void OnStreamConnected(bool wasDisconnected)
    {
        if (_disposed)
        {
            return;
        }

        _connectivity.UpdateServerReachable(true);
        if (wasDisconnected)
        {
            OnReconnected?.Invoke();
        }
    }

    [JSInvokable]
    public void OnStreamDisconnected()
    {
        if (!_disposed)
        {
            _connectivity.UpdateServerReachable(false);
        }
    }

    [JSInvokable]
    public void OnServerEvent(string module, long version)
    {
        if (_disposed || string.IsNullOrWhiteSpace(module))
        {
            return;
        }

        _connectivity.UpdateServerReachable(true);
        OnModuleChanged?.Invoke(module, version);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            await _jsRuntime.InvokeVoidAsync("phewRealtime.dispose");
        }
        catch (Exception ex) when (ex is JSException or TaskCanceledException or ObjectDisposedException or InvalidOperationException)
        {
            // Ignore
        }

        _dotNetRef?.Dispose();
        _dotNetRef = null;
    }
}
