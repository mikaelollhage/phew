/**
 * IndexedDB-backed store for offline shopping list state, outbox operations,
 * local-to-server item mappings, sync metadata, and conflict reviews.
 */

import {
    OFFLINE_STORES,
    PhewOfflineDatabase,
    createOfflineBroadcastChannel,
    requestToPromise,
    toStorageError,
    transactionDone,
    withOfflineLock
} from './phew-offline-db.js';
import {
    OP_TYPES,
    OUTCOMES,
    SHOPPING_MODULE,
    buildExpectedItemState,
    canAcceptIncomingSnapshot,
    createAddItemOperation,
    createDeleteItemOperation,
    createSetCheckedOperation,
    createSetUrgentOperation,
    createUniqueId,
    createUpdateItemOperation,
    isTerminalOutcome,
    normalizeQuickAddText,
    normalizeServerSnapshot,
    resolveEffectiveOutcome
} from './shopping-sync-model.js';

const OUTBOX_LOCK_NAME = 'phew_shopping_outbox_lock';

function allocateNextSeq(existingOps, existingMeta) {
    let seq = Number.isInteger(existingMeta?.nextSeq) && existingMeta.nextSeq >= 1
        ? existingMeta.nextSeq
        : 1;

    if (Array.isArray(existingOps)) {
        for (const existing of existingOps) {
            if (Number.isInteger(existing?.seq) && existing.seq >= seq) {
                seq = existing.seq + 1;
            }
        }
    }
    return seq;
}

function matchesRequestContext(requestContext, currentSnapshot, existingMeta) {
    if (!requestContext || typeof requestContext !== 'object') {
        return true;
    }
    if (!currentSnapshot || !existingMeta) {
        return false;
    }
    if (requestContext.datasetId && currentSnapshot.datasetId !== requestContext.datasetId) {
        return false;
    }
    if (requestContext.syncEpoch && currentSnapshot.syncEpoch !== requestContext.syncEpoch) {
        return false;
    }
    if (requestContext.clientId && existingMeta.clientId !== requestContext.clientId) {
        return false;
    }
    if (requestContext.contextGeneration != null &&
        (existingMeta.contextGeneration || 1) !== requestContext.contextGeneration) {
        return false;
    }
    return true;
}

export class ShoppingOfflineStore {
    constructor(db = new PhewOfflineDatabase(), { navigatorObj, broadcastChannel } = {}) {
        this._db = db;
        this._navigator = navigatorObj !== undefined
            ? navigatorObj
            : (typeof navigator !== 'undefined' ? navigator : null);
        this._channel = broadcastChannel !== undefined
            ? broadcastChannel
            : createOfflineBroadcastChannel();
    }

    _notifyChange(kind) {
        if (this._channel && typeof this._channel.postMessage === 'function') {
            try {
                this._channel.postMessage({ module: SHOPPING_MODULE, kind, ts: Date.now() });
            } catch (_) {
                // Ignore closed channel
            }
        }
    }

    onExternalChange(handler) {
        if (!this._channel || typeof this._channel.addEventListener !== 'function') {
            return () => {};
        }
        const listener = (event) => {
            if (event && event.data && event.data.module === SHOPPING_MODULE) {
                handler(event.data);
            }
        };
        this._channel.addEventListener('message', listener);
        return () => this._channel.removeEventListener('message', listener);
    }

    async readState() {
        return this._db.readModuleState(SHOPPING_MODULE);
    }

    async hasUsableSnapshot() {
        try {
            const state = await this.readState();
            return Boolean(state.snapshot && Array.isArray(state.snapshot.items));
        } catch (_) {
            return false;
        }
    }

    /**
     * Saves an authoritative server snapshot fetched via GET /api/v1/shopping-list/sync/snapshot.
     * Never discards pending operations; allocates a fresh clientId on any identity reset/transition.
     */
    async saveServerSnapshot(rawSnapshot, { allowIdentityReset = false, expectedContext = null } = {}) {
        const now = new Date().toISOString();
        const incoming = normalizeServerSnapshot(rawSnapshot, now);
        if (!incoming) {
            throw new Error('Ogiltig snapshot från servern.');
        }

        const result = await withOfflineLock(OUTBOX_LOCK_NAME, async () => {
            const db = await this._db.open();
            try {
                const tx = db.transaction(
                    [
                        OFFLINE_STORES.SNAPSHOTS,
                        OFFLINE_STORES.PENDING_OPS,
                        OFFLINE_STORES.SYNC_META,
                        OFFLINE_STORES.ITEM_MAPPINGS,
                        OFFLINE_STORES.CONFLICT_REVIEWS
                    ],
                    'readwrite'
                );

                const existingSnapshot = await requestToPromise(
                    tx.objectStore(OFFLINE_STORES.SNAPSHOTS).get(SHOPPING_MODULE)
                );
                const pendingOps = await requestToPromise(
                    tx.objectStore(OFFLINE_STORES.PENDING_OPS).index('byModule').getAll(SHOPPING_MODULE)
                );
                const existingMeta = await requestToPromise(
                    tx.objectStore(OFFLINE_STORES.SYNC_META).get(SHOPPING_MODULE)
                );

                if (!allowIdentityReset && expectedContext &&
                    !matchesRequestContext(expectedContext, existingSnapshot, existingMeta)) {
                    await transactionDone(tx);
                    return { accepted: false, reason: 'stale_context' };
                }

                const hasPending = Array.isArray(pendingOps) && pendingOps.length > 0;
                const partialMetadataMissing = hasPending && (
                    !existingSnapshot ||
                    !existingMeta?.clientId ||
                    !existingMeta?.datasetId ||
                    !existingMeta?.syncEpoch
                );

                if (partialMetadataMissing && !allowIdentityReset) {
                    await transactionDone(tx);
                    return { accepted: false, reason: 'partial_storage_loss' };
                }

                const identityChanged = Boolean(
                    existingSnapshot &&
                    (existingSnapshot.datasetId !== incoming.datasetId ||
                     existingSnapshot.syncEpoch !== incoming.syncEpoch)
                );

                if (identityChanged && hasPending && !allowIdentityReset) {
                    const reason = existingSnapshot.datasetId !== incoming.datasetId
                        ? 'dataset_mismatch'
                        : 'epoch_mismatch';
                    const mismatchMeta = Object.assign({}, existingMeta || { module: SHOPPING_MODULE }, {
                        module: SHOPPING_MODULE,
                        identityMismatch: {
                            reason,
                            serverDatasetId: incoming.datasetId,
                            serverSyncEpoch: incoming.syncEpoch,
                            detectedAt: now
                        }
                    });
                    tx.objectStore(OFFLINE_STORES.SYNC_META).put(mismatchMeta);
                    await transactionDone(tx);
                    return { accepted: false, reason };
                }

                if (allowIdentityReset) {
                    const opsStore = tx.objectStore(OFFLINE_STORES.PENDING_OPS);
                    const conflictStore = tx.objectStore(OFFLINE_STORES.CONFLICT_REVIEWS);

                    // Preserve unresolved operations for review before resetting identity.
                    const sortedPending = (pendingOps || []).slice().sort((a, b) => (a.seq || 0) - (b.seq || 0));
                    for (const op of sortedPending) {
                        conflictStore.put({
                            reviewId: `${SHOPPING_MODULE}:reset:${op.opId}`,
                            module: SHOPPING_MODULE,
                            opId: op.opId,
                            seq: op.seq,
                            type: op.type || null,
                            outcome: OUTCOMES.IDENTITY_RESET_PRESERVED,
                            message: '',
                            itemLabel: op.itemLabel || op.rawText || '',
                            rawText: op.rawText || null,
                            targetServerItemId: op.targetServerItemId ?? null,
                            targetLocalItemId: op.targetLocalItemId ?? null,
                            desiredChecked: op.desiredChecked ?? null,
                            createdAt: now
                        });
                        opsStore.delete(op.opId);
                    }

                    const existingMappings = await requestToPromise(
                        tx.objectStore(OFFLINE_STORES.ITEM_MAPPINGS).index('byModule').getAll(SHOPPING_MODULE)
                    );
                    const mapStore = tx.objectStore(OFFLINE_STORES.ITEM_MAPPINGS);
                    for (const m of existingMappings || []) {
                        mapStore.delete(m.key);
                    }

                    const nextMeta = {
                        module: SHOPPING_MODULE,
                        clientId: createUniqueId('client'),
                        nextSeq: 1,
                        lastAcceptedClientSeq: 0,
                        contextGeneration: (existingMeta?.contextGeneration || 1) + 1,
                        datasetId: incoming.datasetId,
                        syncEpoch: incoming.syncEpoch,
                        lastSyncedAt: now,
                        lastLocalWriteAt: null,
                        initializedAt: now,
                        identityMismatch: null
                    };
                    tx.objectStore(OFFLINE_STORES.SNAPSHOTS).put(incoming);
                    tx.objectStore(OFFLINE_STORES.SYNC_META).put(nextMeta);
                    await transactionDone(tx);
                    return { accepted: true, reason: null };
                }

                if (identityChanged && !hasPending) {
                    const existingMappings = await requestToPromise(
                        tx.objectStore(OFFLINE_STORES.ITEM_MAPPINGS).index('byModule').getAll(SHOPPING_MODULE)
                    );
                    const mapStore = tx.objectStore(OFFLINE_STORES.ITEM_MAPPINGS);
                    for (const m of existingMappings || []) {
                        mapStore.delete(m.key);
                    }
                    // Fresh clientId whenever nextSeq restarts at 1.
                    const nextMeta = {
                        module: SHOPPING_MODULE,
                        clientId: createUniqueId('client'),
                        nextSeq: 1,
                        lastAcceptedClientSeq: 0,
                        contextGeneration: (existingMeta?.contextGeneration || 1) + 1,
                        datasetId: incoming.datasetId,
                        syncEpoch: incoming.syncEpoch,
                        lastSyncedAt: now,
                        lastLocalWriteAt: existingMeta?.lastLocalWriteAt || null,
                        initializedAt: existingMeta?.initializedAt || now,
                        identityMismatch: null
                    };
                    tx.objectStore(OFFLINE_STORES.SNAPSHOTS).put(incoming);
                    tx.objectStore(OFFLINE_STORES.SYNC_META).put(nextMeta);
                    await transactionDone(tx);
                    return { accepted: true, reason: null };
                }

                if (!canAcceptIncomingSnapshot(existingSnapshot, incoming)) {
                    await transactionDone(tx);
                    return { accepted: false, reason: 'stale_revision' };
                }

                const nextMeta = Object.assign({}, existingMeta || {}, {
                    module: SHOPPING_MODULE,
                    clientId: existingMeta?.clientId || createUniqueId('client'),
                    nextSeq: Number.isInteger(existingMeta?.nextSeq) && existingMeta.nextSeq >= 1
                        ? existingMeta.nextSeq
                        : 1,
                    lastAcceptedClientSeq: existingMeta?.lastAcceptedClientSeq || 0,
                    contextGeneration: existingMeta?.contextGeneration || 1,
                    datasetId: incoming.datasetId,
                    syncEpoch: incoming.syncEpoch,
                    lastSyncedAt: now,
                    initializedAt: existingMeta?.initializedAt || now,
                    identityMismatch: null
                });

                tx.objectStore(OFFLINE_STORES.SNAPSHOTS).put(incoming);
                tx.objectStore(OFFLINE_STORES.SYNC_META).put(nextMeta);
                await transactionDone(tx);
                return { accepted: true, reason: null };
            } catch (err) {
                throw toStorageError(err, 'Kunde inte spara inköpslistan lokalt på enheten.');
            }
        }, this._navigator);

        if (result.accepted || result.reason === 'dataset_mismatch' || result.reason === 'epoch_mismatch') {
            this._notifyChange('snapshot');
        }
        return result;
    }

    async enqueueAddItem(rawText) {
        const result = await this._enqueueOperation(({ seq }) =>
            createAddItemOperation({ rawText, seq })
        );
        this._notifyChange('outbox');
        return result;
    }

    async enqueueSetChecked({ key, desiredChecked }) {
        const result = await this._enqueueOperation(({ seq, snapshot, existingOps }) => {
            if (typeof key !== 'string' || (!key.startsWith('srv:') && !key.startsWith('loc:'))) {
                throw new Error('Ogiltig vara för avbockning.');
            }

            if (key.startsWith('srv:')) {
                const serverId = Number.parseInt(key.slice(4), 10);
                const snapshotItem = snapshot.items.find((x) => x.id === serverId);
                if (!snapshotItem) {
                    throw new Error('Varan finns inte i den lokala listan.');
                }
                return createSetCheckedOperation({
                    targetServerItemId: serverId,
                    desiredChecked: Boolean(desiredChecked),
                    expectedState: buildExpectedItemState(snapshotItem),
                    itemLabel: snapshotItem.displayText || snapshotItem.name,
                    seq
                });
            }

            const localItemId = key.slice(4);
            const matchingUpdateOp = (existingOps || [])
                .slice()
                .sort((a, b) => (a.seq || 0) - (b.seq || 0))
                .reverse()
                .find((o) => o && o.type === OP_TYPES.UPDATE_ITEM && o.targetLocalItemId === localItemId);
            const matchingAddOp = (existingOps || []).find(
                (o) => o && o.type === OP_TYPES.ADD_ITEM && o.localItemId === localItemId
            );
            const resolvedLabel = matchingUpdateOp?.rawText || matchingAddOp?.rawText || matchingAddOp?.itemLabel || '';

            return createSetCheckedOperation({
                targetLocalItemId: localItemId,
                desiredChecked: Boolean(desiredChecked),
                itemLabel: resolvedLabel,
                seq
            });
        });
        this._notifyChange('outbox');
        return result;
    }

    async enqueueSetUrgent({ key, desiredUrgent }) {
        const result = await this._enqueueOperation(({ seq, snapshot, existingOps }) => {
            if (typeof key !== 'string' || (!key.startsWith('srv:') && !key.startsWith('loc:'))) {
                throw new Error('Ogiltig vara för akutmarkering.');
            }

            if (key.startsWith('srv:')) {
                const serverId = Number.parseInt(key.slice(4), 10);
                const snapshotItem = snapshot.items.find((x) => x.id === serverId);
                if (!snapshotItem) {
                    throw new Error('Varan finns inte i den lokala listan.');
                }
                return createSetUrgentOperation({
                    targetServerItemId: serverId,
                    desiredUrgent: Boolean(desiredUrgent),
                    itemLabel: snapshotItem.displayText || snapshotItem.name,
                    seq
                });
            }

            const localItemId = key.slice(4);
            const matchingUpdateOp = (existingOps || [])
                .slice()
                .sort((a, b) => (a.seq || 0) - (b.seq || 0))
                .reverse()
                .find((o) => o && o.type === OP_TYPES.UPDATE_ITEM && o.targetLocalItemId === localItemId);
            const matchingAddOp = (existingOps || []).find(
                (o) => o && o.type === OP_TYPES.ADD_ITEM && o.localItemId === localItemId
            );
            const resolvedLabel = matchingUpdateOp?.rawText || matchingAddOp?.rawText || matchingAddOp?.itemLabel || '';

            return createSetUrgentOperation({
                targetLocalItemId: localItemId,
                desiredUrgent: Boolean(desiredUrgent),
                itemLabel: resolvedLabel,
                seq
            });
        });
        this._notifyChange('outbox');
        return result;
    }

    /**
     * Atomically claims the next batch of pending operations for submission and
     * durably marks them everSubmitted = true BEFORE any network request is dispatched.
     * Eliminates TOCTOU races between sync submission and local edits/deletes.
     */
    async claimBatchForSubmission(maxBatchSize, requestContext = null) {
        const result = await withOfflineLock(OUTBOX_LOCK_NAME, async () => {
            const db = await this._db.open();
            try {
                const tx = db.transaction(
                    [OFFLINE_STORES.SNAPSHOTS, OFFLINE_STORES.PENDING_OPS, OFFLINE_STORES.SYNC_META],
                    'readwrite'
                );

                const currentSnapshot = await requestToPromise(
                    tx.objectStore(OFFLINE_STORES.SNAPSHOTS).get(SHOPPING_MODULE)
                );
                const existingMeta = await requestToPromise(
                    tx.objectStore(OFFLINE_STORES.SYNC_META).get(SHOPPING_MODULE)
                );

                if (requestContext && !matchesRequestContext(requestContext, currentSnapshot, existingMeta)) {
                    await transactionDone(tx);
                    return { claimed: false, reason: 'stale_context', batchOps: [], changed: false };
                }

                const opsStore = tx.objectStore(OFFLINE_STORES.PENDING_OPS);
                const existingOps = await requestToPromise(opsStore.index('byModule').getAll(SHOPPING_MODULE));
                const sorted = (existingOps || []).slice().sort((a, b) => (a.seq || 0) - (b.seq || 0));
                const batchOps = sorted.slice(0, maxBatchSize);

                let changed = false;
                for (let i = 0; i < batchOps.length; i++) {
                    const op = batchOps[i];
                    if (op && op.everSubmitted !== true) {
                        const updated = Object.assign({}, op, { everSubmitted: true });
                        opsStore.put(updated);
                        batchOps[i] = updated;
                        changed = true;
                    }
                }

                await transactionDone(tx);
                return { claimed: true, reason: null, batchOps, changed };
            } catch (err) {
                throw toStorageError(err, 'Kunde inte förbereda väntande ändringar för synkronisering.');
            }
        }, this._navigator);

        if (result.claimed && result.changed) {
            this._notifyChange('outbox');
        }
        return result;
    }

    /**
     * Edits a locally created shopping item.
     * - If the pending add_item op is definitely undispatched (everSubmitted === false),
     *   coalesces directly onto add_item (rotating opId while preserving seq & localItemId).
     * - If add_item has already been claimed/submitted or mapped to a server item,
     *   coalesces onto an unsent update_item op or enqueues a safe update_item op.
     */
    async updateLocalItem(localItemId, rawText) {
        if (typeof localItemId !== 'string' || !localItemId.trim()) {
            throw new Error('localItemId krävs.');
        }
        const normalized = normalizeQuickAddText(rawText);
        if (!normalized) {
            throw new Error('Varans namn får inte vara tomt.');
        }

        const now = new Date().toISOString();
        const result = await withOfflineLock(OUTBOX_LOCK_NAME, async () => {
            const db = await this._db.open();
            try {
                const tx = db.transaction(
                    [OFFLINE_STORES.PENDING_OPS, OFFLINE_STORES.SYNC_META, OFFLINE_STORES.ITEM_MAPPINGS],
                    'readwrite'
                );

                const opsStore = tx.objectStore(OFFLINE_STORES.PENDING_OPS);
                const metaStore = tx.objectStore(OFFLINE_STORES.SYNC_META);
                const mappingsStore = tx.objectStore(OFFLINE_STORES.ITEM_MAPPINGS);
                const existingOps = await requestToPromise(opsStore.index('byModule').getAll(SHOPPING_MODULE));
                const existingMeta = await requestToPromise(metaStore.get(SHOPPING_MODULE));
                const existingMappings = await requestToPromise(mappingsStore.index('byModule').getAll(SHOPPING_MODULE));

                const sortedOps = (existingOps || []).slice().sort((a, b) => (a.seq || 0) - (b.seq || 0));
                const targetOp = sortedOps.find(
                    (o) => o && o.type === OP_TYPES.ADD_ITEM && o.localItemId === localItemId
                );
                const mapping = (existingMappings || []).find(
                    (m) => m && m.localItemId === localItemId && Number.isInteger(m.serverItemId)
                );

                // Fast path: undispatched add_item -> coalesce directly onto add_item
                if (targetOp && targetOp.everSubmitted === false) {
                    const rotatedOp = Object.assign({}, targetOp, {
                        opId: createUniqueId('op'),
                        rawText: normalized,
                        itemLabel: normalized,
                        everSubmitted: false
                    });

                    opsStore.delete(targetOp.opId);
                    opsStore.put(rotatedOp);

                    for (const op of sortedOps) {
                        if (
                            op &&
                            op.type === OP_TYPES.SET_CHECKED &&
                            op.targetLocalItemId === localItemId &&
                            op.everSubmitted === false
                        ) {
                            opsStore.put(Object.assign({}, op, { itemLabel: normalized }));
                        }
                    }

                    if (existingMeta) {
                        metaStore.put(Object.assign({}, existingMeta, { lastLocalWriteAt: now }));
                    }

                    await transactionDone(tx);
                    return { updated: true, reason: null, op: rotatedOp, queuedFollowUp: false };
                }

                if (!targetOp && !mapping) {
                    await transactionDone(tx);
                    return { updated: false, reason: 'not_found', op: null, queuedFollowUp: false };
                }

                // Coalesce onto an existing unsent update_item op if one is already pending at the tail
                const unsentUpdateOp = sortedOps
                    .slice()
                    .reverse()
                    .find((o) =>
                        o &&
                        o.type === OP_TYPES.UPDATE_ITEM &&
                        o.everSubmitted === false &&
                        ((targetOp && o.targetLocalItemId === localItemId) ||
                         (mapping && o.targetServerItemId === mapping.serverItemId))
                    );

                if (unsentUpdateOp) {
                    const rotatedUpdate = Object.assign({}, unsentUpdateOp, {
                        opId: createUniqueId('op'),
                        rawText: normalized,
                        itemLabel: normalized,
                        everSubmitted: false
                    });
                    opsStore.delete(unsentUpdateOp.opId);
                    opsStore.put(rotatedUpdate);

                    if (existingMeta) {
                        metaStore.put(Object.assign({}, existingMeta, { lastLocalWriteAt: now }));
                    }

                    await transactionDone(tx);
                    return { updated: true, reason: null, op: rotatedUpdate, queuedFollowUp: true };
                }

                // Enqueue a safe follow-up update_item op
                const seq = allocateNextSeq(sortedOps, existingMeta);
                const updateOp = createUpdateItemOperation({
                    targetLocalItemId: targetOp ? localItemId : null,
                    targetServerItemId: targetOp ? null : mapping.serverItemId,
                    rawText: normalized,
                    itemLabel: normalized,
                    seq,
                    everSubmitted: false
                });
                opsStore.put(updateOp);
                if (existingMeta) {
                    metaStore.put(Object.assign({}, existingMeta, {
                        nextSeq: seq + 1,
                        lastLocalWriteAt: now
                    }));
                }

                await transactionDone(tx);
                return { updated: true, reason: null, op: updateOp, queuedFollowUp: true };
            } catch (err) {
                throw toStorageError(err, 'Kunde inte uppdatera den lokala varan.');
            }
        }, this._navigator);

        if (result.updated) {
            this._notifyChange('outbox');
        }
        return result;
    }

    /**
     * Deletes a locally created shopping item.
     * - If add_item and all dependent/subsequent ops are definitely undispatched (everSubmitted === false),
     *   cancels add_item + dependent ops and contiguously compacts remaining unsent seq numbers.
     * - Otherwise (in-flight, uncertain, or already mapped to server), enqueues a safe compensating
     *   delete_item operation so the item is removed immediately and never resurrects on sync.
     */
    async deleteLocalItem(localItemId) {
        if (typeof localItemId !== 'string' || !localItemId.trim()) {
            throw new Error('localItemId krävs.');
        }

        const now = new Date().toISOString();
        const result = await withOfflineLock(OUTBOX_LOCK_NAME, async () => {
            const db = await this._db.open();
            try {
                const tx = db.transaction(
                    [OFFLINE_STORES.PENDING_OPS, OFFLINE_STORES.SYNC_META, OFFLINE_STORES.ITEM_MAPPINGS],
                    'readwrite'
                );

                const opsStore = tx.objectStore(OFFLINE_STORES.PENDING_OPS);
                const metaStore = tx.objectStore(OFFLINE_STORES.SYNC_META);
                const mappingsStore = tx.objectStore(OFFLINE_STORES.ITEM_MAPPINGS);
                const existingOps = await requestToPromise(opsStore.index('byModule').getAll(SHOPPING_MODULE));
                const existingMeta = await requestToPromise(metaStore.get(SHOPPING_MODULE));
                const existingMappings = await requestToPromise(mappingsStore.index('byModule').getAll(SHOPPING_MODULE));

                const sortedOps = (existingOps || []).slice().sort((a, b) => (a.seq || 0) - (b.seq || 0));
                const targetOp = sortedOps.find(
                    (o) => o && o.type === OP_TYPES.ADD_ITEM && o.localItemId === localItemId
                );
                const mapping = (existingMappings || []).find(
                    (m) => m && m.localItemId === localItemId && Number.isInteger(m.serverItemId)
                );

                if (!targetOp && !mapping) {
                    await transactionDone(tx);
                    return { deleted: false, reason: 'not_found', rawText: null, wasChecked: false, queuedFollowUp: false };
                }

                const canCancelDirectly = Boolean(targetOp && targetOp.everSubmitted === false) &&
                    !sortedOps.some((op) => {
                        if (!op) return false;
                        const isDependent = (op.type === OP_TYPES.SET_CHECKED || op.type === OP_TYPES.SET_URGENT || op.type === OP_TYPES.UPDATE_ITEM) &&
                            op.targetLocalItemId === localItemId;
                        return (op.seq >= targetOp.seq || isDependent) && op.everSubmitted !== false;
                    });

                let latestRawText = targetOp ? targetOp.rawText : '';
                let wasChecked = false;
                for (const op of sortedOps) {
                    if (!op) continue;
                    const matchesLocal = op.targetLocalItemId === localItemId ||
                        (mapping && op.targetServerItemId === mapping.serverItemId);
                    if (matchesLocal && op.type === OP_TYPES.UPDATE_ITEM && op.rawText) {
                        latestRawText = op.rawText;
                    }
                    if (matchesLocal && op.type === OP_TYPES.SET_CHECKED) {
                        wasChecked = Boolean(op.desiredChecked);
                    }
                }

                if (canCancelDirectly) {
                    const removedOps = [];
                    const submittedPrefix = [];
                    const unsentRemaining = [];

                    for (const op of sortedOps) {
                        if (!op) continue;
                        const isTarget = op.opId === targetOp.opId;
                        const isDependent = (op.type === OP_TYPES.SET_CHECKED || op.type === OP_TYPES.SET_URGENT || op.type === OP_TYPES.UPDATE_ITEM) &&
                            op.targetLocalItemId === localItemId;
                        if (isTarget || isDependent) {
                            removedOps.push(op);
                        } else if (op.everSubmitted !== false) {
                            submittedPrefix.push(op);
                        } else {
                            unsentRemaining.push(op);
                        }
                    }

                    let baseSeq = existingMeta?.lastAcceptedClientSeq || 0;
                    for (const op of submittedPrefix) {
                        if (Number.isInteger(op.seq) && op.seq > baseSeq) {
                            baseSeq = op.seq;
                        }
                    }

                    for (const op of removedOps) {
                        opsStore.delete(op.opId);
                    }
                    const opsToReinsert = [];
                    for (let i = 0; i < unsentRemaining.length; i++) {
                        const op = unsentRemaining[i];
                        const nextSeqValue = baseSeq + i + 1;
                        if (op.seq !== nextSeqValue) {
                            opsStore.delete(op.opId);
                            opsToReinsert.push(Object.assign({}, op, { seq: nextSeqValue }));
                        }
                    }
                    for (const op of opsToReinsert) {
                        opsStore.put(op);
                    }

                    if (existingMeta) {
                        const nextSeq = baseSeq + unsentRemaining.length + 1;
                        metaStore.put(Object.assign({}, existingMeta, {
                            nextSeq,
                            lastLocalWriteAt: now
                        }));
                    }

                    await transactionDone(tx);
                    return {
                        deleted: true,
                        reason: null,
                        rawText: latestRawText,
                        wasChecked,
                        queuedFollowUp: false
                    };
                }

                // Safe compensating delete_item op for in-flight/submitted/mapped local items
                const seq = allocateNextSeq(sortedOps, existingMeta);
                const deleteOp = createDeleteItemOperation({
                    targetLocalItemId: targetOp ? localItemId : null,
                    targetServerItemId: targetOp ? null : mapping.serverItemId,
                    itemLabel: latestRawText,
                    seq,
                    everSubmitted: false
                });
                opsStore.put(deleteOp);
                if (existingMeta) {
                    metaStore.put(Object.assign({}, existingMeta, {
                        nextSeq: seq + 1,
                        lastLocalWriteAt: now
                    }));
                }

                await transactionDone(tx);
                return {
                    deleted: true,
                    reason: null,
                    rawText: latestRawText,
                    wasChecked,
                    queuedFollowUp: true
                };
            } catch (err) {
                throw toStorageError(err, 'Kunde inte ta bort den lokala varan.');
            }
        }, this._navigator);

        if (result.deleted) {
            this._notifyChange('outbox');
        }
        return result;
    }

    async _enqueueOperation(buildOp) {
        return withOfflineLock(OUTBOX_LOCK_NAME, async () => {
            const db = await this._db.open();
            try {
                const tx = db.transaction(
                    [OFFLINE_STORES.SNAPSHOTS, OFFLINE_STORES.PENDING_OPS, OFFLINE_STORES.SYNC_META],
                    'readwrite'
                );

                const snapshot = await requestToPromise(
                    tx.objectStore(OFFLINE_STORES.SNAPSHOTS).get(SHOPPING_MODULE)
                );
                if (!snapshot || !Array.isArray(snapshot.items)) {
                    tx.abort();
                    throw new Error('Ingen hämtad inköpslista finns på enheten ännu.');
                }

                const existingMeta = await requestToPromise(
                    tx.objectStore(OFFLINE_STORES.SYNC_META).get(SHOPPING_MODULE)
                );
                const existingOps = await requestToPromise(
                    tx.objectStore(OFFLINE_STORES.PENDING_OPS).index('byModule').getAll(SHOPPING_MODULE)
                );

                if (Array.isArray(existingOps) && existingOps.length > 0 && !existingMeta?.clientId) {
                    tx.abort();
                    throw toStorageError(
                        null,
                        'Lokal synkroniseringsinformation saknas. Återställ listan efter att du granskat väntande ändringar.'
                    );
                }

                let seq = Number.isInteger(existingMeta?.nextSeq) && existingMeta.nextSeq >= 1
                    ? existingMeta.nextSeq
                    : 1;

                if (Array.isArray(existingOps)) {
                    for (const existing of existingOps) {
                        if (Number.isInteger(existing?.seq) && existing.seq >= seq) {
                            seq = existing.seq + 1;
                        }
                    }
                }

                const op = buildOp({ seq, snapshot, existingOps });
                const nextMeta = Object.assign({}, existingMeta || {}, {
                    module: SHOPPING_MODULE,
                    clientId: existingMeta?.clientId || createUniqueId('client'),
                    nextSeq: seq + 1,
                    lastAcceptedClientSeq: existingMeta?.lastAcceptedClientSeq || 0,
                    contextGeneration: existingMeta?.contextGeneration || 1,
                    datasetId: existingMeta?.datasetId || snapshot.datasetId,
                    syncEpoch: existingMeta?.syncEpoch || snapshot.syncEpoch,
                    lastLocalWriteAt: op.createdAt,
                    initializedAt: existingMeta?.initializedAt || snapshot.downloadedAt || op.createdAt
                });

                tx.objectStore(OFFLINE_STORES.PENDING_OPS).add(op);
                tx.objectStore(OFFLINE_STORES.SYNC_META).put(nextMeta);

                await transactionDone(tx);
                return { op, meta: nextMeta };
            } catch (err) {
                throw toStorageError(err, 'Kunde inte spara ändringen på den här enheten. Försök igen.');
            }
        }, this._navigator);
    }

    /**
     * Atomically applies a POST /api/v1/shopping-list/sync/operations response.
     * Validates requestContext inside the transaction so delayed responses from
     * obsolete identities/epochs cannot mutate current state.
     */
    async applySyncBatchResponse(sentOps, response, requestContext = null) {
        const now = new Date().toISOString();
        const result = await withOfflineLock(OUTBOX_LOCK_NAME, async () => {
            const db = await this._db.open();
            try {
                const tx = db.transaction(
                    [
                        OFFLINE_STORES.SNAPSHOTS,
                        OFFLINE_STORES.PENDING_OPS,
                        OFFLINE_STORES.SYNC_META,
                        OFFLINE_STORES.ITEM_MAPPINGS,
                        OFFLINE_STORES.CONFLICT_REVIEWS
                    ],
                    'readwrite'
                );

                const currentSnapshot = await requestToPromise(
                    tx.objectStore(OFFLINE_STORES.SNAPSHOTS).get(SHOPPING_MODULE)
                );
                const existingOps = await requestToPromise(
                    tx.objectStore(OFFLINE_STORES.PENDING_OPS).index('byModule').getAll(SHOPPING_MODULE)
                );
                const existingMeta = await requestToPromise(
                    tx.objectStore(OFFLINE_STORES.SYNC_META).get(SHOPPING_MODULE)
                );

                if (requestContext && !matchesRequestContext(requestContext, currentSnapshot, existingMeta)) {
                    await transactionDone(tx);
                    return { applied: false, reason: 'stale_context', newConflicts: [] };
                }

                if (requestContext && response) {
                    if ((response.datasetId && response.datasetId !== requestContext.datasetId) ||
                        (response.syncEpoch && response.syncEpoch !== requestContext.syncEpoch)) {
                        await transactionDone(tx);
                        return { applied: false, reason: 'stale_context', newConflicts: [] };
                    }
                }

                const opsById = new Map();
                for (const op of existingOps || []) {
                    opsById.set(op.opId, op);
                }

                const opsStore = tx.objectStore(OFFLINE_STORES.PENDING_OPS);
                const mapStore = tx.objectStore(OFFLINE_STORES.ITEM_MAPPINGS);
                const conflictStore = tx.objectStore(OFFLINE_STORES.CONFLICT_REVIEWS);

                const newConflicts = [];
                const sentById = new Map((sentOps || []).map((o) => [o.opId, o]));

                for (const res of response?.results || []) {
                    const effectiveOutcome = resolveEffectiveOutcome(res);
                    const matchedOp = opsById.get(res.opId) || sentById.get(res.opId) || null;

                    if (effectiveOutcome === OUTCOMES.APPLIED) {
                        if (opsById.has(res.opId)) {
                            opsStore.delete(res.opId);
                        }
                        if (res.localItemId && Number.isInteger(res.serverItemId)) {
                            mapStore.put({
                                key: `${SHOPPING_MODULE}:${res.localItemId}`,
                                module: SHOPPING_MODULE,
                                localItemId: res.localItemId,
                                serverItemId: res.serverItemId,
                                mergedIntoExisting: Boolean(res.mergedIntoExisting),
                                createdAt: now
                            });
                        }
                    } else if (isTerminalOutcome(effectiveOutcome)) {
                        if (opsById.has(res.opId)) {
                            opsStore.delete(res.opId);
                        }
                        const review = {
                            reviewId: `${SHOPPING_MODULE}:${res.opId}`,
                            module: SHOPPING_MODULE,
                            opId: res.opId,
                            seq: res.seq,
                            type: matchedOp?.type || null,
                            outcome: effectiveOutcome,
                            message: res.message || '',
                            itemLabel: matchedOp?.itemLabel || matchedOp?.rawText || '',
                            rawText: matchedOp?.rawText || null,
                            targetServerItemId: matchedOp?.targetServerItemId ?? null,
                            targetLocalItemId: matchedOp?.targetLocalItemId ?? null,
                            desiredChecked: matchedOp?.desiredChecked ?? null,
                            createdAt: now
                        };
                        conflictStore.put(review);
                        newConflicts.push(review);
                    }
                }

                if (response?.snapshot) {
                    const incoming = normalizeServerSnapshot(response.snapshot, now);
                    if (incoming && canAcceptIncomingSnapshot(currentSnapshot, incoming)) {
                        tx.objectStore(OFFLINE_STORES.SNAPSHOTS).put(incoming);
                    }
                }

                const lastAccepted = Math.max(
                    existingMeta?.lastAcceptedClientSeq || 0,
                    Number(response?.lastAcceptedClientSeq) || 0
                );
                const nextSeq = Math.max(
                    existingMeta?.nextSeq || 1,
                    lastAccepted + 1
                );

                const nextMeta = Object.assign({}, existingMeta || {}, {
                    module: SHOPPING_MODULE,
                    clientId: existingMeta?.clientId || createUniqueId('client'),
                    nextSeq,
                    lastAcceptedClientSeq: lastAccepted,
                    contextGeneration: existingMeta?.contextGeneration || 1,
                    datasetId: response?.datasetId || existingMeta?.datasetId || currentSnapshot?.datasetId,
                    syncEpoch: response?.syncEpoch || existingMeta?.syncEpoch || currentSnapshot?.syncEpoch,
                    lastSyncedAt: now,
                    identityMismatch: null
                });
                tx.objectStore(OFFLINE_STORES.SYNC_META).put(nextMeta);

                await transactionDone(tx);
                return { applied: true, reason: null, newConflicts };
            } catch (err) {
                throw toStorageError(err, 'Kunde inte uppdatera lokalt synktillstånd efter synkronisering.');
            }
        }, this._navigator);

        if (result.applied) {
            this._notifyChange('synced');
        }
        return result;
    }

    async markIdentityMismatch(reason, serverInfo = {}, requestContext = null) {
        const now = new Date().toISOString();
        const marked = await withOfflineLock(OUTBOX_LOCK_NAME, async () => {
            const db = await this._db.open();
            try {
                const tx = db.transaction(
                    [OFFLINE_STORES.SNAPSHOTS, OFFLINE_STORES.SYNC_META],
                    'readwrite'
                );
                const currentSnapshot = await requestToPromise(
                    tx.objectStore(OFFLINE_STORES.SNAPSHOTS).get(SHOPPING_MODULE)
                );
                const existingMeta = await requestToPromise(
                    tx.objectStore(OFFLINE_STORES.SYNC_META).get(SHOPPING_MODULE)
                );

                if (requestContext && !matchesRequestContext(requestContext, currentSnapshot, existingMeta)) {
                    await transactionDone(tx);
                    return false;
                }

                const nextMeta = Object.assign({}, existingMeta || {}, {
                    module: SHOPPING_MODULE,
                    identityMismatch: {
                        reason: reason || 'epoch_mismatch',
                        serverDatasetId: serverInfo.datasetId || null,
                        serverSyncEpoch: serverInfo.syncEpoch || null,
                        detectedAt: now
                    }
                });
                tx.objectStore(OFFLINE_STORES.SYNC_META).put(nextMeta);
                await transactionDone(tx);
                return true;
            } catch (err) {
                throw toStorageError(err, 'Kunde inte spara synkstatus lokalt.');
            }
        }, this._navigator);
        if (marked) {
            this._notifyChange('mismatch');
        }
        return marked;
    }

    async dismissConflictReview(reviewId) {
        const db = await this._db.open();
        try {
            const tx = db.transaction([OFFLINE_STORES.CONFLICT_REVIEWS], 'readwrite');
            tx.objectStore(OFFLINE_STORES.CONFLICT_REVIEWS).delete(reviewId);
            await transactionDone(tx);
            this._notifyChange('conflicts');
        } catch (err) {
            throw toStorageError(err, 'Kunde inte ta bort konfliktmeddelandet.');
        }
    }

    async clearAll() {
        await withOfflineLock(OUTBOX_LOCK_NAME, async () => {
            const db = await this._db.open();
            try {
                const tx = db.transaction(
                    [
                        OFFLINE_STORES.SNAPSHOTS,
                        OFFLINE_STORES.PENDING_OPS,
                        OFFLINE_STORES.SYNC_META,
                        OFFLINE_STORES.ITEM_MAPPINGS,
                        OFFLINE_STORES.CONFLICT_REVIEWS
                    ],
                    'readwrite'
                );
                tx.objectStore(OFFLINE_STORES.SNAPSHOTS).delete(SHOPPING_MODULE);
                tx.objectStore(OFFLINE_STORES.SYNC_META).delete(SHOPPING_MODULE);

                for (const storeName of [
                    OFFLINE_STORES.PENDING_OPS,
                    OFFLINE_STORES.ITEM_MAPPINGS,
                    OFFLINE_STORES.CONFLICT_REVIEWS
                ]) {
                    const records = await requestToPromise(
                        tx.objectStore(storeName).index('byModule').getAll(SHOPPING_MODULE)
                    );
                    const store = tx.objectStore(storeName);
                    for (const rec of records || []) {
                        const key = storeName === OFFLINE_STORES.PENDING_OPS
                            ? rec.opId
                            : (storeName === OFFLINE_STORES.ITEM_MAPPINGS ? rec.key : rec.reviewId);
                        store.delete(key);
                    }
                }
                await transactionDone(tx);
            } catch (err) {
                throw toStorageError(err, 'Kunde inte rensa lokal offline-data.');
            }
        }, this._navigator);
        this._notifyChange('cleared');
    }
}
