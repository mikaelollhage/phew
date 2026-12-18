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

function createTestEnvironment({ elements = {}, reducedMotion = false, visualViewport, activeElement } = {}) {
    const windowObj = {
        visualViewport,
        matchMedia: (query) => ({
            matches: query.includes('prefers-reduced-motion') ? reducedMotion : false,
            addEventListener: () => {},
            removeEventListener: () => {}
        })
    };
    const documentObj = {
        activeElement,
        querySelector: (selector) => elements[selector] || null,
        getElementById: (id) => elements[id] || null,
        addEventListener: () => {},
        removeEventListener: () => {}
    };
    const context = {
        AbortController,
        window: windowObj,
        document: documentObj,
        navigator: {},
        console: { debug: () => {}, error: () => {} }
    };
    windowObj.document = documentObj;
    vm.runInNewContext(cookingHelperSource, context);
    return context.window.phew;
}

test('Calendar follows a panned keyboard viewport, reveals the focused field and stops tracking on close', () => {
    const listeners = {};
    const viewport = {
        height: 800, offsetTop: 0, scale: 1,
        addEventListener(name, callback, { signal }) {
            listeners[name] = callback;
            signal.addEventListener('abort', () => delete listeners[name]);
        }
    };
    const field = { getBoundingClientRect: () => ({ top: 356, bottom: 400 }) };
    const body = {
        scrollTop: 0,
        contains: element => element === field,
        getBoundingClientRect: () => ({ top: 60, bottom: viewport.height - 60 })
    };
    const backdrop = { style: {}, querySelector: () => body };
    const phew = createTestEnvironment({
        visualViewport: viewport, activeElement: field, elements: { '.calendar-form-backdrop': backdrop }
    });
    phew.trackCalendarViewport(true);
    assert.equal(body.scrollTop, 0);
    viewport.height = 380;
    listeners.resize();
    assert.equal(backdrop.style.height, '380px');
    assert.equal(body.scrollTop, 80);
    viewport.offsetTop = 42;
    listeners.scroll();
    assert.equal(backdrop.style.top, '42px');
    phew.trackCalendarViewport(false);
    assert.deepEqual(Object.keys(listeners), []);
});

test('Scrolls modal container up to reveal field and error above viewport', () => {
    const scrollCalls = [];
    const container = {
        scrollTop: 300,
        scrollHeight: 900,
        clientHeight: 500,
        getBoundingClientRect: () => ({ top: 100, bottom: 600 }),
        scrollTo: (opts) => scrollCalls.push(opts)
    };
    const fieldEl = {
        getBoundingClientRect: () => ({ top: 40, bottom: 80 })
    };
    const errorEl = {
        getBoundingClientRect: () => ({ top: 84, bottom: 112 })
    };

    const phew = createTestEnvironment({
        elements: {
            'calendar-form-body': container,
            'calendar-event-end-time': fieldEl,
            'calendar-event-end-time-error': errorEl
        },
        reducedMotion: false
    });

    const ok = phew.scrollModalFieldIntoView(
        'calendar-form-body',
        'calendar-event-end-time',
        'calendar-event-end-time-error'
    );

    assert.equal(ok, true);
    assert.equal(scrollCalls.length, 1);
    assert.equal(scrollCalls[0].top, 224); // 300 + (40 - 16 - 100)
    assert.equal(scrollCalls[0].behavior, 'smooth');
});

test('Scrolls modal container down to reveal both field and its error message below viewport', () => {
    const scrollCalls = [];
    const container = {
        scrollTop: 0,
        scrollHeight: 1000,
        clientHeight: 500,
        getBoundingClientRect: () => ({ top: 50, bottom: 550 }),
        scrollTo: (opts) => scrollCalls.push(opts)
    };
    const fieldEl = {
        getBoundingClientRect: () => ({ top: 510, bottom: 548 })
    };
    const errorEl = {
        getBoundingClientRect: () => ({ top: 552, bottom: 582 })
    };

    const phew = createTestEnvironment({
        elements: {
            'calendar-form-body': container,
            'calendar-event-end-time': fieldEl,
            'calendar-event-end-time-error': errorEl
        }
    });

    const ok = phew.scrollModalFieldIntoView(
        'calendar-form-body',
        'calendar-event-end-time',
        'calendar-event-end-time-error'
    );

    assert.equal(ok, true);
    assert.equal(scrollCalls.length, 1);
    assert.equal(scrollCalls[0].top, 48); // 582 + 16 - 550
    assert.equal(scrollCalls[0].behavior, 'smooth');
});

test('Respects prefers-reduced-motion by using auto scroll behavior', () => {
    const scrollCalls = [];
    const container = {
        scrollTop: 200,
        scrollHeight: 900,
        clientHeight: 500,
        getBoundingClientRect: () => ({ top: 100, bottom: 600 }),
        scrollTo: (opts) => scrollCalls.push(opts)
    };
    const fieldEl = {
        getBoundingClientRect: () => ({ top: 30, bottom: 70 })
    };

    const phew = createTestEnvironment({
        elements: {
            'calendar-form-body': container,
            'calendar-event-title': fieldEl
        },
        reducedMotion: true
    });

    const ok = phew.scrollModalFieldIntoView(
        'calendar-form-body',
        'calendar-event-title',
        'calendar-event-title-error'
    );

    assert.equal(ok, true);
    assert.equal(scrollCalls.length, 1);
    assert.equal(scrollCalls[0].behavior, 'auto');
});

test('Does not scroll when field and error are already inside modal viewport', () => {
    const scrollCalls = [];
    const container = {
        scrollTop: 100,
        scrollHeight: 900,
        clientHeight: 500,
        getBoundingClientRect: () => ({ top: 50, bottom: 550 }),
        scrollTo: (opts) => scrollCalls.push(opts)
    };
    const fieldEl = {
        getBoundingClientRect: () => ({ top: 150, bottom: 190 })
    };
    const errorEl = {
        getBoundingClientRect: () => ({ top: 194, bottom: 224 })
    };

    const phew = createTestEnvironment({
        elements: {
            'calendar-form-body': container,
            'calendar-event-end-time': fieldEl,
            'calendar-event-end-time-error': errorEl
        }
    });

    const ok = phew.scrollModalFieldIntoView(
        'calendar-form-body',
        'calendar-event-end-time',
        'calendar-event-end-time-error'
    );

    assert.equal(ok, true);
    assert.equal(scrollCalls.length, 0);
});

test('Returns false safely when container or target elements are missing', () => {
    const phew = createTestEnvironment({ elements: {} });
    const ok = phew.scrollModalFieldIntoView('missing-dialog', 'missing-field', 'missing-error');
    assert.equal(ok, false);
});
