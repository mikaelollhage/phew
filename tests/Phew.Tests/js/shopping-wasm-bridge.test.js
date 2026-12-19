'use strict';

const assert = require('assert').strict;
const path = require('path');
const { pathToFileURL } = require('url');

const tests = [];
function test(name, fn) {
    tests.push({ name, fn });
}

function clone(val) {
    return JSON.parse(JSON.stringify(val));
}

function createFullMemoryDb() {
    const stores = {
        snapshots: new Map(),
        pendingOps: new Map(),
        syncMeta: new Map(),
        itemMappings: new Map(),
        conflictReviews: new Map()
    };

    const makeReq = (value) => {
        const req = {};
        queueMicrotask(() => {
            req.result = value;
            if (typeof req.onsuccess === 'function') req.onsuccess({ target: req });
        });
        return req;
    };

    const getKey = (storeName, val) => {
        if (storeName === 'snapshots' || storeName === 'syncMeta') return val.module;
        if (storeName === 'pendingOps') return val.opId;
        if (storeName === 'itemMappings') return val.key;
        if (storeName === 'conflictReviews') return val.reviewId;
        throw new Error(`Unknown store: ${storeName}`);
    };

    const db = {
        transaction() {
            const tx = {};
            let pendingReqs = 0;
            let scheduled = false;
            const maybeComplete = () => {
                if (scheduled || pendingReqs > 0) return;
                scheduled = true;
                setTimeout(() => {
                    scheduled = false;
                    if (pendingReqs === 0 && typeof tx.oncomplete === 'function') {
                        tx.oncomplete();
                    }
                }, 0);
            };
            const trackReq = (value) => {
                pendingReqs++;
                const req = {};
                queueMicrotask(() => {
                    req.result = value;
                    if (typeof req.onsuccess === 'function') req.onsuccess({ target: req });
                    pendingReqs--;
                    maybeComplete();
                });
                return req;
            };
            tx.abort = () => {
                if (typeof tx.onabort === 'function') tx.onabort();
            };
            tx.objectStore = (name) => {
                const map = stores[name];
                if (!map) throw new Error(`Unknown store: ${name}`);
                return {
                    get: (key) => trackReq(map.has(key) ? clone(map.get(key)) : undefined),
                    put: (val) => {
                        map.set(getKey(name, val), clone(val));
                        return trackReq(getKey(name, val));
                    },
                    add: (val) => {
                        map.set(getKey(name, val), clone(val));
                        return trackReq(getKey(name, val));
                    },
                    delete: (key) => {
                        map.delete(key);
                        return trackReq(undefined);
                    },
                    index: () => ({
                        getAll: (mod) => {
                            const vals = [...map.values()]
                                .filter((v) => !mod || v.module === mod)
                                .map((v) => clone(v));
                            return trackReq(vals);
                        }
                    })
                };
            };
            return tx;
        }
    };

    return {
        open: async () => db,
        readModuleState: async (moduleName) => ({
            snapshot: stores.snapshots.has(moduleName) ? clone(stores.snapshots.get(moduleName)) : null,
            pendingOps: [...stores.pendingOps.values()].filter((o) => o.module === moduleName).map(clone).sort((a, b) => (a.seq || 0) - (b.seq || 0)),
            meta: stores.syncMeta.has(moduleName) ? clone(stores.syncMeta.get(moduleName)) : {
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
            mappings: [...stores.itemMappings.values()].filter((m) => m.module === moduleName).map(clone),
            conflicts: [...stores.conflictReviews.values()].filter((c) => c.module === moduleName).map(clone)
        }),
        _stores: stores
    };
}

let bridgeModule;
let storeModule;
let engineModule;

test('shopping-wasm-bridge initializes against real ShoppingOfflineStore and ShoppingSyncEngine with pre-migration IndexedDB state', async () => {
    const memDb = createFullMemoryDb();

    // Seed pre-migration HEAD phew_offline_v1 shopping snapshot + 1 pending op
    memDb._stores.snapshots.set('shopping', {
        module: 'shopping',
        contractVersion: 1,
        datasetId: 'ds_prod',
        syncEpoch: 'ep_1',
        serverRevision: 12,
        items: [
            { id: 10, name: 'Mjölk', displayText: '1 l Mjölk', quantity: 1, unit: 'l', isChecked: false, sortOrder: 1 }
        ]
    });
    memDb._stores.syncMeta.set('shopping', {
        module: 'shopping',
        clientId: 'client_pre_migration',
        nextSeq: 2,
        lastAcceptedClientSeq: 0,
        contextGeneration: 1,
        datasetId: 'ds_prod',
        syncEpoch: 'ep_1'
    });
    memDb._stores.pendingOps.set('op_pre_1', {
        opId: 'op_pre_1',
        module: 'shopping',
        seq: 1,
        type: 'add_item',
        localItemId: 'loc_pre_1',
        rawText: 'Bröd',
        itemLabel: 'Bröd',
        createdAt: '2026-12-06T07:00:00Z'
    });

    const syncedBatches = [];
    const fetchFn = async (url, init) => {
        if (url === '/api/v1/shopping-list/sync/operations') {
            const body = JSON.parse(init.body);
            syncedBatches.push(body);
            return {
                ok: true,
                status: 200,
                json: async () => ({
                    datasetId: 'ds_prod',
                    syncEpoch: 'ep_1',
                    serverRevision: 13,
                    lastAcceptedClientSeq: 1,
                    results: [
                        { opId: 'op_pre_1', seq: 1, outcome: 'applied', localItemId: 'loc_pre_1', serverItemId: 11 }
                    ],
                    snapshot: {
                        contractVersion: 1,
                        datasetId: 'ds_prod',
                        syncEpoch: 'ep_1',
                        serverRevision: 13,
                        items: [
                            { id: 10, name: 'Mjölk', displayText: '1 l Mjölk', quantity: 1, unit: 'l', isChecked: false, sortOrder: 1 },
                            { id: 11, name: 'Bröd', displayText: 'Bröd', isChecked: false, sortOrder: 2 }
                        ]
                    }
                })
            };
        }
        return {
            ok: true,
            status: 200,
            json: async () => ({
                contractVersion: 1,
                datasetId: 'ds_prod',
                syncEpoch: 'ep_1',
                serverRevision: 13,
                items: [
                    { id: 10, name: 'Mjölk', displayText: '1 l Mjölk', quantity: 1, unit: 'l', isChecked: false, sortOrder: 1 },
                    { id: 11, name: 'Bröd', displayText: 'Bröd', isChecked: false, sortOrder: 2 }
                ]
            })
        };
    };

    const store = new storeModule.ShoppingOfflineStore(memDb, { navigatorObj: null, broadcastChannel: null });
    const syncEngine = new engineModule.ShoppingSyncEngine(store, { fetchFn, navigatorObj: null, documentObj: null, windowObj: null });
    const bridge = bridgeModule.createShoppingWasmBridge({
        db: memDb,
        store,
        syncEngine,
        windowObj: null,
        documentObj: null,
        navigatorObj: { onLine: true }
    });

    const initial = await bridge.init(null);
    assert.equal(initial.hasSnapshot, true, 'Existing pre-migration snapshot must load immediately');
    assert.equal(initial.uncheckedItems.length, 2, 'Pre-migration snapshot item + pending local item must both be visible');

    const afterSync = await bridge.syncNow(true);
    assert.equal(syncedBatches.length >= 1, true, 'Pre-migration pending op must be synced, never discarded');
    assert.equal(afterSync.pendingCount, 0);
    assert.equal(afterSync.uncheckedItems.length, 2);

    // Exercise enqueueSetChecked with real ShoppingOfflineStore ({ key, desiredChecked } contract)
    const afterCheck = await bridge.enqueueSetChecked('srv:10', true);
    assert.equal(afterCheck.checkedItems.some((i) => i.serverItemId === 10), true);

    // Exercise dispose + re-init (route navigation away and back)
    bridge.dispose();
    const afterReInit = await bridge.init(null);
    assert.equal(afterReInit.hasSnapshot, true);
});

test('shopping-wasm-bridge awaits initial server snapshot when local IndexedDB has no snapshot yet', async () => {
    const memDb = createFullMemoryDb();
    const fetchFn = async () => ({
        ok: true,
        status: 200,
        json: async () => ({
            contractVersion: 1,
            datasetId: 'ds_fresh',
            syncEpoch: 'ep_1',
            serverRevision: 4,
            items: [
                { id: 1, name: 'Ägg', displayText: '6 st Ägg', quantity: 6, unit: 'st', isChecked: false, sortOrder: 1 }
            ]
        })
    });

    const store = new storeModule.ShoppingOfflineStore(memDb, { navigatorObj: null, broadcastChannel: null });
    const syncEngine = new engineModule.ShoppingSyncEngine(store, { fetchFn, navigatorObj: null, documentObj: null, windowObj: null });
    const bridge = bridgeModule.createShoppingWasmBridge({
        db: memDb,
        store,
        syncEngine,
        windowObj: null,
        documentObj: null,
        navigatorObj: { onLine: true }
    });

    const state = await bridge.init(null);
    assert.equal(state.hasSnapshot, true);
    assert.equal(state.uncheckedItems.length, 1);
    assert.equal(state.uncheckedItems[0].name, 'Ägg');

    // Exercise dismissConflict against real ShoppingOfflineStore.dismissConflictReview
    memDb._stores.conflictReviews.set('shopping:rev_1', {
        reviewId: 'shopping:rev_1',
        module: 'shopping',
        outcome: 'conflict_deleted',
        message: 'Borttagen'
    });
    const afterDismiss = await bridge.dismissConflict('shopping:rev_1');
    assert.equal(afterDismiss.conflicts.length, 0);
});

test('SHOP-OFFLINE-1: Android lie-fi (navigator.onLine=true, serverReachable=false) preserves everSubmitted=false and local edit/delete', async () => {
    const db = createFullMemoryDb();
    const store = new storeModule.ShoppingOfflineStore(db, { navigatorObj: null, broadcastChannel: null });
    await store.saveServerSnapshot({
        datasetId: 'ds-1',
        syncEpoch: 'ep-1',
        serverRevision: 1,
        items: []
    });

    let fetchCount = 0;
    const engine = new engineModule.ShoppingSyncEngine(store, {
        fetchFn: async () => {
            fetchCount++;
            throw new TypeError('Failed to fetch');
        },
        navigatorObj: { onLine: true },
        documentObj: null
    });

    const bridge = bridgeModule.createShoppingWasmBridge({
        db,
        store,
        syncEngine: engine,
        recoveryProbeDelaysMs: [60000],
        windowObj: null,
        documentObj: null,
        navigatorObj: { onLine: true }
    });

    // Initial sync fails -> serverReachable becomes false
    await bridge.init(null);
    await new Promise((r) => setTimeout(r, 30));
    const fetchCountBeforeAdd = fetchCount;

    // Add item while navigator.onLine=true but serverReachable=false
    const afterAdd = await bridge.enqueueAddItem('Mjölk');
    await new Promise((r) => setTimeout(r, 30));
    assert.equal(fetchCount, fetchCountBeforeAdd, 'must not dispatch sync when serverReachable is false');
    assert.equal(afterAdd.uncheckedItems[0].canMutateLocally, true);

    const rawAfterAdd = await store.readState();
    assert.equal(rawAfterAdd.pendingOps[0].everSubmitted, false, 'everSubmitted must remain false offline');

    const editRes = await bridge.updateLocalItem(afterAdd.uncheckedItems[0].localItemId, '2 l mjölk');
    assert.equal(editRes.success, true);
    assert.equal(editRes.state.uncheckedItems[0].name, '2 l mjölk');

    const delRes = await bridge.deleteLocalItem(afterAdd.uncheckedItems[0].localItemId);
    assert.equal(delRes.success, true);
    assert.equal(delRes.state.uncheckedItems.length, 0);
    bridge.dispose();
});

test('SHOP-UX-1: bridge enqueueSetUrgent updates item isUrgent immediately and syncs when online', async () => {
    const db = createFullMemoryDb();
    const store = new storeModule.ShoppingOfflineStore(db, { navigatorObj: { onLine: true }, broadcastChannel: null });
    await store.saveServerSnapshot({
        contractVersion: 1,
        datasetId: 'ds-1',
        syncEpoch: 'ep-1',
        serverRevision: 1,
        items: [{ id: 1, name: 'Mjölk', displayText: 'Mjölk', isChecked: false, isUrgent: false, sortOrder: 1 }]
    });

    const sentOps = [];
    const fetchFn = async (url, init) => {
        if (url.includes('/sync/operations')) {
            const body = JSON.parse(init.body);
            sentOps.push(...body.operations);
            return {
                ok: true,
                status: 200,
                json: async () => ({
                    status: 'ok',
                    datasetId: 'ds-1',
                    syncEpoch: 'ep-1',
                    serverRevision: 2,
                    lastAcceptedClientSeq: body.operations[body.operations.length - 1].seq,
                    results: body.operations.map((o) => ({ opId: o.opId, seq: o.seq, outcome: 'applied', serverItemId: 1 })),
                    snapshot: {
                        contractVersion: 1,
                        datasetId: 'ds-1',
                        syncEpoch: 'ep-1',
                        serverRevision: 2,
                        items: [{ id: 1, name: 'Mjölk', displayText: 'Mjölk', isChecked: false, isUrgent: true, sortOrder: 1 }]
                    }
                })
            };
        }
        return {
            ok: true,
            status: 200,
            json: async () => ({
                contractVersion: 1,
                datasetId: 'ds-1',
                syncEpoch: 'ep-1',
                serverRevision: 1,
                items: [{ id: 1, name: 'Mjölk', displayText: 'Mjölk', isChecked: false, isUrgent: false, sortOrder: 1 }]
            })
        };
    };

    const syncEngine = new engineModule.ShoppingSyncEngine(store, {
        fetchFn,
        navigatorObj: { onLine: true },
        documentObj: { visibilityState: 'visible' }
    });
    const bridge = bridgeModule.createShoppingWasmBridge({
        db,
        store,
        syncEngine,
        navigatorObj: { onLine: true },
        documentObj: { visibilityState: 'visible' },
        windowObj: null
    });

    await bridge.init(null);
    await bridge.syncNow(true);
    const afterUrgent = await bridge.enqueueSetUrgent('srv:1', true);
    assert.equal(afterUrgent.uncheckedItems[0].isUrgent, true);

    await bridge.syncNow(false);
    assert.equal(sentOps.length, 1);
    assert.equal(sentOps[0].type, 'set_urgent');
    assert.equal(sentOps[0].desiredUrgent, true);
    bridge.dispose();
});

async function runAllTests() {
    const baseDir = path.resolve(__dirname, '../../../src/Phew.Web/wwwroot/js/offline');
    bridgeModule = await import(pathToFileURL(path.join(baseDir, 'shopping-wasm-bridge.js')).href);
    storeModule = await import(pathToFileURL(path.join(baseDir, 'shopping-offline-store.js')).href);
    engineModule = await import(pathToFileURL(path.join(baseDir, 'shopping-sync-engine.js')).href);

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
