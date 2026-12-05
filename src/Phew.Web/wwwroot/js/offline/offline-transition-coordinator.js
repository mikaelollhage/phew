export const OFFLINE_TRANSITION_HISTORY_KEY = 'phew.offline.transitionHistory';
export const OFFLINE_TRANSITION_WINDOW_MS = 60000;
export const MAX_OFFLINE_TRANSITIONS_IN_WINDOW = 2;
export const OFFLINE_TRANSITION_COOLDOWN_MS = 10000;
export const RETURN_STABILITY_DEBOUNCE_MS = 2500;
export const RECOVERY_BACKOFF_DELAYS_MS = Object.freeze([10000, 20000, 30000, 60000]);

export function createOfflineTransitionCoordinator(deps = {}) {
    const storage = deps.storageObj !== undefined
        ? deps.storageObj
        : (typeof sessionStorage !== 'undefined' ? sessionStorage : null);
    const setTimer = deps.setTimeoutFn || ((fn, ms) => setTimeout(fn, ms));
    const clearTimer = deps.clearTimeoutFn || ((id) => clearTimeout(id));
    const nowFn = deps.nowFn || (() => Date.now());
    const getContext = deps.getContextFn || (() => ({}));
    const runRecoveryProbe = deps.runRecoveryProbeFn || (async () => {});
    const navigateOnline = deps.navigateOnlineFn || ((url) => {
        if (typeof window !== 'undefined' && window.location) {
            if (typeof window.location.replace === 'function') {
                window.location.replace(url);
            } else {
                window.location.href = url;
            }
        }
    });
    const onStateChange = deps.onStateChangeFn || (() => {});

    let returnTimerId = null;
    let recoveryTimerId = null;
    let recoveryAttempt = 0;
    let probeInFlight = false;
    let autoReturnDeferred = false;
    let disposed = false;

    function readHistory() {
        if (!storage) {
            return [];
        }
        const ts = nowFn();
        try {
            const raw = storage.getItem(OFFLINE_TRANSITION_HISTORY_KEY);
            if (!raw) {
                return [];
            }
            const parsed = JSON.parse(raw);
            if (!Array.isArray(parsed)) {
                return [];
            }
            return parsed.filter((entry) =>
                entry &&
                typeof entry.type === 'string' &&
                typeof entry.ts === 'number' &&
                (ts - entry.ts) >= 0 &&
                (ts - entry.ts) <= OFFLINE_TRANSITION_WINDOW_MS
            );
        } catch (_) {
            return [];
        }
    }

    function canAutoReturn() {
        if (!storage) {
            return true;
        }
        const ts = nowFn();
        const history = readHistory();
        if (history.length >= MAX_OFFLINE_TRANSITIONS_IN_WINDOW) {
            return false;
        }
        for (const entry of history) {
            if (entry.type === 'to_offline' && (ts - entry.ts) < OFFLINE_TRANSITION_COOLDOWN_MS) {
                return false;
            }
        }
        return true;
    }

    function recordTransition(type) {
        if (!storage) {
            return;
        }
        const history = readHistory();
        history.push({ type, ts: nowFn() });
        try {
            storage.setItem(OFFLINE_TRANSITION_HISTORY_KEY, JSON.stringify(history));
        } catch (_) {
            // Ignore storage quota errors
        }
    }

    function clearReturnTimer() {
        if (returnTimerId !== null) {
            clearTimer(returnTimerId);
            returnTimerId = null;
        }
    }

    function clearRecoveryTimer() {
        if (recoveryTimerId !== null) {
            clearTimer(recoveryTimerId);
            recoveryTimerId = null;
        }
    }

    function isEligibleForAutoReturn(ctx) {
        return Boolean(
            ctx &&
            ctx.isVisible &&
            ctx.checkedOnce &&
            ctx.browserOnline &&
            ctx.serverReachable &&
            !ctx.isSyncing &&
            ctx.hasSnapshot &&
            ctx.pendingCount === 0 &&
            ctx.conflictCount === 0 &&
            !ctx.hasIdentityMismatch &&
            !ctx.hasPartialStorageLoss &&
            !ctx.hasActiveError &&
            !ctx.hasUnsavedQuickAdd
        );
    }

    function scheduleReturnTimer() {
        clearReturnTimer();
        returnTimerId = setTimer(() => {
            returnTimerId = null;
            if (disposed) {
                return;
            }
            const latest = getContext();
            if (!isEligibleForAutoReturn(latest)) {
                autoReturnDeferred = false;
                onStateChange({ autoReturnDeferred });
                return;
            }
            if (!canAutoReturn()) {
                autoReturnDeferred = true;
                onStateChange({ autoReturnDeferred });
                return;
            }
            recordTransition('to_online');
            navigateOnline('/inkopslista');
        }, RETURN_STABILITY_DEBOUNCE_MS);
    }

    function scheduleRecoveryTimer() {
        if (disposed || recoveryTimerId !== null || probeInFlight) {
            return;
        }
        const idx = Math.min(recoveryAttempt, RECOVERY_BACKOFF_DELAYS_MS.length - 1);
        const delayMs = RECOVERY_BACKOFF_DELAYS_MS[idx];
        recoveryTimerId = setTimer(async () => {
            recoveryTimerId = null;
            if (disposed || probeInFlight) {
                return;
            }
            const latest = getContext();
            if (!latest || !latest.isVisible || !latest.browserOnline || latest.serverReachable || latest.isSyncing) {
                return;
            }
            probeInFlight = true;
            recoveryAttempt += 1;
            try {
                await runRecoveryProbe();
            } catch (_) {
                // Probe failure handled by state evaluation
            } finally {
                probeInFlight = false;
                if (!disposed) {
                    evaluate();
                }
            }
        }, delayMs);
    }

    function evaluate() {
        if (disposed) {
            return;
        }
        const ctx = getContext();

        // 1. Evaluate low-frequency bounded-backoff recovery probe
        if (ctx && ctx.serverReachable) {
            recoveryAttempt = 0;
            clearRecoveryTimer();
        } else if (ctx && ctx.isVisible && ctx.browserOnline && !ctx.serverReachable && !ctx.isSyncing) {
            scheduleRecoveryTimer();
        } else {
            clearRecoveryTimer();
        }

        // 2. Evaluate guarded auto-return to /inkopslista
        if (isEligibleForAutoReturn(ctx)) {
            if (!canAutoReturn()) {
                clearReturnTimer();
                if (!autoReturnDeferred) {
                    autoReturnDeferred = true;
                    onStateChange({ autoReturnDeferred });
                }
            } else {
                if (autoReturnDeferred) {
                    autoReturnDeferred = false;
                    onStateChange({ autoReturnDeferred });
                }
                if (returnTimerId === null) {
                    scheduleReturnTimer();
                }
            }
        } else {
            clearReturnTimer();
            if (autoReturnDeferred) {
                autoReturnDeferred = false;
                onStateChange({ autoReturnDeferred });
            }
        }
    }

    function noteUserInteraction() {
        if (disposed || returnTimerId === null) {
            return;
        }
        const ctx = getContext();
        if (isEligibleForAutoReturn(ctx) && canAutoReturn()) {
            scheduleReturnTimer();
        } else {
            clearReturnTimer();
        }
    }

    function resetRecoveryBackoff() {
        recoveryAttempt = 0;
        clearRecoveryTimer();
    }

    function isAutoReturnDeferred() {
        return autoReturnDeferred;
    }

    function dispose() {
        disposed = true;
        clearReturnTimer();
        clearRecoveryTimer();
    }

    return {
        evaluate,
        noteUserInteraction,
        resetRecoveryBackoff,
        isAutoReturnDeferred,
        canAutoReturn,
        dispose,
        getDebugState: () => ({
            hasReturnTimer: returnTimerId !== null,
            hasRecoveryTimer: recoveryTimerId !== null,
            recoveryAttempt,
            probeInFlight,
            autoReturnDeferred
        })
    };
}

