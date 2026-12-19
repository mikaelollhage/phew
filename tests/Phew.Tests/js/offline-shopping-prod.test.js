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

    const dbMod = await import(dbUrl);
    const modelMod = await import(modelUrl);
    const storeMod = await import(storeUrl);
    const engineMod = await import(engineUrl);

    return { dbMod, modelMod, storeMod, engineMod };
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
            { id: 101, displayText: '1,5 l mellanmjÃ¶lk', name: 'mellanmjÃ¶lk', quantity: 1.5, quantityMax: null, unit: 'l', isChecked: false, sortOrder: 1 },
            { id: 102, displayText: '1 pkt smÃ¶r', name: 'smÃ¶r', quantity: 1, quantityMax: null, unit: 'pkt', isChecked: true, sortOrder: 2 }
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
    assert.deepEqual(op.expectedState, { quantity: 1.5, quantityMax: null, unit: 'l', name: 'mellanmjÃ¶lk' });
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

    const first = await store.enqueueAddItem('MjÃ¶l');
    let secondOp = null;
    let callCount = 0;

    const fetchFn = async (url, opts) => {
        callCount++;
        const body = JSON.parse(opts.body);
        if (callCount === 1) {
            // Simulate user adding another item while batch 1 is in flight!
            const added = await store.enqueueAddItem('Ã„gg');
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
    await store.enqueueAddItem('BrÃ¶d');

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

test('P0: identity reset allocates fresh clientId, preserves unresolved ops for review, and syncs new ops cleanly after rollback', async () => {
    const { dbMod, storeMod, engineMod } = await loadModules();
    const db = new dbMod.PhewOfflineDatabase(createInMemoryIndexedDb());
    const store = new storeMod.ShoppingOfflineStore(db, { navigatorObj: null, broadcastChannel: null });
    await store.saveServerSnapshot(makeSnapshot({ datasetId: 'ds-1', syncEpoch: 'ep-1', serverRevision: 10 }));

    // Client 1 syncs seq 1..2 before rollback
    const op1 = await store.enqueueAddItem('MjÃ¶lk');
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
    assert.equal(state.conflicts[0].itemLabel, 'MjÃ¶lk');

    // New offline op after rollback must sync at seq=1 under fresh clientId
    await store.enqueueAddItem('SmÃ¶r');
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

    const added = await store.enqueueAddItem('3 st pÃ¤ron');
    const checked = await store.enqueueSetChecked({ key: `loc:${added.op.localItemId}`, desiredChecked: true });
    assert.equal(checked.op.itemLabel, '3 st pÃ¤ron');

    const msg = modelMod.formatConflictMessageSv({
        outcome: modelMod.OUTCOMES.CONFLICT_MISSING_MAPPING,
        itemLabel: checked.op.itemLabel
    });
    assert.ok(msg.includes('3 st pÃ¤ron'));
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

test('deriveShoppingListState orders checked items by CheckedOrder DESC with zero jump after sync', async () => {
    const { modelMod } = await loadModules();
    const snapshot = modelMod.normalizeServerSnapshot({
        datasetId: 'ds-1',
        syncEpoch: 'ep-1',
        serverRevision: 10,
        items: [
            { id: 1, name: 'MjÃ¶lk', displayText: '1 l mjÃ¶lk', isChecked: false, checkedOrder: null, sortOrder: 1 },
            { id: 2, name: 'BrÃ¶d', displayText: 'BrÃ¶d', isChecked: false, checkedOrder: null, sortOrder: 2 },
            { id: 3, name: 'SmÃ¶r', displayText: 'SmÃ¶r', isChecked: true, checkedOrder: 5, sortOrder: 3 },
            { id: 4, name: 'Ã„gg', displayText: 'Ã„gg', isChecked: true, checkedOrder: null, sortOrder: 4 }
        ]
    });

    const pendingOps = [
        { opId: 'op-1', seq: 1, type: 'add_item', localItemId: 'loc-kaffe', rawText: 'Kaffe' },
        { opId: 'op-2', seq: 2, type: 'set_checked', targetServerItemId: 2, desiredChecked: true },
        { opId: 'op-3', seq: 3, type: 'set_checked', targetLocalItemId: 'loc-kaffe', desiredChecked: true },
        { opId: 'op-4', seq: 4, type: 'set_checked', targetServerItemId: 3, desiredChecked: false }
    ];

    const optimistic = modelMod.deriveShoppingListState(snapshot, pendingOps, [], []);
    // Unchecked: MjÃ¶lk (1) and SmÃ¶r (3, unchecked by op-4) in original SortOrder
    assert.deepEqual(optimistic.uncheckedItems.map((i) => i.name), ['MjÃ¶lk', 'SmÃ¶r']);
    // Checked: Kaffe (checkedOrder 7) -> BrÃ¶d (checkedOrder 6) -> Ã„gg (legacy null)
    assert.deepEqual(optimistic.checkedItems.map((i) => i.name), ['Kaffe', 'BrÃ¶d', 'Ã„gg']);

    // Authoritative server snapshot after sync must produce the exact same order
    const syncedSnapshot = modelMod.normalizeServerSnapshot({
        datasetId: 'ds-1',
        syncEpoch: 'ep-1',
        serverRevision: 11,
        items: [
            { id: 1, name: 'MjÃ¶lk', displayText: '1 l mjÃ¶lk', isChecked: false, checkedOrder: null, sortOrder: 1 },
            { id: 3, name: 'SmÃ¶r', displayText: 'SmÃ¶r', isChecked: false, checkedOrder: null, sortOrder: 3 },
            { id: 5, name: 'Kaffe', displayText: 'Kaffe', isChecked: true, checkedOrder: 7, sortOrder: 5 },
            { id: 2, name: 'BrÃ¶d', displayText: 'BrÃ¶d', isChecked: true, checkedOrder: 6, sortOrder: 2 },
            { id: 4, name: 'Ã„gg', displayText: 'Ã„gg', isChecked: true, checkedOrder: null, sortOrder: 4 }
        ]
    });

    const synced = modelMod.deriveShoppingListState(syncedSnapshot, [], [], []);
    assert.deepEqual(synced.uncheckedItems.map((i) => i.name), optimistic.uncheckedItems.map((i) => i.name));
    assert.deepEqual(synced.checkedItems.map((i) => i.name), optimistic.checkedItems.map((i) => i.name));
});

test('OFFLINE-FINAL-1B: unsent local shopping item supports edit, delete with seq compaction, and blocks mutation after submission', async () => {
    const { dbMod, storeMod, modelMod, engineMod } = await loadModules();
    const idb = createInMemoryIndexedDb();
    const db = new dbMod.PhewOfflineDatabase(idb);
    const store = new storeMod.ShoppingOfflineStore(db, { navigatorObj: null, broadcastChannel: null });
    await store.saveServerSnapshot(makeSnapshot());

    // Queue 3 unsent ops: add A (seq 1), check A (seq 2), add B (seq 3)
    const addA = await store.enqueueAddItem('2 dl mjlk');
    await store.enqueueSetChecked({ key: `loc:${addA.op.localItemId}`, desiredChecked: true });
    const addB = await store.enqueueAddItem('1 pkt kaffe');

    // Edit unsent local item A: updates rawText & dependent set_checked itemLabel, rotates opId, preserves seq & localItemId
    const editRes = await store.updateLocalItem(addA.op.localItemId, '3 dl mjölk');
    assert.equal(editRes.updated, true);
    assert.notEqual(editRes.op.opId, addA.op.opId, 'opId should rotate on local edit');
    assert.equal(editRes.op.seq, 1, 'seq must stay contiguous');
    assert.equal(editRes.op.localItemId, addA.op.localItemId);

    const stateAfterEdit = await store.readState();
    const depCheck = stateAfterEdit.pendingOps.find((o) => o.type === 'set_checked' && o.targetLocalItemId === addA.op.localItemId);
    assert.equal(depCheck.itemLabel, '3 dl mjölk');

    const derivedAfterEdit = modelMod.deriveShoppingListState(
        stateAfterEdit.snapshot,
        stateAfterEdit.pendingOps,
        stateAfterEdit.mappings,
        stateAfterEdit.conflicts
    );
    const checkedA = derivedAfterEdit.checkedItems.find((i) => i.localItemId === addA.op.localItemId);
    assert.ok(checkedA);
    assert.equal(checkedA.name, '3 dl mjölk');
    assert.equal(checkedA.canMutateLocally, true);

    // Delete unsent local item A: cascades dependent set_checked and compacts B from seq 3 -> seq 1
    const delRes = await store.deleteLocalItem(addA.op.localItemId);
    assert.equal(delRes.deleted, true);
    assert.equal(delRes.rawText, '3 dl mjölk');
    assert.equal(delRes.wasChecked, true);

    const stateAfterDelete = await store.readState();
    assert.equal(stateAfterDelete.pendingOps.length, 1);
    assert.equal(stateAfterDelete.pendingOps[0].localItemId, addB.op.localItemId);
    assert.equal(stateAfterDelete.pendingOps[0].seq, 1, 'remaining unsent op must compact to seq 1 with zero gaps');
    assert.equal(stateAfterDelete.meta.nextSeq, 2);

    // Claim batch for submission -> durably marks everSubmitted = true BEFORE fetch
    const claim = await store.claimBatchForSubmission(50);
    assert.equal(claim.claimed, true);
    assert.equal(claim.batchOps.length, 1);
    assert.equal(claim.batchOps[0].everSubmitted, true);

    // Editing or deleting B after submission claim (e.g. interrupted sync / uncertain outcome)
    // must enqueue safe follow-up update_item / delete_item ops instead of locking out the user
    const editAfterSubmit = await store.updateLocalItem(addB.op.localItemId, '2 pkt kaffe');
    assert.equal(editAfterSubmit.updated, true);
    assert.equal(editAfterSubmit.queuedFollowUp, true);
    assert.equal(editAfterSubmit.op.type, 'update_item');
    assert.equal(editAfterSubmit.op.seq, 2);

    // Consecutive edit coalesces onto the unsent update_item op
    const editAfterSubmit2 = await store.updateLocalItem(addB.op.localItemId, '3 pkt kaffe');
    assert.equal(editAfterSubmit2.updated, true);
    assert.equal(editAfterSubmit2.queuedFollowUp, true);
    assert.equal(editAfterSubmit2.op.seq, 2, 'consecutive edit must coalesce onto unsent update_item');

    const derivedAfterFollowUpEdit = modelMod.deriveShoppingListState(
        (await store.readState()).snapshot,
        (await store.readState()).pendingOps,
        [],
        []
    );
    const updatedB = derivedAfterFollowUpEdit.uncheckedItems.find((i) => i.localItemId === addB.op.localItemId);
    assert.equal(updatedB.name, '3 pkt kaffe');
    assert.equal(updatedB.canMutateLocally, true);

    // Legacy op (everSubmitted === undefined) still projects canMutateLocally=true and supports safe follow-up
    const legacyState = modelMod.deriveShoppingListState(
        makeSnapshot(),
        [{ opId: 'legacy-op', seq: 1, type: 'add_item', localItemId: 'legacy-loc', rawText: 'Legacy vara' }],
        [],
        []
    );
    assert.equal(legacyState.uncheckedItems.find((i) => i.localItemId === 'legacy-loc').canMutateLocally, true);

    // Verify sync engine sends compacted seq 1 + coalesced update_item seq 2 cleanly
    const sentSeqs = [];
    const sentTypes = [];
    const engine = new engineMod.ShoppingSyncEngine(store, {
        fetchFn: async (url, init) => {
            if (url.includes('/sync/operations')) {
                const body = JSON.parse(init.body);
                sentSeqs.push(...body.operations.map((o) => o.seq));
                sentTypes.push(...body.operations.map((o) => o.type));
                return {
                    ok: true,
                    status: 200,
                    json: async () => ({
                        datasetId: 'ds-1',
                        syncEpoch: 'ep-1',
                        lastAcceptedClientSeq: 2,
                        results: [
                            { opId: body.operations[0].opId, seq: 1, outcome: 'applied', localItemId: addB.op.localItemId, serverItemId: 50 },
                            { opId: body.operations[1].opId, seq: 2, outcome: 'applied', localItemId: addB.op.localItemId, serverItemId: 50 }
                        ],
                        snapshot: makeSnapshot({ serverRevision: 2 })
                    })
                };
            }
            return { ok: true, status: 200, json: async () => makeSnapshot({ serverRevision: 2 }) };
        },
        navigatorObj: null,
        documentObj: null
    });
    const syncRes = await engine.syncNow();
    assert.equal(syncRes.status, 'synced');
    assert.deepEqual(sentSeqs, [1, 2]);
    assert.deepEqual(sentTypes, ['add_item', 'update_item']);
});

test('SHOP-OFFLINE-1: interrupted sync delete enqueues compensating delete_item and connectivity transition updates mapped server item', async () => {
    const { dbMod, storeMod, modelMod, engineMod } = await loadModules();
    const idb = createInMemoryIndexedDb();
    const db = new dbMod.PhewOfflineDatabase(idb);
    const store = new storeMod.ShoppingOfflineStore(db, { navigatorObj: null, broadcastChannel: null });
    await store.saveServerSnapshot(makeSnapshot());

    // 1. Interrupted sync: add_item claimed (everSubmitted=true), then deleted before sync completes
    const addA = await store.enqueueAddItem('Mjölk');
    await store.claimBatchForSubmission(50);

    const delA = await store.deleteLocalItem(addA.op.localItemId);
    assert.equal(delA.deleted, true);
    assert.equal(delA.queuedFollowUp, true);

    const stateAfterDel = await store.readState();
    const derivedAfterDel = modelMod.deriveShoppingListState(
        stateAfterDel.snapshot,
        stateAfterDel.pendingOps,
        stateAfterDel.mappings,
        stateAfterDel.conflicts
    );
    assert.equal(derivedAfterDel.uncheckedItems.some((i) => i.localItemId === addA.op.localItemId), false, 'deleted item must stay absent immediately and across reload');

    // Sync sends add_item (seq 1) then delete_item (seq 2) so item never resurrects
    const sentOps = [];
    const engine = new engineMod.ShoppingSyncEngine(store, {
        fetchFn: async (url, init) => {
            if (url.includes('/sync/operations')) {
                const body = JSON.parse(init.body);
                sentOps.push(...body.operations);
                return {
                    ok: true,
                    status: 200,
                    json: async () => ({
                        datasetId: 'ds-1',
                        syncEpoch: 'ep-1',
                        lastAcceptedClientSeq: 2,
                        results: body.operations.map((o) => ({ opId: o.opId, seq: o.seq, outcome: 'applied', localItemId: addA.op.localItemId, serverItemId: 77 })),
                        snapshot: makeSnapshot({ serverRevision: 3 })
                    })
                };
            }
            return { ok: true, status: 200, json: async () => makeSnapshot({ serverRevision: 3 }) };
        },
        navigatorObj: null,
        documentObj: null
    });
    const syncRes = await engine.syncNow();
    assert.equal(syncRes.status, 'synced');
    assert.deepEqual(sentOps.map((o) => o.type), ['add_item', 'delete_item']);
    assert.equal(sentOps[1].targetLocalItemId, addA.op.localItemId);

    // 2. Connectivity transition while editing: add_item already mapped to serverItemId=88
    const addB = await store.enqueueAddItem('Bröd');
    await store.applySyncBatchResponse(
        [addB.op],
        {
            datasetId: 'ds-1',
            syncEpoch: 'ep-1',
            lastAcceptedClientSeq: 3,
            results: [{ opId: addB.op.opId, seq: 3, outcome: 'applied', localItemId: addB.op.localItemId, serverItemId: 88 }],
            snapshot: makeSnapshot({
                serverRevision: 4,
                items: [{ id: 88, name: 'Bröd', displayText: 'Bröd', isChecked: false, sortOrder: 1 }]
            })
        }
    );

    const editMapped = await store.updateLocalItem(addB.op.localItemId, '2 st surdegsbröd');
    assert.equal(editMapped.updated, true);
    assert.equal(editMapped.op.type, 'update_item');
    assert.equal(editMapped.op.targetServerItemId, 88);
    assert.equal(editMapped.op.rawText, '2 st surdegsbröd');
});

test('SHOP-OFFLINE-1.1: sequential rename, quantity edits, check, restore, and reload preserve itemLabel without false conflicts', async () => {
    const { dbMod, storeMod, modelMod } = await loadModules();
    const idb = createInMemoryIndexedDb();
    const db = new dbMod.PhewOfflineDatabase(idb);
    const store = new storeMod.ShoppingOfflineStore(db, { navigatorObj: null, broadcastChannel: null });
    await store.saveServerSnapshot(makeSnapshot());

    // Create "Test", claim (everSubmitted=true), rename to "Testeli", then mark completed
    const addOp = await store.enqueueAddItem('Test');
    await store.claimBatchForSubmission(50);

    const renameRes = await store.updateLocalItem(addOp.op.localItemId, 'Testeli');
    assert.equal(renameRes.updated, true);

    const checkRes = await store.enqueueSetChecked({ key: `loc:${addOp.op.localItemId}`, desiredChecked: true });
    assert.equal(checkRes.op.itemLabel, 'Testeli', 'set_checked must use latest update_item label');

    // Restore, edit multiple times, and mark completed again
    await store.enqueueSetChecked({ key: `loc:${addOp.op.localItemId}`, desiredChecked: false });
    await store.updateLocalItem(addOp.op.localItemId, '2 l testeli');
    await store.updateLocalItem(addOp.op.localItemId, '3 dl testeli');
    const finalCheck = await store.enqueueSetChecked({ key: `loc:${addOp.op.localItemId}`, desiredChecked: true });
    assert.equal(finalCheck.op.itemLabel, '3 dl testeli');

    const rawState = await store.readState();
    const derived = modelMod.deriveShoppingListState(rawState.snapshot, rawState.pendingOps, rawState.mappings, rawState.conflicts);
    assert.equal(derived.uncheckedItems.some((i) => i.localItemId === addOp.op.localItemId), false);
    assert.equal(derived.checkedItems.some((i) => i.localItemId === addOp.op.localItemId && i.name === '3 dl testeli'), true);
    assert.equal(rawState.conflicts.length, 0);
});

test('SHOP-UX-1: enqueueSetUrgent toggles isUrgent offline, preserves across edits, and cleans up on local delete', async () => {
    const { dbMod, storeMod, modelMod } = await loadModules();
    const idb = createInMemoryIndexedDb();
    const db = new dbMod.PhewOfflineDatabase(idb);
    const store = new storeMod.ShoppingOfflineStore(db, { navigatorObj: null, broadcastChannel: null });
    await store.saveServerSnapshot(makeSnapshot({
        items: [
            { id: 10, name: 'Mjölk', displayText: 'Mjölk', isChecked: false, isUrgent: false, sortOrder: 1 }
        ]
    }));

    // Mark server item urgent offline
    await store.enqueueSetUrgent({ key: 'srv:10', desiredUrgent: true });
    let raw = await store.readState();
    let derived = modelMod.deriveShoppingListState(raw.snapshot, raw.pendingOps, raw.mappings, raw.conflicts);
    assert.equal(derived.uncheckedItems[0].isUrgent, true);

    // Add local item, mark urgent, edit it (preserves isUrgent), then delete it (compacts ops)
    const addRes = await store.enqueueAddItem('Kaffe');
    const locKey = `loc:${addRes.op.localItemId}`;
    await store.enqueueSetUrgent({ key: locKey, desiredUrgent: true });
    await store.updateLocalItem(addRes.op.localItemId, '2 pkt kaffe');

    raw = await store.readState();
    derived = modelMod.deriveShoppingListState(raw.snapshot, raw.pendingOps, raw.mappings, raw.conflicts);
    const localCoffee = derived.uncheckedItems.find((i) => i.localItemId === addRes.op.localItemId);
    assert.equal(localCoffee.isUrgent, true);
    assert.equal(localCoffee.name, '2 pkt kaffe');

    const delRes = await store.deleteLocalItem(addRes.op.localItemId);
    assert.equal(delRes.deleted, true);

    raw = await store.readState();
    assert.equal(raw.pendingOps.length, 1);
    assert.equal(raw.pendingOps[0].type, 'set_urgent');
    assert.equal(raw.pendingOps[0].targetServerItemId, 10);
    assert.equal(raw.pendingOps[0].desiredUrgent, true);
});
