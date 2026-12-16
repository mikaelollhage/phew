(function (globalScope) {
    'use strict';

    const SCHEMA_VERSION = 1;
    const STORAGE_KEY = 'phew.home.quickNavigation';
    const HALF_LIFE_DAYS = 14;
    const MS_PER_DAY = 86400000;
    const INACTIVITY_THRESHOLD = 0.1;
    const COLD_START_ADMISSION_THRESHOLD = 2.0;
    const RELATIVE_HYSTERESIS_FACTOR = 1.20;

    const DEFAULT_ORDER = Object.freeze([
        'shopping-list',
        'calendar',
        'weekly-menu',
        'todo'
    ]);

    const ALL_DESTINATIONS = Object.freeze([
        'shopping-list',
        'calendar',
        'weekly-menu',
        'todo',
        'recipes',
        'favorites',
        'categories'
    ]);

    const DEFAULT_SET = new Set(DEFAULT_ORDER);
    const ALL_SET = new Set(ALL_DESTINATIONS);
    const TIE_BREAK_INDEX = new Map(ALL_DESTINATIONS.map((id, idx) => [id, idx]));

    function createDefaultState() {
        return {
            version: SCHEMA_VERSION,
            scores: {},
            displayedOrder: [...DEFAULT_ORDER],
            hasEstablishedRanking: false
        };
    }

    function normalizePathname(rawUrl) {
        if (typeof rawUrl !== 'string' || !rawUrl.trim()) {
            return '/';
        }

        let path = rawUrl.trim();
        const hashIdx = path.indexOf('#');
        if (hashIdx >= 0) {
            path = path.slice(0, hashIdx);
        }
        const queryIdx = path.indexOf('?');
        if (queryIdx >= 0) {
            path = path.slice(0, queryIdx);
        }

        // Strip scheme/host if a full URL was passed
        if (/^[a-zA-Z][a-zA-Z0-9+.-]*:\/\//.test(path)) {
            try {
                path = new URL(path).pathname;
            } catch (_) {
                return '/';
            }
        }

        if (!path.startsWith('/')) {
            path = '/' + path;
        }

        path = path.toLowerCase();
        if (path.length > 1 && path.endsWith('/')) {
            path = path.replace(/\/+$/, '');
        }
        return path || '/';
    }

    /**
     * Maps an application pathname to its logical destination group.
     * Returns { destination: string|null, preserveGroup: boolean }.
     * - destination: eligible destination ID if tracked, otherwise null.
     * - preserveGroup: true for excluded subroutes within a logical group (e.g. /recept/{id}/laga)
     *   so returning from cooking mode to recipe detail does not re-increment 'recipes'.
     */
    function classifyRoute(rawUrl) {
        const path = normalizePathname(rawUrl);

        if (path === '/' || path === '/hem') {
            return { destination: null, preserveGroup: false };
        }
        if (path === '/inkopslista' || path.startsWith('/inkopslista/') ||
            path === '/shopping-list' || path.startsWith('/shopping-list/')) {
            return { destination: 'shopping-list', preserveGroup: false };
        }
        if (path === '/kalender' || path.startsWith('/kalender/') ||
            path === '/calendar' || path.startsWith('/calendar/')) {
            return { destination: 'calendar', preserveGroup: false };
        }
        if (path === '/veckomeny' || path.startsWith('/veckomeny/') ||
            path === '/weekly-menu' || path.startsWith('/weekly-menu/')) {
            return { destination: 'weekly-menu', preserveGroup: false };
        }
        if (path === '/att-gora' || path.startsWith('/att-gora/') ||
            path === '/todo' || path.startsWith('/todo/')) {
            return { destination: 'todo', preserveGroup: false };
        }
        if (path === '/favoriter' || path.startsWith('/favoriter/') ||
            path === '/favorites' || path.startsWith('/favorites/')) {
            return { destination: 'favorites', preserveGroup: false };
        }
        if (path === '/kategorier' || path.startsWith('/kategorier/') ||
            path === '/categories' || path.startsWith('/categories/')) {
            return { destination: 'categories', preserveGroup: false };
        }
        if (path === '/recept' || /^\/recept\/\d+$/.test(path) ||
            path === '/recipes' || /^\/recipes\/\d+$/.test(path)) {
            return { destination: 'recipes', preserveGroup: false };
        }
        if (path.startsWith('/recept/') || path.startsWith('/recipes/')) {
            // Excluded recipe workflows (/recipes/new, /recipes/{id}/edit, /recipes/{id}/cook)
            return { destination: null, preserveGroup: true, group: 'recipes' };
        }

        // All other routes (/installningar, /backup, /importera, /error, etc.) are excluded
        return { destination: null, preserveGroup: false };
    }

    function mapRouteToDestination(rawUrl) {
        return classifyRoute(rawUrl).destination;
    }

    function computeEffectiveScore(entry, nowMs) {
        if (!entry || typeof entry !== 'object') {
            return 0;
        }
        const score = Number(entry.score);
        const updatedAt = Number(entry.updatedAt);
        if (!Number.isFinite(score) || score <= 0 || !Number.isFinite(updatedAt)) {
            return 0;
        }

        const elapsedMs = nowMs - updatedAt;
        // Guard against clock rollback or future timestamps: never grow scores backwards in time
        const elapsedDays = elapsedMs > 0 ? (elapsedMs / MS_PER_DAY) : 0;
        const effective = score * Math.pow(0.5, elapsedDays / HALF_LIFE_DAYS);
        if (!Number.isFinite(effective) || effective < 0) {
            return 0;
        }
        return effective;
    }

    function normalizeDisplayedOrder(rawOrder) {
        if (!Array.isArray(rawOrder)) {
            return [...DEFAULT_ORDER];
        }
        const seen = new Set();
        const cleaned = [];
        for (const item of rawOrder) {
            if (typeof item === 'string' && ALL_SET.has(item) && !seen.has(item)) {
                seen.add(item);
                cleaned.push(item);
                if (cleaned.length === 4) {
                    break;
                }
            }
        }
        if (cleaned.length < 4) {
            for (const fallback of DEFAULT_ORDER) {
                if (!seen.has(fallback)) {
                    seen.add(fallback);
                    cleaned.push(fallback);
                    if (cleaned.length === 4) {
                        break;
                    }
                }
            }
        }
        return cleaned;
    }

    function normalizeState(rawState) {
        if (!rawState || typeof rawState !== 'object' || rawState.version !== SCHEMA_VERSION) {
            return createDefaultState();
        }

        const normalizedScores = {};
        if (rawState.scores && typeof rawState.scores === 'object' && !Array.isArray(rawState.scores)) {
            for (const id of ALL_DESTINATIONS) {
                const entry = rawState.scores[id];
                if (entry && typeof entry === 'object') {
                    const score = Number(entry.score);
                    const updatedAt = Number(entry.updatedAt);
                    if (Number.isFinite(score) && score > 0 && Number.isFinite(updatedAt)) {
                        normalizedScores[id] = { score, updatedAt };
                    }
                }
            }
        }

        return {
            version: SCHEMA_VERSION,
            scores: normalizedScores,
            displayedOrder: normalizeDisplayedOrder(rawState.displayedOrder),
            hasEstablishedRanking: Boolean(rawState.hasEstablishedRanking)
        };
    }

    function recordVisit(rawState, destinationId, nowMs) {
        const state = normalizeState(rawState);
        if (!ALL_SET.has(destinationId)) {
            return state;
        }
        const safeNow = Number.isFinite(nowMs) ? nowMs : Date.now();
        const currentEffective = computeEffectiveScore(state.scores[destinationId], safeNow);
        state.scores[destinationId] = {
            score: currentEffective + 1,
            updatedAt: safeNow
        };
        return state;
    }

    function arraysEqual(a, b) {
        if (!Array.isArray(a) || !Array.isArray(b) || a.length !== b.length) {
            return false;
        }
        for (let i = 0; i < a.length; i++) {
            if (a[i] !== b[i]) {
                return false;
            }
        }
        return true;
    }

    /**
     * Evaluates the deterministic, idempotent 4-shortcut ranking at nowMs.
     * Returns { shortcuts: string[4], nextState: object }.
     */
    function evaluateRanking(rawState, nowMs) {
        const state = normalizeState(rawState);
        const safeNow = Number.isFinite(nowMs) ? nowMs : Date.now();

        const effectiveScores = {};
        const activeDestinations = [];
        for (const id of ALL_DESTINATIONS) {
            const eff = computeEffectiveScore(state.scores[id], safeNow);
            effectiveScores[id] = eff;
            if (eff >= INACTIVITY_THRESHOLD) {
                activeDestinations.push(id);
            }
        }

        // Complete inactivity: restore exact default order and return to cold-start behavior
        if (activeDestinations.length === 0) {
            const resetState = createDefaultState();
            return {
                shortcuts: [...DEFAULT_ORDER],
                nextState: resetState
            };
        }

        // Determine eligible active candidates (cold-start admission applies when !hasEstablishedRanking)
        const eligibleActive = activeDestinations.filter(id => {
            if (state.hasEstablishedRanking || DEFAULT_SET.has(id)) {
                return true;
            }
            return effectiveScores[id] >= COLD_START_ADMISSION_THRESHOLD;
        });

        if (eligibleActive.length === 0) {
            state.displayedOrder = [...DEFAULT_ORDER];
            return {
                shortcuts: [...DEFAULT_ORDER],
                nextState: state
            };
        }

        const eligibleSet = new Set(eligibleActive);
        const previousOrder = normalizeDisplayedOrder(state.displayedOrder);

        // Preserve relative order of active incumbents from previousOrder
        const activeIncumbents = previousOrder.filter(id => eligibleSet.has(id));
        const incumbentSet = new Set(activeIncumbents);

        // New active challengers sorted by effective score descending, then deterministic tie-breaker
        const newChallengers = eligibleActive
            .filter(id => !incumbentSet.has(id))
            .sort((a, b) => {
                const diff = effectiveScores[b] - effectiveScores[a];
                if (Math.abs(diff) > 1e-12) {
                    return diff;
                }
                return TIE_BREAK_INDEX.get(a) - TIE_BREAK_INDEX.get(b);
            });

        const rankedActive = [...activeIncumbents, ...newChallengers];

        // Stable insertion pass with 20% relative hysteresis (strict partial order -> guaranteed idempotent)
        for (let i = 1; i < rankedActive.length; i++) {
            let j = i;
            while (j > 0) {
                const challenger = rankedActive[j];
                const incumbent = rankedActive[j - 1];
                if (effectiveScores[challenger] > effectiveScores[incumbent] * RELATIVE_HYSTERESIS_FACTOR) {
                    rankedActive[j] = incumbent;
                    rankedActive[j - 1] = challenger;
                    j--;
                } else {
                    break;
                }
            }
        }

        // Fill up to 4 slots using DEFAULT_ORDER (never stale historical non-default destinations)
        const result = rankedActive.slice(0, 4);
        const resultSet = new Set(result);
        for (const fallback of DEFAULT_ORDER) {
            if (result.length >= 4) {
                break;
            }
            if (!resultSet.has(fallback)) {
                resultSet.add(fallback);
                result.push(fallback);
            }
        }

        const hasNonDefaultAdmitted = result.some(id => !DEFAULT_SET.has(id));
        const orderChangedFromDefault = !arraysEqual(result, DEFAULT_ORDER);
        const nextEstablished = state.hasEstablishedRanking || hasNonDefaultAdmitted || orderChangedFromDefault;

        state.displayedOrder = result;
        state.hasEstablishedRanking = nextEstablished;

        return {
            shortcuts: [...result],
            nextState: state
        };
    }

    function createQuickNavController(customDeps) {
        const deps = Object.assign({
            windowObj: typeof window !== 'undefined' ? window : null,
            nowFn: function () { return Date.now(); },
            storage: null
        }, customDeps || {});

        const win = deps.windowObj;
        let initialized = false;
        let disposed = false;
        let lastLogicalDestination = null;
        let origPushState = null;
        let origReplaceState = null;
        let popstateHandler = null;

        function getStorage() {
            if (deps.storage) {
                return deps.storage;
            }
            try {
                return win && win.localStorage ? win.localStorage : null;
            } catch (_) {
                return null;
            }
        }

        function readState() {
            const storage = getStorage();
            if (!storage) {
                return createDefaultState();
            }
            try {
                const raw = storage.getItem(STORAGE_KEY);
                if (!raw) {
                    return createDefaultState();
                }
                const parsed = JSON.parse(raw);
                return normalizeState(parsed);
            } catch (_) {
                return createDefaultState();
            }
        }

        function writeState(state) {
            const storage = getStorage();
            if (!storage) {
                return false;
            }
            try {
                storage.setItem(STORAGE_KEY, JSON.stringify(state));
                return true;
            } catch (_) {
                return false;
            }
        }

        function handleNavigation(url) {
            if (disposed) {
                return false;
            }
            const classification = classifyRoute(url);
            if (!classification.destination) {
                if (!classification.preserveGroup) {
                    lastLogicalDestination = null;
                }
                return false;
            }

            if (classification.destination === lastLogicalDestination) {
                return false;
            }

            lastLogicalDestination = classification.destination;
            const state = readState();
            const updated = recordVisit(state, classification.destination, deps.nowFn());
            writeState(updated);
            return true;
        }

        function getShortcuts() {
            const state = readState();
            const evaluated = evaluateRanking(state, deps.nowFn());
            writeState(evaluated.nextState);
            return evaluated.shortcuts;
        }

        function init(initialUrl) {
            if (initialized && !disposed) {
                return;
            }
            disposed = false;
            initialized = true;

            const startUrl = typeof initialUrl === 'string'
                ? initialUrl
                : (win && win.location ? win.location.pathname : '/');
            const initialClass = classifyRoute(startUrl);
            lastLogicalDestination = initialClass.destination || (initialClass.preserveGroup ? initialClass.group : null);

            if (win && win.history) {
                const historyObj = win.history;
                if (typeof historyObj.pushState === 'function' && !origPushState) {
                    origPushState = historyObj.pushState;
                    historyObj.pushState = function () {
                        const ret = origPushState.apply(this, arguments);
                        if (win.location) {
                            handleNavigation(win.location.pathname);
                        }
                        return ret;
                    };
                }
                if (typeof historyObj.replaceState === 'function' && !origReplaceState) {
                    origReplaceState = historyObj.replaceState;
                    historyObj.replaceState = function () {
                        const ret = origReplaceState.apply(this, arguments);
                        if (win.location) {
                            handleNavigation(win.location.pathname);
                        }
                        return ret;
                    };
                }
            }

            if (win && typeof win.addEventListener === 'function' && !popstateHandler) {
                popstateHandler = function () {
                    // A Back consumed by the drawer is not a visit to the previous page.
                    if (win.location && !win.phew?.isDrawerBack?.(win.location.href)) {
                        handleNavigation(win.location.pathname);
                    }
                };
                win.addEventListener('popstate', popstateHandler);
            }
        }

        function dispose() {
            if (disposed) {
                return;
            }
            disposed = true;
            initialized = false;

            if (win && win.history) {
                if (origPushState) {
                    win.history.pushState = origPushState;
                    origPushState = null;
                }
                if (origReplaceState) {
                    win.history.replaceState = origReplaceState;
                    origReplaceState = null;
                }
            }

            if (win && typeof win.removeEventListener === 'function' && popstateHandler) {
                win.removeEventListener('popstate', popstateHandler);
                popstateHandler = null;
            }
        }

        return {
            init,
            dispose,
            getShortcuts,
            handleNavigation,
            getLastDestination: function () { return lastLogicalDestination; }
        };
    }

    if (typeof window !== 'undefined') {
        const controller = createQuickNavController();
        window.phewQuickNav = {
            init: function () { controller.init(); },
            dispose: function () { controller.dispose(); },
            getShortcuts: function () { return controller.getShortcuts(); }
        };
    }

    if (typeof module !== 'undefined' && module.exports) {
        module.exports = {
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
            normalizePathname,
            classifyRoute,
            mapRouteToDestination,
            computeEffectiveScore,
            normalizeState,
            recordVisit,
            evaluateRanking,
            createQuickNavController
        };
    }
})(typeof window !== 'undefined' ? window : globalThis);
