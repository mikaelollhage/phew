import {
    detectPartialStorageLoss,
    deriveShoppingListState,
    formatConflictMessageSv,
    formatPendingCountText,
    normalizeQuickAddText
} from './shopping-sync-model.js';
import { ShoppingOfflineStore } from './shopping-offline-store.js';
import { ShoppingSyncEngine } from './shopping-sync-engine.js';

const THEME_STORAGE_KEY = 'phew.theme';

const store = new ShoppingOfflineStore();
const syncEngine = new ShoppingSyncEngine(store);

let currentRawState = {
    snapshot: null,
    pendingOps: [],
    meta: { nextSeq: 1 },
    mappings: [],
    conflicts: []
};

let availability = {
    browserOnline: typeof navigator !== 'undefined' ? navigator.onLine !== false : true,
    serverReachable: false,
    checkedOnce: false,
    isSyncing: false
};

const els = {
    themeToggleBtn: document.getElementById('theme-toggle-btn'),
    themeToggleIcon: document.getElementById('theme-toggle-icon'),
    themeColorMeta: document.getElementById('theme-color-meta'),
    returnOnlineLink: document.getElementById('return-online-link'),
    itemSummary: document.getElementById('item-summary'),
    snapshotMeta: document.getElementById('snapshot-meta'),
    statusBar: document.getElementById('status-bar'),
    statusPrimary: document.getElementById('status-primary'),
    statusSecondary: document.getElementById('status-secondary'),
    pendingSummary: document.getElementById('pending-summary'),
    statusActions: document.getElementById('status-actions'),
    retrySyncBtn: document.getElementById('retry-sync-btn'),
    statusOnlineLink: document.getElementById('status-online-link'),
    errorBanner: document.getElementById('error-banner'),
    errorMessage: document.getElementById('error-message'),
    identityMismatchBanner: document.getElementById('identity-mismatch-banner'),
    mismatchPendingList: document.getElementById('mismatch-pending-list'),
    acceptServerResetBtn: document.getElementById('accept-server-reset-btn'),
    conflictReviewBanner: document.getElementById('conflict-review-banner'),
    conflictReviewList: document.getElementById('conflict-review-list'),
    missingSnapshotView: document.getElementById('missing-snapshot-view'),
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
    checkedList: document.getElementById('checked-list')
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
    document.documentElement.style.colorScheme = normalized;
    if (els.themeColorMeta) {
        els.themeColorMeta.setAttribute('content', normalized === 'dark' ? '#000000' : '#FFFFFF');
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
    } catch (_) {
        // Ignore storage errors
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
    } catch (_) {
        return isoString;
    }
}

function renderStatus(derived) {
    const isOfflineMode = !availability.browserOnline || !availability.serverReachable;
    els.statusBar.classList.toggle('is-offline', isOfflineMode && !availability.isSyncing);

    if (availability.isSyncing) {
        els.statusPrimary.textContent = 'Synkroniserar ändringar…';
        els.statusSecondary.hidden = true;
    } else if (!availability.checkedOnce) {
        els.statusPrimary.textContent = 'Kontrollerar anslutning…';
        els.statusSecondary.hidden = true;
    } else if (!availability.browserOnline) {
        els.statusPrimary.textContent = 'Du handlar offline';
        els.statusSecondary.textContent = 'Ingen nätverksanslutning. Ändringarna sparas på den här enheten.';
        els.statusSecondary.hidden = false;
    } else if (!availability.serverReachable) {
        els.statusPrimary.textContent = 'Du handlar offline';
        els.statusSecondary.textContent = 'Servern kan inte nås just nu. Ändringarna sparas på den här enheten.';
        els.statusSecondary.hidden = false;
    } else {
        els.statusPrimary.textContent = 'Ansluten till PHEW!';
        els.statusSecondary.textContent = derived.pendingCount === 0
            ? 'Allt är synkroniserat.'
            : 'Anslutningen är tillbaka.';
        els.statusSecondary.hidden = false;
    }

    if (derived.hasSnapshot) {
        els.pendingSummary.textContent = formatPendingCountText(derived.pendingCount);
        els.pendingSummary.hidden = false;
    } else {
        els.pendingSummary.hidden = true;
    }

    const canReturnOnline = availability.checkedOnce && availability.browserOnline && availability.serverReachable;
    if (els.returnOnlineLink) {
        els.returnOnlineLink.hidden = !canReturnOnline;
    }
    if (els.statusOnlineLink) {
        els.statusOnlineLink.hidden = !canReturnOnline;
    }
    if (els.retrySyncBtn) {
        els.retrySyncBtn.hidden = !(derived.hasSnapshot && derived.pendingCount > 0 && !availability.isSyncing && !currentRawState.meta?.identityMismatch);
    }
    if (els.statusActions) {
        els.statusActions.hidden = els.statusOnlineLink.hidden && els.retrySyncBtn.hidden;
    }
}

function renderConflictsAndMismatch(derived) {
    const mismatch = currentRawState.meta?.identityMismatch;
    const partialLoss = detectPartialStorageLoss(currentRawState);
    if ((mismatch || partialLoss) && els.identityMismatchBanner) {
        els.identityMismatchBanner.hidden = false;
        const headingEl = els.identityMismatchBanner.querySelector('.conflict-heading');
        const descEl = document.getElementById('mismatch-desc');
        if (partialLoss) {
            if (headingEl) headingEl.textContent = 'Lokal synkroniseringsinformation saknas';
            if (descEl) descEl.textContent = 'Delar av den lokala lagringen saknas på enheten. Dina väntande ändringar finns kvar nedan för granskning innan du hämtar en ny lista från servern.';
        } else {
            if (headingEl) headingEl.textContent = 'Inköpslistan på servern har återställts';
            if (descEl) descEl.textContent = 'Serverns inköpslista har bytts ut eller återställts sedan din senaste synkronisering. Dina osparade ändringar finns kvar nedan så att ingenting går förlorat.';
        }
        els.mismatchPendingList.textContent = '';
        for (const op of currentRawState.pendingOps || []) {
            const li = document.createElement('li');
            li.className = 'conflict-item';
            const span = document.createElement('span');
            span.className = 'conflict-item-text';
            if (op.type === 'add_item') {
                span.textContent = `Lägg till: ${op.rawText}`;
            } else {
                const label = op.itemLabel || 'vara';
                span.textContent = op.desiredChecked
                    ? `Bocka av: ${label}`
                    : `Avmarkera: ${label}`;
            }
            li.appendChild(span);
            els.mismatchPendingList.appendChild(li);
        }
    } else if (els.identityMismatchBanner) {
        els.identityMismatchBanner.hidden = true;
    }

    const conflicts = derived.conflicts || [];
    if (conflicts.length > 0 && els.conflictReviewBanner) {
        els.conflictReviewBanner.hidden = false;
        els.conflictReviewList.textContent = '';
        for (const conflict of conflicts) {
            const li = document.createElement('li');
            li.className = 'conflict-item';

            const textSpan = document.createElement('span');
            textSpan.className = 'conflict-item-text';
            textSpan.textContent = formatConflictMessageSv(conflict);

            const dismissBtn = document.createElement('button');
            dismissBtn.type = 'button';
            dismissBtn.className = 'btn-secondary conflict-dismiss-btn';
            dismissBtn.textContent = 'OK, stäng';
            dismissBtn.addEventListener('click', () => handleDismissConflict(conflict.reviewId));

            li.appendChild(textSpan);
            li.appendChild(dismissBtn);
            els.conflictReviewList.appendChild(li);
        }
    } else if (els.conflictReviewBanner) {
        els.conflictReviewBanner.hidden = true;
    }
}

function createItemElement(item) {
    const li = document.createElement('li');
    li.className = `shopping-item${item.isChecked ? ' is-checked' : ''}`;
    li.dataset.itemKey = item.key;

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
    btn.addEventListener('click', () => handleToggleItem(item.key, !item.isChecked));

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
    const derived = deriveShoppingListState(
        currentRawState.snapshot,
        currentRawState.pendingOps,
        currentRawState.mappings,
        currentRawState.conflicts
    );

    renderStatus(derived);
    renderConflictsAndMismatch(derived);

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

    const syncedTime = formatTimestampSv(currentRawState.meta?.lastSyncedAt || derived.snapshot.downloadedAt);
    if (syncedTime) {
        els.snapshotMeta.textContent = `Senast synkroniserad ${syncedTime}`;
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

async function handleToggleItem(key, desiredChecked) {
    clearError();
    try {
        await store.enqueueSetChecked({ key, desiredChecked });
        await reloadFromStore();
        if (availability.browserOnline && document.visibilityState !== 'hidden') {
            syncEngine.resetRetryBudgetAndSync();
        }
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
        if (availability.browserOnline && document.visibilityState !== 'hidden') {
            syncEngine.resetRetryBudgetAndSync();
        }
    } catch (err) {
        showError(err?.message || 'Kunde inte lägga till varan på den här enheten.');
    }
}

async function handleDismissConflict(reviewId) {
    clearError();
    try {
        await store.dismissConflictReview(reviewId);
        await reloadFromStore();
    } catch (err) {
        showError(err?.message || 'Kunde inte stänga meddelandet.');
    }
}

async function handleAcceptServerReset() {
    clearError();
    try {
        availability.isSyncing = true;
        render();
        await syncEngine.refreshSnapshot({ allowIdentityReset: true });
        availability.serverReachable = true;
        availability.checkedOnce = true;
    } catch (err) {
        showError(err?.message || 'Kunde inte hämta den nya listan från servern.');
    } finally {
        availability.isSyncing = false;
        await reloadFromStore();
    }
}

async function runForegroundSyncAndProbe() {
    availability.browserOnline = typeof navigator !== 'undefined' ? navigator.onLine !== false : true;
    if (!availability.browserOnline) {
        availability.serverReachable = false;
        availability.checkedOnce = true;
        render();
        return;
    }

    if (currentRawState.snapshot && currentRawState.pendingOps.length > 0) {
        const res = await syncEngine.resetRetryBudgetAndSync({ forceSnapshotRefresh: false });
        availability.serverReachable = res.status !== 'unreachable';
        availability.checkedOnce = true;
        await reloadFromStore();
    } else if (currentRawState.snapshot) {
        const reachable = await syncEngine.checkServerReachability();
        availability.serverReachable = reachable;
        if (reachable) {
            try {
                await syncEngine.refreshSnapshot();
            } catch (_) {
                // Keep existing snapshot if refresh fails
            }
        }
        availability.checkedOnce = true;
        await reloadFromStore();
    } else {
        availability.serverReachable = await syncEngine.checkServerReachability();
        availability.checkedOnce = true;
        render();
    }
}

function wireEvents() {
    if (els.themeToggleBtn) {
        els.themeToggleBtn.addEventListener('click', toggleTheme);
    }
    if (els.quickAddForm) {
        els.quickAddForm.addEventListener('submit', handleQuickAddSubmit);
    }
    if (els.retrySyncBtn) {
        els.retrySyncBtn.addEventListener('click', () => {
            clearError();
            runForegroundSyncAndProbe();
        });
    }
    if (els.acceptServerResetBtn) {
        els.acceptServerResetBtn.addEventListener('click', handleAcceptServerReset);
    }

    syncEngine.subscribe(async (evt) => {
        if (evt.type === 'sync_started') {
            availability.isSyncing = true;
            render();
        } else if (evt.type === 'sync_completed' || evt.type === 'identity_mismatch' || evt.type === 'partial_storage_loss') {
            availability.isSyncing = false;
            availability.serverReachable = true;
            availability.checkedOnce = true;
            await reloadFromStore();
        } else if (evt.type === 'sync_blocked') {
            availability.isSyncing = false;
            availability.serverReachable = true;
            availability.checkedOnce = true;
            showError('Synkroniseringen pausades eftersom ändringarna inte kunde tas emot i följd. Försök igen eller hämta om listan.');
            await reloadFromStore();
        } else if (evt.type === 'sync_rate_limited' || evt.type === 'sync_http_error') {
            availability.isSyncing = false;
            availability.serverReachable = true;
            availability.checkedOnce = true;
            showError(evt.message || 'Servern kunde inte ta emot ändringarna just nu.');
            render();
        } else if (evt.type === 'sync_failed') {
            availability.isSyncing = false;
            availability.serverReachable = false;
            availability.checkedOnce = true;
            render();
        }
    });

    store.onExternalChange(() => {
        reloadFromStore().catch(() => {});
    });

    window.addEventListener('online', () => {
        availability.browserOnline = true;
        runForegroundSyncAndProbe();
    });
    window.addEventListener('offline', () => {
        availability.browserOnline = false;
        availability.serverReachable = false;
        availability.checkedOnce = true;
        render();
    });
    document.addEventListener('visibilitychange', () => {
        if (document.visibilityState === 'visible') {
            reloadFromStore().then(() => runForegroundSyncAndProbe()).catch(() => {});
        }
    });
    window.addEventListener('pageshow', () => {
        reloadFromStore().then(() => runForegroundSyncAndProbe()).catch(() => {});
    });
}

async function init() {
    applyTheme(document.documentElement.getAttribute('data-theme') || 'light');
    wireEvents();

    try {
        await reloadFromStore();
    } catch (err) {
        showError(err?.message || 'Kunde inte läsa den lokala inköpslistan.');
    }

    await runForegroundSyncAndProbe();
}

init();
