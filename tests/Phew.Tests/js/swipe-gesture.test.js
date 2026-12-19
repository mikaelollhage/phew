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
    DEFAULT_OPTIONS,
    createSwipeController
} = require(path.resolve(__dirname, '../../../src/Phew.Web/wwwroot/js/swipe-gesture.js'));

function createFakeElement(classNames = []) {
    const listeners = new Map();
    const classSet = new Set(classNames);
    return {
        classList: {
            contains: (c) => classSet.has(c),
            add: (c) => classSet.add(c),
            remove: (c) => classSet.delete(c)
        },
        addEventListener(type, fn, options) {
            const key = type + ':' + (options === true ? 'capture' : 'bubble');
            if (!listeners.has(key)) {
                listeners.set(key, []);
            }
            listeners.get(key).push(fn);
        },
        removeEventListener(type, fn, options) {
            const key = type + ':' + (options === true ? 'capture' : 'bubble');
            const arr = listeners.get(key);
            if (!arr) return;
            const idx = arr.indexOf(fn);
            if (idx >= 0) arr.splice(idx, 1);
        },
        dispatch(type, eventObj, capture = false) {
            const key = type + ':' + (capture ? 'capture' : 'bubble');
            const arr = listeners.get(key) || [];
            for (const fn of arr.slice()) {
                fn(eventObj);
            }
        },
        listenerCount(type, capture = false) {
            const key = type + ':' + (capture ? 'capture' : 'bubble');
            return (listeners.get(key) || []).length;
        },
        closest(selector) {
            const parts = selector.split(',').map((s) => s.trim());
            for (const part of parts) {
                if (part.startsWith('.') && classSet.has(part.slice(1))) {
                    return this;
                }
            }
            return null;
        }
    };
}

function createFakeTarget(selectorMatch = null) {
    return {
        closest(selector) {
            if (!selectorMatch) return null;
            const parts = selector.split(',').map((s) => s.trim());
            return parts.includes(selectorMatch) ? this : null;
        }
    };
}

function createFakeEnv(options = {}) {
    let nowMs = 1000;
    const docClasses = new Set(options.disconnected ? ['phew-circuit-disconnected'] : []);
    const dialogs = options.openDialogs || [];
    const reconnectModal = options.reconnectModal || null;

    const documentObj = {
        documentElement: {
            clientWidth: options.viewportWidth || 390,
            classList: {
                contains: (c) => docClasses.has(c),
                add: (c) => docClasses.add(c),
                remove: (c) => docClasses.delete(c)
            }
        },
        getElementById: (id) => (id === 'components-reconnect-modal' ? reconnectModal : null),
        querySelectorAll: (sel) => (sel === '[role="dialog"][aria-modal="true"]' ? dialogs : [])
    };

    const windowObj = {
        innerWidth: options.viewportWidth || 390
    };

    const controller = createSwipeController({
        windowObj,
        documentObj,
        nowFn: () => nowMs
    });

    return {
        controller,
        docClasses,
        advanceTime: (ms) => { nowMs += ms; }
    };
}

function performSwipe(el, startX, startY, endX, endY, opts = {}) {
    const id = opts.identifier ?? 1;
    const target = opts.target || createFakeTarget();
    el.dispatch('touchstart', {
        target,
        touches: [{ identifier: id, clientX: startX, clientY: startY }]
    });
    el.dispatch('touchmove', {
        target,
        touches: [{ identifier: id, clientX: endX, clientY: endY }]
    });
    if (opts.cancel) {
        el.dispatch('touchcancel', { target, touches: [] });
        return;
    }
    el.dispatch('touchend', {
        target,
        touches: opts.remainingTouches || [],
        changedTouches: [{ identifier: id, clientX: endX, clientY: endY }]
    });
}

test('Schedule swipes follow responsive controls and ignore vertical scrolls and short drags', () => {
    const { controller } = createFakeEnv();
    const board = createFakeElement();
    const nav = { offsetWidth: 0 };
    board.querySelector = selector => selector === '.window-nav' ? nav : null;
    const moves = [];
    controller.attach(board, { invokeMethodAsync: (_, step) => { moves.push(step); } },
        { controlsSelector: '.window-nav', minHorizontalPx: 48, horizontalToVerticalRatio: 1.7 });
    performSwipe(board, 240, 100, 150, 100);
    nav.offsetWidth = 320;
    performSwipe(board, 240, 100, 150, 270);
    performSwipe(board, 240, 100, 200, 105);
    assert.deepEqual(moves, []);
    performSwipe(board, 240, 100, 180, 110);
    performSwipe(board, 180, 100, 240, 110);
    assert.deepEqual(moves, [1, -1]);
});

test('Swipe left navigates one week forward (+1) once', () => {
    const { controller } = createFakeEnv();
    const el = createFakeElement(['calendar-days-list']);
    const calls = [];
    const dotNetRef = {
        invokeMethodAsync: (method, dir) => {
            calls.push({ method, dir });
            return Promise.resolve();
        }
    };

    controller.attach(el, dotNetRef);
    performSwipe(el, 280, 300, 180, 308);

    assert.deepEqual(calls, [{ method: 'OnSwipeWeekAsync', dir: 1 }]);
});

test('Swipe right navigates one week backward (-1) once', () => {
    const { controller } = createFakeEnv();
    const el = createFakeElement(['calendar-days-list']);
    const calls = [];
    const dotNetRef = {
        invokeMethodAsync: (method, dir) => {
            calls.push({ method, dir });
            return Promise.resolve();
        }
    };

    controller.attach(el, dotNetRef);
    performSwipe(el, 100, 300, 210, 294);

    assert.deepEqual(calls, [{ method: 'OnSwipeWeekAsync', dir: -1 }]);
});

test('Small horizontal movements do not navigate', () => {
    const { controller } = createFakeEnv();
    const el = createFakeElement(['calendar-days-list']);
    const calls = [];
    const dotNetRef = { invokeMethodAsync: (m, d) => { calls.push({ m, d }); return Promise.resolve(); } };

    controller.attach(el, dotNetRef);
    performSwipe(el, 200, 300, 155, 300); // dx = -45 < 60
    performSwipe(el, 200, 300, 250, 302); // dx = +50 < 60

    assert.equal(calls.length, 0);
});

test('Vertical scrolling and diagonal gestures do not navigate', () => {
    const { controller } = createFakeEnv();
    const el = createFakeElement(['calendar-days-list']);
    const calls = [];
    const dotNetRef = { invokeMethodAsync: (m, d) => { calls.push({ m, d }); return Promise.resolve(); } };

    controller.attach(el, dotNetRef);
    performSwipe(el, 200, 400, 210, 200); // vertical scroll: dx=10, dy=-200
    performSwipe(el, 200, 300, 120, 220); // diagonal: dx=-80, dy=-80 (ratio 1.0 < 1.5)

    assert.equal(calls.length, 0);
});

test('Cancelled and multi-touch gestures do not navigate', () => {
    const { controller } = createFakeEnv();
    const el = createFakeElement(['calendar-days-list']);
    const calls = [];
    const dotNetRef = { invokeMethodAsync: (m, d) => { calls.push({ m, d }); return Promise.resolve(); } };

    controller.attach(el, dotNetRef);

    // Cancelled
    performSwipe(el, 260, 300, 140, 300, { cancel: true });

    // Multi-touch on touchstart
    el.dispatch('touchstart', {
        target: createFakeTarget(),
        touches: [{ identifier: 1, clientX: 260, clientY: 300 }, { identifier: 2, clientX: 280, clientY: 310 }]
    });
    el.dispatch('touchend', {
        target: createFakeTarget(),
        touches: [],
        changedTouches: [{ identifier: 1, clientX: 140, clientY: 300 }]
    });

    // Second finger added mid-gesture
    el.dispatch('touchstart', {
        target: createFakeTarget(),
        touches: [{ identifier: 1, clientX: 260, clientY: 300 }]
    });
    el.dispatch('touchmove', {
        target: createFakeTarget(),
        touches: [{ identifier: 1, clientX: 150, clientY: 300 }, { identifier: 2, clientX: 190, clientY: 310 }]
    });
    el.dispatch('touchend', {
        target: createFakeTarget(),
        touches: [],
        changedTouches: [{ identifier: 1, clientX: 140, clientY: 300 }]
    });

    assert.equal(calls.length, 0);
});

test('Edge-originating gestures near viewport edges are ignored', () => {
    const { controller } = createFakeEnv({ viewportWidth: 390 });
    const el = createFakeElement(['calendar-days-list']);
    const calls = [];
    const dotNetRef = { invokeMethodAsync: (m, d) => { calls.push({ m, d }); return Promise.resolve(); } };

    controller.attach(el, dotNetRef);
    performSwipe(el, 12, 300, 150, 300);  // Near left edge (< 24px)
    performSwipe(el, 378, 300, 240, 300); // Near right edge (> 366px)

    assert.equal(calls.length, 0);
});

test('Excluded interactive targets do not trigger swipe, while event summary row does and suppresses click', () => {
    const { controller, advanceTime } = createFakeEnv();
    const el = createFakeElement(['calendar-days-list']);
    const calls = [];
    const dotNetRef = { invokeMethodAsync: (m, d) => { calls.push({ m, d }); return Promise.resolve(); } };

    controller.attach(el, dotNetRef);

    // Excluded controls
    performSwipe(el, 260, 300, 140, 300, { target: createFakeTarget('.calendar-day-add-btn') });
    performSwipe(el, 260, 300, 140, 300, { target: createFakeTarget('.calendar-event-edit-btn') });
    performSwipe(el, 260, 300, 140, 300, { target: createFakeTarget('input') });
    assert.equal(calls.length, 0);

    // Normal tap on event summary row does NOT suppress click
    let prevented = false;
    let stopped = false;
    performSwipe(el, 200, 300, 202, 301, { target: createFakeTarget('.calendar-event-summary-btn') });
    el.dispatch('click', {
        preventDefault: () => { prevented = true; },
        stopPropagation: () => { stopped = true; }
    }, true);
    assert.equal(calls.length, 0);
    assert.equal(prevented, false);
    assert.equal(stopped, false);

    // Recognized swipe on event summary row DOES navigate AND suppresses synthetic click
    performSwipe(el, 260, 300, 160, 300, { target: createFakeTarget('.calendar-event-summary-btn') });
    assert.equal(calls.length, 1);

    el.dispatch('click', {
        preventDefault: () => { prevented = true; },
        stopPropagation: () => { stopped = true; }
    }, true);
    assert.equal(prevented, true);
    assert.equal(stopped, true);

    // Subsequent click after suppression window is not blocked
    advanceTime(DEFAULT_OPTIONS.clickSuppressMs + 50);
    let laterPrevented = false;
    el.dispatch('click', {
        preventDefault: () => { laterPrevented = true; },
        stopPropagation: () => {}
    }, true);
    assert.equal(laterPrevented, false);
});

test('Disconnected circuit and open modal dialogs do not queue or trigger navigation', () => {
    const { controller, docClasses } = createFakeEnv({ disconnected: true });
    const el = createFakeElement(['calendar-days-list']);
    const calls = [];
    const dotNetRef = { invokeMethodAsync: (m, d) => { calls.push({ m, d }); return Promise.resolve(); } };

    controller.attach(el, dotNetRef);
    performSwipe(el, 260, 300, 140, 300);
    assert.equal(calls.length, 0);

    // Reconnect -> should NOT replay earlier swipe
    docClasses.delete('phew-circuit-disconnected');
    assert.equal(calls.length, 0);

    // Now a fresh swipe works
    performSwipe(el, 260, 300, 140, 300);
    assert.equal(calls.length, 1);

    // Open modal blocks swipe
    const envWithDialog = createFakeEnv({
        openDialogs: [{ id: 'event-modal', classList: { contains: () => false }, getAttribute: () => 'true' }]
    });
    const el2 = createFakeElement(['calendar-days-list']);
    const calls2 = [];
    envWithDialog.controller.attach(el2, { invokeMethodAsync: (m, d) => { calls2.push({ m, d }); return Promise.resolve(); } });
    performSwipe(el2, 260, 300, 140, 300);
    assert.equal(calls2.length, 0);
});

test('In-flight guard prevents duplicate navigation during async load', async () => {
    const { controller } = createFakeEnv();
    const el = createFakeElement(['calendar-days-list']);
    const calls = [];
    let resolvePending;
    const dotNetRef = {
        invokeMethodAsync: (m, d) => {
            calls.push({ m, d });
            return new Promise((resolve) => { resolvePending = resolve; });
        }
    };

    controller.attach(el, dotNetRef);
    performSwipe(el, 260, 300, 140, 300);
    performSwipe(el, 260, 300, 140, 300); // while first is still pending

    assert.equal(calls.length, 1);
    resolvePending();
    await Promise.resolve();
    await Promise.resolve();

    // After completion, another swipe works
    performSwipe(el, 260, 300, 140, 300);
    assert.equal(calls.length, 2);
});

test('Attach prevents duplicate listeners and detach cleans up completely', () => {
    const { controller } = createFakeEnv();
    const el1 = createFakeElement(['calendar-days-list']);
    const el2 = createFakeElement(['calendar-days-list']);
    const dotNetRef = { invokeMethodAsync: () => Promise.resolve() };

    const h1 = controller.attach(el1, dotNetRef);
    const h1Again = controller.attach(el1, dotNetRef, null, h1);
    assert.equal(h1Again, h1);
    assert.equal(controller.getActiveCount(), 1);
    assert.equal(el1.listenerCount('touchstart'), 1);

    // Re-attaching to new DOM element detaches old one
    const h2 = controller.attach(el2, dotNetRef, null, h1);
    assert.notEqual(h2, h1);
    assert.equal(controller.getActiveCount(), 1);
    assert.equal(el1.listenerCount('touchstart'), 0);
    assert.equal(el2.listenerCount('touchstart'), 1);

    // Detach removes all listeners
    assert.equal(controller.detach(h2), true);
    assert.equal(controller.getActiveCount(), 0);
    assert.equal(el2.listenerCount('touchstart'), 0);
    assert.equal(el2.listenerCount('click', true), 0);
});
