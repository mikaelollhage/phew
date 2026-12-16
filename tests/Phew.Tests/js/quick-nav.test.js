const assert = require('assert').strict;
const {
    SCHEMA_VERSION,
    STORAGE_KEY,
    HALF_LIFE_DAYS,
    MS_PER_DAY,
    INACTIVITY_THRESHOLD,
    COLD_START_ADMISSION_THRESHOLD,
    RELATIVE_HYSTERESIS_FACTOR,
    DEFAULT_ORDER,
    ALL_DESTINATIONS,
    createDefaultState,
    mapRouteToDestination,
    computeEffectiveScore,
    normalizeState,
    recordVisit,
    evaluateRanking,
    createQuickNavController
} = require('../../../src/Phew.Web/wwwroot/js/quick-nav.js');

const tests = [];
function test(name, fn) {
    tests.push({ name, fn });
}

function createFakeStorage(initial = {}) {
    const map = new Map(Object.entries(initial));
    return {
        getItem(key) {
            return map.has(key) ? map.get(key) : null;
        },
        setItem(key, value) {
            map.set(key, String(value));
        },
        removeItem(key) {
            map.delete(key);
        },
        dump() {
            return Object.fromEntries(map.entries());
        }
    };
}

function createFakeWindow(initialPath = '/') {
    const listeners = new Map();
    const loc = { pathname: initialPath };
    const hist = {
        pushState(_state, _title, url) {
            if (typeof url === 'string') {
                loc.pathname = url.split('?')[0].split('#')[0] || '/';
            }
        },
        replaceState(_state, _title, url) {
            if (typeof url === 'string') {
                loc.pathname = url.split('?')[0].split('#')[0] || '/';
            }
        }
    };
    return {
        location: loc,
        history: hist,
        addEventListener(type, fn) {
            if (!listeners.has(type)) listeners.set(type, new Set());
            listeners.get(type).add(fn);
        },
        removeEventListener(type, fn) {
            if (listeners.has(type)) listeners.get(type).delete(fn);
        },
        dispatchPopState(newPath) {
            loc.pathname = newPath;
            for (const fn of (listeners.get('popstate') || [])) {
                fn();
            }
        },
        listenerCount(type) {
            return listeners.has(type) ? listeners.get(type).size : 0;
        }
    };
}

const BASE_MS = Date.UTC(2026, 10, 1, 12, 0, 0);

// 1. Default order & 4 unique eligible destinations
test('Scenario A: Fresh browser returns exact default order with 4 unique destinations', () => {
    const res = evaluateRanking(createDefaultState(), BASE_MS);
    assert.deepEqual(res.shortcuts, ['shopping-list', 'calendar', 'weekly-menu', 'todo']);
    assert.equal(new Set(res.shortcuts).size, 4);
    assert.equal(res.nextState.hasEstablishedRanking, false);
});

// 2. Cold-start protection (Scenario B)
test('Scenario B: One isolated visit to non-default destination does not replace default shortcut', () => {
    let state = createDefaultState();
    state = recordVisit(state, 'recipes', BASE_MS);
    const res = evaluateRanking(state, BASE_MS);
    assert.deepEqual(res.shortcuts, ['shopping-list', 'calendar', 'weekly-menu', 'todo']);
    assert.equal(res.nextState.hasEstablishedRanking, false);
});

// 3. Sustained usage (Scenario C)
test('Scenario C: Sustained usage (>= 2.0) admits non-default destination during cold start', () => {
    let state = createDefaultState();
    state = recordVisit(state, 'recipes', BASE_MS);
    state = recordVisit(state, 'recipes', BASE_MS + 3600 * 1000);
    state = recordVisit(state, 'recipes', BASE_MS + 7200 * 1000);
    const res = evaluateRanking(state, BASE_MS + 7200 * 1000);
    assert.ok(res.shortcuts.includes('recipes'));
    assert.equal(res.shortcuts[0], 'recipes');
    assert.equal(res.shortcuts.length, 4);
    assert.equal(res.nextState.hasEstablishedRanking, true);
});

// 4. Relative hysteresis (Scenario D)
test('Scenario D: Similar active scores preserve existing relative order', () => {
    const state = {
        version: SCHEMA_VERSION,
        scores: {
            'shopping-list': { score: 2.0, updatedAt: BASE_MS },
            'calendar': { score: 2.3, updatedAt: BASE_MS } // 2.3 <= 2.0 * 1.20 (2.4)
        },
        displayedOrder: ['shopping-list', 'calendar', 'weekly-menu', 'todo'],
        hasEstablishedRanking: true
    };
    const res = evaluateRanking(state, BASE_MS);
    assert.deepEqual(res.shortcuts, ['shopping-list', 'calendar', 'weekly-menu', 'todo']);
});

// 5. Strong challenger (Scenario E)
test('Scenario E: Strong challenger (> 1.20x) overtakes incumbent', () => {
    const state = {
        version: SCHEMA_VERSION,
        scores: {
            'shopping-list': { score: 2.0, updatedAt: BASE_MS },
            'calendar': { score: 2.5, updatedAt: BASE_MS } // 2.5 > 2.0 * 1.20 (2.4)
        },
        displayedOrder: ['shopping-list', 'calendar', 'weekly-menu', 'todo'],
        hasEstablishedRanking: true
    };
    const res = evaluateRanking(state, BASE_MS);
    assert.equal(res.shortcuts[0], 'calendar');
    assert.equal(res.shortcuts[1], 'shopping-list');
});

// 6. Exponential decay with 14-day half-life
test('Exponential decay uses exact 14-day half-life', () => {
    const entry = { score: 8.0, updatedAt: BASE_MS };
    assert.equal(computeEffectiveScore(entry, BASE_MS), 8.0);
    assert.ok(Math.abs(computeEffectiveScore(entry, BASE_MS + 14 * MS_PER_DAY) - 4.0) < 1e-9);
    assert.ok(Math.abs(computeEffectiveScore(entry, BASE_MS + 28 * MS_PER_DAY) - 2.0) < 1e-9);
});

// 7. Parameterized inactivity durations (14, 30, 90, 140, 365 days)
for (const days of [14, 30, 90, 140, 365]) {
    test(`Inactivity decay at ${days} days behaves according to 14-day half-life and 0.1 threshold`, () => {
        const initialScore = 4.0;
        const expectedEffective = initialScore * Math.pow(0.5, days / HALF_LIFE_DAYS);
        const now = BASE_MS + days * MS_PER_DAY;
        const state = {
            version: SCHEMA_VERSION,
            scores: { 'categories': { score: initialScore, updatedAt: BASE_MS } },
            displayedOrder: ['categories', 'shopping-list', 'calendar', 'weekly-menu'],
            hasEstablishedRanking: true
        };
        const actualEff = computeEffectiveScore(state.scores.categories, now);
        assert.ok(Math.abs(actualEff - expectedEffective) < 1e-9);

        const res = evaluateRanking(state, now);
        if (expectedEffective >= INACTIVITY_THRESHOLD) {
            assert.equal(res.shortcuts[0], 'categories');
            assert.equal(res.nextState.hasEstablishedRanking, true);
        } else {
            // Complete inactivity restores exact default order and cold-start behavior
            assert.deepEqual(res.shortcuts, [...DEFAULT_ORDER]);
            assert.equal(res.nextState.hasEstablishedRanking, false);
        }
    });
}

// 8. Owner's 140-day prototype regression (Scenario G)
test('Scenario G: Owner 140-day prototype regression replaces stale Kategorier and Favoriter', () => {
    const now = BASE_MS + 140 * MS_PER_DAY;
    // Categories & Favorites had high historical scores 140 days ago (decayed by 2^-10 = 1/1024 -> < 0.1)
    const state = {
        version: SCHEMA_VERSION,
        scores: {
            'categories': { score: 50.0, updatedAt: BASE_MS }, // ~0.0488 < 0.1
            'favorites': { score: 40.0, updatedAt: BASE_MS },  // ~0.0391 < 0.1
            'shopping-list': { score: 2.0, updatedAt: now },
            'calendar': { score: 2.0, updatedAt: now },
            'weekly-menu': { score: 1.0, updatedAt: now },
            'recipes': { score: 1.0, updatedAt: now },
            'todo': { score: 0.05, updatedAt: now }
        },
        displayedOrder: ['categories', 'favorites', 'shopping-list', 'calendar'],
        hasEstablishedRanking: true
    };

    const res = evaluateRanking(state, now);
    assert.deepEqual(res.shortcuts, ['shopping-list', 'calendar', 'weekly-menu', 'recipes']);
});

// 9. Scenario F & cold-start restoration after complete inactivity
test('Scenario F: Complete inactivity restores defaults and re-enables cold-start protection', () => {
    const now = BASE_MS + 140 * MS_PER_DAY;
    let state = {
        version: SCHEMA_VERSION,
        scores: { 'categories': { score: 10.0, updatedAt: BASE_MS } }, // decayed < 0.1
        displayedOrder: ['categories', 'shopping-list', 'calendar', 'weekly-menu'],
        hasEstablishedRanking: true
    };
    let res = evaluateRanking(state, now);
    assert.deepEqual(res.shortcuts, [...DEFAULT_ORDER]);
    assert.equal(res.nextState.hasEstablishedRanking, false);

    // One isolated visit to favorites should now be blocked by cold-start protection
    state = recordVisit(res.nextState, 'favorites', now + 1000);
    res = evaluateRanking(state, now + 2000);
    assert.deepEqual(res.shortcuts, [...DEFAULT_ORDER]);
});

// 10. Idempotence (Scenario H)
test('Scenario H: Repeated evaluation with unchanged state is idempotent and never oscillates', () => {
    let state = {
        version: SCHEMA_VERSION,
        scores: {
            'shopping-list': { score: 1.0, updatedAt: BASE_MS },
            'calendar': { score: 1.3, updatedAt: BASE_MS },
            'weekly-menu': { score: 1.1, updatedAt: BASE_MS },
            'recipes': { score: 2.5, updatedAt: BASE_MS }
        },
        displayedOrder: ['shopping-list', 'calendar', 'weekly-menu', 'todo'],
        hasEstablishedRanking: true
    };

    const first = evaluateRanking(state, BASE_MS);
    for (let i = 0; i < 10; i++) {
        const next = evaluateRanking(first.nextState, BASE_MS);
        assert.deepEqual(next.shortcuts, first.shortcuts);
    }
});

// 11. Clock rollback and future timestamps
test('Clock rollback and future timestamps do not cause artificial score growth', () => {
    const futureEntry = { score: 3.0, updatedAt: BASE_MS + 10 * MS_PER_DAY };
    assert.equal(computeEffectiveScore(futureEntry, BASE_MS), 3.0);

    const malformed = {
        version: SCHEMA_VERSION,
        scores: {
            'shopping-list': { score: Infinity, updatedAt: BASE_MS },
            'calendar': { score: -5, updatedAt: BASE_MS },
            'todo': { score: NaN, updatedAt: 'bad' },
            'unknown-dest': { score: 99, updatedAt: BASE_MS }
        },
        displayedOrder: ['unknown-dest', 'shopping-list', 'shopping-list'],
        hasEstablishedRanking: true
    };
    const normalized = normalizeState(malformed);
    assert.deepEqual(Object.keys(normalized.scores), []);
    assert.deepEqual(normalized.displayedOrder, ['shopping-list', 'calendar', 'weekly-menu', 'todo']);
});

// 12. Route mapping, grouping, exclusions, and query/fragment handling
test('Route mapping groups /recept and /recept/{id} and excludes admin/edit/cooking routes', () => {
    assert.equal(mapRouteToDestination('/'), null);
    assert.equal(mapRouteToDestination('/inkopslista'), 'shopping-list');
    assert.equal(mapRouteToDestination('/kalender?datum=2026-11-29'), 'calendar');
    assert.equal(mapRouteToDestination('/veckomeny#top'), 'weekly-menu');
    assert.equal(mapRouteToDestination('/att-gora'), 'todo');
    assert.equal(mapRouteToDestination('/recept'), 'recipes');
    assert.equal(mapRouteToDestination('/recept/42'), 'recipes');
    assert.equal(mapRouteToDestination('/favoriter'), 'favorites');
    assert.equal(mapRouteToDestination('/kategorier'), 'categories');

    // Excluded routes
    assert.equal(mapRouteToDestination('/installningar'), null);
    assert.equal(mapRouteToDestination('/backup'), null);
    assert.equal(mapRouteToDestination('/importera'), null);
    assert.equal(mapRouteToDestination('/recept/ny'), null);
    assert.equal(mapRouteToDestination('/recept/42/redigera'), null);
    assert.equal(mapRouteToDestination('/recept/42/laga?portioner=4'), null);
});

// 13. Navigation tracking lifecycle: no initial/reload inflation, no subroute inflation, Home reset, popstate, cleanup
test('Controller tracks meaningful transitions via pushState/popstate without inflating reloads or subroutes', () => {
    const storage = createFakeStorage();
    const win = createFakeWindow('/');
    let now = BASE_MS;
    const ctrl = createQuickNavController({ windowObj: win, storage, nowFn: () => now });

    // Init on '/' does not record anything
    ctrl.init('/');
    assert.equal(win.listenerCount('popstate'), 1);
    assert.equal(storage.getItem(STORAGE_KEY), null);

    // Repeated init does not duplicate listeners
    ctrl.init('/');
    assert.equal(win.listenerCount('popstate'), 1);

    // Navigate to /recept -> increments recipes once
    win.history.pushState({}, '', '/recept');
    // Navigate to /recept/42 -> same logical group, must NOT increment
    win.history.pushState({}, '', '/recept/42');
    // Navigate to /recept/42/laga -> excluded, preserves group
    win.history.pushState({}, '', '/recept/42/laga');
    // Back to /recept/42 -> must NOT re-increment recipes
    win.dispatchPopState('/recept/42');
    // Query-string change -> must NOT increment
    win.history.replaceState({}, '', '/recept/42?portioner=6');

    let saved = JSON.parse(storage.getItem(STORAGE_KEY));
    assert.equal(saved.scores['recipes'].score, 1);

    // Return to Home '/', then open /recept -> counts as 2nd visit, and again -> 3rd visit!
    win.history.pushState({}, '', '/');
    win.history.pushState({}, '', '/recept');
    win.history.pushState({}, '', '/');
    win.history.pushState({}, '', '/recept');
    saved = JSON.parse(storage.getItem(STORAGE_KEY));
    assert.equal(saved.scores['recipes'].score, 3);

    // Excluded admin route does not record
    win.history.pushState({}, '', '/installningar');
    saved = JSON.parse(storage.getItem(STORAGE_KEY));
    assert.equal(Object.keys(saved.scores).length, 1);

    // Evaluate on Home
    const shortcuts = ctrl.getShortcuts();
    assert.equal(shortcuts[0], 'recipes');

    // Cleanup restores history and removes popstate listener
    ctrl.dispose();
    assert.equal(win.listenerCount('popstate'), 0);
});

test('Drawer Back and Blazor rollback do not record phantom visits', () => {
    const storage = createFakeStorage();
    const win = createFakeWindow('/todo');
    const ctrl = createQuickNavController({ windowObj: win, storage, nowFn: () => BASE_MS });
    ctrl.init('/todo');
    win.phew = { isDrawerBack: () => true };
    win.dispatchPopState('/recipes');
    win.phew = null;
    win.dispatchPopState('/todo');
    assert.equal(storage.getItem(STORAGE_KEY), null);
    win.dispatchPopState('/recipes');
    assert.equal(JSON.parse(storage.getItem(STORAGE_KEY)).scores.recipes.score, 1);
    ctrl.dispose();
});

// 14. Missing / throwing / malformed localStorage fallback
test('Missing, throwing, or malformed localStorage falls back safely to defaults', () => {
    const ctrlMissing = createQuickNavController({ windowObj: createFakeWindow('/'), storage: null });
    assert.deepEqual(ctrlMissing.getShortcuts(), [...DEFAULT_ORDER]);

    const throwingStorage = {
        getItem() { throw new Error('SecurityError'); },
        setItem() { throw new Error('QuotaExceededError'); }
    };
    const ctrlThrow = createQuickNavController({ windowObj: createFakeWindow('/'), storage: throwingStorage });
    assert.deepEqual(ctrlThrow.getShortcuts(), [...DEFAULT_ORDER]);

    const malformedStorage = createFakeStorage({ [STORAGE_KEY]: '{not valid json' });
    const ctrlMalformed = createQuickNavController({ windowObj: createFakeWindow('/'), storage: malformedStorage });
    assert.deepEqual(ctrlMalformed.getShortcuts(), [...DEFAULT_ORDER]);
});

let passed = 0;
let failed = 0;
for (const t of tests) {
    try {
        t.fn();
        console.log(`PASS: ${t.name}`);
        passed++;
    } catch (err) {
        console.error(`FAIL: ${t.name}`);
        console.error(err);
        failed++;
    }
}
console.log(`\nTotal: ${passed} passed, ${failed} failed`);
if (failed > 0) {
    process.exit(1);
}
