'use strict';

const assert = require('assert').strict;
const fs = require('fs');
const path = require('path');
const vm = require('vm');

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

const cookingHelperSource = fs.readFileSync(
    path.resolve(__dirname, '../../../src/Phew.Web/wwwroot/js/cooking-helper.js'),
    'utf8'
);
const { createReconnectController } = require(
    path.resolve(__dirname, '../../../src/Phew.Web/wwwroot/js/reconnect-handler.js')
);

function createEventTarget() {
    const listeners = new Map();
    return {
        addEventListener(type, fn) {
            if (!listeners.has(type)) {
                listeners.set(type, new Set());
            }
            listeners.get(type).add(fn);
        },
        removeEventListener(type, fn) {
            if (listeners.has(type)) {
                listeners.get(type).delete(fn);
            }
        },
        dispatchEvent(event) {
            const set = listeners.get(event.type);
            if (set) {
                for (const fn of Array.from(set)) {
                    fn(event);
                }
            }
        },
        listenerCount(type) {
            return listeners.has(type) ? listeners.get(type).size : 0;
        }
    };
}

function loadPhewHelper(customOptions) {
    const opts = customOptions || {};
    const docTarget = createEventTarget();
    const winTarget = createEventTarget();

    const elementsById = opts.elementsById || {};
    const selectors = opts.selectors || {};

    const documentObj = {
        visibilityState: opts.visibilityState || 'visible',
        documentElement: {
            getAttribute: () => null,
            setAttribute: () => {},
            style: {},
            classList: { add: () => {}, remove: () => {} }
        },
        addEventListener: docTarget.addEventListener.bind(docTarget),
        removeEventListener: docTarget.removeEventListener.bind(docTarget),
        dispatchEvent: docTarget.dispatchEvent.bind(docTarget),
        getElementById: (id) => elementsById[id] || null,
        querySelector: (sel) => selectors[sel] || null,
        querySelectorAll: () => [],
        listenerCount: docTarget.listenerCount.bind(docTarget)
    };

    const windowObj = {
        localStorage: opts.localStorage,
        addEventListener: winTarget.addEventListener.bind(winTarget),
        removeEventListener: winTarget.removeEventListener.bind(winTarget),
        dispatchEvent: winTarget.dispatchEvent.bind(winTarget),
        listenerCount: winTarget.listenerCount.bind(winTarget)
    };

    const context = {
        window: windowObj,
        document: documentObj,
        navigator: { onLine: opts.onLine !== undefined ? opts.onLine : true },
        Event: function (type) { this.type = type; },
        console: { debug: () => {} }
    };
    windowObj.window = windowObj;
    vm.createContext(context);
    vm.runInContext(cookingHelperSource, context);

    return {
        phew: context.window.phew,
        documentObj,
        windowObj
    };
}

test('todo selectedListId localStorage helpers handle valid, missing, and throwing storage', () => {
    const store = new Map();
    const { phew } = loadPhewHelper({
        localStorage: {
            getItem: (k) => (store.has(k) ? store.get(k) : null),
            setItem: (k, v) => store.set(k, v),
            removeItem: (k) => store.delete(k)
        }
    });

    assert.equal(phew.getTodoSelectedListId(), null);
    assert.equal(phew.setTodoSelectedListId(42), true);
    assert.equal(store.get('phew.todo.selectedListId'), '42');
    assert.equal(phew.getTodoSelectedListId(), '42');
    assert.equal(phew.setTodoSelectedListId(null), true);
    assert.equal(phew.getTodoSelectedListId(), null);

    // Throwing localStorage falls back gracefully
    const broken = loadPhewHelper({
        localStorage: {
            getItem: () => { throw new Error('blocked'); },
            setItem: () => { throw new Error('blocked'); },
            removeItem: () => { throw new Error('blocked'); }
        }
    });
    assert.equal(broken.phew.getTodoSelectedListId(), null);
    assert.equal(broken.phew.setTodoSelectedListId(5), false);
});

test('registerTodoSyncListeners handles foreground/reconnect events, avoids duplicates, and unregisters cleanly', () => {
    const { phew, documentObj, windowObj } = loadPhewHelper();
    let resumedCalls = 0;
    const dotNetRef = {
        _id: 1,
        invokeMethodAsync: (method) => {
            if (method === 'OnClientResumedAsync') {
                resumedCalls++;
            }
            return Promise.resolve();
        }
    };

    phew.registerTodoSyncListeners(dotNetRef);
    phew.registerTodoSyncListeners(dotNetRef); // Repeated registration must not duplicate listeners

    assert.equal(documentObj.listenerCount('visibilitychange'), 1);
    assert.equal(windowObj.listenerCount('pageshow'), 1);
    assert.equal(windowObj.listenerCount('online'), 1);
    assert.equal(documentObj.listenerCount('components-reconnect-state-changed'), 1);

    documentObj.dispatchEvent({ type: 'visibilitychange' });
    windowObj.dispatchEvent({ type: 'pageshow' });
    windowObj.dispatchEvent({ type: 'online' });
    documentObj.dispatchEvent({ type: 'components-reconnect-state-changed', detail: { state: 'show' } });
    documentObj.dispatchEvent({ type: 'components-reconnect-state-changed', detail: { state: 'hide' } });
    assert.equal(resumedCalls, 4);

    // Hidden document must not invoke
    documentObj.visibilityState = 'hidden';
    documentObj.dispatchEvent({ type: 'visibilitychange' });
    assert.equal(resumedCalls, 4);

    phew.unregisterTodoSyncListeners();
    assert.equal(documentObj.listenerCount('visibilitychange'), 0);
    assert.equal(windowObj.listenerCount('pageshow'), 0);
    assert.equal(windowObj.listenerCount('online'), 0);
    assert.equal(documentObj.listenerCount('components-reconnect-state-changed'), 0);
});

test('registerRowMenuHost closes open menu on document Escape and unregisters cleanly', () => {
    const selectors = { '.ingredient-row-menu-popover': { id: 'popover' } };
    const { phew, documentObj } = loadPhewHelper({ selectors });
    let closeCalls = 0;
    const dotNetRef = {
        _id: 7,
        invokeMethodAsync: (method) => {
            if (method === 'CloseRowMenuAsync') {
                closeCalls++;
            }
            return Promise.resolve();
        }
    };

    phew.registerRowMenuHost(dotNetRef);
    phew.registerRowMenuHost(dotNetRef);
    assert.equal(documentObj.listenerCount('keydown'), 1);

    documentObj.dispatchEvent({ type: 'keydown', key: 'Escape' });
    assert.equal(closeCalls, 1);

    // No open popover -> Escape does not invoke
    selectors['.ingredient-row-menu-popover'] = null;
    documentObj.dispatchEvent({ type: 'keydown', key: 'Escape' });
    assert.equal(closeCalls, 1);

    phew.unregisterRowMenuHost(dotNetRef);
    assert.equal(documentObj.listenerCount('keydown'), 0);
});

test('focusElement focuses target when enabled and falls back when target is missing or disabled', () => {
    const focused = [];
    const primary = { disabled: false, focus: () => focused.push('primary'), scrollIntoView: () => {} };
    const disabledPrimary = { disabled: true, focus: () => focused.push('disabled'), scrollIntoView: () => {} };
    const fallback = { disabled: false, focus: () => focused.push('fallback'), scrollIntoView: () => {} };

    const { phew } = loadPhewHelper({
        elementsById: {
            'btn-1': primary,
            'btn-disabled': disabledPrimary,
            'fallback-input': fallback
        }
    });

    phew.focusElement('btn-1', 'fallback-input');
    phew.focusElement('missing-btn', 'fallback-input');
    phew.focusElement('btn-disabled', 'fallback-input');

    assert.deepEqual(focused, ['primary', 'fallback', 'fallback']);
});

test('browser-side input in data-phew-dirty-on-input blocks auto-reload until phew:clear-dirty', () => {
    const docTarget = createEventTarget();
    const winTarget = createEventTarget();
    const dirtyContainer = { id: 'todo-container' };
    let reloadCount = 0;

    const doc = {
        visibilityState: 'visible',
        documentElement: { classList: { add: () => {}, remove: () => {} } },
        addEventListener: docTarget.addEventListener.bind(docTarget),
        removeEventListener: docTarget.removeEventListener.bind(docTarget),
        dispatchEvent: docTarget.dispatchEvent.bind(docTarget),
        getElementById: () => null,
        querySelector: (sel) => (sel === '[data-phew-dirty-on-input]' ? dirtyContainer : null),
        querySelectorAll: () => []
    };
    const win = {
        location: { pathname: '/att-gora', search: '' },
        addEventListener: winTarget.addEventListener.bind(winTarget),
        removeEventListener: winTarget.removeEventListener.bind(winTarget)
    };

    const controller = createReconnectController({
        windowObj: win,
        documentObj: doc,
        navigatorObj: { onLine: true },
        storageObj: null,
        reloadFn: () => { reloadCount++; }
    });

    // Clean page is safe
    assert.deepEqual(controller.getReloadSafetyResult(), { safe: true, reason: null });

    // Browser input inside [data-phew-dirty-on-input] before Blazor server updates DOM blocks auto-reload
    docTarget.dispatchEvent({
        type: 'input',
        target: { closest: (sel) => (sel === '[data-phew-dirty-on-input]' ? dirtyContainer : null) }
    });
    assert.deepEqual(controller.getReloadSafetyResult(), { safe: false, reason: 'unsaved' });

    // Clearing dirty state via phew:clear-dirty restores safe auto-reload
    docTarget.dispatchEvent({ type: 'phew:clear-dirty' });
    assert.deepEqual(controller.getReloadSafetyResult(), { safe: true, reason: null });

    controller.handleReconnectStateChanged({ detail: { state: 'rejected' } });
    assert.equal(reloadCount, 1);

    controller.dispose();
});
