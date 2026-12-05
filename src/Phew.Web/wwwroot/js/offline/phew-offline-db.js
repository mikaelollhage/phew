/**
 * Shared IndexedDB foundation for PHEW! offline modules (v1).
 *
 * Strictly separates module snapshots, pending outbox operations,
 * synchronization metadata, local-to-server item mappings, and conflict reviews.
 * Future modules (Calendar, Todo, Recipes) can store their own module-scoped
 * records in these stores without modifying the shopping implementation.
 */

export const PHEW_OFFLINE_DB_NAME = 'phew_offline_v1';
export const PHEW_OFFLINE_DB_VERSION = 1;

export const OFFLINE_STORES = Object.freeze({
    SNAPSHOTS: 'snapshots',
    PENDING_OPS: 'pendingOps',
    SYNC_META: 'syncMeta',
    ITEM_MAPPINGS: 'itemMappings',
    CONFLICT_REVIEWS: 'conflictReviews'
});

export function requestToPromise(request) {
    return new Promise((resolve, reject) => {
        request.onsuccess = () => resolve(request.result);
        request.onerror = () => reject(request.error || new Error('IndexedDB request failed'));
    });
}

export function transactionDone(tx) {
    return new Promise((resolve, reject) => {
        tx.oncomplete = () => resolve();
        tx.onerror = () => reject(tx.error || new Error('IndexedDB transaction failed'));
        tx.onabort = () => reject(tx.error || new Error('IndexedDB transaction aborted'));
    });
}

export function toStorageError(err, fallbackMessage) {
    if (err && err.code === 'STORAGE_ERROR') {
        return err;
    }
    const wrapped = new Error(fallbackMessage);
    wrapped.code = 'STORAGE_ERROR';
    wrapped.cause = err || null;
    return wrapped;
}

/**
 * Coordinates cross-tab async work using Web Locks API when available,
 * falling back to an in-process queue per lock name.
 */
const inProcessLocks = new Map();

export async function withOfflineLock(lockName, fn, navigatorObj = typeof navigator !== 'undefined' ? navigator : null) {
    if (navigatorObj && navigatorObj.locks && typeof navigatorObj.locks.request === 'function') {
        return navigatorObj.locks.request(lockName, () => fn());
    }

    const previous = inProcessLocks.get(lockName) || Promise.resolve();
    let release;
    const current = new Promise((resolve) => {
        release = resolve;
    });
    const chain = previous.then(() => current);
    inProcessLocks.set(lockName, chain);

    await previous;
    try {
        return await fn();
    } finally {
        release();
        if (inProcessLocks.get(lockName) === chain) {
            inProcessLocks.delete(lockName);
        }
    }
}

export function createOfflineBroadcastChannel(channelName = 'phew_offline_sync_v1') {
    if (typeof BroadcastChannel !== 'function') {
        return null;
    }
    try {
        return new BroadcastChannel(channelName);
    } catch (_) {
        return null;
    }
}

export class PhewOfflineDatabase {
    constructor(indexedDbFactory = typeof indexedDB !== 'undefined' ? indexedDB : null, dbName = PHEW_OFFLINE_DB_NAME) {
        this._indexedDb = indexedDbFactory;
        this._dbName = dbName;
        this._dbPromise = null;
    }

    async open() {
        if (!this._indexedDb) {
            throw toStorageError(null, 'Den här webbläsaren saknar stöd för lokal lagring (IndexedDB).');
        }
        if (this._dbPromise) {
            return this._dbPromise;
        }

        this._dbPromise = new Promise((resolve, reject) => {
            let req;
            try {
                req = this._indexedDb.open(this._dbName, PHEW_OFFLINE_DB_VERSION);
            } catch (err) {
                this._dbPromise = null;
                reject(toStorageError(err, 'Kunde inte öppna lokal lagring på enheten.'));
                return;
            }

            req.onupgradeneeded = () => {
                const db = req.result;

                if (!db.objectStoreNames.contains(OFFLINE_STORES.SNAPSHOTS)) {
                    db.createObjectStore(OFFLINE_STORES.SNAPSHOTS, { keyPath: 'module' });
                }

                if (!db.objectStoreNames.contains(OFFLINE_STORES.PENDING_OPS)) {
                    const opsStore = db.createObjectStore(OFFLINE_STORES.PENDING_OPS, { keyPath: 'opId' });
                    opsStore.createIndex('byModule', 'module', { unique: false });
                    opsStore.createIndex('byModuleSeq', ['module', 'seq'], { unique: true });
                }

                if (!db.objectStoreNames.contains(OFFLINE_STORES.SYNC_META)) {
                    db.createObjectStore(OFFLINE_STORES.SYNC_META, { keyPath: 'module' });
                }

                if (!db.objectStoreNames.contains(OFFLINE_STORES.ITEM_MAPPINGS)) {
                    const mapStore = db.createObjectStore(OFFLINE_STORES.ITEM_MAPPINGS, { keyPath: 'key' });
                    mapStore.createIndex('byModule', 'module', { unique: false });
                }

                if (!db.objectStoreNames.contains(OFFLINE_STORES.CONFLICT_REVIEWS)) {
                    const conflictStore = db.createObjectStore(OFFLINE_STORES.CONFLICT_REVIEWS, { keyPath: 'reviewId' });
                    conflictStore.createIndex('byModule', 'module', { unique: false });
                }
            };

            req.onsuccess = () => {
                const db = req.result;
                db.onversionchange = () => {
                    db.close();
                    this._dbPromise = null;
                };
                resolve(db);
            };

            req.onerror = () => {
                this._dbPromise = null;
                reject(toStorageError(req.error, 'Kunde inte öppna lokal lagring på enheten.'));
            };

            req.onblocked = () => {
                this._dbPromise = null;
                reject(toStorageError(null, 'Lokal lagring är blockerad av en annan flik.'));
            };
        });

        return this._dbPromise;
    }

    async readModuleState(moduleName) {
        const db = await this.open();
        try {
            const storeNames = [
                OFFLINE_STORES.SNAPSHOTS,
                OFFLINE_STORES.PENDING_OPS,
                OFFLINE_STORES.SYNC_META,
                OFFLINE_STORES.ITEM_MAPPINGS,
                OFFLINE_STORES.CONFLICT_REVIEWS
            ];
            const tx = db.transaction(storeNames, 'readonly');

            const snapshotReq = tx.objectStore(OFFLINE_STORES.SNAPSHOTS).get(moduleName);
            const opsReq = tx.objectStore(OFFLINE_STORES.PENDING_OPS).index('byModule').getAll(moduleName);
            const metaReq = tx.objectStore(OFFLINE_STORES.SYNC_META).get(moduleName);
            const mappingsReq = tx.objectStore(OFFLINE_STORES.ITEM_MAPPINGS).index('byModule').getAll(moduleName);
            const conflictsReq = tx.objectStore(OFFLINE_STORES.CONFLICT_REVIEWS).index('byModule').getAll(moduleName);

            const [snapshot, pendingOps, meta, mappings, conflicts] = await Promise.all([
                requestToPromise(snapshotReq),
                requestToPromise(opsReq),
                requestToPromise(metaReq),
                requestToPromise(mappingsReq),
                requestToPromise(conflictsReq),
                transactionDone(tx)
            ]);

            const sortedOps = Array.isArray(pendingOps)
                ? pendingOps.slice().sort((a, b) => (a.seq || 0) - (b.seq || 0))
                : [];

            const sortedConflicts = Array.isArray(conflicts)
                ? conflicts.slice().sort((a, b) => (a.seq || 0) - (b.seq || 0))
                : [];

            return {
                snapshot: snapshot || null,
                pendingOps: sortedOps,
                meta: meta || {
                    module: moduleName,
                    clientId: null,
                    nextSeq: 1,
                    lastAcceptedClientSeq: 0,
                    datasetId: null,
                    syncEpoch: null,
                    lastSyncedAt: null,
                    lastLocalWriteAt: null,
                    initializedAt: null
                },
                mappings: Array.isArray(mappings) ? mappings : [],
                conflicts: sortedConflicts
            };
        } catch (err) {
            throw toStorageError(err, 'Kunde inte läsa lokal offline-data från enheten.');
        }
    }

    close() {
        if (this._dbPromise) {
            this._dbPromise.then((db) => db.close()).catch(() => {});
            this._dbPromise = null;
        }
    }
}
