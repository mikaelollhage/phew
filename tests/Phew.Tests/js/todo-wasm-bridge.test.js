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

    const makeRequest = (value) => {
        const req = {};
        queueMicrotask(() => {
            req.result = value;
            if (typeof req.onsuccess === 'function') req.onsuccess({ target: req });
        });
        return req;
    };

    const db = {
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
                    throw new Error(`Unknown store: ${name}`);
                }
            };
        }
    };

    return {
        open: async () => db,
        _snapshots: snapshots,
        _pendingOps: pendingOps,
        _conflictReviews: conflictReviews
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
