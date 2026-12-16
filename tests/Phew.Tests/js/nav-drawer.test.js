'use strict';

const assert = require('assert').strict;
const fs = require('fs');
const path = require('path');
const vm = require('vm');

const source = fs.readFileSync(path.resolve(__dirname, '../../../src/Phew.Web/wwwroot/js/cooking-helper.js'), 'utf8');
const window = new EventTarget();
const document = new EventTarget();
const navigation = window.navigation = new EventTarget();
navigation.currentEntry = { index: 2 };
window.history = { state: { _index: 2 } };
window.location = { href: 'https://localhost/todo' };
window.requestAnimationFrame = fn => fn();
window.CloseWatcher = class {
    destroy() { this.destroyed = true; }
};
document.body = document.documentElement = { classList: { add() {}, remove() {} } };
const focus = [];
const menu = { scrollTop: 140 };
document.getElementById = id => ({
    offsetParent: document.body,
    focus: () => focus.push(id),
    querySelector: selector => selector === '.sidebar-nav' ? menu : null
});
vm.runInNewContext(source, { window, document, AbortController });
const { phew } = window;
let dismissals = 0;
phew.registerNavDrawerListener({
    invokeMethodAsync(name) {
        assert.equal(name, 'DismissDrawerAsync');
        dismissals++;
        phew.setNavDrawerState(false, true);
    }
});

function traverse(index, cancelable = true) {
    const event = new Event('navigate', { cancelable });
    event.navigationType = 'traverse';
    event.destination = { index };
    navigation.dispatchEvent(event);
    return event.defaultPrevented;
}

phew.setNavDrawerState(true, false);
assert.equal(menu.scrollTop, 0);
navigation.dispatchEvent(Object.assign(new Event('navigate'), { navigationType: 'replace' }));
assert.equal(traverse(1), true);
assert.equal(dismissals, 1);
assert.deepEqual(focus, ['mobile-drawer-close-btn', 'mobile-nav-toggle-btn']);
assert.equal(traverse(1), false);
assert.equal(traverse(3), false);
console.log('PASS: Back dismisses once and restores focus without touching history');

phew.setNavDrawerState(true, false);
assert.equal(traverse(3), false);
navigation.currentEntry.index = 3;
window.dispatchEvent(new Event('popstate'));
assert.equal(phew.isDrawerBack(window.location.href), false);
phew.setNavDrawerState(false, false);
assert.equal(traverse(1), false);
console.log('PASS: Forward is allowed and route changes release listeners');

phew.setNavDrawerState(true, false);
assert.equal(traverse(2, false), false);
navigation.currentEntry.index = 2;
window.dispatchEvent(new Event('popstate'));
navigation.currentEntry.index = 3;
window.dispatchEvent(new Event('popstate'));
assert.equal(phew.isDrawerBack(window.location.href), true);
assert.equal(phew.isDrawerBack('https://localhost/recipes'), false);
phew.setNavDrawerState(false, true);
assert.equal(phew.isDrawerBack(window.location.href), false);
console.log('PASS: Blazor fallback identifies only the original Back target');

phew.setNavDrawerState(true, false);
const watcher = phew._navDrawerCloseWatcher;
watcher.onclose();
assert.equal(watcher.destroyed, true);
assert.equal(dismissals, 2);
phew.setNavDrawerState(true, false);
document.dispatchEvent(Object.assign(new Event('keydown'), { key: 'Escape' }));
assert.equal(dismissals, 3);
phew.unregisterNavDrawerListener();
document.dispatchEvent(Object.assign(new Event('keydown'), { key: 'Escape' }));
assert.equal(dismissals, 3);
assert.equal(traverse(2), false);
console.log('PASS: native close, Escape and teardown leave no desktop handlers');
