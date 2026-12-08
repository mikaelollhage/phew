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
const REQUEST_TIMEOUT_MS = 10000;
const PROBE_TIMEOUT_MS = 3500;

export function deriveTodoState(snapshot, pendingOps, statusFlags = {}, conflictReviews = [], itemMappings = []) {
    const baseLists = (snapshot && Array.isArray(snapshot.lists)) ? snapshot.lists : [];
    const lists = baseLists.map((list) => ({
        ...list,
        items: Array.isArray(list.items)
            ? list.items.map((item) => ({ ...item, isOfflinePending: false, canMutateLocally: false }))
            : []
    }));

    const localIdToItem = new Map();
    const serverIdToItem = new Map();
    const mapByLocalId = new Map();
    const deletedLocalIds = new Set();
    const deletedServerIds = new Set();

    if (Array.isArray(itemMappings)) {
        for (const m of itemMappings) {
            if (m && typeof m.localItemId === 'string' && Number.isInteger(m.serverItemId)) {
                mapByLocalId.set(m.localItemId, m.serverItemId);
            }
        }
    }

    for (const list of lists) {
        for (const item of list.items) {
            serverIdToItem.set(item.id, item);
        }
    }

    const sortedOps = [...(pendingOps || [])].sort((a, b) => (a.seq || 0) - (b.seq || 0));
    let nextTempId = -1;
    const isEffectivelyOffline = statusFlags.browserOnline === false || statusFlags.serverReachable === false || Boolean(statusFlags.lastError);

    for (const op of sortedOps) {
        if (op.type === 'add_item') {
            if (op.localItemId && deletedLocalIds.has(op.localItemId)) continue;
            const targetList = lists.find((l) => l.id === op.todoListId);
            if (!targetList) continue;
            const mappedServerId = op.localItemId ? mapByLocalId.get(op.localItemId) : null;
            if (mappedServerId && serverIdToItem.has(mappedServerId)) {
                const mappedItem = serverIdToItem.get(mappedServerId);
                mappedItem.localItemId = op.localItemId;
                mappedItem.canMutateLocally = true;
                continue;
            }
            const maxSort = targetList.items.reduce((m, i) => Math.max(m, i.sortOrder || 0), 0);
            const syntheticItem = {
                id: nextTempId--,
                todoListId: op.todoListId,
                title: op.title,
                notes: op.notes || null,
                isCompleted: false,
                completedAt: null,
                sortOrder: maxSort + 1,
                assignedFamilyMemberId: null,
                createdAt: op.createdAt || new Date().toISOString(),
                updatedAt: op.createdAt || new Date().toISOString(),
                isLocalOnly: true,
                isOfflinePending: Boolean(op.createdOffline) || isEffectivelyOffline,
                localItemId: op.localItemId,
                canMutateLocally: true
            };
            targetList.items.push(syntheticItem);
            if (op.localItemId) {
                localIdToItem.set(op.localItemId, syntheticItem);
            }
        } else if (op.type === 'update_item') {
            let item = null;
            if (op.localItemId) {
                const mappedServerId = mapByLocalId.get(op.localItemId);
                item = (mappedServerId && serverIdToItem.get(mappedServerId))
                    || localIdToItem.get(op.localItemId)
                    || null;
            } else if (op.itemId) {
                item = serverIdToItem.get(op.itemId) || null;
            }
            if (item) {
                item.title = op.title;
                item.notes = op.notes || null;
                item.updatedAt = op.createdAt || item.updatedAt;
                if (Boolean(op.createdOffline) || isEffectivelyOffline) {
                    item.isOfflinePending = true;
                }
            }
        } else if (op.type === 'delete_item') {
            if (op.localItemId) {
                deletedLocalIds.add(op.localItemId);
                const mappedServerId = mapByLocalId.get(op.localItemId);
                if (mappedServerId) deletedServerIds.add(mappedServerId);
            } else if (op.itemId) {
                deletedServerIds.add(op.itemId);
            }
            for (const list of lists) {
                list.items = list.items.filter((it) => {
                    if (op.localItemId && it.localItemId === op.localItemId) return false;
                    if (op.itemId && it.id === op.itemId) return false;
                    const mappedServerId = op.localItemId ? mapByLocalId.get(op.localItemId) : null;
                    if (mappedServerId && it.id === mappedServerId) return false;
                    return true;
                });
            }
        } else if (op.type === 'set_completed') {
            let item = null;
            if (op.localItemId) {
                const mappedServerId = mapByLocalId.get(op.localItemId);
                item = (mappedServerId && serverIdToItem.get(mappedServerId))
                    || localIdToItem.get(op.localItemId)
                    || null;
            } else {
                item = serverIdToItem.get(op.itemId) || null;
            }
            if (item) {
                item.isCompleted = Boolean(op.isCompleted);
                item.completedAt = op.isCompleted ? (op.createdAt || new Date().toISOString()) : null;
                if (Boolean(op.createdOffline) || isEffectivelyOffline) {
                    item.isOfflinePending = true;
                }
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
        const hasMappingsStore = Boolean(
            database.objectStoreNames &&
            typeof database.objectStoreNames.contains === 'function' &&
            database.objectStoreNames.contains(STORE_NAMES.ITEM_MAPPINGS)
        );
        const stores = hasMappingsStore
            ? [STORE_NAMES.SNAPSHOTS, STORE_NAMES.PENDING_OPS, STORE_NAMES.CONFLICT_REVIEWS, STORE_NAMES.ITEM_MAPPINGS]
            : [STORE_NAMES.SNAPSHOTS, STORE_NAMES.PENDING_OPS, STORE_NAMES.CONFLICT_REVIEWS];
        const tx = database.transaction(stores, 'readonly');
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
        const mappingsPromise = hasMappingsStore
            ? idbRequest(tx.objectStore(STORE_NAMES.ITEM_MAPPINGS).index('byModule').getAll(MODULE))
            : Promise.resolve([]);
        const [snapshot, allOps, allConflicts, allMappings] = await Promise.all([
            idbRequest(snapReq),
            idbRequest(opsReq),
            idbRequest(conflictsReq),
            mappingsPromise
        ]);
        const pendingOps = (allOps || []).filter((op) => op && op.module === MODULE);
        const conflictReviews = (allConflicts || [])
            .filter((c) => c && c.module === MODULE)
            .sort((a, b) => (a.createdAt || '').localeCompare(b.createdAt || ''));
        const itemMappings = (allMappings || []).filter((m) => m && m.module === MODULE);
        return { snapshot: snapshot || null, pendingOps, conflictReviews, itemMappings };
    }

    function broadcastStateUpdate() {
        if (!channel) return;
        try {
            channel.postMessage({ module: MODULE, type: 'state_updated' });
        } catch (_) {}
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
        }, raw.conflictReviews, raw.itemMappings);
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

    function newOpId() {
        return `op_${Date.now()}_${Math.random().toString(36).slice(2, 8)}`;
    }

    function newLocalItemId() {
        return `todo_loc_${Date.now()}_${Math.random().toString(36).slice(2, 8)}`;
    }

    function buildAddItemOp({ todoListId, title, notes, seq, expectedRestoreGeneration, localItemId = newLocalItemId(), createdAt = new Date().toISOString(), createdOffline = false }) {
        return {
            opId: newOpId(),
            module: MODULE,
            seq,
            type: 'add_item',
            todoListId,
            localItemId,
            title,
            notes: notes || null,
            expectedRestoreGeneration,
            everSubmitted: false,
            createdOffline: Boolean(createdOffline),
            createdAt
        };
    }

    function buildUpdateItemOp({ todoListId, itemId, localItemId, title, notes, seq, expectedRestoreGeneration, createdAt = new Date().toISOString(), createdOffline = false }) {
        return {
            opId: newOpId(),
            module: MODULE,
            seq,
            type: 'update_item',
            todoListId,
            itemId: localItemId ? null : itemId,
            localItemId: localItemId || null,
            title,
            notes: notes || null,
            expectedRestoreGeneration,
            everSubmitted: false,
            createdOffline: Boolean(createdOffline),
            createdAt
        };
    }

    function buildDeleteItemOp({ todoListId, itemId, localItemId, seq, expectedRestoreGeneration, createdAt = new Date().toISOString() }) {
        return {
            opId: newOpId(),
            module: MODULE,
            seq,
            type: 'delete_item',
            todoListId,
            itemId: localItemId ? null : itemId,
            localItemId: localItemId || null,
            expectedRestoreGeneration,
            everSubmitted: false,
            createdAt
        };
    }

    function buildSetCompletedOp({ todoListId, itemId, localItemId, isCompleted, seq, expectedRestoreGeneration, createdAt = new Date().toISOString(), createdOffline = false }) {
        return {
            opId: newOpId(),
            module: MODULE,
            seq,
            type: 'set_completed',
            todoListId,
            itemId: localItemId ? null : itemId,
            localItemId: localItemId || null,
            isCompleted: Boolean(isCompleted),
            expectedRestoreGeneration,
            everSubmitted: false,
            createdOffline: Boolean(createdOffline),
            createdAt
        };
    }

    async function enqueueAddItem(todoListId, title, notes = null, expectedRestoreGeneration = null) {
        const trimmed = (title || '').trim();
        if (!trimmed) return await getState();
        const createdOffline = !isBrowserOnline() || !serverReachable;

        await withOfflineLock(MODULE, async () => {
            const raw = await readRawState();
            const maxSeq = raw.pendingOps.reduce((m, o) => Math.max(m, o.seq || 0), 0);
            const op = buildAddItemOp({ todoListId, title: trimmed, notes, seq: maxSeq + 1, expectedRestoreGeneration, createdOffline });
            const database = await db.open();
            const tx = database.transaction([STORE_NAMES.PENDING_OPS], 'readwrite');
            await idbRequest(tx.objectStore(STORE_NAMES.PENDING_OPS).add(op));
        });

        await notifyDotNet();
        broadcastStateUpdate();
        if (isBrowserOnline() && serverReachable) {
            void syncNow(false);
        }
        return await getState();
    }

    async function enqueueSetCompleted(todoListId, itemId, localItemId, isCompleted, expectedRestoreGeneration = null) {
        const createdOffline = !isBrowserOnline() || !serverReachable;
        await withOfflineLock(MODULE, async () => {
            const raw = await readRawState();
            const maxSeq = raw.pendingOps.reduce((m, o) => Math.max(m, o.seq || 0), 0);
            const op = buildSetCompletedOp({ todoListId, itemId, localItemId, isCompleted, seq: maxSeq + 1, expectedRestoreGeneration, createdOffline });
            const database = await db.open();
            const tx = database.transaction([STORE_NAMES.PENDING_OPS], 'readwrite');
            await idbRequest(tx.objectStore(STORE_NAMES.PENDING_OPS).add(op));
        });

        await notifyDotNet();
        broadcastStateUpdate();
        if (isBrowserOnline() && serverReachable) {
            void syncNow(false);
        }
        return await getState();
    }

    async function updateLocalItem(localItemId, title, notes = null) {
        const trimmedTitle = (title || '').trim();
        const normalizedNotes = typeof notes === 'string' && notes.trim() ? notes.trim() : null;
        if (!localItemId || !trimmedTitle) {
            return { success: false, reason: 'invalid_input', state: await getState() };
        }

        let outcome = { success: false, reason: 'not_found' };
        const createdOffline = !isBrowserOnline() || !serverReachable;

        await withOfflineLock(MODULE, async () => {
            const raw = await readRawState();
            const sortedOps = [...raw.pendingOps].sort((a, b) => (a.seq || 0) - (b.seq || 0));
            const addOp = sortedOps.find((o) => o && o.type === 'add_item' && o.localItemId === localItemId);
            const mappedEntry = (raw.itemMappings || []).find((m) => m && m.localItemId === localItemId);
            const database = await db.open();
            const tx = database.transaction([STORE_NAMES.PENDING_OPS], 'readwrite');
            const store = tx.objectStore(STORE_NAMES.PENDING_OPS);

            if (addOp && addOp.everSubmitted === false) {
                const rotatedOp = {
                    ...addOp,
                    opId: newOpId(),
                    title: trimmedTitle,
                    notes: normalizedNotes,
                    everSubmitted: false,
                    createdOffline: Boolean(addOp.createdOffline) || createdOffline
                };
                await Promise.all([
                    idbRequest(store.delete(addOp.opId)),
                    idbRequest(store.put(rotatedOp))
                ]);
                outcome = { success: true, reason: null };
                return;
            }

            if (addOp || mappedEntry) {
                const pendingUpdate = [...sortedOps].reverse().find(
                    (o) => o && o.type === 'update_item' && o.localItemId === localItemId && o.everSubmitted === false
                );
                if (pendingUpdate) {
                    const rotatedUpdate = {
                        ...pendingUpdate,
                        opId: newOpId(),
                        title: trimmedTitle,
                        notes: normalizedNotes,
                        everSubmitted: false,
                        createdOffline: Boolean(pendingUpdate.createdOffline) || createdOffline
                    };
                    await Promise.all([
                        idbRequest(store.delete(pendingUpdate.opId)),
                        idbRequest(store.put(rotatedUpdate))
                    ]);
                } else {
                    const maxSeq = sortedOps.reduce((m, o) => Math.max(m, o.seq || 0), 0);
                    const todoListId = addOp?.todoListId ?? raw.snapshot?.lists?.find((l) => l.items?.some((i) => i.id === mappedEntry?.serverItemId))?.id ?? 0;
                    const updateOp = buildUpdateItemOp({
                        todoListId,
                        itemId: mappedEntry?.serverItemId ?? null,
                        localItemId,
                        title: trimmedTitle,
                        notes: normalizedNotes,
                        seq: maxSeq + 1,
                        expectedRestoreGeneration: raw.snapshot?.restoreGeneration ?? null,
                        createdOffline
                    });
                    await idbRequest(store.add(updateOp));
                }
                outcome = { success: true, reason: null };
            }
        });

        await notifyDotNet();
        if (outcome.success) {
            broadcastStateUpdate();
            if (isBrowserOnline() && serverReachable) {
                void syncNow(false);
            }
        }
        return { ...outcome, state: await getState() };
    }

    async function deleteLocalItem(localItemId) {
        if (!localItemId) {
            return {
                success: false,
                reason: 'invalid_input',
                todoListId: 0,
                title: null,
                notes: null,
                wasCompleted: false,
                state: await getState()
            };
        }

        let outcome = {
            success: false,
            reason: 'not_found',
            todoListId: 0,
            title: null,
            notes: null,
            wasCompleted: false
        };

        await withOfflineLock(MODULE, async () => {
            const raw = await readRawState();
            const sortedOps = [...raw.pendingOps].sort((a, b) => (a.seq || 0) - (b.seq || 0));
            const targetOp = sortedOps.find((o) => o && o.type === 'add_item' && o.localItemId === localItemId);
            const mappedEntry = (raw.itemMappings || []).find((m) => m && m.localItemId === localItemId);
            if (!targetOp && !mappedEntry) {
                return;
            }

            const dependentOps = sortedOps.filter(
                (o) => o && (o.type === 'set_completed' || o.type === 'update_item') && o.localItemId === localItemId
            );

            let currentTitle = targetOp?.title ?? null;
            let currentNotes = targetOp?.notes ?? null;
            let wasCompleted = false;
            let todoListId = targetOp?.todoListId ?? 0;

            if (mappedEntry && raw.snapshot?.lists) {
                for (const l of raw.snapshot.lists) {
                    const found = l.items?.find((i) => i.id === mappedEntry.serverItemId);
                    if (found) {
                        todoListId = l.id;
                        currentTitle = currentTitle ?? found.title;
                        currentNotes = currentNotes ?? found.notes ?? null;
                        wasCompleted = Boolean(found.isCompleted);
                        break;
                    }
                }
            }

            for (const dep of dependentOps) {
                if (dep.type === 'update_item') {
                    currentTitle = dep.title;
                    currentNotes = dep.notes ?? null;
                } else if (dep.type === 'set_completed') {
                    wasCompleted = Boolean(dep.isCompleted);
                }
            }

            const database = await db.open();
            const tx = database.transaction([STORE_NAMES.PENDING_OPS], 'readwrite');
            const store = tx.objectStore(STORE_NAMES.PENDING_OPS);

            if (targetOp && targetOp.everSubmitted === false && dependentOps.every((o) => o.everSubmitted === false)) {
                const deletes = [idbRequest(store.delete(targetOp.opId))];
                for (const dep of dependentOps) {
                    deletes.push(idbRequest(store.delete(dep.opId)));
                }
                await Promise.all(deletes);
            } else {
                const opsToDelete = dependentOps.filter((o) => o.everSubmitted === false);
                const maxSeq = sortedOps.reduce((m, o) => Math.max(m, o.seq || 0), 0);
                const deleteOp = buildDeleteItemOp({
                    todoListId,
                    itemId: mappedEntry?.serverItemId ?? null,
                    localItemId,
                    seq: maxSeq + 1,
                    expectedRestoreGeneration: raw.snapshot?.restoreGeneration ?? null
                });
                const writes = opsToDelete.map((o) => idbRequest(store.delete(o.opId)));
                writes.push(idbRequest(store.add(deleteOp)));
                await Promise.all(writes);
            }

            outcome = {
                success: true,
                reason: null,
                todoListId,
                title: currentTitle,
                notes: currentNotes,
                wasCompleted
            };
        });

        await notifyDotNet();
        if (outcome.success) {
            broadcastStateUpdate();
            if (isBrowserOnline() && serverReachable) {
                void syncNow(false);
            }
        }
        return {
            ...outcome,
            state: await getState()
        };
    }

    async function restoreLocalDeletedItem(todoListId, title, notes = null, wasCompleted = false, expectedRestoreGeneration = null) {
        const trimmed = (title || '').trim();
        if (!trimmed) return await getState();
        const normalizedNotes = typeof notes === 'string' && notes.trim() ? notes.trim() : null;

        // Keep add_item + optional set_completed in a single atomic IndexedDB transaction
        // so Undo can never partially restore a completed task as open.
        await withOfflineLock(MODULE, async () => {
            const raw = await readRawState();
            let nextSeq = raw.pendingOps.reduce((m, o) => Math.max(m, o.seq || 0), 0) + 1;
            const localItemId = newLocalItemId();
            const now = new Date().toISOString();
            const createdOffline = !isBrowserOnline() || !serverReachable;

            const addOp = buildAddItemOp({
                todoListId,
                title: trimmed,
                notes: normalizedNotes,
                seq: nextSeq++,
                expectedRestoreGeneration,
                localItemId,
                createdAt: now,
                createdOffline
            });

            const database = await db.open();
            const tx = database.transaction([STORE_NAMES.PENDING_OPS], 'readwrite');
            const store = tx.objectStore(STORE_NAMES.PENDING_OPS);
            const opsToPut = [idbRequest(store.add(addOp))];

            if (wasCompleted) {
                const completeOp = buildSetCompletedOp({
                    todoListId,
                    itemId: null,
                    localItemId,
                    isCompleted: true,
                    seq: nextSeq++,
                    expectedRestoreGeneration,
                    createdAt: now,
                    createdOffline
                });
                opsToPut.push(idbRequest(store.add(completeOp)));
            }

            await Promise.all(opsToPut);
        });

        await notifyDotNet();
        broadcastStateUpdate();
        if (isBrowserOnline() && serverReachable) {
            void syncNow(false);
        }
        return await getState();
    }

    function getNetworkConnection() {
        if (typeof navigator === 'undefined') return null;
        return navigator.connection || navigator.mozConnection || navigator.webkitConnection || null;
    }

    async function fetchWithTimeout(url, options = {}, timeoutMs = REQUEST_TIMEOUT_MS) {
        const controller = typeof AbortController === 'function' ? new AbortController() : null;
        let timerId = null;
        if (controller) {
            timerId = setTimeout(() => controller.abort(), timeoutMs);
        }
        try {
            return await fetchFn(url, Object.assign({
                cache: 'no-store',
                credentials: 'same-origin'
            }, options, controller ? { signal: controller.signal } : {}));
        } finally {
            if (timerId !== null) {
                clearTimeout(timerId);
            }
        }
    }

    async function markBatchSubmitted(ops) {
        const unsubmitted = ops.filter((o) => o && o.everSubmitted !== true);
        if (!unsubmitted.length) return;
        const database = await db.open();
        const tx = database.transaction([STORE_NAMES.PENDING_OPS], 'readwrite');
        const store = tx.objectStore(STORE_NAMES.PENDING_OPS);
        await Promise.all(unsubmitted.map((o) => idbRequest(store.put({ ...o, everSubmitted: true }))));
    }

    async function applyBatchResultsAndSnapshot(ops, results, snapshotDto) {
        const database = await db.open();
        const hasMappingsStore = Boolean(
            database.objectStoreNames &&
            typeof database.objectStoreNames.contains === 'function' &&
            database.objectStoreNames.contains(STORE_NAMES.ITEM_MAPPINGS)
        );
        const stores = hasMappingsStore
            ? [STORE_NAMES.PENDING_OPS, STORE_NAMES.CONFLICT_REVIEWS, STORE_NAMES.ITEM_MAPPINGS, STORE_NAMES.SNAPSHOTS]
            : [STORE_NAMES.PENDING_OPS, STORE_NAMES.CONFLICT_REVIEWS, STORE_NAMES.SNAPSHOTS];
        const tx = database.transaction(stores, 'readwrite');
        const opsStore = tx.objectStore(STORE_NAMES.PENDING_OPS);
        const conflictStore = tx.objectStore(STORE_NAMES.CONFLICT_REVIEWS);
        const snapStore = tx.objectStore(STORE_NAMES.SNAPSHOTS);
        const mappingStore = hasMappingsStore ? tx.objectStore(STORE_NAMES.ITEM_MAPPINGS) : null;

        const opById = new Map(ops.map((o) => [o.opId, o]));
        const writes = [];
        const nowIso = new Date().toISOString();

        for (const res of results || []) {
            const op = opById.get(res.opId);
            if (!op) continue;
            writes.push(idbRequest(opsStore.delete(op.opId)));
            if (res.status === 'applied') {
                if (op.type === 'add_item' && mappingStore && op.localItemId && Number.isInteger(res.serverItemId)) {
                    writes.push(idbRequest(mappingStore.put({
                        key: `${MODULE}:${op.localItemId}`,
                        module: MODULE,
                        localItemId: op.localItemId,
                        serverItemId: res.serverItemId,
                        createdAt: nowIso
                    })));
                }
            } else {
                writes.push(idbRequest(conflictStore.put({
                    reviewId: `todo_rev_${op.opId}`,
                    module: MODULE,
                    opId: op.opId,
                    opType: op.type,
                    todoListId: op.todoListId,
                    itemId: op.itemId ?? null,
                    title: op.title ?? null,
                    notes: op.notes ?? null,
                    isCompleted: op.type === 'set_completed' ? Boolean(op.isCompleted) : null,
                    statusCode: res.statusCode || 400,
                    message: res.message || `Uppgiften kunde inte synkroniseras (HTTP ${res.statusCode || 400}).`,
                    createdAt: nowIso
                })));
            }
        }

        if (snapshotDto) {
            writes.push(idbRequest(snapStore.put({
                module: MODULE,
                version: snapshotDto.version,
                restoreGeneration: snapshotDto.restoreGeneration,
                lists: snapshotDto.lists || [],
                updatedAt: nowIso
            })));
        }

        await Promise.all(writes);
    }

    async function markPendingOpSubmitted(op) {
        if (!op || op.everSubmitted === true) return;
        const database = await db.open();
        const tx = database.transaction([STORE_NAMES.PENDING_OPS], 'readwrite');
        await idbRequest(tx.objectStore(STORE_NAMES.PENDING_OPS).put({ ...op, everSubmitted: true }));
    }

    async function completeAddOpWithMapping(opId, localItemId, serverItemId) {
        const database = await db.open();
        const hasMappingsStore = Boolean(
            database.objectStoreNames &&
            typeof database.objectStoreNames.contains === 'function' &&
            database.objectStoreNames.contains(STORE_NAMES.ITEM_MAPPINGS)
        );
        if (hasMappingsStore && localItemId && Number.isInteger(serverItemId)) {
            const tx = database.transaction([STORE_NAMES.PENDING_OPS, STORE_NAMES.ITEM_MAPPINGS], 'readwrite');
            await Promise.all([
                idbRequest(tx.objectStore(STORE_NAMES.PENDING_OPS).delete(opId)),
                idbRequest(tx.objectStore(STORE_NAMES.ITEM_MAPPINGS).put({
                    key: `${MODULE}:${localItemId}`,
                    module: MODULE,
                    localItemId,
                    serverItemId,
                    createdAt: new Date().toISOString()
                }))
            ]);
            return;
        }
        await removePendingOp(opId);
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
                    everSubmitted: false,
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
                    everSubmitted: false,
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
                        for (const m of raw.itemMappings || []) {
                            if (m && typeof m.localItemId === 'string' && Number.isInteger(m.serverItemId)) {
                                localToServerId.set(m.localItemId, m.serverItemId);
                            }
                        }

                        let usedBatchEndpoint = false;
                        if (ops.length > 0) {
                            await markBatchSubmitted(ops);
                            const batchPayload = {
                                operations: ops.map((op) => ({
                                    opId: op.opId,
                                    type: op.type,
                                    todoListId: op.todoListId,
                                    itemId: op.localItemId ? (localToServerId.get(op.localItemId) ?? op.itemId ?? null) : (op.itemId ?? null),
                                    localItemId: op.localItemId ?? null,
                                    title: op.title ?? null,
                                    notes: op.notes ?? null,
                                    isCompleted: op.type === 'set_completed' ? Boolean(op.isCompleted) : null,
                                    expectedRestoreGeneration: op.expectedRestoreGeneration ?? null
                                }))
                            };
                            const batchResp = await fetchWithTimeout('/api/v1/todo/sync/operations', {
                                method: 'POST',
                                headers: { 'Content-Type': 'application/json' },
                                body: JSON.stringify(batchPayload)
                            }, REQUEST_TIMEOUT_MS);

                            if (batchResp.ok) {
                                const batchResult = await batchResp.json();
                                if (batchResult && Array.isArray(batchResult.results) && batchResult.snapshot) {
                                    await applyBatchResultsAndSnapshot(ops, batchResult.results, batchResult.snapshot);
                                    usedBatchEndpoint = true;
                                }
                            } else if (batchResp.status !== 404 && batchResp.status !== 405) {
                                const httpErr = new Error(`HTTP ${batchResp.status}`);
                                httpErr.isHttpError = true;
                                httpErr.status = batchResp.status;
                                throw httpErr;
                            }
                        }

                        if (!usedBatchEndpoint) {
                            for (const op of ops) {
                                if (op.type === 'add_item') {
                                    await markPendingOpSubmitted(op);
                                    const resp = await fetchWithTimeout('/api/v1/todo/items', {
                                        method: 'POST',
                                        headers: { 'Content-Type': 'application/json' },
                                        body: JSON.stringify({
                                            todoListId: op.todoListId,
                                            title: op.title,
                                            notes: op.notes,
                                            expectedRestoreGeneration: op.expectedRestoreGeneration,
                                            clientOperationId: op.opId
                                        })
                                    }, REQUEST_TIMEOUT_MS);
                                    if (resp.ok) {
                                        const created = await resp.json();
                                        if (op.localItemId && created && created.id) {
                                            localToServerId.set(op.localItemId, created.id);
                                        }
                                        await completeAddOpWithMapping(op.opId, op.localItemId, created?.id ?? null);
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
                                } else if (op.type === 'update_item') {
                                    const targetId = op.localItemId ? localToServerId.get(op.localItemId) : op.itemId;
                                    if (!targetId) {
                                        await recordRejectedOp(
                                            op,
                                            409,
                                            'En offline-redigering kunde inte synkroniseras eftersom den skapade uppgiften avvisades.'
                                        );
                                        continue;
                                    }
                                    await markPendingOpSubmitted(op);
                                    const resp = await fetchWithTimeout(`/api/v1/todo/items/${targetId}`, {
                                        method: 'PUT',
                                        headers: { 'Content-Type': 'application/json' },
                                        body: JSON.stringify({
                                            title: op.title,
                                            notes: op.notes ?? null
                                        })
                                    }, REQUEST_TIMEOUT_MS);
                                    if (resp.ok || resp.status === 404) {
                                        await removePendingOp(op.opId);
                                    } else if (resp.status >= 400 && resp.status < 500 && resp.status !== 429) {
                                        const reason = await extractErrorMessage(
                                            resp,
                                            `Uppgiften "${op.title}" kunde inte uppdateras (HTTP ${resp.status}).`
                                        );
                                        await recordRejectedOp(op, resp.status, reason);
                                    } else {
                                        const httpErr = new Error(`HTTP ${resp.status}`);
                                        httpErr.isHttpError = true;
                                        httpErr.status = resp.status;
                                        throw httpErr;
                                    }
                                } else if (op.type === 'delete_item') {
                                    const targetId = op.localItemId ? localToServerId.get(op.localItemId) : op.itemId;
                                    if (!targetId) {
                                        await removePendingOp(op.opId);
                                        continue;
                                    }
                                    await markPendingOpSubmitted(op);
                                    const genQuery = op.expectedRestoreGeneration != null
                                        ? `?expectedRestoreGeneration=${encodeURIComponent(op.expectedRestoreGeneration)}`
                                        : '';
                                    const resp = await fetchWithTimeout(`/api/v1/todo/items/${targetId}${genQuery}`, {
                                        method: 'DELETE'
                                    }, REQUEST_TIMEOUT_MS);
                                    if (resp.ok || resp.status === 404) {
                                        await removePendingOp(op.opId);
                                    } else if (resp.status >= 400 && resp.status < 500 && resp.status !== 429) {
                                        const reason = await extractErrorMessage(
                                            resp,
                                            `Uppgiften kunde inte tas bort (HTTP ${resp.status}).`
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
                                    await markPendingOpSubmitted(op);
                                    const resp = await fetchWithTimeout(`/api/v1/todo/items/${targetId}/completed`, {
                                        method: 'POST',
                                        headers: { 'Content-Type': 'application/json' },
                                        body: JSON.stringify({
                                            isCompleted: op.isCompleted,
                                            expectedRestoreGeneration: op.expectedRestoreGeneration
                                        })
                                    }, REQUEST_TIMEOUT_MS);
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
                        }

                        hasConflict = false;
                        conflictMessage = null;
                        if (!usedBatchEndpoint && (ops.length > 0 || forceSnapshotRefresh || !raw.snapshot)) {
                            const snapResp = await fetchWithTimeout('/api/v1/todo/snapshot', { cache: 'no-store' }, ops.length === 0 && !raw.snapshot ? REQUEST_TIMEOUT_MS : PROBE_TIMEOUT_MS);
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

    function handleConnectionChange() {
        if (isBrowserOnline()) {
            recoveryIndex = 0;
            clearRecoveryTimer();
            void syncNow(true);
        }
    }

    function handleChannelMessage(event) {
        const data = event && event.data ? event.data : event;
        if (data && data.module === MODULE && data.type === 'state_updated') {
            void notifyDotNet();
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
            const conn = getNetworkConnection();
            if (conn && typeof conn.addEventListener === 'function') {
                conn.addEventListener('change', handleConnectionChange);
            }
            if (channel) {
                if (typeof channel.addEventListener === 'function') {
                    channel.addEventListener('message', handleChannelMessage);
                } else {
                    channel.onmessage = handleChannelMessage;
                }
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
        const conn = getNetworkConnection();
        if (conn && typeof conn.removeEventListener === 'function') {
            conn.removeEventListener('change', handleConnectionChange);
        }
        if (channel) {
            if (typeof channel.removeEventListener === 'function') {
                channel.removeEventListener('message', handleChannelMessage);
            } else if (channel.onmessage === handleChannelMessage) {
                channel.onmessage = null;
            }
        }
    }

    return {
        init,
        dispose,
        getState,
        enqueueAddItem,
        enqueueSetCompleted,
        updateLocalItem,
        deleteLocalItem,
        restoreLocalDeletedItem,
        syncNow,
        acceptServerReset,
        dismissConflict,
        retryConflict
    };
}

if (typeof window !== 'undefined') {
    window.phewTodoWasm = createTodoWasmBridge();
}
