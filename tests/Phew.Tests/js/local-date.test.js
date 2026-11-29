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
    MIDNIGHT_BUFFER_MS,
    computeLocalDateInfo,
    createLocalDateController
} = require(path.resolve(__dirname, '../../../src/Phew.Web/wwwroot/js/local-date.js'));

function createFakeTimerHarness(startMs) {
    let currentMs = startMs;
    let nextId = 1;
    const timers = new Map();

    return {
        now: () => currentMs,
        setNow: (ms) => { currentMs = ms; },
        setTimeout: (fn, delay) => {
            const id = nextId++;
            timers.set(id, { fn, runAt: currentMs + (delay || 0), delay });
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
        pendingCount: () => timers.size,
        pendingTimers: () => Array.from(timers.values())
    };
}

function createFakeDom(options = {}) {
    let visibilityState = options.visibilityState || 'visible';
    let disconnected = Boolean(options.disconnected);
    const docListeners = new Map();
    const winListeners = new Map();
    const modalListeners = new Map();

    function addToMap(map, type, fn) {
        if (!map.has(type)) map.set(type, new Set());
        map.get(type).add(fn);
    }
    function removeFromMap(map, type, fn) {
        if (map.has(type)) map.get(type).delete(fn);
    }
    function dispatchFromMap(map, type, event) {
        if (!map.has(type)) return;
        for (const fn of Array.from(map.get(type))) {
            fn(event || {});
        }
    }

    const modal = {
        addEventListener: (type, fn) => addToMap(modalListeners, type, fn),
        removeEventListener: (type, fn) => removeFromMap(modalListeners, type, fn),
        dispatch: (type, event) => dispatchFromMap(modalListeners, type, event)
    };

    const doc = {
        get visibilityState() { return visibilityState; },
        set visibilityState(v) { visibilityState = v; },
        get hidden() { return visibilityState === 'hidden'; },
        body: {
            classList: {
                contains: (cls) => cls === 'phew-circuit-disconnected' && disconnected
            }
        },
        getElementById: (id) => (id === 'components-reconnect-modal' ? modal : null),
        addEventListener: (type, fn) => addToMap(docListeners, type, fn),
        removeEventListener: (type, fn) => removeFromMap(docListeners, type, fn),
        dispatch: (type, event) => dispatchFromMap(docListeners, type, event),
        listenerCount: (type) => (docListeners.has(type) ? docListeners.get(type).size : 0)
    };

    const win = {
        addEventListener: (type, fn) => addToMap(winListeners, type, fn),
        removeEventListener: (type, fn) => removeFromMap(winListeners, type, fn),
        dispatch: (type, event) => dispatchFromMap(winListeners, type, event),
        listenerCount: (type) => (winListeners.has(type) ? winListeners.get(type).size : 0)
    };

    return {
        doc,
        win,
        modal,
        setDisconnected: (v) => { disconnected = v; },
        modalListenerCount: (type) => (modalListeners.has(type) ? modalListeners.get(type).size : 0)
    };
}

test('computeLocalDateInfo schedules single one-shot timer for next local midnight', () => {
    const start = new Date(2026, 10, 29, 23, 50, 0, 0).getTime(); // 23:50:00
    const info = computeLocalDateInfo(start, 'Europe/Stockholm');

    assert.equal(info.dateStr, '2026-11-29');
    assert.equal(info.timeZone, 'Europe/Stockholm');
    assert.equal(info.msUntilNextMidnight, 10 * 60 * 1000 + MIDNIGHT_BUFFER_MS);
});

test('midnight one-shot timer advances date and reschedules for following midnight', async () => {
    const start = new Date(2026, 10, 29, 23, 59, 0, 0).getTime();
    const timers = createFakeTimerHarness(start);
    const { doc, win } = createFakeDom();
    const calls = [];
    const dotNetRef = {
        invokeMethodAsync: async (method, dateStr, tz) => {
            calls.push({ method, dateStr, tz });
        }
    };

    const controller = createLocalDateController({
        windowObj: win,
        documentObj: doc,
        setTimeoutFn: timers.setTimeout,
        clearTimeoutFn: timers.clearTimeout,
        nowFn: timers.now
    });

    const initial = controller.init(dotNetRef);
    assert.equal(initial.date, '2026-11-29');
    assert.equal(timers.pendingCount(), 1);
    assert.equal(calls.length, 0);

    // 30s later: still same day, no polling, no server calls
    await timers.advanceBy(30 * 1000);
    assert.equal(calls.length, 0);

    // Cross midnight
    await timers.advanceBy(31 * 1000);
    await Promise.resolve();
    assert.equal(calls.length, 1);
    assert.equal(calls[0].method, 'OnClientLocalDateChangedAsync');
    assert.equal(calls[0].dateStr, '2026-11-30');
    assert.equal(timers.pendingCount(), 1); // Scheduled for next midnight

    controller.dispose();
    assert.equal(timers.pendingCount(), 0);
});

test('foreground return after midnight and after multiple days reconciles immediately', async () => {
    const start = new Date(2026, 10, 29, 22, 0, 0, 0).getTime();
    const timers = createFakeTimerHarness(start);
    const { doc, win } = createFakeDom();
    const calls = [];
    const dotNetRef = {
        invokeMethodAsync: async (_m, dateStr) => { calls.push(dateStr); }
    };

    const controller = createLocalDateController({
        windowObj: win,
        documentObj: doc,
        setTimeoutFn: timers.setTimeout,
        clearTimeoutFn: timers.clearTimeout,
        nowFn: timers.now
    });
    controller.init(dotNetRef);

    // App hidden: timer is cleared
    doc.visibilityState = 'hidden';
    doc.dispatch('visibilitychange');
    assert.equal(timers.pendingCount(), 0);

    // Device sleeps 3 days without firing JS timers
    timers.setNow(new Date(2026, 11, 2, 9, 15, 0, 0).getTime());

    // App returns to foreground
    doc.visibilityState = 'visible';
    doc.dispatch('visibilitychange');
    await Promise.resolve();

    assert.deepEqual(calls, ['2026-12-02']);
    assert.equal(timers.pendingCount(), 1);

    controller.dispose();
});

test('reconnection after date change reconciles and does not invoke while disconnected', async () => {
    const start = new Date(2026, 10, 29, 23, 55, 0, 0).getTime();
    const timers = createFakeTimerHarness(start);
    const { doc, win, modal } = createFakeDom();
    const calls = [];
    const dotNetRef = {
        invokeMethodAsync: async (_m, dateStr) => { calls.push(dateStr); }
    };

    const controller = createLocalDateController({
        windowObj: win,
        documentObj: doc,
        setTimeoutFn: timers.setTimeout,
        clearTimeoutFn: timers.clearTimeout,
        nowFn: timers.now
    });
    controller.init(dotNetRef);

    // Circuit disconnects
    modal.dispatch('components-reconnect-state-changed', { detail: { state: 'show' } });
    assert.equal(timers.pendingCount(), 0);

    // Midnight passes while disconnected; foreground event must not invoke .NET
    timers.setNow(new Date(2026, 10, 30, 8, 0, 0, 0).getTime());
    win.dispatch('pageshow', { persisted: true });
    await Promise.resolve();
    assert.equal(calls.length, 0);

    // Circuit reconnects
    modal.dispatch('components-reconnect-state-changed', { detail: { state: 'hide' } });
    await Promise.resolve();
    assert.deepEqual(calls, ['2026-11-30']);

    controller.dispose();
});

test('unchanged date on foreground return produces zero server invocations', async () => {
    const start = new Date(2026, 10, 29, 10, 0, 0, 0).getTime();
    const timers = createFakeTimerHarness(start);
    const { doc, win } = createFakeDom();
    let invokeCount = 0;
    const dotNetRef = {
        invokeMethodAsync: async () => { invokeCount++; }
    };

    const controller = createLocalDateController({
        windowObj: win,
        documentObj: doc,
        setTimeoutFn: timers.setTimeout,
        clearTimeoutFn: timers.clearTimeout,
        nowFn: timers.now
    });
    controller.init(dotNetRef);

    doc.visibilityState = 'hidden';
    doc.dispatch('visibilitychange');
    timers.setNow(new Date(2026, 10, 29, 18, 0, 0, 0).getTime());
    doc.visibilityState = 'visible';
    doc.dispatch('visibilitychange');
    win.dispatch('pageshow');
    win.dispatch('online');
    await Promise.resolve();

    assert.equal(invokeCount, 0);
    controller.dispose();
});

test('concurrent foreground events do not cause duplicate refreshes', async () => {
    const start = new Date(2026, 10, 29, 23, 0, 0, 0).getTime();
    const timers = createFakeTimerHarness(start);
    const { doc, win } = createFakeDom();
    let resolveInvoke;
    let invokeCount = 0;
    const dotNetRef = {
        invokeMethodAsync: () => {
            invokeCount++;
            return new Promise((resolve) => { resolveInvoke = resolve; });
        }
    };

    const controller = createLocalDateController({
        windowObj: win,
        documentObj: doc,
        setTimeoutFn: timers.setTimeout,
        clearTimeoutFn: timers.clearTimeout,
        nowFn: timers.now
    });
    controller.init(dotNetRef);

    timers.setNow(new Date(2026, 10, 30, 8, 0, 0, 0).getTime());
    doc.dispatch('visibilitychange');
    win.dispatch('pageshow');
    win.dispatch('online');

    assert.equal(invokeCount, 1);
    resolveInvoke();
    await Promise.resolve();
    await Promise.resolve();
    assert.equal(invokeCount, 1);

    controller.dispose();
});

test('repeated init does not duplicate listeners and dispose cleans up completely', () => {
    const start = new Date(2026, 10, 29, 10, 0, 0, 0).getTime();
    const timers = createFakeTimerHarness(start);
    const dom = createFakeDom();
    const dotNetRef = { invokeMethodAsync: async () => {} };

    const controller = createLocalDateController({
        windowObj: dom.win,
        documentObj: dom.doc,
        setTimeoutFn: timers.setTimeout,
        clearTimeoutFn: timers.clearTimeout,
        nowFn: timers.now
    });

    controller.init(dotNetRef);
    controller.init(dotNetRef);

    assert.equal(dom.doc.listenerCount('visibilitychange'), 1);
    assert.equal(dom.win.listenerCount('pageshow'), 1);
    assert.equal(dom.win.listenerCount('online'), 1);
    assert.equal(dom.modalListenerCount('components-reconnect-state-changed'), 1);
    assert.equal(timers.pendingCount(), 1);

    controller.dispose();

    assert.equal(dom.doc.listenerCount('visibilitychange'), 0);
    assert.equal(dom.win.listenerCount('pageshow'), 0);
    assert.equal(dom.win.listenerCount('online'), 0);
    assert.equal(dom.modalListenerCount('components-reconnect-state-changed'), 0);
    assert.equal(timers.pendingCount(), 0);
});
