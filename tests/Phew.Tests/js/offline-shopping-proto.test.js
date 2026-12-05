'use strict';

const assert = require('assert').strict;
const path = require('path');
const { pathToFileURL } = require('url');

const tests = [];
function test(name, fn) {
    tests.push({ name, fn });
}

async function runAllTests() {
    let passed = 0;
    for (const t of tests) {
        await t.fn();
        passed++;
        console.log('PASS:', t.name);
    }
    console.log(`\nTotal: ${passed} passed, 0 failed`);
}

setImmediate(() => {
    runAllTests().catch((err) => {
        console.error('FAIL:', err);
        process.exit(1);
    });
});

async function loadModules() {
    const modelUrl = pathToFileURL(path.resolve(__dirname, '../../../prototypes/offline-shopping/store-model.js')).href;
    const idbUrl = pathToFileURL(path.resolve(__dirname, '../../../prototypes/offline-shopping/idb-store.js')).href;
    const model = await import(modelUrl);
    const idb = await import(idbUrl);
    return { model, idb };
}

/**
 * Minimal in-memory IndexedDB mock supporting objectStores, unique index 'seq',
 * readwrite/readonly transactions, abort, and simulated failures.
 */
function createInMemoryIndexedDb({ failOnOpen = false, failOnAdd = false } = {}) {
    const databases = new Map();

    function makeRequest(executor) {
        const req = { result: undefined, error: null, onsuccess: null, onerror: null, onupgradeneeded: null, onblocked: null };
        queueMicrotask(() => executor(req));
        return req;
    }

    return {
        open(name, version) {
            return makeRequest((req) => {
                if (failOnOpen) {
                    req.error = new Error('Simulated open failure');
                    req.onerror?.();
                    return;
                }
                let dbEntry = databases.get(name);
                const isNew = !dbEntry;
                if (!dbEntry) {
                    dbEntry = { version, stores: new Map() };
                    databases.set(name, dbEntry);
                }

                const db = {
                    objectStoreNames: {
                        contains: (storeName) => dbEntry.stores.has(storeName)
                    },
                    createObjectStore(storeName, opts = {}) {
                        const storeData = { keyPath: opts.keyPath || null, records: new Map(), indexes: new Map() };
                        dbEntry.stores.set(storeName, storeData);
                        return {
                            createIndex(indexName, keyPath, indexOpts = {}) {
                                storeData.indexes.set(indexName, { keyPath, unique: Boolean(indexOpts.unique) });
                            }
                        };
                    },
                    transaction(storeNames, mode) {
                        const tx = {
                            mode,
                            error: null,
                            oncomplete: null,
                            onerror: null,
                            onabort: null,
                            _aborted: false,
                            _pending: 0,
                            _maybeComplete() {
                                if (!this._aborted && this._pending === 0) {
                                    setTimeout(() => {
                                        if (!this._aborted && this._pending === 0) this.oncomplete?.();
                                    }, 0);
                                }
                            },
                            abort() {
                                this._aborted = true;
                                queueMicrotask(() => this.onabort?.());
                            },
                            objectStore(storeName) {
                                const storeData = dbEntry.stores.get(storeName);
                                if (!storeData) throw new Error(`Unknown store ${storeName}`);
                                const schedule = (fn) => {
                                    tx._pending++;
                                    return makeRequest((opReq) => {
                                        if (tx._aborted) {
                                            tx._pending--;
                                            return;
                                        }
                                        try {
                                            opReq.result = fn();
                                            opReq.onsuccess?.();
                                        } catch (err) {
                                            tx._aborted = true;
                                            tx.error = err;
                                            opReq.error = err;
                                            opReq.onerror?.();
                                            tx.onerror?.();
                                        } finally {
                                            tx._pending--;
                                            tx._maybeComplete();
                                        }
                                    });
                                };
                                return {
                                    get: (key) => schedule(() => {
                                        const val = storeData.records.get(key);
                                        return val ? JSON.parse(JSON.stringify(val)) : undefined;
                                    }),
                                    put: (val, key) => schedule(() => {
                                        const k = storeData.keyPath ? val[storeData.keyPath] : key;
                                        storeData.records.set(k, JSON.parse(JSON.stringify(val)));
                                        return k;
                                    }),
                                    add: (val) => schedule(() => {
                                        if (failOnAdd) {
                                            throw new Error('QuotaExceededError');
                                        }
                                        const k = val[storeData.keyPath];
                                        if (storeData.records.has(k)) throw new Error('ConstraintError');
                                        storeData.records.set(k, JSON.parse(JSON.stringify(val)));
                                        return k;
                                    }),
                                    clear: () => schedule(() => {
                                        storeData.records.clear();
                                    }),
                                    index: (indexName) => {
                                        const idx = storeData.indexes.get(indexName);
                                        if (!idx) throw new Error(`Unknown index ${indexName}`);
                                        return {
                                            getAll: () => schedule(() => {
                                                const all = Array.from(storeData.records.values()).map((v) => JSON.parse(JSON.stringify(v)));
                                                all.sort((a, b) => (a[idx.keyPath] ?? 0) - (b[idx.keyPath] ?? 0));
                                                return all;
                                            })
                                        };
                                    }
                                };
                            }
                        };
                        setTimeout(() => tx._maybeComplete(), 0);
                        return tx;
                    },
                    close() {}
                };

                req.result = db;
                if (isNew) {
                    req.onupgradeneeded?.();
                }
                req.onsuccess?.();
            });
        }
    };
}

test('deriveShoppingListState distinguishes missing snapshot from initialized empty snapshot', async () => {
    const { model } = await loadModules();

    const missing = model.deriveShoppingListState(null, []);
    assert.equal(missing.hasSnapshot, false);
    assert.equal(missing.uncheckedItems.length, 0);
    assert.equal(missing.checkedItems.length, 0);
    assert.equal(missing.pendingCount, 0);

    const emptySnap = model.buildSyntheticSnapshot({ empty: true, now: new Date('2026-12-05T16:00:00.000Z') });
    const emptyDerived = model.deriveShoppingListState(emptySnap, []);
    assert.equal(emptyDerived.hasSnapshot, true);
    assert.equal(emptyDerived.snapshot.isSynthetic, true);
    assert.equal(emptyDerived.uncheckedItems.length, 0);
    assert.equal(emptyDerived.checkedItems.length, 0);
    assert.equal(emptyDerived.pendingCount, 0);
});

test('deriveShoppingListState applies set_checked and add_item ops in seq order', async () => {
    const { model } = await loadModules();
    const snap = model.buildSyntheticSnapshot({ empty: false });
    const op1 = model.createSetCheckedOperation({ targetItemId: 'srv-101', desiredChecked: true, seq: 1 });
    const op2 = model.createAddItemOperation({ rawText: '  2   st   avokado  ', seq: 2, localItemId: 'local-avo' });
    const op3 = model.createSetCheckedOperation({ targetItemId: 'local-avo', desiredChecked: true, seq: 3 });
    const op4 = model.createSetCheckedOperation({ targetItemId: 'srv-106', desiredChecked: false, seq: 4 });

    // Pass out of order to verify seq sorting
    const derived = model.deriveShoppingListState(snap, [op3, op1, op4, op2]);
    assert.equal(derived.pendingCount, 4);
    assert.equal(derived.uncheckedItems.some((i) => i.id === 'srv-106'), true);
    assert.equal(derived.uncheckedItems.some((i) => i.id === 'srv-101'), false);

    const added = derived.checkedItems.find((i) => i.id === 'local-avo');
    assert.ok(added);
    assert.equal(added.displayText, '2 st avokado');
    assert.equal(added.isLocalOnly, true);
    assert.equal(added.isChecked, true);
});

test('formatPendingCountText formats Swedish singular, plural, and zero counts', async () => {
    const { model } = await loadModules();
    assert.equal(model.formatPendingCountText(0), 'Inga väntande ändringar');
    assert.equal(model.formatPendingCountText(1), '1 ändring väntar på synkronisering');
    assert.equal(model.formatPendingCountText(3), '3 ändringar väntar på synkronisering');
});

test('OfflineShoppingIdbStore persists snapshot, pendingOps, and meta separately across reads', async () => {
    const { model, idb } = await loadModules();
    const fakeIdb = createInMemoryIndexedDb();
    const store = new idb.OfflineShoppingIdbStore(fakeIdb, 'test-db');

    const initial = await store.readState();
    assert.equal(initial.snapshot, null);
    assert.deepEqual(initial.pendingOps, []);

    const snap = model.buildSyntheticSnapshot({ empty: false });
    await store.saveSnapshot(snap);

    const r1 = await store.enqueueSetChecked('srv-101', true);
    const r2 = await store.enqueueAddItem('1 kg bananer');
    assert.equal(r1.op.seq, 1);
    assert.equal(r2.op.seq, 2);
    assert.equal(r2.meta.nextSeq, 3);

    // Re-open with a new store instance against the same IndexedDB backend
    const store2 = new idb.OfflineShoppingIdbStore(fakeIdb, 'test-db');
    const state = await store2.readState();
    assert.equal(state.snapshot.snapshotId, snap.snapshotId);
    assert.equal(state.pendingOps.length, 2);
    assert.equal(state.meta.nextSeq, 3);

    const derived = model.deriveShoppingListState(state.snapshot, state.pendingOps);
    assert.equal(derived.pendingCount, 2);
    assert.equal(derived.uncheckedItems.some((i) => i.displayText === '1 kg bananer'), true);

    await store2.clearAll();
    const cleared = await store2.readState();
    assert.equal(cleared.snapshot, null);
    assert.equal(cleared.pendingOps.length, 0);
});

test('OfflineShoppingIdbStore surfaces Swedish STORAGE_ERROR on missing IndexedDB, open failure, and write failure', async () => {
    const { model, idb } = await loadModules();

    const noIdbStore = new idb.OfflineShoppingIdbStore(null, 'test-db');
    await assert.rejects(() => noIdbStore.readState(), (err) => err.code === 'STORAGE_ERROR');

    const failOpenStore = new idb.OfflineShoppingIdbStore(createInMemoryIndexedDb({ failOnOpen: true }), 'test-db');
    await assert.rejects(() => failOpenStore.readState(), (err) => err.code === 'STORAGE_ERROR');

    const failWriteStore = new idb.OfflineShoppingIdbStore(createInMemoryIndexedDb({ failOnAdd: true }), 'test-db');
    await failWriteStore.saveSnapshot(model.buildSyntheticSnapshot({ empty: true }));
    await assert.rejects(
        () => failWriteStore.enqueueAddItem('Mjölk'),
        (err) => err.code === 'STORAGE_ERROR' && err.message.includes('Kunde inte spara ändringen')
    );

    // Verify failed write did not leave partial op or advance nextSeq
    const afterFail = await failWriteStore.readState();
    assert.equal(afterFail.pendingOps.length, 0);
    assert.equal(afterFail.meta.nextSeq, 1);
});
