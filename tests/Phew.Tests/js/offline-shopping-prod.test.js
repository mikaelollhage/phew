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
    const dbUrl = pathToFileURL(path.resolve(__dirname, '../../../src/Phew.Web/wwwroot/js/offline/phew-offline-db.js')).href;
    const modelUrl = pathToFileURL(path.resolve(__dirname, '../../../src/Phew.Web/wwwroot/js/offline/shopping-sync-model.js')).href;
    const storeUrl = pathToFileURL(path.resolve(__dirname, '../../../src/Phew.Web/wwwroot/js/offline/shopping-offline-store.js')).href;
    const engineUrl = pathToFileURL(path.resolve(__dirname, '../../../src/Phew.Web/wwwroot/js/offline/shopping-sync-engine.js')).href;
    const reconnectUrl = path.resolve(__dirname, '../../../src/Phew.Web/wwwroot/js/reconnect-handler.js');

    const dbMod = await import(dbUrl);
    const modelMod = await import(modelUrl);
    const storeMod = await import(storeUrl);
    const engineMod = await import(engineUrl);
    const reconnectMod = require(reconnectUrl);

    return { dbMod, modelMod, storeMod, engineMod, reconnectMod };
}

function getByKeyPath(record, keyPath) {
    if (Array.isArray(keyPath)) {
        return JSON.stringify(keyPath.map((k) => record[k]));
    }
    return record[keyPath];
}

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
                    req.onerror && req.onerror();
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
                                        if (!this._aborted && this._pending === 0) {
                                            this.oncomplete && this.oncomplete();
                                        }
                                    }, 0);
                                }
                            },
                            abort() {
                                this._aborted = true;
                                queueMicrotask(() => this.onabort && this.onabort());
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
                                            opReq.onsuccess && opReq.onsuccess();
                                        } catch (err) {
                                            tx._aborted = true;
                                            tx.error = err;
                                            opReq.error = err;
                                            opReq.onerror && opReq.onerror();
                                            tx.onerror && tx.onerror();
                                        } finally {
                                            tx._pending--;
                                            tx._maybeComplete();
                                        }
                                    });
                                };

                                return {
                                    get(key) {
                                        return schedule(() => storeData.records.get(key));
                                    },
                                    put(value) {
                                        return schedule(() => {
                                            const k = storeData.keyPath ? value[storeData.keyPath] : undefined;
                                            storeData.records.set(k, JSON.parse(JSON.stringify(value)));
                                            return k;
                                        });
                                    },
                                    add(value) {
                                        return schedule(() => {
                                            if (failOnAdd) throw new Error('Simulated QuotaExceededError');
                                            const k = value[storeData.keyPath];
                                            if (storeData.records.has(k)) throw new Error('Duplicate primary key');
                                            for (const idx of storeData.indexes.values()) {
                                                if (idx.unique) {
                                                    const newIdxKey = getByKeyPath(value, idx.keyPath);
                                                    for (const existing of storeData.records.values()) {
                                                        if (getByKeyPath(existing, idx.keyPath) === newIdxKey) {
                                                            throw new Error('Duplicate unique index key');
                                                        }
                                                    }
                                                }
                                            }
                                            storeData.records.set(k, JSON.parse(JSON.stringify(value)));
                                            return k;
                                        });
                                    },
                                    delete(key) {
                                        return schedule(() => storeData.records.delete(key));
                                    },
                                    index(indexName) {
                                        const idx = storeData.indexes.get(indexName);
                                        if (!idx) throw new Error(`Unknown index ${indexName}`);
                                        return {
                                            getAll(filterVal) {
                                                return schedule(() => {
                                                    const all = Array.from(storeData.records.values());
                                                    if (filterVal === undefined) return all;
                                                    return all.filter((r) => r[idx.keyPath] === filterVal);
                                                });
                                            }
                                        };
                                    }
                                };
                            }
                        };
                        return tx;
                    },
                    close() {}
                };

                req.result = db;
                if (isNew && req.onupgradeneeded) {
                    req.onupgradeneeded();
                }
                req.onsuccess && req.onsuccess();
            });
        }
    };
}

function makeSnapshot(overrides = {}) {
    return Object.assign({
        contractVersion: 1,
        datasetId: 'ds-1',
        syncEpoch: 'ep-1',
        serverRevision: 10,
        generatedAtUtc: '2026-12-05T10:00:00Z',
        items: [
            { id: 101, displayText: '1,5 l mellanmjölk', name: 'mellanmjölk', quantity: 1.5, quantityMax: null, unit: 'l', isChecked: false, sortOrder: 1 },
            { id: 102, displayText: '1 pkt smör', name: 'smör', quantity: 1, quantityMax: null, unit: 'pkt', isChecked: true, sortOrder: 2 }
        ]
    }, overrides);
}

test('deriveShoppingListState distinguishes missing snapshot from valid empty snapshot', async () => {
    const { modelMod } = await loadModules();
    const missing = modelMod.deriveShoppingListState(null, []);
    assert.equal(missing.hasSnapshot, false);

    const empty = modelMod.deriveShoppingListState(makeSnapshot({ items: [] }), []);
    assert.equal(empty.hasSnapshot, true);
    assert.equal(empty.uncheckedItems.length, 0);
    assert.equal(empty.checkedItems.length, 0);
});

test('enqueueSetChecked includes ExpectedState for server items and rejects missing snapshot', async () => {
    const { dbMod, storeMod } = await loadModules();
    const db = new dbMod.PhewOfflineDatabase(createInMemoryIndexedDb());
    const store = new storeMod.ShoppingOfflineStore(db, { navigatorObj: null, broadcastChannel: null });

    await assert.rejects(
        () => store.enqueueSetChecked({ key: 'srv:101', desiredChecked: true }),
        (err) => err.code === 'STORAGE_ERROR'
    );

    await store.saveServerSnapshot(makeSnapshot());
    const { op } = await store.enqueueSetChecked({ key: 'srv:101', desiredChecked: true });
    assert.equal(op.targetServerItemId, 101);
    assert.equal(op.desiredChecked, true);
    assert.deepEqual(op.expectedState, { quantity: 1.5, quantityMax: null, unit: 'l', name: 'mellanmjölk' });
});

test('lost response retry sends same opId and handles duplicate with OriginalOutcome', async () => {
    const { dbMod, storeMod, engineMod } = await loadModules();
    const db = new dbMod.PhewOfflineDatabase(createInMemoryIndexedDb());
    const store = new storeMod.ShoppingOfflineStore(db, { navigatorObj: null, broadcastChannel: null });
    await store.saveServerSnapshot(makeSnapshot());

    const { op } = await store.enqueueAddItem('2 st avokado');
    let attempts = 0;
    const seenOpIds = [];

    const fetchFn = async (url, opts) => {
        attempts++;
        const body = JSON.parse(opts.body);
        seenOpIds.push(body.operations[0].opId);
        if (attempts === 1) {
            throw new Error('Network connection lost after server commit');
        }
        return {
            ok: true,
            status: 200,
            json: async () => ({
                contractVersion: 1,
                status: 'ok',
                datasetId: 'ds-1',
                syncEpoch: 'ep-1',
                serverRevision: 11,
                lastAcceptedClientSeq: op.seq,
                results: [{
                    opId: op.opId,
                    seq: op.seq,
                    outcome: 'duplicate',
                    originalOutcome: 'applied',
                    localItemId: op.localItemId,
                    serverItemId: 205
                }],
                snapshot: makeSnapshot({
                    serverRevision: 11,
                    items: [
                        ...makeSnapshot().items,
                        { id: 205, displayText: '2 st avokado', name: 'avokado', quantity: 2, unit: 'st', isChecked: false, sortOrder: 3 }
                    ]
                })
            })
        };
    };

    const engine = new engineMod.ShoppingSyncEngine(store, { fetchFn, navigatorObj: null, documentObj: null });
    const first = await engine.syncNow();
    assert.equal(first.status, 'unreachable');

    let state = await store.readState();
    assert.equal(state.pendingOps.length, 1);

    const second = await engine.syncNow();
    assert.equal(second.status, 'synced');
    assert.equal(seenOpIds[0], seenOpIds[1]);

    state = await store.readState();
    assert.equal(state.pendingOps.length, 0);
    assert.equal(state.mappings.length, 1);
    assert.equal(state.mappings[0].serverItemId, 205);
});

test('in-flight new operations are preserved and synced in subsequent batch', async () => {
    const { dbMod, storeMod, engineMod } = await loadModules();
    const db = new dbMod.PhewOfflineDatabase(createInMemoryIndexedDb());
    const store = new storeMod.ShoppingOfflineStore(db, { navigatorObj: null, broadcastChannel: null });
    await store.saveServerSnapshot(makeSnapshot());

    const first = await store.enqueueAddItem('Mjöl');
    let secondOp = null;
    let callCount = 0;

    const fetchFn = async (url, opts) => {
        callCount++;
        const body = JSON.parse(opts.body);
        if (callCount === 1) {
            // Simulate user adding another item while batch 1 is in flight!
            const added = await store.enqueueAddItem('Ägg');
            secondOp = added.op;
            return {
                ok: true,
                status: 200,
                json: async () => ({
                    status: 'ok',
                    datasetId: 'ds-1',
                    syncEpoch: 'ep-1',
                    serverRevision: 11,
                    lastAcceptedClientSeq: first.op.seq,
                    results: [{
                        opId: first.op.opId,
                        seq: first.op.seq,
                        outcome: 'applied',
                        localItemId: first.op.localItemId,
                        serverItemId: 206
                    }],
                    snapshot: makeSnapshot({ serverRevision: 11 })
                })
            };
        }
        return {
            ok: true,
            status: 200,
            json: async () => ({
                status: 'ok',
                datasetId: 'ds-1',
                syncEpoch: 'ep-1',
                serverRevision: 12,
                lastAcceptedClientSeq: secondOp.seq,
                results: [{
                    opId: secondOp.opId,
                    seq: secondOp.seq,
                    outcome: 'applied',
                    localItemId: secondOp.localItemId,
                    serverItemId: 207
                }],
                snapshot: makeSnapshot({ serverRevision: 12 })
            })
        };
    };

    const engine = new engineMod.ShoppingSyncEngine(store, { fetchFn, navigatorObj: null, documentObj: null });
    const res = await engine.syncNow();
    assert.equal(res.status, 'synced');
    assert.equal(callCount, 2);

    const state = await store.readState();
    assert.equal(state.pendingOps.length, 0);
    assert.equal(state.snapshot.serverRevision, 12);
});

test('older snapshot response cannot overwrite newer accepted snapshot', async () => {
    const { dbMod, storeMod } = await loadModules();
    const db = new dbMod.PhewOfflineDatabase(createInMemoryIndexedDb());
    const store = new storeMod.ShoppingOfflineStore(db, { navigatorObj: null, broadcastChannel: null });

    await store.saveServerSnapshot(makeSnapshot({ serverRevision: 20 }));
    const staleRes = await store.saveServerSnapshot(makeSnapshot({ serverRevision: 15, items: [] }));
    assert.equal(staleRes.accepted, false);
    assert.equal(staleRes.reason, 'stale_revision');

    const state = await store.readState();
    assert.equal(state.snapshot.serverRevision, 20);
    assert.equal(state.snapshot.items.length, 2);
});

test('terminal conflicts consume seq and move to conflictReviews without blocking later ops', async () => {
    const { dbMod, storeMod, engineMod } = await loadModules();
    const db = new dbMod.PhewOfflineDatabase(createInMemoryIndexedDb());
    const store = new storeMod.ShoppingOfflineStore(db, { navigatorObj: null, broadcastChannel: null });
    await store.saveServerSnapshot(makeSnapshot());

    const op1 = await store.enqueueSetChecked({ key: 'srv:101', desiredChecked: true });
    const op2 = await store.enqueueAddItem('Kaffe');

    const fetchFn = async () => ({
        ok: true,
        status: 200,
        json: async () => ({
            status: 'ok',
            datasetId: 'ds-1',
            syncEpoch: 'ep-1',
            serverRevision: 15,
            lastAcceptedClientSeq: op2.op.seq,
            results: [
                { opId: op1.op.opId, seq: op1.op.seq, outcome: 'conflict_quantity_changed', message: 'Quantity changed' },
                { opId: op2.op.opId, seq: op2.op.seq, outcome: 'applied', localItemId: op2.op.localItemId, serverItemId: 301 }
            ],
            snapshot: makeSnapshot({ serverRevision: 15 })
        })
    });

    const engine = new engineMod.ShoppingSyncEngine(store, { fetchFn, navigatorObj: null, documentObj: null });
    const res = await engine.syncNow();
    assert.equal(res.status, 'synced');
    assert.equal(res.conflicts.length, 1);

    const state = await store.readState();
    assert.equal(state.pendingOps.length, 0);
    assert.equal(state.conflicts.length, 1);
    assert.equal(state.conflicts[0].outcome, 'conflict_quantity_changed');
    assert.equal(state.meta.lastAcceptedClientSeq, op2.op.seq);
});

test('HTTP 409 identity_mismatch preserves pending ops until explicit reset', async () => {
    const { dbMod, storeMod, engineMod } = await loadModules();
    const db = new dbMod.PhewOfflineDatabase(createInMemoryIndexedDb());
    const store = new storeMod.ShoppingOfflineStore(db, { navigatorObj: null, broadcastChannel: null });
    await store.saveServerSnapshot(makeSnapshot());
    await store.enqueueAddItem('Bröd');

    const fetchFn = async (url, opts) => {
        if (opts.method === 'POST') {
            return {
                ok: false,
                status: 409,
                json: async () => ({
                    status: 'identity_mismatch',
                    mismatchReason: 'epoch_mismatch',
                    datasetId: 'ds-1',
                    syncEpoch: 'ep-restored'
                })
            };
        }
        return {
            ok: true,
            status: 200,
            json: async () => makeSnapshot({ syncEpoch: 'ep-restored', serverRevision: 1 })
        };
    };

    const engine = new engineMod.ShoppingSyncEngine(store, { fetchFn, navigatorObj: null, documentObj: null });
    const res = await engine.syncNow();
    assert.equal(res.status, 'identity_mismatch');
    assert.equal(res.reason, 'epoch_mismatch');

    let state = await store.readState();
    assert.equal(state.pendingOps.length, 1);
    assert.equal(state.meta.identityMismatch.reason, 'epoch_mismatch');

    await engine.refreshSnapshot({ allowIdentityReset: true });
    state = await store.readState();
    assert.equal(state.pendingOps.length, 0);
    assert.equal(state.snapshot.syncEpoch, 'ep-restored');
    assert.equal(state.meta.identityMismatch, null);
});

test('concurrent enqueue calls allocate strictly monotonic unique seq numbers', async () => {
    const { dbMod, storeMod } = await loadModules();
    const db = new dbMod.PhewOfflineDatabase(createInMemoryIndexedDb());
    const store = new storeMod.ShoppingOfflineStore(db, { navigatorObj: null, broadcastChannel: null });
    await store.saveServerSnapshot(makeSnapshot());

    const results = await Promise.all([
        store.enqueueAddItem('Vara 1'),
        store.enqueueAddItem('Vara 2'),
        store.enqueueAddItem('Vara 3')
    ]);

    const seqs = results.map((r) => r.op.seq).sort((a, b) => a - b);
    assert.deepEqual(seqs, [1, 2, 3]);
});

test('IndexedDB write failure surfaces STORAGE_ERROR without silent loss', async () => {
    const { dbMod, storeMod } = await loadModules();
    const db = new dbMod.PhewOfflineDatabase(createInMemoryIndexedDb({ failOnAdd: true }));
    const store = new storeMod.ShoppingOfflineStore(db, { navigatorObj: null, broadcastChannel: null });
    await store.saveServerSnapshot(makeSnapshot());

    await assert.rejects(
        () => store.enqueueAddItem('Ost'),
        (err) => err.code === 'STORAGE_ERROR'
    );
});

test('reconnect-handler reveals Fortsätt handla offline button when snapshot exists', async () => {
    const { reconnectMod } = await loadModules();
    const listeners = new Map();
    const offlineBtn = {
        hidden: true,
        addEventListener: (ev, fn) => listeners.set('btn:' + ev, fn),
        removeEventListener: () => {}
    };
    const modal = {
        attributes: {},
        setAttribute(k, v) { this.attributes[k] = v; },
        addEventListener: (ev, fn) => listeners.set('modal:' + ev, fn),
        removeEventListener: () => {},
        querySelector: () => null,
        querySelectorAll: (sel) => sel === '[data-reconnect-action="offline-shopping"]' ? [offlineBtn] : []
    };

    let navigated = false;
    const ctrl = reconnectMod.createReconnectController({
        documentObj: {
            visibilityState: 'visible',
            documentElement: { classList: { add() {}, remove() {} } },
            getElementById: (id) => id === 'components-reconnect-modal' ? modal : null,
            addEventListener() {},
            removeEventListener() {},
            querySelector: () => null,
            querySelectorAll: () => []
        },
        windowObj: { addEventListener() {}, removeEventListener() {}, location: { pathname: '/', search: '' } },
        navigatorObj: { onLine: false },
        storageObj: null,
        blazorObj: {},
        hasOfflineShoppingFn: async () => true,
        navigateOfflineFn: () => { navigated = true; }
    });

    ctrl.handleReconnectStateChanged({ detail: { state: 'failed' } });
    await new Promise((r) => setTimeout(r, 10));
    assert.equal(offlineBtn.hidden, false);

    listeners.get('btn:click')();
    assert.equal(navigated, true);

    ctrl.dispose();
});

test('P0: identity reset allocates fresh clientId, preserves unresolved ops for review, and syncs new ops cleanly after rollback', async () => {
    const { dbMod, storeMod, engineMod } = await loadModules();
    const db = new dbMod.PhewOfflineDatabase(createInMemoryIndexedDb());
    const store = new storeMod.ShoppingOfflineStore(db, { navigatorObj: null, broadcastChannel: null });
    await store.saveServerSnapshot(makeSnapshot({ datasetId: 'ds-1', syncEpoch: 'ep-1', serverRevision: 10 }));

    // Client 1 syncs seq 1..2 before rollback
    const op1 = await store.enqueueAddItem('Mjölk');
    const originalClientId = op1.meta.clientId;
    assert.ok(originalClientId);

    // Simulate server restored to older snapshot that already has originalClientId at seq=2, new epoch 'ep-2'
    const serverAcceptedByClient = new Map([[originalClientId, 2]]);
    let lastPostedPayload = null;

    const fetchFn = async (url, opts) => {
        if (opts.method === 'GET') {
            return {
                ok: true,
                status: 200,
                json: async () => makeSnapshot({ datasetId: 'ds-1', syncEpoch: 'ep-2', serverRevision: 5 })
            };
        }
        const body = JSON.parse(opts.body);
        lastPostedPayload = body;
        const lastSeq = serverAcceptedByClient.get(body.clientId) || 0;
        const op = body.operations[0];
        if (op.seq !== lastSeq + 1) {
            return {
                ok: true,
                status: 200,
                json: async () => ({
                    status: 'ok',
                    datasetId: 'ds-1',
                    syncEpoch: 'ep-2',
                    serverRevision: 5,
                    lastAcceptedClientSeq: lastSeq,
                    results: [{ opId: op.opId, seq: op.seq, outcome: 'conflict_sequence_gap' }],
                    snapshot: makeSnapshot({ datasetId: 'ds-1', syncEpoch: 'ep-2', serverRevision: 5 })
                })
            };
        }
        serverAcceptedByClient.set(body.clientId, op.seq);
        return {
            ok: true,
            status: 200,
            json: async () => ({
                status: 'ok',
                datasetId: 'ds-1',
                syncEpoch: 'ep-2',
                serverRevision: 6,
                lastAcceptedClientSeq: op.seq,
                results: [{ opId: op.opId, seq: op.seq, outcome: 'applied', localItemId: op.localItemId, serverItemId: 501 }],
                snapshot: makeSnapshot({ datasetId: 'ds-1', syncEpoch: 'ep-2', serverRevision: 6 })
            })
        };
    };

    const engine = new engineMod.ShoppingSyncEngine(store, { fetchFn, navigatorObj: null, documentObj: null });
    await engine.refreshSnapshot({ allowIdentityReset: true });

    let state = await store.readState();
    assert.notEqual(state.meta.clientId, originalClientId, 'clientId must rotate on identity reset');
    assert.equal(state.meta.nextSeq, 1);
    assert.equal(state.pendingOps.length, 0);
    assert.equal(state.conflicts.length, 1);
    assert.equal(state.conflicts[0].outcome, 'identity_reset_preserved');
    assert.equal(state.conflicts[0].itemLabel, 'Mjölk');

    // New offline op after rollback must sync at seq=1 under fresh clientId
    await store.enqueueAddItem('Smör');
    const syncRes = await engine.syncNow();
    assert.equal(syncRes.status, 'synced');
    assert.notEqual(lastPostedPayload.clientId, originalClientId);
    assert.equal(lastPostedPayload.operations[0].seq, 1);
});

test('P0: zero-progress batch stops repeated submission and never reports synced', async () => {
    const { dbMod, storeMod, engineMod } = await loadModules();
    const db = new dbMod.PhewOfflineDatabase(createInMemoryIndexedDb());
    const store = new storeMod.ShoppingOfflineStore(db, { navigatorObj: null, broadcastChannel: null });
    await store.saveServerSnapshot(makeSnapshot());
    const { op } = await store.enqueueAddItem('Ost');

    let postCalls = 0;
    const events = [];
    const fetchFn = async () => {
        postCalls++;
        return {
            ok: true,
            status: 200,
            json: async () => ({
                status: 'ok',
                datasetId: 'ds-1',
                syncEpoch: 'ep-1',
                serverRevision: 10,
                lastAcceptedClientSeq: 0,
                results: [{ opId: op.opId, seq: op.seq, outcome: 'conflict_sequence_gap' }],
                snapshot: makeSnapshot()
            })
        };
    };

    const engine = new engineMod.ShoppingSyncEngine(store, { fetchFn, navigatorObj: null, documentObj: null });
    engine.subscribe((e) => events.push(e.type));
    const res = await engine.syncNow();

    assert.equal(postCalls, 1, 'must stop after zero-progress batch');
    assert.equal(res.status, 'blocked');
    assert.equal(res.reason, 'no_progress');
    assert.ok(events.includes('sync_blocked'));
    assert.ok(!events.includes('sync_completed'));
});

test('P1: delayed sync response from obsolete context cannot corrupt reset state (even without Web Locks)', async () => {
    const { dbMod, storeMod, engineMod } = await loadModules();
    const db = new dbMod.PhewOfflineDatabase(createInMemoryIndexedDb());
    const store = new storeMod.ShoppingOfflineStore(db, { navigatorObj: null, broadcastChannel: null });
    await store.saveServerSnapshot(makeSnapshot({ datasetId: 'ds-1', syncEpoch: 'ep-1', serverRevision: 10 }));

    const oldOp = await store.enqueueAddItem('Gammal vara');
    const oldContext = {
        clientId: oldOp.meta.clientId,
        datasetId: 'ds-1',
        syncEpoch: 'ep-1',
        contextGeneration: oldOp.meta.contextGeneration
    };

    // Simulate identity reset occurring while old sync request was in flight
    await store.saveServerSnapshot(
        makeSnapshot({ datasetId: 'ds-1', syncEpoch: 'ep-2', serverRevision: 1, items: [] }),
        { allowIdentityReset: true }
    );
    const newOp = await store.enqueueAddItem('Ny vara');

    // Now delayed response from oldContext arrives
    const applyRes = await store.applySyncBatchResponse(
        [oldOp.op],
        {
            status: 'ok',
            datasetId: 'ds-1',
            syncEpoch: 'ep-1',
            serverRevision: 99,
            lastAcceptedClientSeq: oldOp.op.seq,
            results: [{ opId: oldOp.op.opId, seq: oldOp.op.seq, outcome: 'applied', localItemId: oldOp.op.localItemId, serverItemId: 999 }],
            snapshot: makeSnapshot({ datasetId: 'ds-1', syncEpoch: 'ep-1', serverRevision: 99 })
        },
        oldContext
    );

    assert.equal(applyRes.applied, false);
    assert.equal(applyRes.reason, 'stale_context');

    const state = await store.readState();
    assert.equal(state.snapshot.syncEpoch, 'ep-2');
    assert.equal(state.snapshot.serverRevision, 1);
    assert.equal(state.pendingOps.length, 1);
    assert.equal(state.pendingOps[0].opId, newOp.op.opId);
    assert.equal(state.mappings.length, 0);
});

test('P2: local-item set_checked populates itemLabel and conflict messages are clear Swedish', async () => {
    const { dbMod, storeMod, modelMod } = await loadModules();
    const db = new dbMod.PhewOfflineDatabase(createInMemoryIndexedDb());
    const store = new storeMod.ShoppingOfflineStore(db, { navigatorObj: null, broadcastChannel: null });
    await store.saveServerSnapshot(makeSnapshot());

    const added = await store.enqueueAddItem('3 st päron');
    const checked = await store.enqueueSetChecked({ key: `loc:${added.op.localItemId}`, desiredChecked: true });
    assert.equal(checked.op.itemLabel, '3 st päron');

    const msg = modelMod.formatConflictMessageSv({
        outcome: modelMod.OUTCOMES.CONFLICT_MISSING_MAPPING,
        itemLabel: checked.op.itemLabel
    });
    assert.ok(msg.includes('3 st päron'));
    assert.ok(!msg.includes('mapping'));
});

test('P2: HTTP 429 and HTTP 500 preserve serverReachable=true instead of reporting unreachable', async () => {
    const { dbMod, storeMod, engineMod } = await loadModules();
    const db = new dbMod.PhewOfflineDatabase(createInMemoryIndexedDb());
    const store = new storeMod.ShoppingOfflineStore(db, { navigatorObj: null, broadcastChannel: null });
    await store.saveServerSnapshot(makeSnapshot());
    await store.enqueueAddItem('Te');

    const engine429 = new engineMod.ShoppingSyncEngine(store, {
        fetchFn: async () => ({ ok: false, status: 429, headers: { get: () => '2' } }),
        navigatorObj: null,
        documentObj: null
    });
    const res429 = await engine429.syncNow();
    assert.equal(res429.status, 'rate_limited');
    assert.equal(res429.serverReachable, true);

    const engine500 = new engineMod.ShoppingSyncEngine(store, {
        fetchFn: async () => ({ ok: false, status: 500 }),
        navigatorObj: null,
        documentObj: null
    });
    const res500 = await engine500.syncNow();
    assert.equal(res500.status, 'http_error');
    assert.equal(res500.serverReachable, true);
});

test('P2: partial local storage loss preserves pendingOps without generating new clientId or replaying', async () => {
    const { dbMod, storeMod, engineMod } = await loadModules();
    const idb = createInMemoryIndexedDb();
    const db = new dbMod.PhewOfflineDatabase(idb);
    const store = new storeMod.ShoppingOfflineStore(db, { navigatorObj: null, broadcastChannel: null });
    await store.saveServerSnapshot(makeSnapshot());
    await store.enqueueAddItem('Osparat kaffe');

    // Simulate partial storage loss: syncMeta lost while pendingOps remains
    const rawDb = await db.open();
    await new Promise((resolve, reject) => {
        const tx = rawDb.transaction(['syncMeta'], 'readwrite');
        tx.objectStore('syncMeta').delete('shopping');
        tx.oncomplete = resolve;
        tx.onerror = reject;
    });

    let networkCalled = false;
    const engine = new engineMod.ShoppingSyncEngine(store, {
        fetchFn: async () => { networkCalled = true; return { ok: true, status: 200, json: async () => ({}) }; },
        navigatorObj: null,
        documentObj: null
    });

    const res = await engine.syncNow();
    assert.equal(res.status, 'partial_storage_loss');
    assert.equal(networkCalled, false, 'must not replay ops with missing clientId');

    const state = await store.readState();
    assert.equal(state.pendingOps.length, 1);
    assert.equal(state.pendingOps[0].rawText, 'Osparat kaffe');
});

test('withOfflineLock cleans up in-process lock map and serializes concurrent callers', async () => {
    const { dbMod } = await loadModules();
    const order = [];
    await Promise.all([
        dbMod.withOfflineLock('test-cleanup-lock', async () => {
            order.push('a-start');
            await new Promise((r) => setTimeout(r, 10));
            order.push('a-end');
        }, null),
        dbMod.withOfflineLock('test-cleanup-lock', async () => {
            order.push('b-start');
            order.push('b-end');
        }, null)
    ]);
    assert.deepEqual(order, ['a-start', 'a-end', 'b-start', 'b-end']);
});

test('reconnect-handler protects unsaved drafts with confirmation before navigating to offline shopping', async () => {
    const { reconnectMod } = await loadModules();
    const listeners = new Map();
    const offlineBtn = {
        hidden: true,
        addEventListener: (ev, fn) => listeners.set('btn:' + ev, fn),
        removeEventListener: () => {}
    };
    const modal = {
        attributes: {},
        setAttribute(k, v) { this.attributes[k] = v; },
        addEventListener: (ev, fn) => listeners.set('modal:' + ev, fn),
        removeEventListener: () => {},
        querySelector: () => null,
        querySelectorAll: (sel) => sel === '[data-reconnect-action="offline-shopping"]' ? [offlineBtn] : []
    };

    let confirmAnswer = false;
    let confirmCalls = 0;
    let navigated = false;

    const ctrl = reconnectMod.createReconnectController({
        documentObj: {
            visibilityState: 'visible',
            documentElement: { classList: { add() {}, remove() {} } },
            getElementById: (id) => id === 'components-reconnect-modal' ? modal : null,
            addEventListener() {},
            removeEventListener() {},
            querySelector: (sel) => sel === '[data-phew-unsaved="true"]' ? {} : null,
            querySelectorAll: () => []
        },
        windowObj: { addEventListener() {}, removeEventListener() {}, location: { pathname: '/', search: '' } },
        navigatorObj: { onLine: false },
        storageObj: null,
        blazorObj: {},
        hasOfflineShoppingFn: async () => true,
        confirmFn: () => { confirmCalls++; return confirmAnswer; },
        navigateOfflineFn: () => { navigated = true; }
    });

    ctrl.handleReconnectStateChanged({ detail: { state: 'failed' } });
    await new Promise((r) => setTimeout(r, 10));

    // User cancels confirmation -> must not navigate
    listeners.get('btn:click')();
    assert.equal(confirmCalls, 1);
    assert.equal(navigated, false);

    // User confirms -> navigates
    confirmAnswer = true;
    listeners.get('btn:click')();
    assert.equal(confirmCalls, 2);
    assert.equal(navigated, true);

    ctrl.dispose();
});

test('deriveShoppingListState orders checked items by CheckedOrder DESC with zero jump after sync', async () => {
    const { modelMod } = await loadModules();
    const snapshot = modelMod.normalizeServerSnapshot({
        datasetId: 'ds-1',
        syncEpoch: 'ep-1',
        serverRevision: 10,
        items: [
            { id: 1, name: 'Mjölk', displayText: '1 l mjölk', isChecked: false, checkedOrder: null, sortOrder: 1 },
            { id: 2, name: 'Bröd', displayText: 'Bröd', isChecked: false, checkedOrder: null, sortOrder: 2 },
            { id: 3, name: 'Smör', displayText: 'Smör', isChecked: true, checkedOrder: 5, sortOrder: 3 },
            { id: 4, name: 'Ägg', displayText: 'Ägg', isChecked: true, checkedOrder: null, sortOrder: 4 }
        ]
    });

    const pendingOps = [
        { opId: 'op-1', seq: 1, type: 'add_item', localItemId: 'loc-kaffe', rawText: 'Kaffe' },
        { opId: 'op-2', seq: 2, type: 'set_checked', targetServerItemId: 2, desiredChecked: true },
        { opId: 'op-3', seq: 3, type: 'set_checked', targetLocalItemId: 'loc-kaffe', desiredChecked: true },
        { opId: 'op-4', seq: 4, type: 'set_checked', targetServerItemId: 3, desiredChecked: false }
    ];

    const optimistic = modelMod.deriveShoppingListState(snapshot, pendingOps, [], []);
    // Unchecked: Mjölk (1) and Smör (3, unchecked by op-4) in original SortOrder
    assert.deepEqual(optimistic.uncheckedItems.map((i) => i.name), ['Mjölk', 'Smör']);
    // Checked: Kaffe (checkedOrder 7) -> Bröd (checkedOrder 6) -> Ägg (legacy null)
    assert.deepEqual(optimistic.checkedItems.map((i) => i.name), ['Kaffe', 'Bröd', 'Ägg']);

    // Authoritative server snapshot after sync must produce the exact same order
    const syncedSnapshot = modelMod.normalizeServerSnapshot({
        datasetId: 'ds-1',
        syncEpoch: 'ep-1',
        serverRevision: 11,
        items: [
            { id: 1, name: 'Mjölk', displayText: '1 l mjölk', isChecked: false, checkedOrder: null, sortOrder: 1 },
            { id: 3, name: 'Smör', displayText: 'Smör', isChecked: false, checkedOrder: null, sortOrder: 3 },
            { id: 5, name: 'Kaffe', displayText: 'Kaffe', isChecked: true, checkedOrder: 7, sortOrder: 5 },
            { id: 2, name: 'Bröd', displayText: 'Bröd', isChecked: true, checkedOrder: 6, sortOrder: 2 },
            { id: 4, name: 'Ägg', displayText: 'Ägg', isChecked: true, checkedOrder: null, sortOrder: 4 }
        ]
    });

    const synced = modelMod.deriveShoppingListState(syncedSnapshot, [], [], []);
    assert.deepEqual(synced.uncheckedItems.map((i) => i.name), optimistic.uncheckedItems.map((i) => i.name));
    assert.deepEqual(synced.checkedItems.map((i) => i.name), optimistic.checkedItems.map((i) => i.name));
});

test('offline transition coordinator handles guarded auto-return, conflict blocking, interaction debounce, and prolonged outage recovery', async () => {
    const coordUrl = pathToFileURL(path.resolve(__dirname, '../../../src/Phew.Web/wwwroot/js/offline/offline-transition-coordinator.js')).href;
    const { createOfflineTransitionCoordinator } = await import(coordUrl);

    let nowMs = 100000;
    let nextId = 1;
    const timers = new Map();
    const storageMap = new Map();
    const storage = {
        getItem: (k) => storageMap.has(k) ? storageMap.get(k) : null,
        setItem: (k, v) => storageMap.set(k, String(v))
    };

    const setTimeoutFn = (fn, ms) => {
        const id = nextId++;
        timers.set(id, { fn, runAt: nowMs + ms });
        return id;
    };
    const clearTimeoutFn = (id) => timers.delete(id);
    const advanceBy = async (ms) => {
        nowMs += ms;
        const due = [...timers.entries()].filter(([, t]) => t.runAt <= nowMs).sort((a, b) => a[1].runAt - b[1].runAt);
        for (const [id, t] of due) {
            timers.delete(id);
            await t.fn();
        }
    };

    let ctx = {
        isVisible: true,
        checkedOnce: true,
        browserOnline: true,
        serverReachable: false,
        isSyncing: false,
        hasSnapshot: true,
        pendingCount: 0,
        conflictCount: 1,
        hasIdentityMismatch: false,
        hasPartialStorageLoss: false,
        hasActiveError: false,
        hasUnsavedQuickAdd: false
    };

    let probeCount = 0;
    let navigatedUrl = null;

    const coord = createOfflineTransitionCoordinator({
        storageObj: storage,
        setTimeoutFn,
        clearTimeoutFn,
        nowFn: () => nowMs,
        getContextFn: () => ctx,
        runRecoveryProbeFn: async () => {
            probeCount++;
            if (probeCount === 2) {
                ctx.serverReachable = true;
            }
        },
        navigateOnlineFn: (url) => { navigatedUrl = url; }
    });

    // 1. Prolonged server outage while navigator.onLine=true: probes at 10s then 20s
    coord.evaluate();
    await advanceBy(9999);
    assert.equal(probeCount, 0);
    await advanceBy(1);
    assert.equal(probeCount, 1);

    await advanceBy(19999);
    assert.equal(probeCount, 1);
    await advanceBy(1);
    assert.equal(probeCount, 2);
    assert.equal(ctx.serverReachable, true);

    // 2. Conflict blocks automatic return even when server is reachable
    coord.evaluate();
    await advanceBy(5000);
    assert.equal(navigatedUrl, null);

    // 3. Unsaved quick-add input blocks automatic return
    ctx.conflictCount = 0;
    ctx.hasUnsavedQuickAdd = true;
    coord.evaluate();
    await advanceBy(5000);
    assert.equal(navigatedUrl, null);

    // 4. Clearing quick-add starts 2500ms stability debounce; user tap resets it
    ctx.hasUnsavedQuickAdd = false;
    coord.evaluate();
    await advanceBy(2000);
    coord.noteUserInteraction();
    await advanceBy(1000);
    assert.equal(navigatedUrl, null, 'Interaction must reset 2500ms stability debounce');
    await advanceBy(1500);
    assert.equal(navigatedUrl, '/inkopslista');

    coord.dispose();
});
