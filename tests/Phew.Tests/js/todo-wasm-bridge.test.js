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

function createMemoryDb() {
    const snapshots = new Map();
    const pendingOps = new Map();
    const conflictReviews = new Map();
    const itemMappings = new Map();

    const makeRequest = (value) => {
        const req = {};
        queueMicrotask(() => {
            req.result = value;
            if (typeof req.onsuccess === 'function') req.onsuccess({ target: req });
        });
        return req;
    };

    const db = {
        objectStoreNames: {
            contains: (name) => ['snapshots', 'pendingOps', 'conflictReviews', 'itemMappings'].includes(name)
        },
        transaction() {
            return {
                objectStore(name) {
                    if (name === 'snapshots') {
                        return {
                            get: (key) => makeRequest(snapshots.get(key) || null),
                            put: (val) => {
                                snapshots.set(val.module, clone(val));
                                return makeRequest(val.module);
                            }
                        };
                    }
                    if (name === 'pendingOps') {
                        return {
                            add: (op) => {
                                pendingOps.set(op.opId, clone(op));
                                return makeRequest(op.opId);
                            },
                            put: (op) => {
                                pendingOps.set(op.opId, clone(op));
                                return makeRequest(op.opId);
                            },
                            delete: (opId) => {
                                pendingOps.delete(opId);
                                return makeRequest(undefined);
                            },
                            index: () => ({
                                getAll: () => makeRequest([...pendingOps.values()].map((o) => clone(o)))
                            })
                        };
                    }
                    if (name === 'conflictReviews') {
                        return {
                            put: (val) => {
                                conflictReviews.set(val.reviewId, clone(val));
                                return makeRequest(val.reviewId);
                            },
                            delete: (reviewId) => {
                                conflictReviews.delete(reviewId);
                                return makeRequest(undefined);
                            },
                            index: () => ({
                                getAll: () => makeRequest([...conflictReviews.values()].map((c) => clone(c)))
                            })
                        };
                    }
                    if (name === 'itemMappings') {
                        return {
                            put: (val) => {
                                itemMappings.set(val.key, clone(val));
                                return makeRequest(val.key);
                            },
                            index: () => ({
                                getAll: () => makeRequest([...itemMappings.values()].map((m) => clone(m)))
                            })
                        };
                    }
                    throw new Error(`Unknown store: ${name}`);
                }
            };
        }
    };

    return {
        open: async () => db,
        _snapshots: snapshots,
        _pendingOps: pendingOps,
        _conflictReviews: conflictReviews,
        _itemMappings: itemMappings
    };
}

let bridgeModule;

test('deriveTodoState overlays pending add_item and set_completed operations deterministically', async () => {
    const snapshot = {
        version: 3,
        restoreGeneration: 1,
        lists: [
            { id: 1, name: 'Hemma', items: [{ id: 10, todoListId: 1, title: 'Diska', isCompleted: false, sortOrder: 1 }] }
        ]
    };
    const pendingOps = [
        { opId: 'op1', seq: 1, type: 'add_item', todoListId: 1, localItemId: 'loc1', title: 'Städa' },
        { opId: 'op2', seq: 2, type: 'set_completed', todoListId: 1, localItemId: 'loc1', isCompleted: true }
    ];

    const state = bridgeModule.deriveTodoState(snapshot, pendingOps, { hasConflict: false });
    assert.equal(state.hasSnapshot, true);
    assert.equal(state.pendingCount, 2);
    assert.equal(state.lists[0].items.length, 2);
    const added = state.lists[0].items.find((i) => i.title === 'Städa');
    assert.ok(added);
    assert.equal(added.isCompleted, true);
    assert.equal(added.isLocalOnly, true);
});

test('todo-wasm-bridge preserves rejected 4xx/409 op persistently without blocking subsequent queued ops', async () => {
    const memDb = createMemoryDb();
    memDb._snapshots.set('todo', {
        module: 'todo',
        version: 1,
        restoreGeneration: 1,
        lists: [{ id: 1, name: 'Hemma', items: [] }]
    });

    const sentBodies = [];
    const serverItems = [];
    const bridge = bridgeModule.createTodoWasmBridge({
        db: memDb,
        broadcastChannel: null,
        fetch: async (url, init) => {
            if (url === '/api/v1/todo/items') {
                const body = JSON.parse(init.body);
                sentBodies.push(body);
                if (body.title === 'Avvisad-uppgift') {
                    return {
                        ok: false,
                        status: 400,
                        json: async () => ({ error: 'Ogiltig lista för uppgiften.' })
                    };
                }
                const created = { id: 100 + serverItems.length, todoListId: body.todoListId, title: body.title, isCompleted: false, sortOrder: 1 };
                serverItems.push(created);
                return {
                    ok: true,
                    status: 200,
                    json: async () => created
                };
            }
            return {
                ok: true,
                status: 200,
                json: async () => ({
                    version: 2,
                    restoreGeneration: 2,
                    lists: [{ id: 1, name: 'Hemma', items: serverItems }]
                })
            };
        }
    });

    await bridge.enqueueAddItem(1, 'Avvisad-uppgift', 'Viktig anteckning', 1);
    await bridge.enqueueAddItem(1, 'Giltig-uppgift', null, 1);
    const afterSync = await bridge.syncNow(false);

    assert.equal(sentBodies.length, 2, 'Both queued ops must be attempted so a rejected op does not block later ops');
    assert.ok(sentBodies[0].clientOperationId, 'clientOperationId must be sent for idempotency');
    assert.equal(afterSync.pendingCount, 0, 'Rejected op moves to persistent conflictReviews; valid op succeeds');
    assert.equal(afterSync.conflicts.length, 1, 'Rejected op must be preserved in conflicts');
    assert.equal(afterSync.conflicts[0].title, 'Avvisad-uppgift');
    assert.equal(afterSync.conflicts[0].notes, 'Viktig anteckning');
    assert.equal(afterSync.conflicts[0].statusCode, 400);
    assert.equal(afterSync.conflicts[0].message, 'Ogiltig lista för uppgiften.');
    assert.equal(serverItems.length, 1, 'Subsequent valid op must still sync');
    assert.equal(serverItems[0].title, 'Giltig-uppgift');

    // Simulate full page reload with a brand-new bridge instance against the same IndexedDB
    const reloadedBridge = bridgeModule.createTodoWasmBridge({
        db: memDb,
        broadcastChannel: null,
        fetch: async () => ({
            ok: true,
            status: 200,
            json: async () => ({ version: 2, restoreGeneration: 2, lists: [{ id: 1, name: 'Hemma', items: serverItems }] })
        })
    });
    const reloadedState = await reloadedBridge.getState();
    assert.equal(reloadedState.conflicts.length, 1, 'Rejected op must persist across reloads');
    assert.equal(reloadedState.conflicts[0].title, 'Avvisad-uppgift');
});

test('todo-wasm-bridge retryConflict re-enqueues preserved payload and dismissConflict removes it', async () => {
    const memDb = createMemoryDb();
    memDb._snapshots.set('todo', {
        module: 'todo',
        version: 1,
        restoreGeneration: 1,
        lists: [{ id: 1, name: 'Hemma', items: [] }]
    });

    let failFirst = true;
    const accepted = [];
    const bridge = bridgeModule.createTodoWasmBridge({
        db: memDb,
        broadcastChannel: null,
        fetch: async (url, init) => {
            if (url === '/api/v1/todo/items') {
                const body = JSON.parse(init.body);
                if (failFirst) {
                    failFirst = false;
                    return {
                        ok: false,
                        status: 409,
                        json: async () => ({ error: 'Säkerhetskopia återställd.' })
                    };
                }
                const created = { id: 201, todoListId: body.todoListId, title: body.title, notes: body.notes, isCompleted: false, sortOrder: 1 };
                accepted.push(body);
                return { ok: true, status: 200, json: async () => created };
            }
            return {
                ok: true,
                status: 200,
                json: async () => ({
                    version: 3,
                    restoreGeneration: 2,
                    lists: [{ id: 1, name: 'Hemma', items: accepted.length ? [{ id: 201, todoListId: 1, title: 'Återförsök', isCompleted: false, sortOrder: 1 }] : [] }]
                })
            };
        }
    });

    await bridge.enqueueAddItem(1, 'Återförsök', 'Behåll denna text', 1);
    const rejectedState = await bridge.syncNow(false);
    assert.equal(rejectedState.conflicts.length, 1);
    assert.equal(rejectedState.hasConflict, true);
    const reviewId = rejectedState.conflicts[0].reviewId;

    const afterRetry = await bridge.retryConflict(reviewId);
    assert.equal(afterRetry.conflicts.length, 0);
    assert.equal(accepted.length, 1);
    assert.equal(accepted[0].title, 'Återförsök');
    assert.equal(accepted[0].notes, 'Behåll denna text');
    assert.equal(accepted[0].expectedRestoreGeneration, 2, 'Retry should use latest restoreGeneration');

    // Add another conflict directly to verify dismissConflict
    memDb._conflictReviews.set('manual_review_1', {
        reviewId: 'manual_review_1',
        module: 'todo',
        opType: 'add_item',
        todoListId: 1,
        title: 'Avfärda mig',
        statusCode: 400,
        message: 'Fel',
        createdAt: new Date().toISOString()
    });
    const beforeDismiss = await bridge.getState();
    assert.equal(beforeDismiss.conflicts.length, 1);
    const afterDismiss = await bridge.dismissConflict('manual_review_1');
    assert.equal(afterDismiss.conflicts.length, 0);
});

test('todo-wasm-bridge treats network fetch failure as offline (lastError=null) and HTTP 500 as server error', async () => {
    const memDb = createMemoryDb();
    memDb._snapshots.set('todo', {
        module: 'todo',
        version: 1,
        restoreGeneration: 1,
        lists: [{ id: 1, name: 'Hemma', items: [] }],
        updatedAt: '2026-12-06T18:30:00.000Z'
    });

    // Network failure (e.g. Android on 5G outside LAN while navigator.onLine === true)
    const offlineBridge = bridgeModule.createTodoWasmBridge({
        db: memDb,
        broadcastChannel: null,
        fetch: async () => {
            throw new TypeError('Failed to fetch');
        }
    });

    const networkFailedState = await offlineBridge.syncNow(true);
    assert.equal(networkFailedState.serverReachable, false, 'Network failure must mark server unreachable');
    assert.equal(networkFailedState.lastError, null, 'Network failure must NOT set a Todo-specific lastError that overrides global offline banner');
    assert.equal(networkFailedState.lastSyncedAt, '2026-12-06T18:30:00.000Z', 'Existing snapshot lastSyncedAt must be preserved');

    // Genuine HTTP 500 error while server responds
    const serverErrBridge = bridgeModule.createTodoWasmBridge({
        db: memDb,
        broadcastChannel: null,
        fetch: async () => ({
            ok: false,
            status: 500,
            json: async () => ({ error: 'Internal Server Error' })
        })
    });

    const httpErrorState = await serverErrBridge.syncNow(true);
    assert.equal(httpErrorState.serverReachable, true, 'HTTP 500 means server responded and is reachable');
    assert.ok(httpErrorState.lastError, 'Genuine HTTP 500 should surface a Todo sync error');
});

test('OFFLINE-FINAL-1B: unsent local todo supports edit, delete with cascade, undo, and blocks legacy/submitted mutations', async () => {
    const memDb = createMemoryDb();
    memDb._snapshots.set('todo', {
        module: 'todo',
        version: 1,
        restoreGeneration: 1,
        lists: [{ id: 1, name: 'Hemma', items: [] }]
    });

    const bridge = bridgeModule.createTodoWasmBridge({
        db: memDb,
        broadcastChannel: null,
        fetch: null
    });

    const addedState = await bridge.enqueueAddItem(1, 'Ring tandlkar', null, 1);
    const localItem = addedState.lists[0].items[0];
    assert.equal(localItem.isLocalOnly, true);
    assert.equal(localItem.canMutateLocally, true);

    // Complete local item, then edit title & notes
    await bridge.enqueueSetCompleted(1, localItem.id, localItem.localItemId, true, 1);
    const editRes = await bridge.updateLocalItem(localItem.localItemId, 'Ring tandläkare', 'Boka tid kl 10');
    assert.equal(editRes.success, true);
    const editedItem = editRes.state.lists[0].items[0];
    assert.equal(editedItem.title, 'Ring tandläkare');
    assert.equal(editedItem.notes, 'Boka tid kl 10');
    assert.equal(editedItem.isCompleted, true);

    // Delete local item: cascades dependent set_completed
    const delRes = await bridge.deleteLocalItem(localItem.localItemId);
    assert.equal(delRes.success, true);
    assert.equal(delRes.title, 'Ring tandläkare');
    assert.equal(delRes.notes, 'Boka tid kl 10');
    assert.equal(delRes.wasCompleted, true);
    assert.equal(delRes.state.pendingCount, 0);
    assert.equal(delRes.state.lists[0].items.length, 0);

    // Undo local delete: creates fresh add_item + set_completed with new localItemId
    const restoredState = await bridge.restoreLocalDeletedItem(1, delRes.title, delRes.notes, delRes.wasCompleted, 1);
    assert.equal(restoredState.pendingCount, 2);
    assert.equal(restoredState.lists[0].items.length, 1);
    assert.notEqual(restoredState.lists[0].items[0].localItemId, localItem.localItemId);
    assert.equal(restoredState.lists[0].items[0].isCompleted, true);
    assert.equal(restoredState.lists[0].items[0].canMutateLocally, true);

    // Legacy op without everSubmitted must be conservatively immutable
    memDb._pendingOps.set('legacy_op', {
        opId: 'legacy_op',
        module: 'todo',
        seq: 99,
        type: 'add_item',
        todoListId: 1,
        localItemId: 'legacy_loc',
        title: 'Legacy todo'
    });
    const legacyState = await bridge.getState();
    const legacyItem = legacyState.lists[0].items.find((i) => i.localItemId === 'legacy_loc');
    assert.equal(legacyItem.canMutateLocally, false);
    const legacyEdit = await bridge.updateLocalItem('legacy_loc', 'Ändrad');
    assert.equal(legacyEdit.success, false);
    assert.equal(legacyEdit.reason, 'already_submitted');
});

test('OFFLINE-FINAL-1B: Todo persists localItemId->serverItemId in ITEM_MAPPINGS across transient failure and handles BroadcastChannel', async () => {
    const memDb = createMemoryDb();
    memDb._snapshots.set('todo', {
        module: 'todo',
        version: 1,
        restoreGeneration: 1,
        lists: [{ id: 1, name: 'Hemma', items: [] }]
    });

    let completedCalls = 0;
    const bridge1 = bridgeModule.createTodoWasmBridge({
        db: memDb,
        broadcastChannel: null,
        fetch: async (url) => {
            if (url === '/api/v1/todo/items') {
                return { ok: true, status: 200, json: async () => ({ id: 777, todoListId: 1, title: 'Handla', isCompleted: false }) };
            }
            if (url === '/api/v1/todo/items/777/completed') {
                completedCalls++;
                if (completedCalls === 1) {
                    return { ok: false, status: 503, json: async () => ({ error: 'Transient error' }) };
                }
                return { ok: true, status: 200, json: async () => ({ id: 777, isCompleted: true }) };
            }
            return {
                ok: true,
                status: 200,
                json: async () => ({ version: 2, restoreGeneration: 1, lists: [{ id: 1, name: 'Hemma', items: [{ id: 777, todoListId: 1, title: 'Handla', isCompleted: true, sortOrder: 1 }] }] })
            };
        }
    });

    const added = await bridge1.enqueueAddItem(1, 'Handla', null, 1);
    const locId = added.lists[0].items[0].localItemId;
    await bridge1.enqueueSetCompleted(1, -1, locId, true, 1);

    // First sync: add_item succeeds (persisting ITEM_MAPPINGS), set_completed hits 503
    await bridge1.syncNow(false);
    assert.equal(completedCalls, 1);
    assert.equal(memDb._itemMappings.size, 1, 'localItemId -> serverItemId mapping must be persisted in IndexedDB');

    // Second sync (simulating reload with new bridge instance): set_completed resolves serverId 777 from ITEM_MAPPINGS
    const listeners = [];
    const fakeChannel = {
        addEventListener: (_type, fn) => listeners.push(fn),
        removeEventListener: (_type, fn) => {
            const idx = listeners.indexOf(fn);
            if (idx >= 0) listeners.splice(idx, 1);
        },
        postMessage: (msg) => {
            for (const fn of listeners) fn({ data: msg });
        }
    };
    let dotNetNotified = 0;
    const bridge2 = bridgeModule.createTodoWasmBridge({
        db: memDb,
        broadcastChannel: fakeChannel,
        fetch: async (url) => {
            if (url === '/api/v1/todo/items/777/completed') {
                completedCalls++;
                return { ok: true, status: 200, json: async () => ({ id: 777, isCompleted: true }) };
            }
            return {
                ok: true,
                status: 200,
                json: async () => ({ version: 2, restoreGeneration: 1, lists: [{ id: 1, name: 'Hemma', items: [{ id: 777, todoListId: 1, title: 'Handla', isCompleted: true, sortOrder: 1 }] }] })
            };
        }
    });
    await bridge2.init({ invokeMethodAsync: async () => { dotNetNotified++; } });
    const afterSecondSync = await bridge2.syncNow(false);
    assert.equal(completedCalls, 2);
    assert.equal(afterSecondSync.conflicts.length, 0, 'Must NOT produce a false 409 conflict after reload');
    assert.equal(afterSecondSync.pendingCount, 0);

    // BroadcastChannel message from another tab triggers dotNet refresh
    const beforeBroadcast = dotNetNotified;
    fakeChannel.postMessage({ module: 'todo', type: 'state_updated' });
    await new Promise((r) => setTimeout(r, 10));
    assert.ok(dotNetNotified > beforeBroadcast, 'BroadcastChannel state_updated must notify Blazor');
    bridge2.dispose();
});

async function runAllTests() {
    const modulePath = path.resolve(__dirname, '../../../src/Phew.Web/wwwroot/js/offline/todo-wasm-bridge.js');
    bridgeModule = await import(pathToFileURL(modulePath).href);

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
