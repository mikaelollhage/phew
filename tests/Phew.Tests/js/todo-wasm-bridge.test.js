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
    assert.equal(legacyItem.canMutateLocally, true);
    const legacyEdit = await bridge.updateLocalItem('legacy_loc', 'Ändrad');
    assert.equal(legacyEdit.success, true);
    assert.equal(memDb._pendingOps.get('legacy_op').title, 'Legacy todo', 'submitted legacy op must remain immutable');
    assert.ok(Array.from(memDb._pendingOps.values()).some((o) => o.type === 'update_item' && o.localItemId === 'legacy_loc' && o.title === 'Ändrad'));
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

test('TODO-OFFLINE-1: Android lie-fi (navigator.onLine=true, serverReachable=false) preserves everSubmitted=false and local edit/delete', async () => {
    global.navigator = { onLine: true };
    const memDb = createMemoryDb();
    memDb._snapshots.set('todo', {
        module: 'todo',
        version: 1,
        restoreGeneration: 1,
        lists: [{ id: 1, name: 'Hemma', items: [] }]
    });

    let fetchCalls = 0;
    const bridge = bridgeModule.createTodoWasmBridge({
        db: memDb,
        broadcastChannel: null,
        fetch: async () => {
            fetchCalls++;
            throw new TypeError('Failed to fetch');
        }
    });

    await bridge.init({ invokeMethodAsync: async () => {} });
    const afterInit = await bridge.syncNow(true);
    assert.equal(afterInit.serverReachable, false, 'failed initial sync must mark serverReachable=false');

    const callsBeforeEnqueue = fetchCalls;
    const afterAdd = await bridge.enqueueAddItem(1, 'Mjölk', null, 1);
    assert.equal(fetchCalls, callsBeforeEnqueue, 'must not call fetch during lie-fi when serverReachable=false');
    const localItem = afterAdd.lists[0].items.find((i) => i.isLocalOnly);
    assert.ok(localItem, 'local item must exist');
    assert.equal(localItem.canMutateLocally, true, 'everSubmitted must remain false during lie-fi');

    const editRes = await bridge.updateLocalItem(localItem.localItemId, 'Havremjölk', null);
    assert.equal(editRes.success, true, 'local edit must succeed during lie-fi');
    assert.equal(editRes.state.lists[0].items[0].title, 'Havremjölk');
    bridge.dispose();
});

test('TODO-FIX-2: online creation sets isOfflinePending=false (no flashing Lokal), offline creation sets isOfflinePending=true', async () => {
    global.navigator = { onLine: true };
    const memDb = createMemoryDb();
    memDb._snapshots.set('todo', {
        module: 'todo',
        version: 1,
        restoreGeneration: 1,
        lists: [{ id: 1, name: 'Hemma', items: [] }]
    });

    let resolvePost;
    let postDone = false;
    const bridge = bridgeModule.createTodoWasmBridge({
        db: memDb,
        broadcastChannel: null,
        fetch: async (url) => {
            if (url === '/api/v1/todo/items') {
                await new Promise((r) => { resolvePost = r; });
                postDone = true;
                return { ok: true, status: 200, json: async () => ({ id: 501, todoListId: 1, title: 'Online-uppgift', isCompleted: false, sortOrder: 1 }) };
            }
            return {
                ok: true,
                status: 200,
                json: async () => ({
                    version: 2,
                    restoreGeneration: 1,
                    lists: [{ id: 1, name: 'Hemma', items: postDone ? [{ id: 501, todoListId: 1, title: 'Online-uppgift', isCompleted: false, sortOrder: 1 }] : [] }]
                })
            };
        }
    });

    await bridge.init({ invokeMethodAsync: async () => {} });
    await bridge.syncNow(true);
    const optimistic = await bridge.enqueueAddItem(1, 'Online-uppgift', null, 1);
    const pendingOnlineItem = optimistic.lists[0].items[0];
    assert.equal(pendingOnlineItem.isLocalOnly, true);
    assert.equal(pendingOnlineItem.isOfflinePending, false, 'online creation must NOT flash Lokal');
    if (resolvePost) resolvePost();
    await bridge.syncNow(false);

    // Now go offline and create a task
    global.navigator = { onLine: false };
    await bridge.enqueueAddItem(1, 'Offline-uppgift', null, 1);
    const offlineState = await bridge.getState();
    const offlineItem = offlineState.lists[0].items.find((i) => i.title === 'Offline-uppgift');
    assert.equal(offlineItem.isOfflinePending, true, 'offline creation MUST show Lokal');
    bridge.dispose();
});

test('TODO-FIX-4: submitted and mapped local tasks support multiple offline edits, delete without resurrection, and sync cleanly', async () => {
    global.navigator = { onLine: true };
    const memDb = createMemoryDb();
    memDb._snapshots.set('todo', {
        module: 'todo',
        version: 1,
        restoreGeneration: 1,
        lists: [{ id: 1, name: 'Hemma', items: [] }]
    });

    const requests = [];
    let failNetwork = false;
    const bridge = bridgeModule.createTodoWasmBridge({
        db: memDb,
        broadcastChannel: null,
        fetch: async (url, init) => {
            if (failNetwork) throw new TypeError('Network lost');
            requests.push({ url, method: init?.method || 'GET', body: init?.body ? JSON.parse(init.body) : null });
            if (url === '/api/v1/todo/items') {
                return { ok: true, status: 200, json: async () => ({ id: 801, todoListId: 1, title: 'Skapad', isCompleted: false, sortOrder: 1 }) };
            }
            if (url === '/api/v1/todo/items/801' && init?.method === 'PUT') {
                return { ok: true, status: 200, json: async () => ({ id: 801, todoListId: 1, title: 'Redigerad 2', isCompleted: false, sortOrder: 1 }) };
            }
            if (url.startsWith('/api/v1/todo/items/801') && init?.method === 'DELETE') {
                return { ok: true, status: 200, json: async () => ({ deleted: true }) };
            }
            return { ok: true, status: 200, json: async () => ({ version: 3, restoreGeneration: 1, lists: [{ id: 1, name: 'Hemma', items: [] }] }) };
        }
    });

    await bridge.init({ invokeMethodAsync: async () => {} });
    await bridge.syncNow(true);

    // Simulate interrupted sync: create offline, mark submitted, then edit twice & delete
    failNetwork = true;
    await bridge.enqueueAddItem(1, 'Skapad', null, 1);
    await bridge.syncNow(false); // marks add_item everSubmitted=true, then fails network

    const stateAfterFail = await bridge.getState();
    const local = stateAfterFail.lists[0].items[0];
    assert.equal(local.canMutateLocally, true, 'submitted uncertain local item must remain locally editable');

    const edit1 = await bridge.updateLocalItem(local.localItemId, 'Redigerad 1', 'Not');
    assert.equal(edit1.success, true);
    const edit2 = await bridge.updateLocalItem(local.localItemId, 'Redigerad 2', 'Not 2');
    assert.equal(edit2.success, true);
    assert.equal(edit2.state.lists[0].items[0].title, 'Redigerad 2');

    const delRes = await bridge.deleteLocalItem(local.localItemId);
    assert.equal(delRes.success, true);
    assert.equal(delRes.state.lists[0].items.length, 0, 'deleted item must not resurrect');

    // Reconnect and sync: add_item -> delete_item (no duplicate/resurrection)
    failNetwork = false;
    global.navigator = { onLine: true };
    const finalState = await bridge.syncNow(true);
    assert.equal(finalState.pendingCount, 0);
    assert.equal(finalState.lists[0].items.length, 0);
    assert.ok(requests.some((r) => r.method === 'DELETE' && r.url.startsWith('/api/v1/todo/items/801')));
    bridge.dispose();
});

test('TODO-FIX-8: batch sync endpoint flushes 10 ops in a single HTTP request and connection change triggers recovery', async () => {
    let connListener = null;
    global.navigator = {
        onLine: true,
        connection: {
            addEventListener: (ev, fn) => { if (ev === 'change') connListener = fn; },
            removeEventListener: () => { connListener = null; }
        }
    };
    const memDb = createMemoryDb();
    memDb._snapshots.set('todo', {
        module: 'todo',
        version: 1,
        restoreGeneration: 1,
        lists: [{ id: 1, name: 'Hemma', items: [] }]
    });

    let batchCalls = 0;
    let fail = true;
    const bridge = bridgeModule.createTodoWasmBridge({
        db: memDb,
        broadcastChannel: null,
        fetch: async (url, init) => {
            if (fail) throw new TypeError('Offline');
            if (url === '/api/v1/todo/sync/operations') {
                batchCalls++;
                const body = JSON.parse(init.body);
                return {
                    ok: true,
                    status: 200,
                    json: async () => ({
                        results: body.operations.map((o, idx) => ({ opId: o.opId, status: 'applied', statusCode: 200, localItemId: o.localItemId, serverItemId: 900 + idx })),
                        snapshot: { version: 5, restoreGeneration: 1, lists: [{ id: 1, name: 'Hemma', items: body.operations.map((o, idx) => ({ id: 900 + idx, todoListId: 1, title: o.title, isCompleted: false, sortOrder: idx + 1 })) }] }
                    })
                };
            }
            return { ok: true, status: 200, json: async () => ({ version: 1, restoreGeneration: 1, lists: [{ id: 1, name: 'Hemma', items: [] }] }) };
        }
    });

    await bridge.init({ invokeMethodAsync: async () => {} });
    for (let i = 0; i < 10; i++) {
        await bridge.enqueueAddItem(1, `Batch ${i}`, null, 1);
    }
    fail = false;
    assert.ok(connListener, 'navigator.connection change listener must be registered');
    connListener();
    await new Promise((r) => setTimeout(r, 30));
    const after = await bridge.getState();
    assert.equal(batchCalls, 1, '10 pending ops must flush in 1 single batch HTTP request');
    assert.equal(after.pendingCount, 0);
    assert.equal(after.lists[0].items.length, 10);
    bridge.dispose();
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
