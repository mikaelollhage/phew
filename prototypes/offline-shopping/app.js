import {
    buildSyntheticSnapshot,
    deriveShoppingListState,
    formatPendingCountText,
    normalizeQuickAddText
} from './store-model.js';
import { OfflineShoppingIdbStore } from './idb-store.js';

const THEME_STORAGE_KEY = 'phew.offlineProto.theme';
const PING_URL = './proto-ping.json';
const PING_TIMEOUT_MS = 2000;

const store = new OfflineShoppingIdbStore();

let currentRawState = {
    snapshot: null,
    pendingOps: [],
    meta: { nextSeq: 1 }
};

let availability = {
    browserOnline: typeof navigator !== 'undefined' ? navigator.onLine !== false : true,
    serverReachable: true,
    checkedOnce: false
};

const els = {
    themeToggleBtn: document.getElementById('theme-toggle-btn'),
    themeToggleIcon: document.getElementById('theme-toggle-icon'),
    themeColorMeta: document.getElementById('theme-color-meta'),
    itemSummary: document.getElementById('item-summary'),
    snapshotMeta: document.getElementById('snapshot-meta'),
    statusBar: document.getElementById('status-bar'),
    statusPrimary: document.getElementById('status-primary'),
    statusSecondary: document.getElementById('status-secondary'),
    pendingSummary: document.getElementById('pending-summary'),
    errorBanner: document.getElementById('error-banner'),
    errorMessage: document.getElementById('error-message'),
    missingSnapshotView: document.getElementById('missing-snapshot-view'),
    initSampleBtn: document.getElementById('init-sample-btn'),
    initEmptyBtn: document.getElementById('init-empty-btn'),
    shoppingView: document.getElementById('shopping-view'),
    quickAddForm: document.getElementById('quick-add-form'),
    quickAddInput: document.getElementById('quick-add-input'),
    emptyListState: document.getElementById('empty-list-state'),
    uncheckedSection: document.getElementById('unchecked-section'),
    uncheckedCount: document.getElementById('unchecked-count'),
    allCheckedNote: document.getElementById('all-checked-note'),
    uncheckedList: document.getElementById('unchecked-list'),
    checkedSection: document.getElementById('checked-section'),
    checkedCount: document.getElementById('checked-count'),
    checkedList: document.getElementById('checked-list'),
    reseedSampleBtn: document.getElementById('reseed-sample-btn'),
    reseedEmptyBtn: document.getElementById('reseed-empty-btn'),
    clearDataBtn: document.getElementById('clear-data-btn')
};

function showError(message) {
    els.errorMessage.textContent = message;
    els.errorBanner.hidden = false;
}

function clearError() {
    els.errorMessage.textContent = '';
    els.errorBanner.hidden = true;
}

function applyTheme(theme) {
    const normalized = theme === 'dark' ? 'dark' : 'light';
    document.documentElement.setAttribute('data-theme', normalized);
    if (els.themeColorMeta) {
        els.themeColorMeta.setAttribute('content', normalized === 'dark' ? '#141416' : '#ffffff');
    }
    if (els.themeToggleIcon) {
        els.themeToggleIcon.textContent = normalized === 'dark' ? '☀️' : '🌙';
    }
    if (els.themeToggleBtn) {
        els.themeToggleBtn.setAttribute(
            'aria-label',
            normalized === 'dark' ? 'Byt till ljust tema' : 'Byt till mörkt tema'
        );
    }
}

function toggleTheme() {
    const current = document.documentElement.getAttribute('data-theme') === 'dark' ? 'dark' : 'light';
    const next = current === 'dark' ? 'light' : 'dark';
    applyTheme(next);
    try {
        localStorage.setItem(THEME_STORAGE_KEY, next);
    } catch {
        // Ignore localStorage failures for theme preference
    }
}

function formatTimestampSv(isoString) {
    if (!isoString) return '';
    const date = new Date(isoString);
    if (Number.isNaN(date.getTime())) return '';
    try {
        return new Intl.DateTimeFormat('sv-SE', {
            dateStyle: 'short',
            timeStyle: 'short'
        }).format(date);
    } catch {
        return isoString;
    }
}

function renderStatus(derived) {
    const isOfflineMode = !availability.browserOnline || !availability.serverReachable;
    els.statusBar.classList.toggle('is-offline', isOfflineMode);

    if (!availability.checkedOnce) {
        els.statusPrimary.textContent = 'Kontrollerar anslutning…';
        els.statusSecondary.hidden = true;
    } else if (!availability.browserOnline) {
        els.statusPrimary.textContent = 'Du handlar offline';
        els.statusSecondary.textContent = 'Ändringarna är sparade på den här enheten.';
        els.statusSecondary.hidden = false;
    } else if (!availability.serverReachable) {
        els.statusPrimary.textContent = 'Du handlar offline';
        els.statusSecondary.textContent = 'Prototypservern kan inte nås just nu. Ändringarna är sparade på den här enheten.';
        els.statusSecondary.hidden = false;
    } else {
        els.statusPrimary.textContent = 'Prototypservern är nåbar (lokalt läge)';
        els.statusSecondary.textContent = 'Ändringar sparas på den här enheten och skickas aldrig till PHEW!.';
        els.statusSecondary.hidden = false;
    }

    if (derived.hasSnapshot) {
        els.pendingSummary.textContent = formatPendingCountText(derived.pendingCount);
        els.pendingSummary.hidden = false;
    } else {
        els.pendingSummary.hidden = true;
    }
}

function createItemElement(item) {
    const li = document.createElement('li');
    li.className = `shopping-item${item.isChecked ? ' is-checked' : ''}`;
    li.dataset.itemId = item.id;

    const btn = document.createElement('button');
    btn.type = 'button';
    btn.className = 'item-row-btn';
    btn.setAttribute('aria-pressed', String(item.isChecked));
    btn.setAttribute(
        'aria-label',
        item.isChecked ? `Avmarkera ${item.displayText}` : `Markera ${item.displayText} som klar`
    );

    const checkbox = document.createElement('span');
    checkbox.className = 'item-checkbox';
    checkbox.setAttribute('aria-hidden', 'true');
    checkbox.textContent = item.isChecked ? '✓' : '';

    const body = document.createElement('span');
    body.className = 'item-body';

    const textSpan = document.createElement('span');
    textSpan.className = 'item-text';
    textSpan.textContent = item.displayText;
    body.appendChild(textSpan);

    if (item.isLocalOnly || item.category) {
        const metaSpan = document.createElement('span');
        metaSpan.className = 'item-meta';
        metaSpan.textContent = item.isLocalOnly ? 'Tillagd lokalt' : item.category;
        body.appendChild(metaSpan);
    }

    btn.appendChild(checkbox);
    btn.appendChild(body);
    btn.addEventListener('click', () => handleToggleItem(item.id, !item.isChecked));

    li.appendChild(btn);
    return li;
}

function renderList(listEl, items) {
    listEl.textContent = '';
    for (const item of items) {
        listEl.appendChild(createItemElement(item));
    }
}

function render() {
    const derived = deriveShoppingListState(currentRawState.snapshot, currentRawState.pendingOps);
    renderStatus(derived);

    if (!derived.hasSnapshot) {
        els.itemSummary.textContent = '';
        els.snapshotMeta.hidden = true;
        els.missingSnapshotView.hidden = false;
        els.shoppingView.hidden = true;
        return;
    }

    els.missingSnapshotView.hidden = true;
    els.shoppingView.hidden = false;

    const totalCount = derived.uncheckedItems.length + derived.checkedItems.length;
    if (totalCount > 0) {
        els.itemSummary.textContent = `${derived.uncheckedItems.length} kvar · ${derived.checkedItems.length} klara`;
    } else {
        els.itemSummary.textContent = '0 varor';
    }

    const syncedTime = formatTimestampSv(derived.snapshot.downloadedAt);
    if (syncedTime) {
        els.snapshotMeta.textContent = `Syntetisk testdata · Hämtad ${syncedTime}`;
        els.snapshotMeta.hidden = false;
    } else {
        els.snapshotMeta.hidden = true;
    }

    if (totalCount === 0) {
        els.emptyListState.hidden = false;
        els.uncheckedSection.hidden = true;
        els.checkedSection.hidden = true;
        return;
    }

    els.emptyListState.hidden = true;

    els.uncheckedSection.hidden = false;
    els.uncheckedCount.textContent = `(${derived.uncheckedItems.length})`;
    if (derived.uncheckedItems.length === 0) {
        els.allCheckedNote.hidden = false;
        els.uncheckedList.hidden = true;
        els.uncheckedList.textContent = '';
    } else {
        els.allCheckedNote.hidden = true;
        els.uncheckedList.hidden = false;
        renderList(els.uncheckedList, derived.uncheckedItems);
    }

    if (derived.checkedItems.length === 0) {
        els.checkedSection.hidden = true;
        els.checkedList.textContent = '';
    } else {
        els.checkedSection.hidden = false;
        els.checkedCount.textContent = `(${derived.checkedItems.length})`;
        renderList(els.checkedList, derived.checkedItems);
    }
}

async function reloadFromStore() {
    currentRawState = await store.readState();
    render();
}

async function handleInitializeSnapshot(empty) {
    clearError();
    try {
        const snapshot = buildSyntheticSnapshot({ empty });
        await store.saveSnapshot(snapshot);
        await reloadFromStore();
    } catch (err) {
        showError(err?.message || 'Kunde inte spara snapshot lokalt på enheten.');
    }
}

async function handleClearData() {
    clearError();
    try {
        await store.clearAll();
        await reloadFromStore();
    } catch (err) {
        showError(err?.message || 'Kunde inte rensa lokal data.');
    }
}

async function handleToggleItem(itemId, desiredChecked) {
    clearError();
    try {
        await store.enqueueSetChecked(itemId, desiredChecked);
        await reloadFromStore();
    } catch (err) {
        showError(err?.message || 'Kunde inte spara ändringen på den här enheten.');
    }
}

async function handleQuickAddSubmit(event) {
    event.preventDefault();
    clearError();
    const normalized = normalizeQuickAddText(els.quickAddInput.value);
    if (!normalized) {
        els.quickAddInput.focus();
        return;
    }

    try {
        await store.enqueueAddItem(normalized);
        els.quickAddInput.value = '';
        await reloadFromStore();
        els.quickAddInput.focus();
    } catch (err) {
        showError(err?.message || 'Kunde inte lägga till varan på den här enheten.');
    }
}

async function checkAvailability() {
    const browserOnline = typeof navigator !== 'undefined' ? navigator.onLine !== false : true;
    let serverReachable = false;

    if (browserOnline) {
        const controller = typeof AbortController !== 'undefined' ? new AbortController() : null;
        const timer = controller ? setTimeout(() => controller.abort(), PING_TIMEOUT_MS) : null;
        try {
            const resp = await fetch(`${PING_URL}?t=${Date.now()}`, {
                method: 'GET',
                cache: 'no-store',
                signal: controller ? controller.signal : undefined
            });
            serverReachable = resp.ok;
        } catch {
            serverReachable = false;
        } finally {
            if (timer) clearTimeout(timer);
        }
    }

    availability = {
        browserOnline,
        serverReachable,
        checkedOnce: true
    };
    renderStatus(deriveShoppingListState(currentRawState.snapshot, currentRawState.pendingOps));
}

async function registerPrototypeServiceWorker() {
    if (!('serviceWorker' in navigator)) {
        return;
    }
    try {
        await navigator.serviceWorker.register('./sw.js', { scope: './' });
    } catch {
        // Prototype still works online/with IDB even if SW registration fails
    }
}

function bindEvents() {
    els.themeToggleBtn.addEventListener('click', toggleTheme);
    els.initSampleBtn.addEventListener('click', () => handleInitializeSnapshot(false));
    els.initEmptyBtn.addEventListener('click', () => handleInitializeSnapshot(true));
    els.reseedSampleBtn.addEventListener('click', () => handleInitializeSnapshot(false));
    els.reseedEmptyBtn.addEventListener('click', () => handleInitializeSnapshot(true));
    els.clearDataBtn.addEventListener('click', handleClearData);
    els.quickAddForm.addEventListener('submit', handleQuickAddSubmit);

    window.addEventListener('online', () => {
        checkAvailability();
    });
    window.addEventListener('offline', () => {
        availability = { browserOnline: false, serverReachable: false, checkedOnce: true };
        renderStatus(deriveShoppingListState(currentRawState.snapshot, currentRawState.pendingOps));
    });
    document.addEventListener('visibilitychange', () => {
        if (document.visibilityState === 'visible') {
            checkAvailability();
        }
    });
}

async function init() {
    applyTheme(document.documentElement.getAttribute('data-theme') || 'light');
    bindEvents();
    registerPrototypeServiceWorker();

    try {
        await reloadFromStore();
    } catch (err) {
        showError(err?.message || 'Kunde inte läsa lokal lagring på den här enheten.');
    }

    await checkAvailability();
}

// Expose minimal test/inspection hook for automated browser verification only
window.__phewOfflineProto = {
    checkAvailability,
    reloadFromStore,
    setStoreForTest: (customStore) => {
        Object.assign(store, customStore);
    }
};

init();
