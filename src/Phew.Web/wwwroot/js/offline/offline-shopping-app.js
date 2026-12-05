import {
    detectPartialStorageLoss,
    deriveShoppingListState,
    formatConflictMessageSv,
    normalizeQuickAddText
} from './shopping-sync-model.js';
import { ShoppingOfflineStore } from './shopping-offline-store.js';
import { ShoppingSyncEngine } from './shopping-sync-engine.js';
import { createOfflineTransitionCoordinator } from './offline-transition-coordinator.js';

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

let transitionCoordinator = null;

const els = {
    themeColorMeta: document.getElementById('theme-color-meta'),
    itemSummary: document.getElementById('item-summary'),
    sectionSubcount: document.getElementById('section-subcount'),
    statusBar: document.getElementById('status-bar'),
    statusPrimary: document.getElementById('status-primary'),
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

function resolveThemePreference() {
    let pref = 'system';
    try {
        const stored = window.localStorage ? window.localStorage.getItem(THEME_STORAGE_KEY) : null;
        if (stored) {
            const norm = String(stored).trim().toLowerCase();
            if (norm === 'light' || norm === 'dark' || norm === 'system') {
                pref = norm;
            }
        }
    } catch (_) {
        // Ignore storage errors
    }
    let sysDark = true;
    try {
        if (window.matchMedia) {
            sysDark = window.matchMedia('(prefers-color-scheme: dark)').matches;
        }
    } catch (_) {
        // Default to dark if matchMedia unavailable
    }
    const resolved = pref === 'light' ? 'light' : (pref === 'dark' ? 'dark' : (sysDark ? 'dark' : 'light'));
    document.documentElement.setAttribute('data-theme', resolved);
    document.documentElement.setAttribute('data-theme-preference', pref);
    document.documentElement.style.colorScheme = resolved;
    if (els.themeColorMeta) {
        els.themeColorMeta.setAttribute('content', resolved === 'light' ? '#FFFFFF' : '#000000');
    }
}

function renderStatus(derived) {
    const hasError = Boolean(els.errorBanner && !els.errorBanner.hidden);
    const hasMismatch = Boolean(currentRawState.meta?.identityMismatch) || detectPartialStorageLoss(currentRawState);
    const isOfflineMode = !availability.browserOnline || !availability.serverReachable;
    const autoReturnDeferred = Boolean(transitionCoordinator && transitionCoordinator.isAutoReturnDeferred());

    els.statusBar.classList.toggle('is-syncing', availability.isSyncing);
    els.statusBar.classList.toggle('is-warning', !availability.isSyncing && (hasError || hasMismatch));
    els.statusBar.classList.toggle('is-offline', !availability.isSyncing && !hasError && !hasMismatch && isOfflineMode);

    if (availability.isSyncing) {
        els.statusPrimary.textContent = derived.pendingCount > 0
            ? `Synkroniserar · ${derived.pendingCount} kvar…`
            : 'Synkroniserar…';
    } else if (hasError || hasMismatch) {
        els.statusPrimary.textContent = 'Kunde inte synkronisera';
    } else if (!availability.checkedOnce || isOfflineMode) {
        els.statusPrimary.textContent = derived.pendingCount > 0
            ? `Handlar offline · ${derived.pendingCount} väntar på synk`
            : 'Handlar offline';
    } else {
        els.statusPrimary.textContent = derived.pendingCount > 0
            ? `Synkroniserar · ${derived.pendingCount} kvar…`
            : 'Synkroniserad';
    }

    // Normal server unavailability is an expected operating condition, not a failure.
    // Show manual recovery actions only for genuine exceptional conditions requiring user intervention.
    const showRetrySync = Boolean(
        derived.hasSnapshot &&
        !availability.isSyncing &&
        !currentRawState.meta?.identityMismatch &&
        hasError
    );
    const showOpenOnline = Boolean(
        availability.checkedOnce &&
        availability.browserOnline &&
        availability.serverReachable &&
        (autoReturnDeferred || hasError || hasMismatch || (derived.conflicts || []).length > 0)
    );

    if (els.retrySyncBtn) {
        els.retrySyncBtn.hidden = !showRetrySync;
    }
    if (els.statusOnlineLink) {
        els.statusOnlineLink.hidden = !showOpenOnline;
    }
    if (els.statusActions) {
        els.statusActions.hidden = !showRetrySync && !showOpenOnline;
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

function formatQuantityText(quantity, quantityMax) {
    if (quantity === null || quantity === undefined) {
        return '';
    }
    const fmt = (n) => Number(n).toLocaleString('sv-SE', { maximumFractionDigits: 2 });
    if (quantityMax !== null && quantityMax !== undefined && quantityMax > quantity) {
        return `${fmt(quantity)}–${fmt(quantityMax)}`;
    }
    return fmt(quantity);
}

function createItemElement(item) {
    const li = document.createElement('li');
    li.className = `ingredient-item${item.isChecked ? ' checked' : ''} shopping-item-row`;
    li.dataset.itemKey = item.key;

    const target = document.createElement('div');
    target.className = 'shopping-row-check-target';
    target.setAttribute('role', 'checkbox');
    target.setAttribute('aria-checked', String(item.isChecked));
    target.setAttribute('tabindex', '0');
    target.setAttribute(
        'aria-label',
        item.isChecked
            ? `Återställ ${item.displayText} till att handla`
            : `Markera ${item.displayText} som klar`
    );

    const body = document.createElement('div');
    body.className = 'shopping-item-body';

    if (item.isChecked) {
        const checkedSpan = document.createElement('span');
        checkedSpan.className = 'shopping-checked-text';
        checkedSpan.textContent = item.displayText;
        body.appendChild(checkedSpan);
    } else {
        const textDiv = document.createElement('div');
        textDiv.className = 'shopping-item-text';

        if (item.quantity !== null && item.quantity !== undefined) {
            const qtySpan = document.createElement('span');
            qtySpan.className = 'shopping-item-qty';
            qtySpan.textContent = `${formatQuantityText(item.quantity, item.quantityMax)} `;
            textDiv.appendChild(qtySpan);
        }
        if (item.unit && item.unit.trim()) {
            const unitSpan = document.createElement('span');
            unitSpan.className = 'shopping-item-unit';
            unitSpan.textContent = `${item.unit.trim()} `;
            textDiv.appendChild(unitSpan);
        }
        const nameSpan = document.createElement('span');
        nameSpan.className = 'shopping-item-name';
        nameSpan.textContent = item.name || item.displayText;
        textDiv.appendChild(nameSpan);

        body.appendChild(textDiv);

        if (item.isLocalOnly) {
            const localSpan = document.createElement('span');
            localSpan.className = 'offline-item-local-badge';
            localSpan.textContent = 'Tillagd lokalt';
            body.appendChild(localSpan);
        }
    }

    target.appendChild(body);
    target.addEventListener('click', () => handleToggleItem(item.key, !item.isChecked));
    target.addEventListener('keydown', (e) => {
        if (e.key === ' ' || e.key === 'Spacebar' || e.key === 'Enter') {
            e.preventDefault();
            handleToggleItem(item.key, !item.isChecked);
        }
    });

    if (item.isChecked) {
        li.appendChild(target);
    } else {
        const mainLine = document.createElement('div');
        mainLine.className = 'shopping-row-main-line';
        mainLine.appendChild(target);
        li.appendChild(mainLine);
    }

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
        els.missingSnapshotView.hidden = false;
        els.shoppingView.hidden = true;
        if (transitionCoordinator) {
            transitionCoordinator.evaluate();
        }
        return;
    }

    els.missingSnapshotView.hidden = true;
    els.shoppingView.hidden = false;

    const totalCount = derived.uncheckedItems.length + derived.checkedItems.length;
    if (totalCount > 0) {
        els.itemSummary.textContent = `${derived.uncheckedItems.length} kvar att handla · ${derived.checkedItems.length} klara`;
        if (els.sectionSubcount) {
            els.sectionSubcount.textContent = `${derived.checkedItems.length} av ${totalCount} klara`;
        }
    } else {
        els.itemSummary.textContent = '';
        if (els.sectionSubcount) {
            els.sectionSubcount.textContent = '';
        }
    }

    if (totalCount === 0) {
        els.emptyListState.hidden = false;
        els.allCheckedNote.hidden = true;
        els.uncheckedList.hidden = true;
        els.uncheckedList.textContent = '';
        els.checkedSection.hidden = true;
        els.uncheckedCount.textContent = '(0)';
        if (transitionCoordinator) {
            transitionCoordinator.evaluate();
        }
        return;
    }

    els.emptyListState.hidden = true;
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

    if (transitionCoordinator) {
        transitionCoordinator.evaluate();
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
    if (window.matchMedia) {
        const mediaQuery = window.matchMedia('(prefers-color-scheme: dark)');
        const onSystemThemeChange = () => resolveThemePreference();
        if (typeof mediaQuery.addEventListener === 'function') {
            mediaQuery.addEventListener('change', onSystemThemeChange);
        } else if (typeof mediaQuery.addListener === 'function') {
            mediaQuery.addListener(onSystemThemeChange);
        }
    }
    window.addEventListener('storage', (evt) => {
        if (evt.key === THEME_STORAGE_KEY) {
            resolveThemePreference();
        }
    });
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
        if (transitionCoordinator) {
            transitionCoordinator.resetRecoveryBackoff();
        }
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
            if (transitionCoordinator) {
                transitionCoordinator.resetRecoveryBackoff();
            }
            reloadFromStore().then(() => runForegroundSyncAndProbe()).catch(() => {});
        } else if (transitionCoordinator) {
            transitionCoordinator.evaluate();
        }
    });
    window.addEventListener('pageshow', () => {
        if (transitionCoordinator) {
            transitionCoordinator.resetRecoveryBackoff();
        }
        reloadFromStore().then(() => runForegroundSyncAndProbe()).catch(() => {});
    });

    if (els.quickAddInput) {
        els.quickAddInput.addEventListener('input', () => {
            if (transitionCoordinator) {
                transitionCoordinator.evaluate();
            }
        });
    }
    document.addEventListener('pointerdown', () => {
        if (transitionCoordinator) {
            transitionCoordinator.noteUserInteraction();
        }
    }, { passive: true });
    document.addEventListener('keydown', () => {
        if (transitionCoordinator) {
            transitionCoordinator.noteUserInteraction();
        }
    });
}

async function init() {
    transitionCoordinator = createOfflineTransitionCoordinator({
        getContextFn: () => ({
            isVisible: document.visibilityState !== 'hidden',
            checkedOnce: availability.checkedOnce,
            browserOnline: availability.browserOnline,
            serverReachable: availability.serverReachable,
            isSyncing: availability.isSyncing,
            hasSnapshot: Boolean(currentRawState.snapshot && Array.isArray(currentRawState.snapshot.items)),
            pendingCount: (currentRawState.pendingOps || []).length,
            conflictCount: (currentRawState.conflicts || []).length,
            hasIdentityMismatch: Boolean(currentRawState.meta?.identityMismatch),
            hasPartialStorageLoss: detectPartialStorageLoss(currentRawState),
            hasActiveError: Boolean(els.errorBanner && !els.errorBanner.hidden),
            hasUnsavedQuickAdd: Boolean(els.quickAddInput && els.quickAddInput.value.trim().length > 0)
        }),
        runRecoveryProbeFn: () => runForegroundSyncAndProbe(),
        onStateChangeFn: () => render()
    });

    resolveThemePreference();
    wireEvents();

    try {
        await reloadFromStore();
    } catch (err) {
        showError(err?.message || 'Kunde inte läsa den lokala inköpslistan.');
    }

    await runForegroundSyncAndProbe();
}

init();
