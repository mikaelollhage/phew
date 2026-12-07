using System.Globalization;

namespace Phew.Client.Services;

public enum ConnectivityBannerKind
{
    Hidden,
    Offline,
    Error,
    Syncing,
    Synced
}

public sealed record ConnectivityBannerState(
    ConnectivityBannerKind Kind,
    string CssClass,
    string Message,
    bool IsTransient)
{
    public static readonly ConnectivityBannerState Hidden = new(
        ConnectivityBannerKind.Hidden,
        string.Empty,
        string.Empty,
        IsTransient: false);

    public bool IsVisible => Kind != ConnectivityBannerKind.Hidden;
}

/// <summary>
/// Shared client connectivity and synchronization state for the WASM shell.
/// Separates internal synchronization state (browser online status, server reachability,
/// per-module sync activity, pending operation counts, unresolved conflicts, errors, and
/// last successful sync timestamp) from user-facing banner notification policy.
/// </summary>
public sealed class ConnectivityService : IDisposable
{
    private static readonly TimeSpan TransientStatusDuration = TimeSpan.FromSeconds(3.5);

    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<string, ModuleSyncState> _moduleStates = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _transientCts;
    private bool _isRecoverySessionActive;
    private bool _disposed;

    private sealed record ModuleSyncState(
        bool IsSyncing,
        int PendingCount,
        string? LastSyncError,
        int UnresolvedConflictCount);

    public ConnectivityService(TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public bool IsBrowserOnline { get; private set; } = true;
    public bool IsServerReachable { get; private set; } = true;
    public bool IsSyncing { get; private set; }
    public int PendingCount { get; private set; }
    public int UnresolvedConflictCount { get; private set; }
    public string? LastSyncError { get; private set; }
    public string? TransientStatusMessage { get; private set; }
    public DateTimeOffset? LastSyncedAt { get; private set; }

    public bool IsEffectivelyOnline => IsBrowserOnline && IsServerReachable;
    public ConnectivityBannerState BannerState => BuildBannerState();

    public event Action? OnChanged;
    public event Action<DateTimeOffset>? OnLastSyncedAtChanged;

    public string? FormatLastSyncedLocal() =>
        LastSyncedAt.HasValue
            ? LastSyncedAt.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
            : null;

    public void RecordSuccessfulSync(DateTimeOffset? syncedAtUtc = null)
    {
        var timestamp = (syncedAtUtc ?? _timeProvider.GetUtcNow()).ToUniversalTime();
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
            if (_isRecoverySessionActive || TransientStatusMessage != null)
            {
                changed = true;
            }
            _isRecoverySessionActive = false;
            ClearTransientStatusInternal();
        }
        if (changed)
        {
            if (!wasEffectivelyOnline && IsEffectivelyOnline)
            {
                HandleConnectivityRestoredInternal();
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
            _isRecoverySessionActive = false;
            ClearTransientStatusInternal();
        }
        else if (!wasEffectivelyOnline && IsEffectivelyOnline)
        {
            HandleConnectivityRestoredInternal();
        }

        OnChanged?.Invoke();
    }

    public void UpdateSyncState(bool isSyncing, int pendingCount, string? lastSyncError = null, int unresolvedConflictCount = 0)
    {
        UpdateModuleSyncState("default", isSyncing, pendingCount, lastSyncError, unresolvedConflictCount);
    }

    public void UpdateModuleSyncState(
        string module,
        bool isSyncing,
        int pendingCount,
        string? lastSyncError = null,
        int unresolvedConflictCount = 0)
    {
        var key = string.IsNullOrWhiteSpace(module) ? "default" : module.Trim();

        _moduleStates[key] = new ModuleSyncState(
            isSyncing,
            Math.Max(0, pendingCount),
            lastSyncError,
            Math.Max(0, unresolvedConflictCount));

        var nextSyncing = _moduleStates.Values.Any(s => s.IsSyncing);
        var nextPending = _moduleStates.Values.Sum(s => s.PendingCount);
        var nextConflicts = _moduleStates.Values.Sum(s => s.UnresolvedConflictCount);
        var nextError = _moduleStates.Values
            .Select(s => s.LastSyncError)
            .FirstOrDefault(e => !string.IsNullOrWhiteSpace(e));

        if (IsSyncing == nextSyncing &&
            PendingCount == nextPending &&
            UnresolvedConflictCount == nextConflicts &&
            string.Equals(LastSyncError, nextError, StringComparison.Ordinal))
        {
            return;
        }

        IsSyncing = nextSyncing;
        PendingCount = nextPending;
        UnresolvedConflictCount = nextConflicts;
        LastSyncError = nextError;

        if (!IsEffectivelyOnline)
        {
            ClearTransientStatusInternal();
        }
        else if (!string.IsNullOrWhiteSpace(LastSyncError))
        {
            ClearTransientStatusInternal();
            if (_isRecoverySessionActive && !IsSyncing && PendingCount == 0)
            {
                _isRecoverySessionActive = false;
            }
        }
        else if (_isRecoverySessionActive && !IsSyncing && PendingCount == 0)
        {
            _isRecoverySessionActive = false;
            if (UnresolvedConflictCount == 0)
            {
                ShowTransientStatusInternal("Ändringar synkroniserade");
            }
            else
            {
                ClearTransientStatusInternal();
            }
        }

        OnChanged?.Invoke();
    }

    public void NotifySynced(string message = "Ändringar synkroniserade")
    {
        if (!IsEffectivelyOnline ||
            IsSyncing ||
            PendingCount > 0 ||
            UnresolvedConflictCount > 0 ||
            !string.IsNullOrWhiteSpace(LastSyncError))
        {
            return;
        }

        ShowTransientStatusInternal(message);
        OnChanged?.Invoke();
    }

    private void HandleConnectivityRestoredInternal()
    {
        ClearTransientStatusInternal();
        if (PendingCount > 0)
        {
            _isRecoverySessionActive = true;
        }
        else
        {
            _isRecoverySessionActive = false;
        }
    }

    private ConnectivityBannerState BuildBannerState()
    {
        if (!IsEffectivelyOnline)
        {
            var lastSynced = FormatLastSyncedLocal();
            var baseText = !string.IsNullOrWhiteSpace(lastSynced)
                ? $"Offline-läge · Senast synkad {lastSynced}"
                : "Offline-läge";
            var text = PendingCount > 0
                ? $"{baseText} · {PendingCount} väntande"
                : baseText;
            return new ConnectivityBannerState(ConnectivityBannerKind.Offline, "is-offline", text, IsTransient: false);
        }

        if (!string.IsNullOrWhiteSpace(LastSyncError))
        {
            return new ConnectivityBannerState(ConnectivityBannerKind.Error, "is-error", LastSyncError!, IsTransient: false);
        }

        if (_isRecoverySessionActive && (IsSyncing || PendingCount > 0))
        {
            var text = PendingCount > 0
                ? $"Synkroniserar {PendingCount} ändring{(PendingCount == 1 ? "" : "ar")}…"
                : "Synkroniserar…";
            return new ConnectivityBannerState(ConnectivityBannerKind.Syncing, "is-syncing", text, IsTransient: true);
        }

        if (!string.IsNullOrWhiteSpace(TransientStatusMessage))
        {
            return new ConnectivityBannerState(ConnectivityBannerKind.Synced, "is-synced", TransientStatusMessage!, IsTransient: true);
        }

        return ConnectivityBannerState.Hidden;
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
            await Task.Delay(TransientStatusDuration, _timeProvider, ct);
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
