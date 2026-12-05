/**
 * Pure operation model for OFFLINE-1B shopping list prototype.
 * Kept framework-free and side-effect-free so it runs identically in
 * browser ES modules and Node.js automated tests.
 */

export const OP_TYPES = Object.freeze({
    SET_CHECKED: 'set_checked',
    ADD_ITEM: 'add_item'
});

/**
 * Generates a unique identifier suitable for operation IDs and local item IDs.
 * Uses crypto.randomUUID when available, with a monotonic-safe fallback.
 */
export function createUniqueId(prefix = 'id') {
    if (typeof globalThis.crypto?.randomUUID === 'function') {
        return `${prefix}-${globalThis.crypto.randomUUID()}`;
    }
    const rand = Math.random().toString(36).slice(2, 10);
    return `${prefix}-${Date.now().toString(36)}-${rand}`;
}

/**
 * Normalizes raw quick-add text into a clean display item.
 * Returns null if the input is empty or whitespace-only.
 */
export function normalizeQuickAddText(rawText) {
    if (typeof rawText !== 'string') {
        return null;
    }
    const trimmed = rawText.trim().replace(/\s+/g, ' ');
    return trimmed.length > 0 ? trimmed : null;
}

/**
 * Creates a desired-state completion operation.
 */
export function createSetCheckedOperation({ targetItemId, desiredChecked, seq, opId, createdAt }) {
    if (typeof targetItemId !== 'string' || targetItemId.trim().length === 0) {
        throw new Error('targetItemId is required for set_checked operation.');
    }
    if (typeof desiredChecked !== 'boolean') {
        throw new Error('desiredChecked must be a boolean.');
    }
    if (!Number.isInteger(seq) || seq < 1) {
        throw new Error('seq must be a positive integer.');
    }
    return {
        opId: opId || createUniqueId('op'),
        seq,
        type: OP_TYPES.SET_CHECKED,
        targetItemId,
        desiredChecked,
        createdAt: createdAt || new Date().toISOString()
    };
}

/**
 * Creates a raw-text quick-add operation with a stable localItemId.
 */
export function createAddItemOperation({ rawText, seq, opId, localItemId, createdAt }) {
    const normalized = normalizeQuickAddText(rawText);
    if (!normalized) {
        throw new Error('rawText must be a non-empty string.');
    }
    if (!Number.isInteger(seq) || seq < 1) {
        throw new Error('seq must be a positive integer.');
    }
    return {
        opId: opId || createUniqueId('op'),
        seq,
        type: OP_TYPES.ADD_ITEM,
        localItemId: localItemId || createUniqueId('local'),
        rawText: normalized,
        createdAt: createdAt || new Date().toISOString()
    };
}

/**
 * Derives the visible shopping list state by applying pending operations
 * (ordered by seq ascending) onto the last authoritative snapshot.
 *
 * Returns:
 * - hasSnapshot: boolean (distinguishes missing snapshot from empty snapshot)
 * - snapshot: metadata about the snapshot or null
 * - uncheckedItems: array of items for "Att handla"
 * - checkedItems: array of items for "Klart"
 * - pendingCount: number of pending local operations
 */
export function deriveShoppingListState(snapshot, pendingOps = []) {
    if (!snapshot || typeof snapshot !== 'object' || !Array.isArray(snapshot.items)) {
        return {
            hasSnapshot: false,
            snapshot: null,
            uncheckedItems: [],
            checkedItems: [],
            pendingCount: 0
        };
    }

    const orderedOps = [...pendingOps].sort((a, b) => (a.seq ?? 0) - (b.seq ?? 0));
    const itemsById = new Map();
    const orderedIds = [];

    for (const rawItem of snapshot.items) {
        if (!rawItem || typeof rawItem.id !== 'string') {
            continue;
        }
        const item = {
            id: rawItem.id,
            displayText: String(rawItem.displayText ?? rawItem.name ?? '').trim(),
            category: rawItem.category ? String(rawItem.category) : '',
            isChecked: Boolean(rawItem.isChecked),
            isLocalOnly: false
        };
        itemsById.set(item.id, item);
        orderedIds.push(item.id);
    }

    for (const op of orderedOps) {
        if (!op || typeof op !== 'object') {
            continue;
        }
        if (op.type === OP_TYPES.ADD_ITEM) {
            const text = normalizeQuickAddText(op.rawText);
            if (!text || typeof op.localItemId !== 'string' || itemsById.has(op.localItemId)) {
                continue;
            }
            itemsById.set(op.localItemId, {
                id: op.localItemId,
                displayText: text,
                category: '',
                isChecked: false,
                isLocalOnly: true
            });
            orderedIds.push(op.localItemId);
        } else if (op.type === OP_TYPES.SET_CHECKED) {
            const target = itemsById.get(op.targetItemId);
            if (target) {
                target.isChecked = Boolean(op.desiredChecked);
            }
        }
    }

    const uncheckedItems = [];
    const checkedItems = [];

    for (const id of orderedIds) {
        const item = itemsById.get(id);
        if (!item) {
            continue;
        }
        if (item.isChecked) {
            checkedItems.push(item);
        } else {
            uncheckedItems.push(item);
        }
    }

    return {
        hasSnapshot: true,
        snapshot: {
            snapshotId: snapshot.snapshotId || 'unknown',
            syncEpoch: snapshot.syncEpoch || 'proto-epoch-1',
            revision: Number.isFinite(snapshot.revision) ? snapshot.revision : 0,
            downloadedAt: snapshot.downloadedAt || null,
            isSynthetic: snapshot.isSynthetic !== false
        },
        uncheckedItems,
        checkedItems,
        pendingCount: orderedOps.length
    };
}

/**
 * Builds an explicit synthetic snapshot for prototype initialization.
 * Never called automatically on launch; only on explicit user action.
 */
export function buildSyntheticSnapshot({ empty = false, now = new Date() } = {}) {
    const items = empty
        ? []
        : [
            { id: 'srv-101', displayText: '1,5 l mellanmjölk', category: 'Mejeri', isChecked: false },
            { id: 'srv-102', displayText: '400 g krossade tomater', category: 'Skafferi', isChecked: false },
            { id: 'srv-103', displayText: '1 st gul lök', category: 'Frukt & grönt', isChecked: false },
            { id: 'srv-104', displayText: '500 g spagetti', category: 'Skafferi', isChecked: false },
            { id: 'srv-105', displayText: '250 g körsbärstomater', category: 'Frukt & grönt', isChecked: false },
            { id: 'srv-106', displayText: '1 pkt smör', category: 'Mejeri', isChecked: true },
            { id: 'srv-107', displayText: '1 påse kaffe', category: 'Skafferi', isChecked: true }
        ];

    return {
        snapshotId: createUniqueId('snap'),
        syncEpoch: 'proto-epoch-1',
        revision: empty ? 1 : 42,
        downloadedAt: now.toISOString(),
        isSynthetic: true,
        items
    };
}

/**
 * Formats the Swedish pending operation count message.
 */
export function formatPendingCountText(count) {
    if (!Number.isFinite(count) || count <= 0) {
        return 'Inga väntande ändringar';
    }
    if (count === 1) {
        return '1 ändring väntar på synkronisering';
    }
    return `${count} ändringar väntar på synkronisering`;
}
