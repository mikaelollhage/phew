/**
 * Lightweight bridge between the online Blazor application and the
 * IndexedDB offline shopping store / sync engine.
 */

import { ShoppingOfflineStore } from './shopping-offline-store.js';
import { ShoppingSyncEngine } from './shopping-sync-engine.js';
import { detectPartialStorageLoss, formatConflictMessageSv } from './shopping-sync-model.js';

const store = new ShoppingOfflineStore();
const syncEngine = new ShoppingSyncEngine(store);

async function getStatusSummary() {
    const state = await store.readState();
    const conflicts = (state.conflicts || []).map((c) => ({
        reviewId: c.reviewId,
        outcome: c.outcome,
        message: formatConflictMessageSv(c)
    }));
    return {
        hasSnapshot: Boolean(state.snapshot && Array.isArray(state.snapshot.items)),
        pendingCount: (state.pendingOps || []).length,
        conflictCount: conflicts.length,
        conflicts,
        hasIdentityMismatch: Boolean(state.meta?.identityMismatch) || detectPartialStorageLoss(state)
    };
}

window.phewOfflineShopping = {
    hasUsableSnapshot: function () {
        return store.hasUsableSnapshot();
    },

    checkServerReachability: function () {
        return syncEngine.checkServerReachability();
    },

    syncAndRefreshSnapshot: async function () {
        try {
            const res = await syncEngine.syncNow({ forceSnapshotRefresh: true });
            const summary = await getStatusSummary();
            return Object.assign({ syncStatus: res.status }, summary);
        } catch (_) {
            try {
                const summary = await getStatusSummary();
                return Object.assign({ syncStatus: 'error' }, summary);
            } catch (__) {
                return {
                    syncStatus: 'error',
                    hasSnapshot: false,
                    pendingCount: 0,
                    conflictCount: 0,
                    conflicts: [],
                    hasIdentityMismatch: false
                };
            }
        }
    },

    dismissConflict: async function (reviewId) {
        await store.dismissConflictReview(reviewId);
        return getStatusSummary();
    },

    acceptServerReset: async function () {
        await syncEngine.refreshSnapshot({ allowIdentityReset: true });
        return getStatusSummary();
    },

    getStatusSummary: getStatusSummary
};

if (typeof window !== 'undefined' && typeof window._onPhewOfflineShoppingReady === 'function') {
    try {
        window._onPhewOfflineShoppingReady();
    } catch (_) {
        // Ignore callback errors
    }
}

if (typeof window !== 'undefined' &&
    window.location &&
    typeof window.location.pathname === 'string' &&
    window.location.pathname.toLowerCase().startsWith('/inkopslista')) {
    window.phewOfflineShopping.syncAndRefreshSnapshot().catch(() => {});
}
