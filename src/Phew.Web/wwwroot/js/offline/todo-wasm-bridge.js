/**
 * Production WASM JS interop bridge for TodoPage.razor.
 * Reuses the shared production IndexedDB ('phew_offline_v1') with module = 'todo'
 * for Tier 1 offline reading and outbox mutations (add_item, set_completed).
 */

import {
    PhewOfflineDatabase,
    OFFLINE_STORES as STORE_NAMES,
    withOfflineLock,
    createOfflineBroadcastChannel,
    requestToPromise as idbRequest
} from './phew-offline-db.js';

const MODULE = 'todo';
const RECOVERY_PROBE_DELAYS_MS = [3000, 5000, 10000, 20000, 30000];

export function deriveTodoState(snapshot, pendingOps, statusFlags = {}, conflictReviews = []) {
    const baseLists = (snapshot && Array.isArray(snapshot.lists)) ? snapshot.lists : [];
    const lists = baseLists.map((list) => ({
        ...list,
        items: Array.isArray(list.items) ? list.items.map((item) => ({ ...item })) : []
    }));

    const localIdToItem = new Map();
    const serverIdToItem = new Map();

    for (const list of lists) {
        for (const item of list.items) {
            serverIdToItem.set(item.id, item);
        }
    }

    const sortedOps = [...(pendingOps || [])].sort((a, b) => (a.seq || 0) - (b.seq || 0));
    let nextTempId = -1;

    for (const op of sortedOps) {
        if (op.type === 'add_item') {
            const targetList = lists.find((l) => l.id === op.todoListId);
            if (!targetList) continue;
            const maxSort = targetList.items.reduce((m, i) => Math.max(m, i.sortOrder || 0), 0);
            const syntheticItem = {
                id: nextTempId--,
                todoListId: op.todoListId,
                title: op.title,
                notes: op.notes || null,
                isCompleted: false,
                completedAt: null,
                sortOrder: maxSort + 1,
                createdAt: op.createdAt || new Date().toISOString(),
                updatedAt: op.createdAt || new Date().toISOString(),
                isLocalOnly: true,
                localItemId: op.localItemId
            };
            targetList.items.push(syntheticItem);
            if (op.localItemId) {
                localIdToItem.set(op.localItemId, syntheticItem);
            }
        } else if (op.type === 'set_completed') {
            const item = op.localItemId
                ? localIdToItem.get(op.localItemId)
                : serverIdToItem.get(op.itemId);
            if (item) {
                item.isCompleted = Boolean(op.isCompleted);
                item.completedAt = op.isCompleted ? (op.createdAt || new Date().toISOString()) : null;
            }
        }
    }

    for (const list of lists) {
        list.items.sort((a, b) => {
            if (a.isCompleted !== b.isCompleted) return a.isCompleted ? 1 : -1;
            if ((a.sortOrder || 0) !== (b.sortOrder || 0)) return (a.sortOrder || 0) - (b.sortOrder || 0);
            return (a.id || 0) - (b.id || 0);
        });
    }

    return {
        hasSnapshot: Boolean(snapshot && Array.isArray(snapshot.lists)),
        version: snapshot?.version ?? 0,
        restoreGeneration: snapshot?.restoreGeneration ?? 0,
        pendingCount: sortedOps.length,
        isSyncing: Boolean(statusFlags.isSyncing),
        browserOnline: statusFlags.browserOnline !== false,
        serverReachable: statusFlags.serverReachable !== false,
        hasConflict: Boolean(statusFlags.hasConflict) || (Array.isArray(conflictReviews) && conflictReviews.length > 0),
        conflictMessage: statusFlags.conflictMessage || null,
        lastError: statusFlags.lastError || null,
        lastSyncedAt: snapshot?.updatedAt || null,
        conflicts: Array.isArray(conflictReviews) ? conflictReviews : [],
        lists
    };
}

export function createTodoWasmBridge(deps = {}) {
    const db = deps.db || new PhewOfflineDatabase();
    const channel = deps.broadcastChannel !== undefined
        ? deps.broadcastChannel
        : createOfflineBroadcastChannel();
    const fetchFn = deps.fetch || (typeof fetch === 'function' ? fetch.bind(globalThis) : null);

    let dotNetRef = null;
    let isInitialized = false;
    let isSyncing = false;
    let serverReachable = true;
    let hasConflict = false;
    let conflictMessage = null;
    let lastError = null;
    let recoveryTimer = null;
    let recoveryIndex = 0;

    function isBrowserOnline() {
        return typeof navigator === 'undefined' ? true : navigator.onLine !== false;
    }

    function isDocumentVisible() {
        return typeof document === 'undefined' ? true : document.visibilityState !== 'hidden';
    }

    async function readRawState() {
        const database = await db.open();
        const tx = database.transaction([STORE_NAMES.SNAPSHOTS, STORE_NAMES.PENDING_OPS, STORE_NAMES.CONFLICT_REVIEWS], 'readonly');
        const snapReq = tx.objectStore(STORE_NAMES.SNAPSHOTS).get(MODULE);
        const opsStore = tx.objectStore(STORE_NAMES.PENDING_OPS);
        let opsReq;
        if (opsStore.indexNames && typeof opsStore.indexNames.contains === 'function' && opsStore.indexNames.contains('byModuleSeq')) {
            const opsIndex = opsStore.index('byModuleSeq');
            const range = typeof IDBKeyRange !== 'undefined'
                ? IDBKeyRange.bound([MODULE, 0], [MODULE, Number.MAX_SAFE_INTEGER])
                : undefined;
            opsReq = range ? opsIndex.getAll(range) : opsIndex.getAll();
        } else if (opsStore.indexNames && typeof opsStore.indexNames.contains === 'function' && opsStore.indexNames.contains('byModule')) {
            opsReq = opsStore.index('byModule').getAll(MODULE);
        } else {
            const opsIndex = opsStore.index('byModuleSeq');
            const range = typeof IDBKeyRange !== 'undefined'
                ? IDBKeyRange.bound([MODULE, 0], [MODULE, Number.MAX_SAFE_INTEGER])
                : undefined;
            opsReq = range ? opsIndex.getAll(range) : opsIndex.getAll();
        }
        const conflictStore = tx.objectStore(STORE_NAMES.CONFLICT_REVIEWS);
        const conflictIndex = conflictStore.index('byModule');
        const conflictsReq = conflictIndex.getAll(MODULE);
        const [snapshot, allOps, allConflicts] = await Promise.all([
            idbRequest(snapReq),
            idbRequest(opsReq),
            idbRequest(conflictsReq)
        ]);
        const pendingOps = (allOps || []).filter((op) => op && op.module === MODULE);
        const conflictReviews = (allConflicts || [])
            .filter((c) => c && c.module === MODULE)
            .sort((a, b) => (a.createdAt || '').localeCompare(b.createdAt || ''));
        return { snapshot: snapshot || null, pendingOps, conflictReviews };
    }

    async function getState() {
        const raw = await readRawState();
        return deriveTodoState(raw.snapshot, raw.pendingOps, {
            isSyncing,
            browserOnline: isBrowserOnline(),
            serverReachable,
            hasConflict,
            conflictMessage,
            lastError
        }, raw.conflictReviews);
    }

    async function notifyDotNet() {
        if (!dotNetRef) return;
        try {
            const state = await getState();
            await dotNetRef.invokeMethodAsync('OnTodoBridgeStateChangedAsync', state);
        } catch (_) {
            // Ignore when disposed
        }
    }

    function clearRecoveryTimer() {
        if (recoveryTimer !== null) {
            clearTimeout(recoveryTimer);
            recoveryTimer = null;
        }
    }

    function scheduleRecoveryProbe() {
        if (!isInitialized || recoveryTimer !== null || !isDocumentVisible() || !isBrowserOnline() || serverReachable) {
            return;
        }
        const delay = RECOVERY_PROBE_DELAYS_MS[Math.min(recoveryIndex, RECOVERY_PROBE_DELAYS_MS.length - 1)];
        recoveryIndex += 1;
        recoveryTimer = setTimeout(async () => {
            recoveryTimer = null;
            if (!isInitialized || !isDocumentVisible() || !isBrowserOnline() || serverReachable) return;
            await syncNow(true);
        }, delay);
    }

    async function enqueueAddItem(todoListId, title, notes = null, expectedRestoreGeneration = null) {
        const trimmed = (title || '').trim();
        if (!trimmed) return await getState();

        await withOfflineLock(MODULE, async () => {
            const raw = await readRawState();
            const maxSeq = raw.pendingOps.reduce((m, o) => Math.max(m, o.seq || 0), 0);
            const localItemId = `todo_loc_${Date.now()}_${Math.random().toString(36).slice(2, 8)}`;
            const op = {
                opId: `op_${Date.now()}_${Math.random().toString(36).slice(2, 8)}`,
                module: MODULE,
                seq: maxSeq + 1,
                type: 'add_item',
                todoListId,
                localItemId,
                title: trimmed,
                notes: notes || null,
                expectedRestoreGeneration,
                createdAt: new Date().toISOString()
            };
            const database = await db.open();
            const tx = database.transaction([STORE_NAMES.PENDING_OPS], 'readwrite');
            await idbRequest(tx.objectStore(STORE_NAMES.PENDING_OPS).add(op));
        });

        await notifyDotNet();
        if (isBrowserOnline()) {
            void syncNow(false);
        }
        return await getState();
    }

    async function enqueueSetCompleted(todoListId, itemId, localItemId, isCompleted, expectedRestoreGeneration = null) {
        await withOfflineLock(MODULE, async () => {
            const raw = await readRawState();
            const maxSeq = raw.pendingOps.reduce((m, o) => Math.max(m, o.seq || 0), 0);
            const op = {
                opId: `op_${Date.now()}_${Math.random().toString(36).slice(2, 8)}`,
                module: MODULE,
                seq: maxSeq + 1,
                type: 'set_completed',
                todoListId,
                itemId: localItemId ? null : itemId,
                localItemId: localItemId || null,
                isCompleted: Boolean(isCompleted),
                expectedRestoreGeneration,
                createdAt: new Date().toISOString()
            };
            const database = await db.open();
            const tx = database.transaction([STORE_NAMES.PENDING_OPS], 'readwrite');
            await idbRequest(tx.objectStore(STORE_NAMES.PENDING_OPS).add(op));
        });

        await notifyDotNet();
        if (isBrowserOnline()) {
            void syncNow(false);
        }
        return await getState();
    }

    async function removePendingOp(opId) {
        const database = await db.open();
        const tx = database.transaction([STORE_NAMES.PENDING_OPS], 'readwrite');
        await idbRequest(tx.objectStore(STORE_NAMES.PENDING_OPS).delete(opId));
    }

    async function saveSnapshot(snapshotDto) {
        const database = await db.open();
        const tx = database.transaction([STORE_NAMES.SNAPSHOTS], 'readwrite');
        await idbRequest(tx.objectStore(STORE_NAMES.SNAPSHOTS).put({
            module: MODULE,
            version: snapshotDto.version,
            restoreGeneration: snapshotDto.restoreGeneration,
            lists: snapshotDto.lists || [],
            updatedAt: new Date().toISOString()
        }));
    }

    async function clearAllPendingOps() {
        const raw = await readRawState();
        if (!raw.pendingOps.length) return;
        const database = await db.open();
        const tx = database.transaction([STORE_NAMES.PENDING_OPS], 'readwrite');
        const store = tx.objectStore(STORE_NAMES.PENDING_OPS);
        await Promise.all(raw.pendingOps.map((op) => idbRequest(store.delete(op.opId))));
    }

    async function extractErrorMessage(resp, fallback) {
        try {
            const payload = await resp.json();
            if (payload && typeof payload.message === 'string' && payload.message.trim()) {
                return payload.message.trim();
            }
            if (payload && typeof payload.error === 'string' && payload.error.trim()) {
                return payload.error.trim();
            }
        } catch (_) {}
        return fallback;
    }

    async function recordRejectedOp(op, statusCode, message) {
        const review = {
            reviewId: `todo_rev_${op.opId}`,
            module: MODULE,
            opId: op.opId,
            opType: op.type,
            todoListId: op.todoListId,
            itemId: op.itemId ?? null,
            title: op.title ?? null,
            notes: op.notes ?? null,
            isCompleted: op.type === 'set_completed' ? Boolean(op.isCompleted) : null,
            statusCode,
            message,
            createdAt: new Date().toISOString()
        };
        const database = await db.open();
        const tx = database.transaction([STORE_NAMES.PENDING_OPS, STORE_NAMES.CONFLICT_REVIEWS], 'readwrite');
        await Promise.all([
            idbRequest(tx.objectStore(STORE_NAMES.PENDING_OPS).delete(op.opId)),
            idbRequest(tx.objectStore(STORE_NAMES.CONFLICT_REVIEWS).put(review))
        ]);
    }

    async function dismissConflict(reviewId) {
        await withOfflineLock(MODULE, async () => {
            const database = await db.open();
            const tx = database.transaction([STORE_NAMES.CONFLICT_REVIEWS], 'readwrite');
            await idbRequest(tx.objectStore(STORE_NAMES.CONFLICT_REVIEWS).delete(reviewId));
        });
        await notifyDotNet();
        return await getState();
    }

    async function retryConflict(reviewId) {
        await withOfflineLock(MODULE, async () => {
            const raw = await readRawState();
            const review = raw.conflictReviews.find((c) => c.reviewId === reviewId);
            if (!review) return;

            const maxSeq = raw.pendingOps.reduce((m, o) => Math.max(m, o.seq || 0), 0);
            const currentRestoreGen = raw.snapshot?.restoreGeneration ?? null;
            const newOpId = `op_${Date.now()}_${Math.random().toString(36).slice(2, 8)}`;
            const retriedOp = review.opType === 'add_item'
                ? {
                    opId: newOpId,
                    module: MODULE,
                    seq: maxSeq + 1,
                    type: 'add_item',
                    todoListId: review.todoListId,
                    localItemId: `todo_loc_${Date.now()}_${Math.random().toString(36).slice(2, 8)}`,
                    title: review.title || '',
                    notes: review.notes || null,
                    expectedRestoreGeneration: currentRestoreGen,
                    createdAt: new Date().toISOString()
                }
                : {
                    opId: newOpId,
                    module: MODULE,
                    seq: maxSeq + 1,
                    type: 'set_completed',
                    todoListId: review.todoListId,
                    itemId: review.itemId,
                    localItemId: null,
                    isCompleted: Boolean(review.isCompleted),
                    expectedRestoreGeneration: currentRestoreGen,
                    createdAt: new Date().toISOString()
                };

            const database = await db.open();
            const tx = database.transaction([STORE_NAMES.PENDING_OPS, STORE_NAMES.CONFLICT_REVIEWS], 'readwrite');
            await Promise.all([
                idbRequest(tx.objectStore(STORE_NAMES.CONFLICT_REVIEWS).delete(reviewId)),
                idbRequest(tx.objectStore(STORE_NAMES.PENDING_OPS).add(retriedOp))
            ]);
        });
        await notifyDotNet();
        if (isBrowserOnline()) {
            return await syncNow(false);
        }
        return await getState();
    }

    async function acceptServerReset() {
        await withOfflineLock(MODULE, async () => {
            await clearAllPendingOps();
        });
        hasConflict = false;
        conflictMessage = null;
        lastError = null;
        return await syncNow(true);
    }

    let activeSyncPromise = null;
    let syncRequestedWhileBusy = false;

    async function syncNow(forceSnapshotRefresh = false) {
        if (!fetchFn) return await getState();
        if (!isBrowserOnline()) {
            serverReachable = false;
            await notifyDotNet();
            return await getState();
        }
        if (activeSyncPromise) {
            syncRequestedWhileBusy = true;
            await activeSyncPromise;
            return await getState();
        }

        activeSyncPromise = (async () => {
            do {
                syncRequestedWhileBusy = false;
                isSyncing = true;
                lastError = null;
                await notifyDotNet();

                try {
                    await withOfflineLock(MODULE, async () => {
                        const raw = await readRawState();
                        const ops = [...raw.pendingOps].sort((a, b) => (a.seq || 0) - (b.seq || 0));
                        const localToServerId = new Map();

                        for (const op of ops) {
                            if (op.type === 'add_item') {
                                const resp = await fetchFn('/api/v1/todo/items', {
                                    method: 'POST',
                                    headers: { 'Content-Type': 'application/json' },
                                    body: JSON.stringify({
                                        todoListId: op.todoListId,
                                        title: op.title,
                                        notes: op.notes,
                                        expectedRestoreGeneration: op.expectedRestoreGeneration,
                                        clientOperationId: op.opId
                                    })
                                });
                                if (resp.ok) {
                                    const created = await resp.json();
                                    if (op.localItemId && created && created.id) {
                                        localToServerId.set(op.localItemId, created.id);
                                    }
                                    await removePendingOp(op.opId);
                                } else if (resp.status >= 400 && resp.status < 500 && resp.status !== 429) {
                                    const reason = await extractErrorMessage(
                                        resp,
                                        `Uppgiften "${op.title}" kunde inte synkroniseras (HTTP ${resp.status}).`
                                    );
                                    await recordRejectedOp(op, resp.status, reason);
                                } else {
                                    const httpErr = new Error(`HTTP ${resp.status}`);
                                    httpErr.isHttpError = true;
                                    httpErr.status = resp.status;
                                    throw httpErr;
                                }
                            } else if (op.type === 'set_completed') {
                                const targetId = op.localItemId ? localToServerId.get(op.localItemId) : op.itemId;
                                if (!targetId) {
                                    await recordRejectedOp(
                                        op,
                                        409,
                                        'En offline-avbockning kunde inte synkroniseras eftersom den skapade uppgiften avvisades.'
                                    );
                                    continue;
                                }
                                const resp = await fetchFn(`/api/v1/todo/items/${targetId}/completed`, {
                                    method: 'POST',
                                    headers: { 'Content-Type': 'application/json' },
                                    body: JSON.stringify({
                                        isCompleted: op.isCompleted,
                                        expectedRestoreGeneration: op.expectedRestoreGeneration
                                    })
                                });
                                if (resp.ok) {
                                    await removePendingOp(op.opId);
                                } else if (resp.status >= 400 && resp.status < 500 && resp.status !== 429) {
                                    const reason = await extractErrorMessage(
                                        resp,
                                        `En offline-avbockning kunde inte synkroniseras (HTTP ${resp.status}).`
                                    );
                                    await recordRejectedOp(op, resp.status, reason);
                                } else {
                                    const httpErr = new Error(`HTTP ${resp.status}`);
                                    httpErr.isHttpError = true;
                                    httpErr.status = resp.status;
                                    throw httpErr;
                                }
                            }
                        }

                        hasConflict = false;
                        conflictMessage = null;
                        if (ops.length > 0 || forceSnapshotRefresh || !raw.snapshot) {
                            const snapResp = await fetchFn('/api/v1/todo/snapshot', { cache: 'no-store' });
                            if (!snapResp.ok) {
                                const httpErr = new Error(`HTTP ${snapResp.status}`);
                                httpErr.isHttpError = true;
                                httpErr.status = snapResp.status;
                                throw httpErr;
                            }
                            const snapDto = await snapResp.json();
                            await saveSnapshot(snapDto);
                        }
                    });

                    serverReachable = true;
                    lastError = null;
                    recoveryIndex = 0;
                    clearRecoveryTimer();
                } catch (err) {
                    syncRequestedWhileBusy = false;
                    if (err && err.isHttpError) {
                        serverReachable = true;
                        lastError = err.status === 429
                            ? 'För många synkförsök. Försöker igen om en stund.'
                            : 'Kunde inte synkronisera Att göra-listorna just nu.';
                    } else {
                        serverReachable = false;
                        lastError = null;
                        scheduleRecoveryProbe();
                    }
                } finally {
                    isSyncing = false;
                    forceSnapshotRefresh = false;
                    await notifyDotNet();
                    if (channel) {
                        try {
                            channel.postMessage({ module: MODULE, type: 'state_updated' });
                        } catch (_) {}
                    }
                }
            } while (syncRequestedWhileBusy && isBrowserOnline());
        })();

        try {
            await activeSyncPromise;
        } finally {
            activeSyncPromise = null;
        }

        return await getState();
    }

    function handleOnline() {
        recoveryIndex = 0;
        clearRecoveryTimer();
        void syncNow(true);
    }

    function handleOffline() {
        serverReachable = false;
        lastError = null;
        clearRecoveryTimer();
        void notifyDotNet();
    }

    function handleVisibilityChange() {
        if (!isDocumentVisible()) {
            clearRecoveryTimer();
            return;
        }
        if (isBrowserOnline()) {
            void syncNow(!serverReachable);
        }
    }

    async function init(ref) {
        dotNetRef = ref || null;
        if (!isInitialized) {
            isInitialized = true;
            if (typeof window !== 'undefined') {
                window.addEventListener('online', handleOnline);
                window.addEventListener('offline', handleOffline);
            }
            if (typeof document !== 'undefined') {
                document.addEventListener('visibilitychange', handleVisibilityChange);
            }
        }
        const initial = await getState();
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
        clearRecoveryTimer();
        if (typeof window !== 'undefined') {
            window.removeEventListener('online', handleOnline);
            window.removeEventListener('offline', handleOffline);
        }
        if (typeof document !== 'undefined') {
            document.removeEventListener('visibilitychange', handleVisibilityChange);
        }
    }

    return {
        init,
        dispose,
        getState,
        enqueueAddItem,
        enqueueSetCompleted,
        syncNow,
        acceptServerReset,
        dismissConflict,
        retryConflict
    };
}

if (typeof window !== 'undefined') {
    window.phewTodoWasm = createTodoWasmBridge();
}
