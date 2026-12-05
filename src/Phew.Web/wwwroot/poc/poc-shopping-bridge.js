/**
 * Thin JS interop boundary for the ARCH-OFFLINE-1B Blazor WebAssembly POC.
 * Reuses the production IndexedDB and shopping sync engine against an isolated
 * IndexedDB database ('phew_offline_poc_v1') and isolated BroadcastChannel.
 */

import {
    PhewOfflineDatabase,
    createOfflineBroadcastChannel
} from '../js/offline/phew-offline-db.js';
import {
    detectPartialStorageLoss,
    deriveShoppingListState,
    formatConflictMessageSv
} from '../js/offline/shopping-sync-model.js';
import { ShoppingOfflineStore } from '../js/offline/shopping-offline-store.js';
import { SYNC_EVENTS, ShoppingSyncEngine } from '../js/offline/shopping-sync-engine.js';

export const POC_OFFLINE_DB_NAME = 'phew_offline_poc_v1';
export const POC_BROADCAST_CHANNEL_NAME = 'phew_offline_poc_sync_v1';
const SSE_ENDPOINT = '/api/v1/poc/shopping-events';
const DEFAULT_RECOVERY_PROBE_DELAYS_MS = [3000, 5000, 10000, 20000, 30000];

export function createPocShoppingBridge(deps = {}) {
    const pocDb = deps.db || new PhewOfflineDatabase(undefined, POC_OFFLINE_DB_NAME);
    const pocChannel = deps.broadcastChannel !== undefined
        ? deps.broadcastChannel
        : createOfflineBroadcastChannel(POC_BROADCAST_CHANNEL_NAME);
    const store = deps.store || new ShoppingOfflineStore(pocDb, { broadcastChannel: pocChannel });
    const syncEngine = deps.syncEngine || new ShoppingSyncEngine(store, deps.syncEngineDeps);
    const recoveryProbeDelaysMs = Array.isArray(deps.recoveryProbeDelaysMs)
        ? deps.recoveryProbeDelaysMs
        : DEFAULT_RECOVERY_PROBE_DELAYS_MS;
    const windowObj = deps.windowObj !== undefined ? deps.windowObj : (typeof window !== 'undefined' ? window : null);
    const documentObj = deps.documentObj !== undefined ? deps.documentObj : (typeof document !== 'undefined' ? document : null);
    const navigatorObj = deps.navigatorObj !== undefined ? deps.navigatorObj : (typeof navigator !== 'undefined' ? navigator : null);
    const EventSourceCtor = deps.EventSourceCtor !== undefined
        ? deps.EventSourceCtor
        : (typeof EventSource === 'function' ? EventSource : null);

let dotNetRef = null;
let unsubscribeStore = null;
let unsubscribeSync = null;
let eventSource = null;
let isInitialized = false;
let isSyncing = false;
let serverReachable = true;
let checkedServerOnce = false;
let lastError = null;
let sseRefreshTimer = null;
let recoveryProbeTimer = null;
let recoveryProbeIndex = 0;

function isBrowserOnline() {
    return !navigatorObj ? true : navigatorObj.onLine !== false;
}

function isDocumentVisible() {
    return !documentObj ? true : documentObj.visibilityState !== 'hidden';
}

function getNetworkConnection() {
    if (!navigatorObj) {
        return null;
    }
    return navigatorObj.connection || navigatorObj.mozConnection || navigatorObj.webkitConnection || null;
}

function mapItem(item) {
    return {
        key: item.key,
        serverItemId: item.serverItemId ?? null,
        localItemId: item.localItemId ?? null,
        displayText: item.displayText || item.name || '',
        name: item.name || item.displayText || '',
        quantity: item.quantity ?? null,
        quantityMax: item.quantityMax ?? null,
        unit: item.unit ?? null,
        isChecked: Boolean(item.isChecked),
        checkedOrder: item.checkedOrder ?? null,
        isLocalOnly: Boolean(item.isLocalOnly)
    };
}

async function buildStateDto() {
    const rawState = await store.readState();
    const derived = deriveShoppingListState(
        rawState.snapshot,
        rawState.pendingOps,
        rawState.mappings,
        rawState.conflicts
    );

    const hasIdentityMismatch = Boolean(rawState.meta?.identityMismatch) || detectPartialStorageLoss(rawState);
    const pendingMismatchLabels = hasIdentityMismatch
        ? (rawState.pendingOps || []).map((op) => op.itemLabel || op.rawText || op.type)
        : [];

    const conflicts = (derived.conflicts || []).map((c) => ({
        reviewId: c.reviewId,
        outcome: c.outcome,
        message: formatConflictMessageSv(c)
    }));

    return {
        hasSnapshot: Boolean(derived.hasSnapshot),
        serverRevision: derived.snapshot?.serverRevision ?? 0,
        pendingCount: derived.pendingCount || 0,
        isSyncing,
        browserOnline: isBrowserOnline(),
        serverReachable,
        checkedServerOnce,
        lastError,
        hasIdentityMismatch,
        pendingMismatchLabels,
        conflicts,
        uncheckedItems: (derived.uncheckedItems || []).map(mapItem),
        checkedItems: (derived.checkedItems || []).map(mapItem)
    };
}

async function notifyDotNetStateChanged() {
    if (!dotNetRef) {
        return;
    }
    try {
        const dto = await buildStateDto();
        await dotNetRef.invokeMethodAsync('OnBridgeStateUpdatedAsync', dto);
    } catch (_) {
        // Ignore if component is disposing
    }
}

function clearRecoveryProbeTimer() {
    if (recoveryProbeTimer !== null) {
        clearTimeout(recoveryProbeTimer);
        recoveryProbeTimer = null;
    }
}

function resetRecoveryProbe() {
    recoveryProbeIndex = 0;
    clearRecoveryProbeTimer();
}

function scheduleRecoveryProbe() {
    clearRecoveryProbeTimer();
    if (!isInitialized || serverReachable || !isBrowserOnline() || !isDocumentVisible()) {
        return;
    }
    const delayMs = recoveryProbeDelaysMs[Math.min(recoveryProbeIndex, recoveryProbeDelaysMs.length - 1)];
    recoveryProbeTimer = setTimeout(async () => {
        recoveryProbeTimer = null;
        if (!isInitialized || serverReachable || !isBrowserOnline() || !isDocumentVisible()) {
            return;
        }
        const reachable = await syncEngine.checkServerReachability();
        if (reachable) {
            resetRecoveryProbe();
            ensureEventSource();
            triggerBackgroundSync(true);
            return;
        }
        recoveryProbeIndex = Math.min(recoveryProbeIndex + 1, recoveryProbeDelaysMs.length - 1);
        scheduleRecoveryProbe();
    }, delayMs);
}

function closeEventSource() {
    if (sseRefreshTimer !== null) {
        clearTimeout(sseRefreshTimer);
        sseRefreshTimer = null;
    }
    if (eventSource) {
        try {
            eventSource.close();
        } catch (_) {
            // Ignore close errors
        }
        eventSource = null;
    }
}

function ensureEventSource() {
    if (typeof EventSourceCtor !== 'function' || !isBrowserOnline() || !isDocumentVisible() || !serverReachable) {
        closeEventSource();
        return;
    }
    if (eventSource && eventSource.readyState !== (EventSourceCtor.CLOSED ?? 2)) {
        return;
    }
    closeEventSource();

    try {
        eventSource = new EventSourceCtor(SSE_ENDPOINT);
        eventSource.addEventListener('shopping-changed', () => {
            if (sseRefreshTimer !== null) {
                clearTimeout(sseRefreshTimer);
            }
            sseRefreshTimer = setTimeout(() => {
                sseRefreshTimer = null;
                triggerBackgroundSync(true);
            }, 80);
        });
        eventSource.addEventListener('open', () => {
            const wasUnreachable = !serverReachable;
            serverReachable = true;
            checkedServerOnce = true;
            resetRecoveryProbe();
            if (wasUnreachable) {
                triggerBackgroundSync(true);
            }
        });
    } catch (_) {
        closeEventSource();
    }
}

function triggerBackgroundSync(forceSnapshotRefresh = false) {
    if (!isBrowserOnline()) {
        serverReachable = false;
        checkedServerOnce = true;
        closeEventSource();
        clearRecoveryProbeTimer();
        notifyDotNetStateChanged();
        return;
    }
    syncEngine.syncNow({ forceSnapshotRefresh }).catch(() => {
        // Handled via syncEngine event subscription
    });
}

function handleOnline() {
    resetRecoveryProbe();
    triggerBackgroundSync(true);
}

function handleNetworkConnectionChange() {
    if (!isBrowserOnline()) {
        handleOffline();
        return;
    }
    if (isDocumentVisible()) {
        resetRecoveryProbe();
        triggerBackgroundSync(true);
    }
}

function handleOffline() {
    serverReachable = false;
    checkedServerOnce = true;
    closeEventSource();
    clearRecoveryProbeTimer();
    notifyDotNetStateChanged();
}

function handleVisibilityChange() {
    if (isDocumentVisible()) {
        if (isBrowserOnline()) {
            resetRecoveryProbe();
            triggerBackgroundSync(true);
        }
    } else {
        closeEventSource();
        clearRecoveryProbeTimer();
    }
}

function handleSyncEvent(event) {
    if (!event || typeof event !== 'object') {
        return;
    }

    switch (event.type) {
        case SYNC_EVENTS.STARTED:
            isSyncing = true;
            lastError = null;
            break;
        case SYNC_EVENTS.COMPLETED:
        case SYNC_EVENTS.IDLE:
            isSyncing = false;
            checkedServerOnce = true;
            serverReachable = true;
            lastError = null;
            resetRecoveryProbe();
            ensureEventSource();
            break;
        case SYNC_EVENTS.IDENTITY_MISMATCH:
            isSyncing = false;
            checkedServerOnce = true;
            serverReachable = true;
            lastError = null;
            resetRecoveryProbe();
            ensureEventSource();
            break;
        case SYNC_EVENTS.FAILED:
            isSyncing = false;
            checkedServerOnce = true;
            serverReachable = false;
            lastError = null;
            closeEventSource();
            scheduleRecoveryProbe();
            break;
        case SYNC_EVENTS.RATE_LIMITED:
            isSyncing = false;
            checkedServerOnce = true;
            serverReachable = true;
            lastError = event.message || 'Servern tog emot många förfrågningar. Försöker igen strax.';
            break;
        case SYNC_EVENTS.HTTP_ERROR:
        case SYNC_EVENTS.BLOCKED:
        case SYNC_EVENTS.PARTIAL_STORAGE_LOSS:
            isSyncing = false;
            checkedServerOnce = true;
            serverReachable = event.serverReachable !== false;
            lastError = event.message || 'Synkroniseringen misslyckades.';
            break;
        case SYNC_EVENTS.STALE_CONTEXT:
            isSyncing = false;
            checkedServerOnce = true;
            serverReachable = true;
            break;
        default:
            break;
    }

    notifyDotNetStateChanged();
}

return {
    initialize: async function (ref) {
        dotNetRef = ref;

        if (!isInitialized) {
            isInitialized = true;
            unsubscribeStore = store.onExternalChange(() => {
                notifyDotNetStateChanged();
            });
            unsubscribeSync = syncEngine.subscribe(handleSyncEvent);

            if (windowObj && typeof windowObj.addEventListener === 'function') {
                windowObj.addEventListener('online', handleOnline);
                windowObj.addEventListener('offline', handleOffline);
            }
            if (documentObj && typeof documentObj.addEventListener === 'function') {
                documentObj.addEventListener('visibilitychange', handleVisibilityChange);
            }
            const connection = getNetworkConnection();
            if (connection && typeof connection.addEventListener === 'function') {
                connection.addEventListener('change', handleNetworkConnectionChange);
            }
        }

        const initialDto = await buildStateDto();
        triggerBackgroundSync(true);
        return initialDto;
    },

    getState: function () {
        return buildStateDto();
    },

    enqueueAddItem: async function (rawText) {
        lastError = null;
        await store.enqueueAddItem(rawText);
        const dto = await buildStateDto();
        triggerBackgroundSync(false);
        return dto;
    },

    enqueueSetChecked: async function (key, desiredChecked) {
        lastError = null;
        await store.enqueueSetChecked({ key, desiredChecked: Boolean(desiredChecked) });
        const dto = await buildStateDto();
        triggerBackgroundSync(false);
        return dto;
    },

    syncNow: async function () {
        lastError = null;
        if (!isBrowserOnline()) {
            serverReachable = false;
            checkedServerOnce = true;
            closeEventSource();
            return buildStateDto();
        }
        await syncEngine.syncNow({ forceSnapshotRefresh: true });
        return buildStateDto();
    },

    dismissConflict: async function (reviewId) {
        await store.dismissConflictReview(reviewId);
        return buildStateDto();
    },

    acceptServerReset: async function () {
        lastError = null;
        await syncEngine.refreshSnapshot({ allowIdentityReset: true });
        return buildStateDto();
    },

    getThemePreference: function () {
        try {
            return windowObj && windowObj.localStorage ? (windowObj.localStorage.getItem('phew.theme') || 'system') : 'system';
        } catch (_) {
            return 'system';
        }
    },

    dispose: function () {
        dotNetRef = null;
        resetRecoveryProbe();
        closeEventSource();
        if (unsubscribeStore) {
            unsubscribeStore();
            unsubscribeStore = null;
        }
        if (unsubscribeSync) {
            unsubscribeSync();
            unsubscribeSync = null;
        }
        if (windowObj && typeof windowObj.removeEventListener === 'function') {
            windowObj.removeEventListener('online', handleOnline);
            windowObj.removeEventListener('offline', handleOffline);
        }
        if (documentObj && typeof documentObj.removeEventListener === 'function') {
            documentObj.removeEventListener('visibilitychange', handleVisibilityChange);
        }
        const connection = getNetworkConnection();
        if (connection && typeof connection.removeEventListener === 'function') {
            connection.removeEventListener('change', handleNetworkConnectionChange);
        }
        syncEngine.dispose();
        isInitialized = false;
    }
};
}

if (typeof window !== 'undefined') {
    window.phewPocShopping = createPocShoppingBridge();
}
