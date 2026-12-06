using System.Globalization;

namespace Phew.Client.Services;

/// <summary>
/// Shared client connectivity and synchronization state for the WASM shell.
/// Aggregates browser online status, server reachability, per-module sync status,
/// pending operation counts, actual last successful sync timestamp, and transient
/// reconnection/sync-completion notices.
/// </summary>
public sealed class ConnectivityService : IDisposable
{
    private readonly Dictionary<string, ModuleSyncState> _moduleStates = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _transientCts;
    private bool _disposed;

    private sealed record ModuleSyncState(bool IsSyncing, int PendingCount, string? LastSyncError);

    public bool IsBrowserOnline { get; private set; } = true;
    public bool IsServerReachable { get; private set; } = true;
    public bool IsSyncing { get; private set; }
    public int PendingCount { get; private set; }
    public string? LastSyncError { get; private set; }
    public string? TransientStatusMessage { get; private set; }
    public DateTimeOffset? LastSyncedAt { get; private set; }

    public bool IsEffectivelyOnline => IsBrowserOnline && IsServerReachable;

    public event Action? OnChanged;
    public event Action<DateTimeOffset>? OnLastSyncedAtChanged;

    public string? FormatLastSyncedLocal() =>
        LastSyncedAt.HasValue
            ? LastSyncedAt.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
            : null;

    public void RecordSuccessfulSync(DateTimeOffset? syncedAtUtc = null)
    {
        var timestamp = (syncedAtUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();
        if (LastSyncedAt.HasValue && timestamp <= LastSyncedAt.Value)
        {
            return;
        }

        LastSyncedAt = timestamp;
        OnLastSyncedAtChanged?.Invoke(timestamp);
        if (!IsEffectivelyOnline)
        {
            OnChanged?.Invoke();
        }
    }

    public void TryRecordSuccessfulSyncIso(string? isoTimestamp)
    {
        if (string.IsNullOrWhiteSpace(isoTimestamp))
        {
            return;
        }

        if (DateTimeOffset.TryParse(isoTimestamp, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
        {
            RecordSuccessfulSync(parsed.ToUniversalTime());
        }
    }

    public void UpdateBrowserOnline(bool online)
    {
        var wasEffectivelyOnline = IsEffectivelyOnline;
        var changed = IsBrowserOnline != online;
        IsBrowserOnline = online;
        if (!online)
        {
            if (IsServerReachable)
            {
                IsServerReachable = false;
                changed = true;
            }
            if (ClearAllModuleSyncingInternal())
            {
                changed = true;
            }
            ClearTransientStatusInternal();
        }
        if (changed)
        {
            if (!wasEffectivelyOnline && IsEffectivelyOnline)
            {
                ShowTransientStatusInternal(PendingCount > 0 ? null : "Anslutningen är tillbaka");
            }
            OnChanged?.Invoke();
        }
    }

    public void UpdateServerReachable(bool reachable)
    {
        if (IsServerReachable == reachable)
        {
            return;
        }

        var wasEffectivelyOnline = IsEffectivelyOnline;
        IsServerReachable = reachable;
        if (!reachable)
        {
            ClearAllModuleSyncingInternal();
            ClearTransientStatusInternal();
        }
        else if (!wasEffectivelyOnline && IsEffectivelyOnline && !IsSyncing)
        {
            ShowTransientStatusInternal(PendingCount > 0 ? null : "Anslutningen är tillbaka");
        }

        OnChanged?.Invoke();
    }

    public void UpdateSyncState(bool isSyncing, int pendingCount, string? lastSyncError = null)
    {
        UpdateModuleSyncState("default", isSyncing, pendingCount, lastSyncError);
    }

    public void UpdateModuleSyncState(string module, bool isSyncing, int pendingCount, string? lastSyncError = null)
    {
        var key = string.IsNullOrWhiteSpace(module) ? "default" : module.Trim();
        var prevTotalPending = PendingCount;
        var prevSyncing = IsSyncing;
        var prevError = LastSyncError;

        _moduleStates[key] = new ModuleSyncState(isSyncing, Math.Max(0, pendingCount), lastSyncError);

        var nextSyncing = _moduleStates.Values.Any(s => s.IsSyncing);
        var nextPending = _moduleStates.Values.Sum(s => s.PendingCount);
        var nextError = _moduleStates.Values
            .Select(s => s.LastSyncError)
            .FirstOrDefault(e => !string.IsNullOrWhiteSpace(e));

        if (IsSyncing == nextSyncing &&
            PendingCount == nextPending &&
            string.Equals(LastSyncError, nextError, StringComparison.Ordinal))
        {
            return;
        }

        IsSyncing = nextSyncing;
        PendingCount = nextPending;
        LastSyncError = nextError;

        if (IsSyncing || !string.IsNullOrWhiteSpace(LastSyncError))
        {
            ClearTransientStatusInternal();
        }
        else if (IsEffectivelyOnline && prevTotalPending > 0 && nextPending == 0 && string.IsNullOrWhiteSpace(nextError))
        {
            ShowTransientStatusInternal("Ändringar synkroniserade");
        }
        else if (prevSyncing && !nextSyncing && IsEffectivelyOnline && nextPending == 0 && string.IsNullOrWhiteSpace(nextError) && prevError != null)
        {
            ShowTransientStatusInternal("Synkronisering klar");
        }

        OnChanged?.Invoke();
    }

    public void NotifySynced(string message = "Ändringar synkroniserade")
    {
        if (!IsEffectivelyOnline || IsSyncing || !string.IsNullOrWhiteSpace(LastSyncError))
        {
            return;
        }

        ShowTransientStatusInternal(message);
        OnChanged?.Invoke();
    }

    private void ShowTransientStatusInternal(string? message)
    {
        ClearTransientStatusInternal();
        if (string.IsNullOrWhiteSpace(message) || _disposed)
        {
            return;
        }

        TransientStatusMessage = message;
        var cts = new CancellationTokenSource();
        _transientCts = cts;
        _ = ClearTransientAfterDelayAsync(cts.Token);
    }

    private async Task ClearTransientAfterDelayAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(3.5), ct);
            if (!ct.IsCancellationRequested && !_disposed && TransientStatusMessage != null)
            {
                TransientStatusMessage = null;
                OnChanged?.Invoke();
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private bool ClearAllModuleSyncingInternal()
    {
        var changed = IsSyncing;
        foreach (var key in _moduleStates.Keys.ToList())
        {
            var cur = _moduleStates[key];
            if (cur.IsSyncing)
            {
                _moduleStates[key] = cur with { IsSyncing = false };
                changed = true;
            }
        }
        IsSyncing = false;
        return changed;
    }

    private void ClearTransientStatusInternal()
    {
        if (_transientCts != null)
        {
            try
            {
                _transientCts.Cancel();
                _transientCts.Dispose();
            }
            catch
            {
            }
            _transientCts = null;
        }
        TransientStatusMessage = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ClearTransientStatusInternal();
    }
}
