/**
 * Production WASM JS interop bridge for ShoppingListPage.razor.
 * Reuses the existing production IndexedDB ('phew_offline_v1'), BroadcastChannel
 * ('phew_offline_sync_v1'), ShoppingOfflineStore, and ShoppingSyncEngine without
 * overwriting or abandoning existing pending offline operations.
 */

import { PhewOfflineDatabase } from './phew-offline-db.js';
import {
    detectPartialStorageLoss,
    deriveShoppingListState,
    formatConflictMessageSv
} from './shopping-sync-model.js';
import { ShoppingOfflineStore } from './shopping-offline-store.js';
import { SYNC_EVENTS, ShoppingSyncEngine } from './shopping-sync-engine.js';

const DEFAULT_RECOVERY_PROBE_DELAYS_MS = [3000, 5000, 10000, 20000, 30000];

export function createShoppingWasmBridge(deps = {}) {
    const db = deps.db || new PhewOfflineDatabase();
    const store = deps.store || new ShoppingOfflineStore(db);
    const syncEngine = deps.syncEngine || new ShoppingSyncEngine(store, deps.syncEngineDeps);
    const recoveryProbeDelaysMs = Array.isArray(deps.recoveryProbeDelaysMs)
        ? deps.recoveryProbeDelaysMs
        : DEFAULT_RECOVERY_PROBE_DELAYS_MS;
    const windowObj = deps.windowObj !== undefined ? deps.windowObj : (typeof window !== 'undefined' ? window : null);
    const documentObj = deps.documentObj !== undefined ? deps.documentObj : (typeof document !== 'undefined' ? document : null);
    const navigatorObj = deps.navigatorObj !== undefined ? deps.navigatorObj : (typeof navigator !== 'undefined' ? navigator : null);

    let dotNetRef = null;
    let unsubscribeStore = null;
    let unsubscribeSync = null;
    let isInitialized = false;
    let isSyncing = false;
    let serverReachable = true;
    let checkedServerOnce = false;
    let lastError = null;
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
            comment: item.comment ?? null,
            isChecked: Boolean(item.isChecked),
            isUrgent: Boolean(item.isUrgent),
            checkedOrder: item.checkedOrder ?? null,
            sortOrder: item.sortOrder ?? 0,
            isLocalOnly: Boolean(item.isLocalOnly),
            canMutateLocally: Boolean(item.canMutateLocally)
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
            lastSyncedAt: rawState.meta?.lastSyncedAt || rawState.snapshot?.savedAt || null,
            hasIdentityMismatch,
            pendingMismatchLabels,
            conflicts,
            uncheckedItems: (derived.uncheckedItems || []).map(mapItem),
            checkedItems: (derived.checkedItems || []).map(mapItem)
        };
    }

    async function notifyDotNet() {
        if (!dotNetRef) {
            return;
        }
        try {
            const state = await buildStateDto();
            await dotNetRef.invokeMethodAsync('OnBridgeStateChangedAsync', state);
        } catch (_) {
            // Ignore when component is disposed
        }
    }

    function clearRecoveryProbeTimer() {
        if (recoveryProbeTimer !== null) {
            clearTimeout(recoveryProbeTimer);
            recoveryProbeTimer = null;
        }
    }

    function stopRecoveryProbe() {
        clearRecoveryProbeTimer();
        recoveryProbeIndex = 0;
    }

    function scheduleRecoveryProbe() {
        if (!isInitialized || recoveryProbeTimer !== null || !isDocumentVisible() || !isBrowserOnline() || serverReachable) {
            return;
        }
        const delayMs = recoveryProbeDelaysMs[Math.min(recoveryProbeIndex, recoveryProbeDelaysMs.length - 1)];
        recoveryProbeIndex += 1;
        recoveryProbeTimer = setTimeout(async () => {
            recoveryProbeTimer = null;
            if (!isInitialized || !isDocumentVisible() || !isBrowserOnline() || serverReachable) {
                return;
            }
            const reachable = await syncEngine.checkServerReachability();
            if (reachable) {
                serverReachable = true;
                lastError = null;
                stopRecoveryProbe();
                await notifyDotNet();
                await syncNow(true);
            } else {
                scheduleRecoveryProbe();
            }
        }, delayMs);
    }

    function handleSyncEvent(event) {
        if (!event || !event.type) {
            return;
        }

        switch (event.type) {
            case SYNC_EVENTS.STARTED:
                isSyncing = true;
                break;
            case SYNC_EVENTS.COMPLETED:
            case SYNC_EVENTS.IDLE:
            case SYNC_EVENTS.IDENTITY_MISMATCH:
                isSyncing = false;
                checkedServerOnce = true;
                serverReachable = event.serverReachable !== false;
                lastError = null;
                stopRecoveryProbe();
                break;
            case SYNC_EVENTS.FAILED:
                isSyncing = false;
                checkedServerOnce = true;
                serverReachable = false;
                lastError = null;
                scheduleRecoveryProbe();
                break;
            case SYNC_EVENTS.RATE_LIMITED:
                isSyncing = false;
                checkedServerOnce = true;
                serverReachable = true;
                lastError = event.message || 'För många synkförsök. Försöker igen om en stund.';
                break;
            case SYNC_EVENTS.HTTP_ERROR:
            case SYNC_EVENTS.BLOCKED:
            case SYNC_EVENTS.PARTIAL_STORAGE_LOSS:
                isSyncing = false;
                checkedServerOnce = true;
                serverReachable = event.serverReachable !== false;
                lastError = event.message || 'Kunde inte synkronisera med servern just nu.';
                break;
            case SYNC_EVENTS.STALE_CONTEXT:
                isSyncing = false;
                checkedServerOnce = true;
                serverReachable = true;
                break;
            default:
                break;
        }

        void notifyDotNet();
    }

    async function syncNow(forceSnapshotRefresh = false) {
        if (!isBrowserOnline()) {
            serverReachable = false;
            checkedServerOnce = true;
            await notifyDotNet();
            return await buildStateDto();
        }
        try {
            await syncEngine.syncNow({ forceSnapshotRefresh: Boolean(forceSnapshotRefresh) });
        } catch (_) {
            // Handled via syncEngine events
        }
        return await buildStateDto();
    }

    function handleOnline() {
        stopRecoveryProbe();
        void syncNow(true);
    }

    function handleOffline() {
        serverReachable = false;
        stopRecoveryProbe();
        void notifyDotNet();
    }

    function handleVisibilityChange() {
        if (!isDocumentVisible()) {
            clearRecoveryProbeTimer();
            return;
        }
        if (!serverReachable && isBrowserOnline()) {
            void syncNow(true);
        } else {
            void syncNow(false);
        }
    }

    function handleConnectionChange() {
        if (isBrowserOnline()) {
            stopRecoveryProbe();
            void syncNow(true);
        }
    }

    async function init(ref) {
        dotNetRef = ref || null;
        if (!isInitialized) {
            isInitialized = true;
            unsubscribeStore = store.onExternalChange(() => {
                void notifyDotNet();
            });
            unsubscribeSync = syncEngine.subscribe(handleSyncEvent);

            if (windowObj && typeof windowObj.addEventListener === 'function') {
                windowObj.addEventListener('online', handleOnline);
                windowObj.addEventListener('offline', handleOffline);
            }
            if (documentObj && typeof documentObj.addEventListener === 'function') {
                documentObj.addEventListener('visibilitychange', handleVisibilityChange);
            }
            const conn = getNetworkConnection();
            if (conn && typeof conn.addEventListener === 'function') {
                conn.addEventListener('change', handleConnectionChange);
            }
        }

        const initial = await buildStateDto();
        if (isBrowserOnline()) {
            if (!initial.hasSnapshot) {
                return await syncNow(true);
            }
            void syncNow(true);
        }
        return initial;
    }

    function dispose() {
        isInitialized = false;
        dotNetRef = null;
        stopRecoveryProbe();
        if (typeof unsubscribeStore === 'function') {
            unsubscribeStore();
            unsubscribeStore = null;
        }
        if (typeof unsubscribeSync === 'function') {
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
        const conn = getNetworkConnection();
        if (conn && typeof conn.removeEventListener === 'function') {
            conn.removeEventListener('change', handleConnectionChange);
        }
    }

    async function enqueueSetChecked(targetKey, isChecked) {
        lastError = null;
        await store.enqueueSetChecked({ key: targetKey, desiredChecked: Boolean(isChecked) });
        const dto = await buildStateDto();
        if (isBrowserOnline() && serverReachable) {
            void syncNow(false);
        }
        return dto;
    }

    async function enqueueSetUrgent(targetKey, isUrgent) {
        lastError = null;
        await store.enqueueSetUrgent({ key: targetKey, desiredUrgent: Boolean(isUrgent) });
        const dto = await buildStateDto();
        if (isBrowserOnline() && serverReachable) {
            void syncNow(false);
        }
        return dto;
    }

    async function enqueueAddItem(rawText) {
        lastError = null;
        await store.enqueueAddItem(rawText);
        const dto = await buildStateDto();
        if (isBrowserOnline() && serverReachable) {
            void syncNow(false);
        }
        return dto;
    }

    async function updateLocalItem(localItemId, rawText) {
        lastError = null;
        const result = await store.updateLocalItem(localItemId, rawText);
        const dto = await buildStateDto();
        if (result.updated && isBrowserOnline() && serverReachable) {
            void syncNow(false);
        }
        return {
            success: Boolean(result.updated),
            reason: result.reason || null,
            rawText: result.op?.rawText || null,
            wasChecked: false,
            state: dto
        };
    }

    async function deleteLocalItem(localItemId) {
        lastError = null;
        const result = await store.deleteLocalItem(localItemId);
        const dto = await buildStateDto();
        if (result.deleted && result.queuedFollowUp && isBrowserOnline() && serverReachable) {
            void syncNow(false);
        }
        return {
            success: Boolean(result.deleted),
            reason: result.reason || null,
            rawText: result.rawText || null,
            wasChecked: Boolean(result.wasChecked),
            state: dto
        };
    }

    async function restoreLocalDeletedItem(rawText, wasChecked) {
        lastError = null;
        const addResult = await store.enqueueAddItem(rawText);
        if (wasChecked && addResult?.op?.localItemId) {
            await store.enqueueSetChecked({
                key: `loc:${addResult.op.localItemId}`,
                desiredChecked: true
            });
        }
        const dto = await buildStateDto();
        if (isBrowserOnline() && serverReachable) {
            void syncNow(false);
        }
        return dto;
    }

    async function acceptServerReset() {
        lastError = null;
        await syncEngine.refreshSnapshot({ allowIdentityReset: true });
        return await buildStateDto();
    }

    async function dismissConflict(reviewId) {
        await store.dismissConflictReview(reviewId);
        return await buildStateDto();
    }

    async function dismissAllConflicts() {
        const rawState = await store.readState();
        for (const c of rawState.conflicts || []) {
            if (c && c.reviewId) {
                await store.dismissConflictReview(c.reviewId);
            }
        }
        return await buildStateDto();
    }

    return {
        init,
        dispose,
        getState: buildStateDto,
        enqueueSetChecked,
        enqueueSetUrgent,
        enqueueAddItem,
        updateLocalItem,
        deleteLocalItem,
        restoreLocalDeletedItem,
        syncNow,
        acceptServerReset,
        dismissConflict,
        dismissAllConflicts
    };
}

if (typeof window !== 'undefined') {
    const bridge = createShoppingWasmBridge();
    window.phewShoppingWasm = bridge;
}
