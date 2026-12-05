'use strict';

const assert = require('assert').strict;
const path = require('path');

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

const {
    RETRY_DELAYS_MS,
    createReconnectController
} = require(path.resolve(__dirname, '../../../src/Phew.Web/wwwroot/js/reconnect-handler.js'));

function createFakeTimerHarness(startMs = 1000) {
    let currentMs = startMs;
    let nextId = 1;
    const timers = new Map();

    return {
        now: () => currentMs,
        setTimeout: (fn, delay) => {
            const id = nextId++;
            timers.set(id, { fn, runAt: currentMs + (delay || 0) });
            return id;
        },
        clearTimeout: (id) => {
            timers.delete(id);
        },
        advanceBy: async (ms) => {
            const target = currentMs + ms;
            while (true) {
                let earliestId = null;
                let earliest = null;
                for (const [id, entry] of timers.entries()) {
                    if (entry.runAt <= target && (!earliest || entry.runAt < earliest.runAt)) {
                        earliestId = id;
                        earliest = entry;
                    }
                }
                if (!earliest) {
                    break;
                }
                timers.delete(earliestId);
                currentMs = earliest.runAt;
                await earliest.fn();
            }
            currentMs = target;
        },
        pendingCount: () => timers.size
    };
}

function createFakeDom(options = {}) {
    const attributes = {};
    const textNodes = {
        retrying: { textContent: 'Återansluter…' },
        offline: { textContent: 'Ingen nätverksanslutning' },
        paused: { textContent: 'Återställer sessionen…' },
        failed: { textContent: 'Kunde inte återansluta' },
        rejected: { textContent: 'Sessionen har upphört. Ladda om sidan för att fortsätta.' }
    };
    const subtextNodes = {
        offline: { textContent: 'Vi försöker igen när nätverket återkommer.', hidden: false },
        failed: { textContent: 'Du kan försöka igen eller ladda om sidan.', hidden: false },
        rejected: { textContent: '', hidden: true }
    };
    const retryBtn = {
        style: { display: '' },
        listeners: {},
        addEventListener(type, fn) { this.listeners[type] = fn; },
        removeEventListener(type, fn) { delete this.listeners[type]; }
    };
    const modal = {
        listeners: {},
        setAttribute(k, v) { attributes[k] = String(v); },
        getAttribute(k) { return attributes[k] ?? null; },
        addEventListener(type, fn) { this.listeners[type] = fn; },
        removeEventListener(type, fn) { delete this.listeners[type]; },
        querySelector(sel) {
            if (sel === '[data-reconnect-action="retry"]') return retryBtn;
            const match = sel.match(/^\[data-reconnect-text="([^"]+)"\]$/);
            if (match) return textNodes[match[1]] || null;
            const subMatch = sel.match(/^\[data-reconnect-subtext="([^"]+)"\]$/);
            if (subMatch) return subtextNodes[subMatch[1]] || null;
            return null;
        }
    };

    const rootClasses = new Set();
    const docListeners = {};
    const winListeners = {};
    const storageMap = new Map();

    const selectors = new Map(options.selectors || []);
    const dialogs = options.dialogs || [];

    const documentObj = {
        visibilityState: options.visibilityState || 'visible',
        hidden: options.visibilityState === 'hidden',
        documentElement: {
            classList: {
                add: (c) => rootClasses.add(c),
                remove: (c) => rootClasses.delete(c),
                contains: (c) => rootClasses.has(c)
            }
        },
        getElementById(id) {
            if (id === 'components-reconnect-modal') return modal;
            if (id === 'settings-new-member-input') return options.newMemberInput || null;
            return null;
        },
        querySelector(sel) {
            return selectors.get(sel) || null;
        },
        querySelectorAll(sel) {
            if (sel === '[role="dialog"][aria-modal="true"]') return dialogs;
            return [];
        },
        addEventListener(type, fn) { docListeners[type] = fn; },
        removeEventListener(type, fn) { delete docListeners[type]; }
    };

    const windowObj = {
        location: {
            pathname: options.pathname || '/recept/42',
            search: options.search || '?portioner=6',
            reload: () => {}
        },
        addEventListener(type, fn) { winListeners[type] = fn; },
        removeEventListener(type, fn) { delete winListeners[type]; }
    };

    const navigatorObj = {
        onLine: options.onLine !== undefined ? options.onLine : true
    };

    const storageObj = {
        getItem: (k) => storageMap.has(k) ? storageMap.get(k) : null,
        setItem: (k, v) => storageMap.set(k, String(v)),
        removeItem: (k) => storageMap.delete(k)
    };

    return {
        modal,
        attributes,
        textNodes,
        subtextNodes,
        retryBtn,
        rootClasses,
        documentObj,
        windowObj,
        navigatorObj,
        storageObj,
        selectors,
        dialogs
    };
}

function fireState(controller, state) {
    controller.handleReconnectStateChanged({ detail: { state } });
}

test('brief interruption (<400ms) recovers without showing banner or locking UI', async () => {
    const timers = createFakeTimerHarness();
    const dom = createFakeDom();
    const controller = createReconnectController({
        windowObj: dom.windowObj,
        documentObj: dom.documentObj,
        navigatorObj: dom.navigatorObj,
        storageObj: dom.storageObj,
        blazorObj: {},
        setTimeoutFn: timers.setTimeout,
        clearTimeoutFn: timers.clearTimeout,
        nowFn: timers.now
    });

    fireState(controller, 'show');
    await timers.advanceBy(200);
    assert.equal(dom.attributes['data-phew-reconnect-visible'], undefined);
    assert.equal(dom.rootClasses.has('phew-circuit-disconnected'), false);

    fireState(controller, 'hide');
    await timers.advanceBy(500);
    assert.equal(dom.attributes['data-phew-reconnect-visible'], 'false');
    assert.equal(dom.rootClasses.has('phew-circuit-disconnected'), false);
    assert.equal(controller.getSnapshot().circuitState, 'connected');
    controller.dispose();
});

test('longer interruption shows Återansluter… then hides immediately on hide', async () => {
    const timers = createFakeTimerHarness();
    const dom = createFakeDom();
    const controller = createReconnectController({
        windowObj: dom.windowObj,
        documentObj: dom.documentObj,
        navigatorObj: dom.navigatorObj,
        storageObj: dom.storageObj,
        blazorObj: {},
        setTimeoutFn: timers.setTimeout,
        clearTimeoutFn: timers.clearTimeout,
        nowFn: timers.now
    });

    fireState(controller, 'show');
    await timers.advanceBy(450);
    assert.equal(dom.attributes['data-phew-reconnect-visible'], 'true');
    assert.equal(dom.attributes['data-phew-reconnect-ui-state'], 'retrying');
    assert.equal(dom.textNodes.retrying.textContent, 'Återansluter…');
    assert.equal(dom.rootClasses.has('phew-circuit-disconnected'), true);

    fireState(controller, 'hide');
    assert.equal(dom.attributes['data-phew-reconnect-visible'], 'false');
    assert.equal(dom.rootClasses.has('phew-circuit-disconnected'), false);
    controller.dispose();
});

test('returning to foreground with healthy connection does not reconnect or reload', async () => {
    const timers = createFakeTimerHarness();
    const dom = createFakeDom();
    let reconnectCalls = 0;
    let reloadCalls = 0;
    const controller = createReconnectController({
        windowObj: dom.windowObj,
        documentObj: dom.documentObj,
        navigatorObj: dom.navigatorObj,
        storageObj: dom.storageObj,
        blazorObj: { reconnect: async () => { reconnectCalls++; return true; } },
        setTimeoutFn: timers.setTimeout,
        clearTimeoutFn: timers.clearTimeout,
        nowFn: timers.now,
        reloadFn: () => { reloadCalls++; }
    });

    dom.documentObj.visibilityState = 'hidden';
    controller.handleVisibilityChange();
    dom.documentObj.visibilityState = 'visible';
    controller.handleVisibilityChange();
    controller.handlePageShow({ persisted: true });

    assert.equal(reconnectCalls, 0);
    assert.equal(reloadCalls, 0);
    controller.dispose();
});

test('paused circuit resumes via Blazor.resumeCircuit when visible', async () => {
    const timers = createFakeTimerHarness();
    const dom = createFakeDom({ visibilityState: 'hidden' });
    let resumeCalls = 0;
    const controller = createReconnectController({
        windowObj: dom.windowObj,
        documentObj: dom.documentObj,
        navigatorObj: dom.navigatorObj,
        storageObj: dom.storageObj,
        blazorObj: { resumeCircuit: async () => { resumeCalls++; return true; } },
        setTimeoutFn: timers.setTimeout,
        clearTimeoutFn: timers.clearTimeout,
        nowFn: timers.now
    });

    fireState(controller, 'paused');
    assert.equal(resumeCalls, 0, 'Should not resume while document is hidden');

    dom.documentObj.visibilityState = 'visible';
    controller.handleVisibilityChange();
    await Promise.resolve();

    assert.equal(resumeCalls, 1);
    assert.equal(controller.getSnapshot().circuitState, 'connected');
    controller.dispose();
});

test('failed state uses bounded retries [0, 2000, 5000, 10000] then stops at manual fallback', async () => {
    const timers = createFakeTimerHarness();
    const dom = createFakeDom();
    let reconnectCalls = 0;
    const controller = createReconnectController({
        windowObj: dom.windowObj,
        documentObj: dom.documentObj,
        navigatorObj: dom.navigatorObj,
        storageObj: dom.storageObj,
        blazorObj: { reconnect: async () => { reconnectCalls++; return false; } },
        setTimeoutFn: timers.setTimeout,
        clearTimeoutFn: timers.clearTimeout,
        nowFn: timers.now
    });

    assert.deepEqual(RETRY_DELAYS_MS, [0, 2000, 5000, 10000]);

    fireState(controller, 'failed');
    await timers.advanceBy(0);
    assert.equal(reconnectCalls, 1);

    await timers.advanceBy(2000);
    assert.equal(reconnectCalls, 2);

    await timers.advanceBy(5000);
    assert.equal(reconnectCalls, 3);

    await timers.advanceBy(10000);
    assert.equal(reconnectCalls, 4);

    // No more automatic retries after bounded schedule
    await timers.advanceBy(30000);
    assert.equal(reconnectCalls, 4);
    assert.equal(dom.attributes['data-phew-reconnect-ui-state'], 'failed');
    assert.equal(dom.textNodes.failed.textContent, 'Kunde inte återansluta');
    assert.equal(dom.subtextNodes.failed.textContent, 'Du kan försöka igen eller ladda om sidan.');
    assert.equal(dom.retryBtn.style.display, '');
    controller.dispose();
});

test('hidden document cancels pending retry timer and resumes on visibilitychange', async () => {
    const timers = createFakeTimerHarness();
    const dom = createFakeDom();
    let reconnectCalls = 0;
    const controller = createReconnectController({
        windowObj: dom.windowObj,
        documentObj: dom.documentObj,
        navigatorObj: dom.navigatorObj,
        storageObj: dom.storageObj,
        blazorObj: { reconnect: async () => { reconnectCalls++; return false; } },
        setTimeoutFn: timers.setTimeout,
        clearTimeoutFn: timers.clearTimeout,
        nowFn: timers.now
    });

    fireState(controller, 'failed');
    await timers.advanceBy(0);
    assert.equal(reconnectCalls, 1);
    assert.equal(controller.getSnapshot().hasRetryTimer, true);

    dom.documentObj.visibilityState = 'hidden';
    controller.handleVisibilityChange();
    assert.equal(controller.getSnapshot().hasRetryTimer, false);

    await timers.advanceBy(20000);
    assert.equal(reconnectCalls, 1, 'No retries while hidden');

    dom.documentObj.visibilityState = 'visible';
    controller.handleVisibilityChange();
    await Promise.resolve();
    assert.equal(reconnectCalls, 2);
    controller.dispose();
});

test('offline state shows Ingen nätverksanslutning and online triggers recovery', async () => {
    const timers = createFakeTimerHarness();
    const dom = createFakeDom({ onLine: false });
    let reconnectCalls = 0;
    const controller = createReconnectController({
        windowObj: dom.windowObj,
        documentObj: dom.documentObj,
        navigatorObj: dom.navigatorObj,
        storageObj: dom.storageObj,
        blazorObj: {
            reconnect: async () => {
                reconnectCalls++;
                return true;
            }
        },
        setTimeoutFn: timers.setTimeout,
        clearTimeoutFn: timers.clearTimeout,
        nowFn: timers.now
    });

    fireState(controller, 'failed');
    assert.equal(dom.attributes['data-phew-reconnect-ui-state'], 'offline');
    assert.equal(dom.textNodes.offline.textContent, 'Ingen nätverksanslutning');
    assert.equal(dom.subtextNodes.offline.textContent, 'Vi försöker igen när nätverket återkommer.');
    assert.equal(controller.getSnapshot().hasRetryTimer, false);

    dom.navigatorObj.onLine = true;
    controller.handleOnline();
    await Promise.resolve();
    assert.equal(reconnectCalls, 1);
    assert.equal(controller.getSnapshot().circuitState, 'connected');
    controller.dispose();
});

test('concurrent visibilitychange and online events do not run duplicate recovery attempts', async () => {
    const timers = createFakeTimerHarness();
    const dom = createFakeDom();
    let resolveReconnect;
    let reconnectCalls = 0;
    const controller = createReconnectController({
        windowObj: dom.windowObj,
        documentObj: dom.documentObj,
        navigatorObj: dom.navigatorObj,
        storageObj: dom.storageObj,
        blazorObj: {
            reconnect: () => new Promise((resolve) => {
                reconnectCalls++;
                resolveReconnect = resolve;
            })
        },
        setTimeoutFn: timers.setTimeout,
        clearTimeoutFn: timers.clearTimeout,
        nowFn: timers.now
    });

    fireState(controller, 'failed');
    await timers.advanceBy(0);
    assert.equal(reconnectCalls, 1);

    controller.handleVisibilityChange();
    controller.handleOnline();
    controller.handlePageShow({ persisted: true });
    assert.equal(reconnectCalls, 1, 'In-flight guard blocks concurrent recovery calls');

    resolveReconnect(true);
    await Promise.resolve();
    assert.equal(controller.getSnapshot().circuitState, 'connected');
    controller.dispose();
});

test('rejected circuit reloads automatically when safe and enforces reload-loop guard', () => {
    const timers = createFakeTimerHarness();
    const dom = createFakeDom();
    let reloadCalls = 0;

    const controller1 = createReconnectController({
        windowObj: dom.windowObj,
        documentObj: dom.documentObj,
        navigatorObj: dom.navigatorObj,
        storageObj: dom.storageObj,
        blazorObj: {},
        setTimeoutFn: timers.setTimeout,
        clearTimeoutFn: timers.clearTimeout,
        nowFn: timers.now,
        reloadFn: () => { reloadCalls++; }
    });
    fireState(controller1, 'rejected');
    assert.equal(reloadCalls, 1);
    controller1.dispose();

    const controller2 = createReconnectController({
        windowObj: dom.windowObj,
        documentObj: dom.documentObj,
        navigatorObj: dom.navigatorObj,
        storageObj: dom.storageObj,
        blazorObj: {},
        setTimeoutFn: timers.setTimeout,
        clearTimeoutFn: timers.clearTimeout,
        nowFn: timers.now,
        reloadFn: () => { reloadCalls++; }
    });
    fireState(controller2, 'rejected');
    assert.equal(reloadCalls, 2);
    controller2.dispose();

    // 3rd reload within 30s window must be blocked to prevent infinite loop
    const controller3 = createReconnectController({
        windowObj: dom.windowObj,
        documentObj: dom.documentObj,
        navigatorObj: dom.navigatorObj,
        storageObj: dom.storageObj,
        blazorObj: {},
        setTimeoutFn: timers.setTimeout,
        clearTimeoutFn: timers.clearTimeout,
        nowFn: timers.now,
        reloadFn: () => { reloadCalls++; }
    });
    fireState(controller3, 'rejected');
    assert.equal(reloadCalls, 2, 'Reload loop guard stops 3rd reload');
    assert.equal(dom.attributes['data-phew-reconnect-ui-state'], 'rejected');
    assert.equal(dom.textNodes.rejected.textContent, 'Kunde inte återansluta');
    assert.equal(dom.subtextNodes.rejected.textContent, 'Automatisk omladdning pausades. Du kan ladda om sidan manuellt.');
    controller3.dispose();
});

test('rejected circuit blocks auto-reload for unsaved changes, cooking mode, pending ops, and open dialogs', () => {
    const cases = [
        { name: 'unsaved marker', selectors: [['[data-phew-unsaved="true"]', {}]], expectedSubtext: 'Osparade ändringar kan gå förlorade vid omladdning.' },
        { name: 'pending marker', selectors: [['[data-phew-pending="true"]', {}]], expectedSubtext: 'En pågående åtgärd hindrade automatisk omladdning.' },
        { name: 'cooking mode active', selectors: [['[data-phew-cooking-active="true"]', {}]], expectedSubtext: 'Matlagningsläget var aktivt, så sidan laddades inte om automatiskt.' },
        { name: 'open modal dialog', dialogs: [{ id: 'calendar-modal' }], expectedSubtext: 'En öppen dialog hindrade automatisk omladdning.' },
        { name: 'new family member input', newMemberInput: { value: 'Kalle' }, expectedSubtext: 'Osparade ändringar kan gå förlorade vid omladdning.' }
    ];

    for (const c of cases) {
        const timers = createFakeTimerHarness();
        const dom = createFakeDom(c);
        let reloadCalls = 0;
        const controller = createReconnectController({
            windowObj: dom.windowObj,
            documentObj: dom.documentObj,
            navigatorObj: dom.navigatorObj,
            storageObj: dom.storageObj,
            blazorObj: {},
            setTimeoutFn: timers.setTimeout,
            clearTimeoutFn: timers.clearTimeout,
            nowFn: timers.now,
            reloadFn: () => { reloadCalls++; }
        });

        fireState(controller, 'rejected');
        assert.equal(reloadCalls, 0, `Auto-reload should be blocked for ${c.name}`);
        assert.equal(dom.attributes['data-phew-reconnect-ui-state'], 'rejected');
        assert.equal(dom.textNodes.rejected.textContent, 'Sessionen har upphört. Ladda om sidan för att fortsätta.');
        assert.equal(dom.subtextNodes.rejected.textContent, c.expectedSubtext);
        assert.equal(dom.subtextNodes.rejected.hidden, false);
        controller.dispose();
    }
});

test('auto-transitions from /inkopslista to offline after 1500ms offline grace, but never from other routes', async () => {
    // 1. On /inkopslista with navigator.onLine=false and usable snapshot -> navigates after 1500ms
    const timers1 = createFakeTimerHarness();
    const dom1 = createFakeDom({ pathname: '/inkopslista', onLine: false });
    let offlineNav1 = 0;
    const c1 = createReconnectController({
        windowObj: dom1.windowObj,
        documentObj: dom1.documentObj,
        navigatorObj: dom1.navigatorObj,
        storageObj: dom1.storageObj,
        blazorObj: {},
        setTimeoutFn: timers1.setTimeout,
        clearTimeoutFn: timers1.clearTimeout,
        nowFn: timers1.now,
        hasOfflineShoppingFn: async () => true,
        navigateOfflineFn: () => { offlineNav1++; }
    });

    fireState(c1, 'show');
    await timers1.advanceBy(1499);
    await Promise.resolve();
    assert.equal(offlineNav1, 0);

    await timers1.advanceBy(1);
    await Promise.resolve();
    await Promise.resolve();
    assert.equal(offlineNav1, 1);
    c1.dispose();

    // 2. On unrelated route (/recept) -> never auto-navigates
    const timers2 = createFakeTimerHarness();
    const dom2 = createFakeDom({ pathname: '/recept', onLine: false });
    let offlineNav2 = 0;
    const c2 = createReconnectController({
        windowObj: dom2.windowObj,
        documentObj: dom2.documentObj,
        navigatorObj: dom2.navigatorObj,
        storageObj: dom2.storageObj,
        blazorObj: {},
        setTimeoutFn: timers2.setTimeout,
        clearTimeoutFn: timers2.clearTimeout,
        nowFn: timers2.now,
        hasOfflineShoppingFn: async () => true,
        navigateOfflineFn: () => { offlineNav2++; }
    });

    fireState(c2, 'show');
    await timers2.advanceBy(5000);
    await Promise.resolve();
    assert.equal(offlineNav2, 0);
    c2.dispose();
});

test('on /inkopslista with navigator.onLine=true, switches offline after bounded retries fail or rejected+unreachable, but reloads if rejected+reachable', async () => {
    // 1. failed state with onLine=true -> switches offline after retryIndex >= 2
    const timers1 = createFakeTimerHarness();
    const dom1 = createFakeDom({ pathname: '/inkopslista', onLine: true });
    let offlineNav1 = 0;
    const c1 = createReconnectController({
        windowObj: dom1.windowObj,
        documentObj: dom1.documentObj,
        navigatorObj: dom1.navigatorObj,
        storageObj: dom1.storageObj,
        blazorObj: { reconnect: async () => false },
        setTimeoutFn: timers1.setTimeout,
        clearTimeoutFn: timers1.clearTimeout,
        nowFn: timers1.now,
        hasOfflineShoppingFn: async () => true,
        navigateOfflineFn: () => { offlineNav1++; }
    });

    fireState(c1, 'failed');
    await timers1.advanceBy(0); // retry 0ms
    await Promise.resolve();
    await Promise.resolve();
    assert.equal(offlineNav1, 0);

    await timers1.advanceBy(2000); // retry 2000ms
    await Promise.resolve();
    await Promise.resolve();
    await Promise.resolve();
    await Promise.resolve();
    assert.equal(offlineNav1, 1);
    c1.dispose();

    // 2. rejected + reachable -> reloads /inkopslista instead of switching offline
    const timers2 = createFakeTimerHarness();
    const dom2 = createFakeDom({ pathname: '/inkopslista', onLine: true });
    let offlineNav2 = 0;
    let reload2 = 0;
    const c2 = createReconnectController({
        windowObj: dom2.windowObj,
        documentObj: dom2.documentObj,
        navigatorObj: dom2.navigatorObj,
        storageObj: dom2.storageObj,
        blazorObj: {},
        setTimeoutFn: timers2.setTimeout,
        clearTimeoutFn: timers2.clearTimeout,
        nowFn: timers2.now,
        hasOfflineShoppingFn: async () => true,
        checkServerReachabilityFn: async () => true,
        reloadFn: () => { reload2++; },
        navigateOfflineFn: () => { offlineNav2++; }
    });

    fireState(c2, 'rejected');
    await new Promise((r) => setImmediate(r));
    assert.equal(offlineNav2, 0);
    assert.equal(reload2, 1);
    c2.dispose();
});

test('auto-transition on /inkopslista respects unsaved drafts and shared transition-loop budget + cooldown', async () => {
    const timers = createFakeTimerHarness();
    const dom = createFakeDom({
        pathname: '/inkopslista',
        onLine: false,
        selectors: [['[data-phew-unsaved="true"]', {}]]
    });
    let offlineNav = 0;
    const c = createReconnectController({
        windowObj: dom.windowObj,
        documentObj: dom.documentObj,
        navigatorObj: dom.navigatorObj,
        storageObj: dom.storageObj,
        blazorObj: {},
        setTimeoutFn: timers.setTimeout,
        clearTimeoutFn: timers.clearTimeout,
        nowFn: timers.now,
        hasOfflineShoppingFn: async () => true,
        navigateOfflineFn: () => { offlineNav++; }
    });

    fireState(c, 'show');
    await timers.advanceBy(3000);
    await Promise.resolve();
    assert.equal(offlineNav, 0, 'Unsaved input must block auto-transition');
    c.dispose();

    // Cooldown after recent to_online must block auto-transition
    const timers2 = createFakeTimerHarness();
    const dom2 = createFakeDom({ pathname: '/inkopslista', onLine: false });
    dom2.storageObj.setItem('phew.offline.transitionHistory', JSON.stringify([
        { type: 'to_online', ts: timers2.now() - 2000 }
    ]));
    let offlineNav2 = 0;
    const c2 = createReconnectController({
        windowObj: dom2.windowObj,
        documentObj: dom2.documentObj,
        navigatorObj: dom2.navigatorObj,
        storageObj: dom2.storageObj,
        blazorObj: {},
        setTimeoutFn: timers2.setTimeout,
        clearTimeoutFn: timers2.clearTimeout,
        nowFn: timers2.now,
        hasOfflineShoppingFn: async () => true,
        navigateOfflineFn: () => { offlineNav2++; }
    });

    fireState(c2, 'show');
    await timers2.advanceBy(3000);
    await Promise.resolve();
    assert.equal(offlineNav2, 0, '10s cooldown after return must block auto-transition');
    c2.dispose();
});

test('on /inkopslista with navigator.onLine=true, switches offline during reconnecting state when reachability probe confirms server is down', async () => {
    // 1. Server unreachable during Blazor show/retrying -> transitions without waiting for failed
    const timers1 = createFakeTimerHarness();
    const dom1 = createFakeDom({ pathname: '/inkopslista', onLine: true });
    let offlineNav1 = 0;
    let probeCalls1 = 0;
    const c1 = createReconnectController({
        windowObj: dom1.windowObj,
        documentObj: dom1.documentObj,
        navigatorObj: dom1.navigatorObj,
        storageObj: dom1.storageObj,
        blazorObj: {},
        setTimeoutFn: timers1.setTimeout,
        clearTimeoutFn: timers1.clearTimeout,
        nowFn: timers1.now,
        hasOfflineShoppingFn: async () => true,
        checkServerReachabilityFn: async () => { probeCalls1++; return false; },
        navigateOfflineFn: () => { offlineNav1++; }
    });

    fireState(c1, 'show');
    await timers1.advanceBy(1999);
    await new Promise((r) => setImmediate(r));
    assert.equal(offlineNav1, 0);

    // Repeated Blazor 'retrying' events must not reset the 2000ms grace timer
    fireState(c1, 'retrying');
    await timers1.advanceBy(1);
    await new Promise((r) => setImmediate(r));
    assert.equal(probeCalls1, 1);
    assert.equal(offlineNav1, 1);
    c1.dispose();

    // 2. Server IS reachable during Blazor show/retrying -> stays online to let Blazor reconnect
    const timers2 = createFakeTimerHarness();
    const dom2 = createFakeDom({ pathname: '/inkopslista', onLine: true });
    let offlineNav2 = 0;
    const c2 = createReconnectController({
        windowObj: dom2.windowObj,
        documentObj: dom2.documentObj,
        navigatorObj: dom2.navigatorObj,
        storageObj: dom2.storageObj,
        blazorObj: {},
        setTimeoutFn: timers2.setTimeout,
        clearTimeoutFn: timers2.clearTimeout,
        nowFn: timers2.now,
        hasOfflineShoppingFn: async () => true,
        checkServerReachabilityFn: async () => true,
        navigateOfflineFn: () => { offlineNav2++; }
    });

    fireState(c2, 'show');
    await timers2.advanceBy(2500);
    await new Promise((r) => setImmediate(r));
    assert.equal(offlineNav2, 0);
    c2.dispose();
});
