'use strict';

const assert = require('assert').strict;
const fs = require('fs');
const path = require('path');
const vm = require('vm');

const scriptPath = path.resolve(__dirname, '../../../src/Phew.Web/wwwroot/js/calendar-push.js');
const scriptSource = fs.readFileSync(scriptPath, 'utf8');

const tests = [];
function test(name, fn) {
    tests.push({ name, fn });
}

test('only reminder requests include the device subscription auth key', async () => {
    const { api } = loadCalendarPushHarness({ permission: 'granted' });
    assert.equal((await api.getEnvironmentState()).auth, undefined);
    const device = await api.getEnvironmentState(true);
    assert.equal(device.endpoint, createFakeSubscription().endpoint);
    assert.equal(device.auth, 'BwcHBwcHBwcHBwcHBwcHBw');
});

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

function createStorage(initial = {}) {
    const store = new Map(Object.entries(initial));
    return {
        getItem: (key) => (store.has(key) ? store.get(key) : null),
        setItem: (key, val) => store.set(key, String(val)),
        removeItem: (key) => store.delete(key),
        dump: () => Object.fromEntries(store.entries())
    };
}

function createFakeSubscription(endpoint = 'https://fcm.googleapis.com/fcm/send/device-1') {
    const p256dhBytes = new Uint8Array(65);
    p256dhBytes[0] = 0x04;
    const authBytes = new Uint8Array(16).fill(7);
    return {
        endpoint,
        getKey: (name) => {
            if (name === 'p256dh') return p256dhBytes.buffer;
            if (name === 'auth') return authBytes.buffer;
            return null;
        }
    };
}

function loadCalendarPushHarness(options = {}) {
    const storage = options.storage || createStorage();
    const listeners = new Map();
    let requestPermissionCalls = 0;
    let subscribeCalls = 0;
    const fetchCalls = [];

    const subscription = options.subscription !== undefined ? options.subscription : createFakeSubscription();
    const registration = {
        pushManager: {
            getSubscription: async () => subscription,
            subscribe: async () => {
                subscribeCalls++;
                return subscription || createFakeSubscription();
            }
        }
    };

    const NotificationMock = {
        permission: options.permission || 'granted',
        requestPermission: async () => {
            requestPermissionCalls++;
            return NotificationMock.permission;
        }
    };

    const windowObj = {
        __phewDisableAutoPushReconcile: options.disableAutoReconcile !== false,
        localStorage: storage,
        navigator: {
            userAgent: 'Mozilla/5.0 (Linux; Android 14) Chrome/120.0.0.0 Mobile',
            platform: 'Linux armv8l',
            maxTouchPoints: 5,
            onLine: options.onLine !== undefined ? options.onLine : true,
            serviceWorker: {
                ready: Promise.resolve(registration),
                getRegistration: async () => registration
            }
        },
        PushManager: function () {},
        Notification: NotificationMock,
        atob: (b64) => Buffer.from(b64, 'base64').toString('binary'),
        btoa: (bin) => Buffer.from(bin, 'binary').toString('base64'),
        addEventListener: (event, fn) => {
            if (!listeners.has(event)) listeners.set(event, []);
            listeners.get(event).push(fn);
        },
        dispatchEvent: async (event) => {
            const list = listeners.get(event) || [];
            for (const fn of list) {
                await fn();
            }
        },
        fetch: async (url, init) => {
            fetchCalls.push({ url, init });
            if (options.fetchImpl) {
                return options.fetchImpl(url, init);
            }
            return {
                ok: true,
                status: 200,
                json: async () => ({ isSubscribed: true, success: true })
            };
        }
    };

    const context = {
        window: windowObj,
        globalThis: windowObj,
        navigator: windowObj.navigator,
        Notification: NotificationMock,
        document: { readyState: 'complete' },
        queueMicrotask,
        Uint8Array,
        Promise,
        Error,
        encodeURIComponent
    };
    windowObj.window = windowObj;

    vm.runInNewContext(scriptSource, context);

    return {
        api: windowObj.phewPush,
        storage,
        NotificationMock,
        windowObj,
        getRequestPermissionCalls: () => requestPermissionCalls,
        getSubscribeCalls: () => subscribeCalls,
        fetchCalls
    };
}

test('explicit opt-in persists across reloads and missing preference is not treated as opt-out', async () => {
    const sharedStorage = createStorage();

    // Fresh state: preference is null
    const firstBoot = loadCalendarPushHarness({ storage: sharedStorage });
    const initialEnv = await firstBoot.api.getEnvironmentState();
    assert.equal(initialEnv.preference, null);

    // Explicit opt-in persisted
    firstBoot.api.setEnabledPreference(true);
    assert.equal(sharedStorage.getItem('phew.push.enabled'), 'true');

    // Simulated reload with same localStorage
    const secondBoot = loadCalendarPushHarness({ storage: sharedStorage });
    const reloadedEnv = await secondBoot.api.getEnvironmentState();
    assert.equal(reloadedEnv.preference, 'true');
});

test('explicit opt-out remains respected across reloads and skips reconciliation', async () => {
    const sharedStorage = createStorage();
    const firstBoot = loadCalendarPushHarness({ storage: sharedStorage });
    firstBoot.api.setEnabledPreference(false);

    const secondBoot = loadCalendarPushHarness({
        storage: sharedStorage,
        permission: 'granted'
    });
    const env = await secondBoot.api.getEnvironmentState();
    assert.equal(env.preference, 'false');

    const res = await secondBoot.api.reconcileSubscription();
    assert.equal(res.status, 'skipped');
    assert.equal(res.reason, 'opted_out');
    assert.equal(secondBoot.fetchCalls.length, 0);
    assert.equal(secondBoot.getRequestPermissionCalls(), 0);
});

test('reconcileSubscription re-registers existing browser subscription when server marks it inactive', async () => {
    const storage = createStorage({ 'phew.push.enabled': 'true' });
    const harness = loadCalendarPushHarness({
        storage,
        permission: 'granted',
        fetchImpl: async (url, init) => {
            if (url.startsWith('/api/v1/push/status')) {
                return { ok: true, status: 200, json: async () => ({ isSubscribed: false }) };
            }
            if (url === '/api/v1/push/subscribe') {
                const body = JSON.parse(init.body);
                assert.equal(body.endpoint, 'https://fcm.googleapis.com/fcm/send/device-1');
                assert.ok(body.p256dh.length > 0);
                assert.ok(body.auth.length > 0);
                return { ok: true, status: 200, json: async () => ({ success: true, subscriptionId: 42 }) };
            }
            throw new Error('Unexpected URL: ' + url);
        }
    });

    const result = await harness.api.reconcileSubscription();
    assert.equal(result.status, 'reconciled');
    assert.equal(harness.fetchCalls.length, 2);
    assert.equal(harness.fetchCalls[1].url, '/api/v1/push/subscribe');
    assert.equal(harness.getRequestPermissionCalls(), 0);
    assert.equal(harness.getSubscribeCalls(), 0);
});

test('reconcileSubscription does not duplicate active server subscriptions', async () => {
    const storage = createStorage({ 'phew.push.enabled': 'true' });
    const harness = loadCalendarPushHarness({
        storage,
        permission: 'granted',
        fetchImpl: async (url) => {
            if (url.startsWith('/api/v1/push/status')) {
                return { ok: true, status: 200, json: async () => ({ isSubscribed: true }) };
            }
            throw new Error('Subscribe must not be called when already active');
        }
    });

    const result = await harness.api.reconcileSubscription();
    assert.equal(result.status, 'active');
    assert.equal(harness.fetchCalls.length, 1);
});

test('reconcileSubscription never requests permission and never creates subscription when getSubscription is null', async () => {
    const storage = createStorage({ 'phew.push.enabled': 'true' });
    const harness = loadCalendarPushHarness({
        storage,
        permission: 'granted',
        subscription: null
    });

    const result = await harness.api.reconcileSubscription();
    assert.equal(result.status, 'missing_subscription');
    assert.equal(harness.getRequestPermissionCalls(), 0);
    assert.equal(harness.getSubscribeCalls(), 0);
    assert.equal(harness.fetchCalls.length, 0);
});

test('revoked browser permission is respected without requesting permission', async () => {
    const storage = createStorage({ 'phew.push.enabled': 'true' });
    const harness = loadCalendarPushHarness({
        storage,
        permission: 'denied'
    });

    const result = await harness.api.reconcileSubscription();
    assert.equal(result.status, 'skipped');
    assert.equal(result.reason, 'permission_denied');
    assert.equal(harness.getRequestPermissionCalls(), 0);
    assert.equal(harness.fetchCalls.length, 0);
});

test('transient server failures return transient_error and allow subsequent retry', async () => {
    const storage = createStorage({ 'phew.push.enabled': 'true' });
    let failNext = true;
    const harness = loadCalendarPushHarness({
        storage,
        permission: 'granted',
        fetchImpl: async (url) => {
            if (failNext) {
                throw new TypeError('NetworkError');
            }
            if (url.startsWith('/api/v1/push/status')) {
                return { ok: true, status: 200, json: async () => ({ isSubscribed: true }) };
            }
            return { ok: true, status: 200, json: async () => ({ success: true }) };
        }
    });

    const first = await harness.api.reconcileSubscription();
    assert.equal(first.status, 'transient_error');

    failNext = false;
    const second = await harness.api.reconcileSubscription();
    assert.equal(second.status, 'active');
});

test('concurrent reconcileSubscription calls coalesce without duplicate requests', async () => {
    const storage = createStorage({ 'phew.push.enabled': 'true' });
    let releaseStatus;
    const statusGate = new Promise((resolve) => {
        releaseStatus = resolve;
    });

    const harness = loadCalendarPushHarness({
        storage,
        permission: 'granted',
        fetchImpl: async (url) => {
            if (url.startsWith('/api/v1/push/status')) {
                await statusGate;
                return { ok: true, status: 200, json: async () => ({ isSubscribed: false }) };
            }
            return { ok: true, status: 200, json: async () => ({ success: true }) };
        }
    });

    const p1 = harness.api.reconcileSubscription();
    const p2 = harness.api.reconcileSubscription();
    const p3 = harness.api.reconcileSubscription();
    releaseStatus();

    const [r1, r2, r3] = await Promise.all([p1, p2, p3]);
    assert.equal(r1.status, 'reconciled');
    assert.equal(r2.status, 'reconciled');
    assert.equal(r3.status, 'reconciled');
    assert.equal(harness.fetchCalls.length, 2); // 1 status + 1 subscribe
});

test('online event triggers automatic reconciliation', async () => {
    const storage = createStorage({ 'phew.push.enabled': 'true' });
    const harness = loadCalendarPushHarness({
        storage,
        permission: 'granted',
        disableAutoReconcile: false,
        fetchImpl: async (url) => {
            if (url.startsWith('/api/v1/push/status')) {
                return { ok: true, status: 200, json: async () => ({ isSubscribed: true }) };
            }
            return { ok: true, status: 200, json: async () => ({ success: true }) };
        }
    });

    // Wait for initial boot microtask reconciliation
    await new Promise((r) => setTimeout(r, 10));
    const initialCalls = harness.fetchCalls.length;
    assert.ok(initialCalls >= 1);

    await harness.windowObj.dispatchEvent('online');
    await new Promise((r) => setTimeout(r, 10));
    assert.ok(harness.fetchCalls.length > initialCalls);
});
