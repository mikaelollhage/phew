'use strict';

const assert = require('assert').strict;
const fs = require('fs');
const path = require('path');
const vm = require('vm');

const cookingHelperPath = path.resolve(__dirname, '../../../src/Phew.Web/wwwroot/js/cooking-helper.js');
const code = fs.readFileSync(cookingHelperPath, 'utf8');

const sandbox = {
    window: { innerWidth: 390, innerHeight: 844 },
    console,
    setTimeout,
    clearTimeout
};
vm.runInNewContext(code, sandbox);

const phew = sandbox.window.phew;
assert.ok(phew && typeof phew.computeContextualMenuPlacement === 'function');

const tests = [];
function test(name, fn) {
    tests.push({ name, fn });
}

test('opens downward when sufficient space exists below trigger', () => {
    const res = phew.computeContextualMenuPlacement(
        { top: 120, bottom: 164, left: 330, right: 374 },
        { width: 176, height: 180 },
        { left: 8, top: 68, right: 382, bottom: 836 }
    );
    assert.equal(res.placement, 'bottom');
    assert.equal(res.top, 168);
    assert.equal(res.maxHeight, null);
    assert.ok(res.left >= 8 && res.left + 176 <= 382);
});

test('opens upward when insufficient space below but sufficient space above', () => {
    const res = phew.computeContextualMenuPlacement(
        { top: 740, bottom: 784, left: 330, right: 374 },
        { width: 176, height: 180 },
        { left: 8, top: 68, right: 382, bottom: 836 }
    );
    assert.equal(res.placement, 'top');
    assert.equal(res.top, 556);
    assert.equal(res.maxHeight, null);
});

test('chooses direction with most space and caps maxHeight when constrained in both directions', () => {
    const res = phew.computeContextualMenuPlacement(
        { top: 200, bottom: 244, left: 260, right: 304 },
        { width: 176, height: 320 },
        { left: 8, top: 68, right: 382, bottom: 420 }
    );
    assert.equal(res.placement, 'bottom');
    assert.ok(res.maxHeight !== null && res.maxHeight <= 172);
    assert.ok(res.top >= 68);
});

test('shifts horizontally to stay inside narrow 320px viewport', () => {
    const res = phew.computeContextualMenuPlacement(
        { top: 120, bottom: 164, left: 10, right: 54 },
        { width: 200, height: 160 },
        { left: 8, top: 68, right: 312, bottom: 560 }
    );
    assert.equal(res.left, 8);
});

test('clamps contextual menu bounds above fixed recipe-edit-bottom-actions save bar', () => {
    const prevDoc = sandbox.document;
    const prevGetComputedStyle = sandbox.getComputedStyle;
    const prevWindow = sandbox.window;

    sandbox.window = { innerWidth: 390, innerHeight: 844 };
    sandbox.document = {
        querySelector: (sel) => {
            if (sel === '.recipe-edit-bottom-actions') {
                return { getBoundingClientRect: () => ({ top: 770, bottom: 844, height: 74 }) };
            }
            return null;
        }
    };
    sandbox.getComputedStyle = () => ({ display: 'flex', position: 'fixed' });

    try {
        const bounds = phew._getContextualMenuViewportBounds({ closest: () => null });
        assert.equal(bounds.bottom, 762);
    } finally {
        sandbox.document = prevDoc;
        sandbox.getComputedStyle = prevGetComputedStyle;
        sandbox.window = prevWindow;
    }
});

test('import review lifts the save bar and focused field above the keyboard and releases listeners', () => {
    const listeners = {};
    let inset;
    let scrolled;
    const viewport = {
        height: 844, offsetTop: 0, scale: 1,
        addEventListener(name, callback, options) {
            listeners[name] = callback;
            options.signal.addEventListener('abort', () => delete listeners[name]);
        }
    };
    const bar = {
        offsetHeight: 65,
        contains: () => false,
        getBoundingClientRect: () => ({ top: 779 - parseInt(inset, 10) })
    };
    const page = {
        style: { setProperty: (name, value) => { inset = value; } },
        contains: () => true,
        querySelector: () => bar,
        addEventListener: viewport.addEventListener
    };
    const context = {
        AbortController,
        window: { innerHeight: 844, visualViewport: viewport, scrollBy: (_, y) => { scrolled = y; } },
        document: {
            querySelector: () => page,
            activeElement: { matches: () => true, getBoundingClientRect: () => ({ height: 44, bottom: 600 }) }
        }
    };
    vm.runInNewContext(code, context);
    context.window.phew.trackImportViewport(true);
    assert.equal(inset, '0px');
    assert.equal(scrolled, undefined);
    viewport.height = 504;
    viewport.offsetTop = 20;
    listeners.resize();
    assert.equal(inset, '320px');
    assert.equal(scrolled, 149);
    viewport.scale = 2;
    listeners.scroll();
    assert.equal(inset, '0px');
    context.window.phew.trackImportViewport(false);
    assert.deepEqual(Object.keys(listeners), []);
});

let passed = 0;
for (const t of tests) {
    t.fn();
    passed++;
    console.log('PASS:', t.name);
}
console.log(`\nTotal: ${passed} passed, 0 failed`);
