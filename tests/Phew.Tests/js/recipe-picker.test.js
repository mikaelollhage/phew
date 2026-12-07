const assert = require('assert').strict;
const fs = require('fs');
const path = require('path');
const vm = require('vm');

function loadRecipePickerModule({ coarsePointer = false, innerWidth = 1280 } = {}) {
  const filePath = path.resolve(__dirname, '../../../src/Phew.Web/wwwroot/js/recipe-picker.js');
  let source = fs.readFileSync(filePath, 'utf8');
  source = source.replace(/export function /g, 'function ');
  source += '\nmodule.exports = { captureOpener, focusOnOpen, restoreOpener };\n';

  const docClasses = new Set();
  const bodyClasses = new Set();
  const openerBtn = {
    isConnected: true,
    focused: false,
    focus() { this.focused = true; }
  };

  const sandbox = {
    module: { exports: {} },
    exports: {},
    document: {
      activeElement: openerBtn,
      body: { classList: { add: (c) => bodyClasses.add(c), remove: (c) => bodyClasses.delete(c) } },
      documentElement: { classList: { add: (c) => docClasses.add(c), remove: (c) => docClasses.delete(c) } }
    },
    window: {
      innerWidth,
      matchMedia: (q) => ({ matches: q === '(pointer: coarse)' ? coarsePointer : false })
    },
    requestAnimationFrame: (cb) => cb()
  };

  vm.runInNewContext(source, sandbox);
  return {
    ...sandbox.module.exports,
    docClasses,
    bodyClasses,
    openerBtn
  };
}

let passed = 0;
function test(name, fn) {
  fn();
  console.log(`PASS: ${name}`);
  passed++;
}

test('focusOnOpen focuses dialog container instead of search input on mobile/coarse pointer', () => {
  const mod = loadRecipePickerModule({ coarsePointer: true, innerWidth: 390 });
  const searchEl = { focused: false, focus() { this.focused = true; } };
  const dialogEl = { focused: false, focus() { this.focused = true; } };
  mod.focusOnOpen(searchEl, dialogEl);
  assert.equal(searchEl.focused, false);
  assert.equal(dialogEl.focused, true);
});

test('focusOnOpen focuses search input on desktop fine pointer', () => {
  const mod = loadRecipePickerModule({ coarsePointer: false, innerWidth: 1280 });
  const searchEl = { focused: false, focus() { this.focused = true; } };
  const dialogEl = { focused: false, focus() { this.focused = true; } };
  mod.focusOnOpen(searchEl, dialogEl);
  assert.equal(searchEl.focused, true);
  assert.equal(dialogEl.focused, false);
});

test('captureOpener and restoreOpener manage scroll lock and restore focus', () => {
  const mod = loadRecipePickerModule({ coarsePointer: true, innerWidth: 390 });
  mod.captureOpener();
  assert.equal(mod.docClasses.has('rb-modal-open'), true);
  assert.equal(mod.bodyClasses.has('rb-modal-open'), true);
  mod.restoreOpener();
  assert.equal(mod.docClasses.has('rb-modal-open'), false);
  assert.equal(mod.bodyClasses.has('rb-modal-open'), false);
  assert.equal(mod.openerBtn.focused, true);
});

console.log(`\nTotal: ${passed} passed, 0 failed`);
