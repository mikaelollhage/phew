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

function createInMemoryShoppingStore(initialSnapshot) {
    const state = {
        snapshot: initialSnapshot,
        pendingOps: [],
        meta: {
            module: 'shopping',
            clientId: 'client-1',
            nextSeq: 1,
            lastAcceptedClientSeq: 0,
            contextGeneration: 1,
            datasetId: initialSnapshot.datasetId,
            syncEpoch: initialSnapshot.syncEpoch
        },
        mappings: [],
        conflicts: []
    };

    return {
        async readState() {
            return JSON.parse(JSON.stringify(state));
        },
        onExternalChange() {
            return () => {};
        },
        async saveServerSnapshot(rawSnapshot) {
            state.snapshot = {
                module: 'shopping',
                contractVersion: 1,
                datasetId: rawSnapshot.datasetId,
                syncEpoch: rawSnapshot.syncEpoch,
                serverRevision: rawSnapshot.serverRevision,
                items: rawSnapshot.items || []
            };
            return { accepted: true, reason: null };
        },
        async enqueueAddItem(rawText) {
            const seq = state.meta.nextSeq++;
            const op = {
                opId: `op-${seq}`,
                module: 'shopping',
                seq,
                type: 'add_item',
                localItemId: `loc-${seq}`,
                rawText,
                itemLabel: rawText,
                createdAt: new Date().toISOString()
            };
            state.pendingOps.push(op);
            return { op, meta: state.meta };
        },
        async applySyncBatchResponse(sentOps, response) {
            const sentIds = new Set((sentOps || []).map((o) => o.opId));
            state.pendingOps = state.pendingOps.filter((o) => !sentIds.has(o.opId));
            if (response && response.snapshot) {
                await this.saveServerSnapshot(response.snapshot);
            }
            return { applied: true, reason: null, newConflicts: [] };
        }
    };
}

function createFakeEventTarget() {
    const listeners = new Map();
    return {
        addEventListener(type, fn) {
            if (!listeners.has(type)) listeners.set(type, new Set());
            listeners.get(type).add(fn);
        },
        removeEventListener(type, fn) {
            listeners.get(type)?.delete(fn);
        },
        dispatchEvent(evt) {
            for (const fn of listeners.get(evt.type) || []) {
                fn(evt);
            }
        }
    };
}

async function waitFor(predicate, timeoutMs = 1500) {
    const start = Date.now();
    while (Date.now() - start < timeoutMs) {
        if (predicate()) return;
        await new Promise((r) => setTimeout(r, 10));
    }
    throw new Error('Timed out waiting for condition');
}

test('bridge-to-engine contract recovers automatically when server returns while navigator.onLine stays true', async () => {
    const engineUrl = pathToFileURL(path.resolve(__dirname, '../../../src/Phew.Web/wwwroot/js/offline/shopping-sync-engine.js')).href;
    const bridgeUrl = pathToFileURL(path.resolve(__dirname, '../../../src/Phew.Web/wwwroot/poc/poc-shopping-bridge.js')).href;

    const { SYNC_EVENTS, ShoppingSyncEngine } = await import(engineUrl);
    const { createPocShoppingBridge } = await import(bridgeUrl);

    assert.equal(SYNC_EVENTS.STARTED, 'sync_started');
    assert.equal(SYNC_EVENTS.COMPLETED, 'sync_completed');
    assert.equal(SYNC_EVENTS.FAILED, 'sync_failed');

    let serverReachableOnWire = true;
    let currentRevision = 1;
    const serverItems = [];

    const fetchFn = async (url, options = {}) => {
        if (!serverReachableOnWire) {
            throw new TypeError('Failed to fetch');
        }
        if (url.includes('/snapshot')) {
            return {
                ok: true,
                status: 200,
                json: async () => ({
                    contractVersion: 1,
                    datasetId: 'ds-1',
                    syncEpoch: 'ep-1',
                    serverRevision: currentRevision,
                    items: serverItems
                })
            };
        }
        if (url.includes('/operations') && options.method === 'POST') {
            const body = JSON.parse(options.body);
            currentRevision++;
            for (const op of body.operations) {
                if (op.type === 'add_item') {
                    serverItems.push({ id: serverItems.length + 1, displayText: op.rawText, name: op.rawText, isChecked: false });
                }
            }
            return {
                ok: true,
                status: 200,
                json: async () => ({
                    status: 'ok',
                    datasetId: 'ds-1',
                    syncEpoch: 'ep-1',
                    lastAcceptedClientSeq: body.operations[body.operations.length - 1].seq,
                    results: body.operations.map((op) => ({ opId: op.opId, seq: op.seq, outcome: 'applied' })),
                    snapshot: {
                        contractVersion: 1,
                        datasetId: 'ds-1',
                        syncEpoch: 'ep-1',
                        serverRevision: currentRevision,
                        items: serverItems
                    }
                })
            };
        }
        throw new Error(`Unexpected fetch: ${url}`);
    };

    const windowTarget = createFakeEventTarget();
    const documentTarget = Object.assign(createFakeEventTarget(), { visibilityState: 'visible' });
    const connectionTarget = createFakeEventTarget();
    const navigatorObj = { onLine: true, connection: connectionTarget };

    let eventSourceInstances = 0;
    let eventSourceCloses = 0;
    class FakeEventSource {
        constructor() {
            eventSourceInstances++;
            this.readyState = 1;
        }
        addEventListener() {}
        close() {
            this.readyState = 2;
            eventSourceCloses++;
        }
    }

    const store = createInMemoryShoppingStore({
        module: 'shopping',
        contractVersion: 1,
        datasetId: 'ds-1',
        syncEpoch: 'ep-1',
        serverRevision: 1,
        items: []
    });
    const syncEngine = new ShoppingSyncEngine(store, { fetchFn, navigatorObj, documentObj: documentTarget, windowObj: windowTarget });

    const bridgeUpdates = [];
    const dotNetRef = {
        async invokeMethodAsync(method, dto) {
            if (method === 'OnBridgeStateUpdatedAsync') {
                bridgeUpdates.push(dto);
            }
        }
    };

    const bridge = createPocShoppingBridge({
        store,
        syncEngine,
        windowObj: windowTarget,
        documentObj: documentTarget,
        navigatorObj,
        EventSourceCtor: FakeEventSource,
        recoveryProbeDelaysMs: [20, 40]
    });

    await bridge.initialize(dotNetRef);
    await waitFor(() => bridgeUpdates.some((u) => u.checkedServerOnce && u.serverReachable === true && !u.isSyncing));
    assert.ok(eventSourceInstances >= 1);

    // Server becomes unreachable while browser stays online (navigator.onLine === true)
    serverReachableOnWire = false;
    await bridge.enqueueAddItem('2 l mjölk');

    await waitFor(() => {
        const last = bridgeUpdates[bridgeUpdates.length - 1];
        return last && last.serverReachable === false && last.pendingCount === 1;
    });
    assert.ok(eventSourceCloses >= 1, 'SSE should close when server becomes unreachable');

    // Server returns WITHOUT any browser 'online' event
    const instancesBeforeRecovery = eventSourceInstances;
    serverReachableOnWire = true;

    await waitFor(() => {
        const last = bridgeUpdates[bridgeUpdates.length - 1];
        return last && last.serverReachable === true && last.pendingCount === 0 && !last.isSyncing;
    });

    assert.ok(eventSourceInstances > instancesBeforeRecovery, 'SSE should re-open automatically on recovery');
    const finalState = await bridge.getState();
    assert.equal(finalState.serverReachable, true);
    assert.equal(finalState.pendingCount, 0);
    assert.equal(finalState.uncheckedItems.length, 1);
    assert.equal(finalState.uncheckedItems[0].name, '2 l mjölk');

    bridge.dispose();
});

test('navigator.connection change triggers immediate sync when server was unreachable', async () => {
    const engineUrl = pathToFileURL(path.resolve(__dirname, '../../../src/Phew.Web/wwwroot/js/offline/shopping-sync-engine.js')).href;
    const bridgeUrl = pathToFileURL(path.resolve(__dirname, '../../../src/Phew.Web/wwwroot/poc/poc-shopping-bridge.js')).href;

    const { ShoppingSyncEngine } = await import(engineUrl);
    const { createPocShoppingBridge } = await import(bridgeUrl);

    let serverReachableOnWire = false;
    const fetchFn = async (url) => {
        if (!serverReachableOnWire) throw new TypeError('Failed to fetch');
        return {
            ok: true,
            status: 200,
            json: async () => ({
                contractVersion: 1,
                datasetId: 'ds-1',
                syncEpoch: 'ep-1',
                serverRevision: 2,
                items: []
            })
        };
    };

    const windowTarget = createFakeEventTarget();
    const documentTarget = Object.assign(createFakeEventTarget(), { visibilityState: 'visible' });
    const connectionTarget = createFakeEventTarget();
    const navigatorObj = { onLine: true, connection: connectionTarget };
    const store = createInMemoryShoppingStore({
        module: 'shopping',
        contractVersion: 1,
        datasetId: 'ds-1',
        syncEpoch: 'ep-1',
        serverRevision: 1,
        items: []
    });
    const syncEngine = new ShoppingSyncEngine(store, { fetchFn, navigatorObj, documentObj: documentTarget, windowObj: windowTarget });

    const bridgeUpdates = [];
    const bridge = createPocShoppingBridge({
        store,
        syncEngine,
        windowObj: windowTarget,
        documentObj: documentTarget,
        navigatorObj,
        EventSourceCtor: null,
        recoveryProbeDelaysMs: [60000]
    });

    await bridge.initialize({
        async invokeMethodAsync(_m, dto) {
            bridgeUpdates.push(dto);
        }
    });
    await waitFor(() => bridgeUpdates.some((u) => u.checkedServerOnce && u.serverReachable === false));

    // Simulate Wi-Fi -> LAN/Wi-Fi switch via navigator.connection change (no 'online' event)
    serverReachableOnWire = true;
    connectionTarget.dispatchEvent({ type: 'change' });

    await waitFor(() => {
        const last = bridgeUpdates[bridgeUpdates.length - 1];
        return last && last.serverReachable === true && last.serverRevision === 2;
    });

    bridge.dispose();
});
