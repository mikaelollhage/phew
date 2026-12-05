/**
 * Isolated IndexedDB persistence layer for OFFLINE-1B prototype.
 *
 * Object stores (strictly separated):
 * - snapshot: key 'current' -> last authoritative snapshot
 * - pendingOps: keyPath 'opId', index 'seq' -> queued local operations
 * - meta: key 'state' -> operation ordering metadata (nextSeq, clientId, lastLocalWriteAt)
 */

import {
    createAddItemOperation,
    createSetCheckedOperation,
    createUniqueId
} from './store-model.js';

export const DB_NAME = 'phew_offline_shopping_proto_v1';
export const DB_VERSION = 1;

const STORE_SNAPSHOT = 'snapshot';
const STORE_PENDING_OPS = 'pendingOps';
const STORE_META = 'meta';

const SNAPSHOT_KEY = 'current';
const META_KEY = 'state';

function requestToPromise(request) {
    return new Promise((resolve, reject) => {
        request.onsuccess = () => resolve(request.result);
        request.onerror = () => reject(request.error || new Error('IndexedDB request failed'));
    });
}

function transactionDone(tx) {
    return new Promise((resolve, reject) => {
        tx.oncomplete = () => resolve();
        tx.onerror = () => reject(tx.error || new Error('IndexedDB transaction failed'));
        tx.onabort = () => reject(tx.error || new Error('IndexedDB transaction aborted'));
    });
}

function toStorageError(err, fallbackMessage) {
    const wrapped = new Error(fallbackMessage);
    wrapped.code = 'STORAGE_ERROR';
    wrapped.cause = err;
    return wrapped;
}

export class OfflineShoppingIdbStore {
    constructor(indexedDbFactory = globalThis.indexedDB, dbName = DB_NAME) {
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
                req = this._indexedDb.open(this._dbName, DB_VERSION);
            } catch (err) {
                this._dbPromise = null;
                reject(toStorageError(err, 'Kunde inte öppna lokal lagring på enheten.'));
                return;
            }

            req.onupgradeneeded = () => {
                const db = req.result;
                if (!db.objectStoreNames.contains(STORE_SNAPSHOT)) {
                    db.createObjectStore(STORE_SNAPSHOT);
                }
                if (!db.objectStoreNames.contains(STORE_PENDING_OPS)) {
                    const opsStore = db.createObjectStore(STORE_PENDING_OPS, { keyPath: 'opId' });
                    opsStore.createIndex('seq', 'seq', { unique: true });
                }
                if (!db.objectStoreNames.contains(STORE_META)) {
                    db.createObjectStore(STORE_META);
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

    async readState() {
        const db = await this.open();
        try {
            const tx = db.transaction([STORE_SNAPSHOT, STORE_PENDING_OPS, STORE_META], 'readonly');
            const snapshotReq = tx.objectStore(STORE_SNAPSHOT).get(SNAPSHOT_KEY);
            const opsReq = tx.objectStore(STORE_PENDING_OPS).index('seq').getAll();
            const metaReq = tx.objectStore(STORE_META).get(META_KEY);

            const [snapshot, pendingOps, meta] = await Promise.all([
                requestToPromise(snapshotReq),
                requestToPromise(opsReq),
                requestToPromise(metaReq),
                transactionDone(tx)
            ]);

            return {
                snapshot: snapshot || null,
                pendingOps: Array.isArray(pendingOps) ? pendingOps : [],
                meta: meta || { nextSeq: 1, clientId: null, lastLocalWriteAt: null }
            };
        } catch (err) {
            throw toStorageError(err, 'Kunde inte läsa den sparade inköpslistan från enheten.');
        }
    }

    /**
     * Atomically replaces the stored snapshot and clears pending operations
     * (used only for explicit synthetic snapshot initialization in the prototype).
     */
    async saveSnapshot(snapshot) {
        const db = await this.open();
        try {
            const tx = db.transaction([STORE_SNAPSHOT, STORE_PENDING_OPS, STORE_META], 'readwrite');
            const existingMeta = await requestToPromise(tx.objectStore(STORE_META).get(META_KEY));
            const nextMeta = {
                clientId: existingMeta?.clientId || createUniqueId('client'),
                nextSeq: 1,
                lastLocalWriteAt: null,
                initializedAt: new Date().toISOString()
            };

            tx.objectStore(STORE_SNAPSHOT).put(snapshot, SNAPSHOT_KEY);
            tx.objectStore(STORE_PENDING_OPS).clear();
            tx.objectStore(STORE_META).put(nextMeta, META_KEY);

            await transactionDone(tx);
            return { snapshot, pendingOps: [], meta: nextMeta };
        } catch (err) {
            throw toStorageError(err, 'Kunde inte spara inköpslistan lokalt på enheten.');
        }
    }

    /**
     * Atomically appends a desired-state completion operation and advances meta.nextSeq.
     */
    async enqueueSetChecked(targetItemId, desiredChecked) {
        return this._enqueueOperation((seq) =>
            createSetCheckedOperation({ targetItemId, desiredChecked, seq })
        );
    }

    /**
     * Atomically appends a raw-text add operation and advances meta.nextSeq.
     */
    async enqueueAddItem(rawText) {
        return this._enqueueOperation((seq) =>
            createAddItemOperation({ rawText, seq })
        );
    }

    async _enqueueOperation(buildOp) {
        const db = await this.open();
        try {
            const tx = db.transaction([STORE_SNAPSHOT, STORE_PENDING_OPS, STORE_META], 'readwrite');
            const snapshot = await requestToPromise(tx.objectStore(STORE_SNAPSHOT).get(SNAPSHOT_KEY));
            if (!snapshot) {
                tx.abort();
                throw new Error('Ingen hämtad inköpslista finns på enheten ännu.');
            }

            const existingMeta = await requestToPromise(tx.objectStore(STORE_META).get(META_KEY));
            const seq = Number.isInteger(existingMeta?.nextSeq) && existingMeta.nextSeq >= 1
                ? existingMeta.nextSeq
                : 1;

            const op = buildOp(seq);
            const nextMeta = {
                clientId: existingMeta?.clientId || createUniqueId('client'),
                nextSeq: seq + 1,
                lastLocalWriteAt: op.createdAt,
                initializedAt: existingMeta?.initializedAt || snapshot.downloadedAt || op.createdAt
            };

            tx.objectStore(STORE_PENDING_OPS).add(op);
            tx.objectStore(STORE_META).put(nextMeta, META_KEY);

            await transactionDone(tx);
            return { op, meta: nextMeta };
        } catch (err) {
            if (err?.code === 'STORAGE_ERROR') {
                throw err;
            }
            throw toStorageError(err, 'Kunde inte spara ändringen på den här enheten. Försök igen.');
        }
    }

    /**
     * Clears all prototype data (snapshot, pendingOps, meta) to return to the
     * "never received a snapshot" state.
     */
    async clearAll() {
        const db = await this.open();
        try {
            const tx = db.transaction([STORE_SNAPSHOT, STORE_PENDING_OPS, STORE_META], 'readwrite');
            tx.objectStore(STORE_SNAPSHOT).clear();
            tx.objectStore(STORE_PENDING_OPS).clear();
            tx.objectStore(STORE_META).clear();
            await transactionDone(tx);
        } catch (err) {
            throw toStorageError(err, 'Kunde inte rensa lokal prototypdata.');
        }
    }

    close() {
        if (this._dbPromise) {
            this._dbPromise.then((db) => db.close()).catch(() => {});
            this._dbPromise = null;
        }
    }
}
