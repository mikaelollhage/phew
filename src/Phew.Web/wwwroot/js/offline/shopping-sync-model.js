/**
 * Pure shopping-list offline model, projection, and sync protocol helpers.
 * Framework-free and side-effect-free so it runs identically in browsers and Node.js tests.
 */

export const SHOPPING_MODULE = 'shopping';
export const SYNC_CONTRACT_VERSION = 1;
export const MAX_OPERATIONS_PER_BATCH = 50;
export const MAX_RAW_TEXT_LENGTH = 200;

export const OP_TYPES = Object.freeze({
    SET_CHECKED: 'set_checked',
    SET_URGENT: 'set_urgent',
    ADD_ITEM: 'add_item',
    UPDATE_ITEM: 'update_item',
    DELETE_ITEM: 'delete_item'
});

export const OUTCOMES = Object.freeze({
    APPLIED: 'applied',
    DUPLICATE: 'duplicate',
    CONFLICT_OP_ID_REUSED: 'conflict_op_id_reused',
    CONFLICT_SEQUENCE_GAP: 'conflict_sequence_gap',
    CONFLICT_DELETED: 'conflict_deleted',
    CONFLICT_QUANTITY_CHANGED: 'conflict_quantity_changed',
    CONFLICT_MERGED_ITEM: 'conflict_merged_item',
    CONFLICT_MISSING_MAPPING: 'conflict_missing_mapping',
    REJECTED_INVALID: 'rejected_invalid',
    IDENTITY_RESET_PRESERVED: 'identity_reset_preserved'
});

const TERMINAL_CONFLICT_OUTCOMES = new Set([
    OUTCOMES.CONFLICT_OP_ID_REUSED,
    OUTCOMES.CONFLICT_DELETED,
    OUTCOMES.CONFLICT_QUANTITY_CHANGED,
    OUTCOMES.CONFLICT_MERGED_ITEM,
    OUTCOMES.CONFLICT_MISSING_MAPPING,
    OUTCOMES.REJECTED_INVALID
]);

export function createUniqueId(prefix = 'id') {
    if (typeof globalThis !== 'undefined' && globalThis.crypto && typeof globalThis.crypto.randomUUID === 'function') {
        return `${prefix}-${globalThis.crypto.randomUUID()}`;
    }
    const rand = Math.random().toString(36).slice(2, 10);
    return `${prefix}-${Date.now().toString(36)}-${rand}`;
}

export function normalizeQuickAddText(rawText) {
    if (typeof rawText !== 'string') {
        return null;
    }
    const trimmed = rawText.trim().replace(/\s+/g, ' ');
    if (trimmed.length === 0) {
        return null;
    }
    return trimmed.length > MAX_RAW_TEXT_LENGTH
        ? trimmed.slice(0, MAX_RAW_TEXT_LENGTH)
        : trimmed;
}

export function buildExpectedItemState(snapshotItem) {
    if (!snapshotItem || typeof snapshotItem !== 'object') {
        return null;
    }
    return {
        quantity: snapshotItem.quantity ?? null,
        quantityMax: snapshotItem.quantityMax ?? null,
        unit: snapshotItem.unit ?? null,
        name: snapshotItem.name ?? snapshotItem.displayText ?? ''
    };
}

export function createSetCheckedOperation({
    targetServerItemId = null,
    targetLocalItemId = null,
    desiredChecked,
    expectedState = null,
    itemLabel = '',
    seq,
    opId,
    createdAt,
    everSubmitted = false
}) {
    const hasServerId = Number.isInteger(targetServerItemId) && targetServerItemId > 0;
    const hasLocalId = typeof targetLocalItemId === 'string' && targetLocalItemId.trim().length > 0;

    if (hasServerId === hasLocalId) {
        throw new Error('Exactly one of targetServerItemId or targetLocalItemId is required.');
    }
    if (typeof desiredChecked !== 'boolean') {
        throw new Error('desiredChecked must be a boolean.');
    }
    if (!Number.isInteger(seq) || seq < 1) {
        throw new Error('seq must be a positive integer.');
    }
    if (hasServerId && desiredChecked === true && !expectedState) {
        throw new Error('expectedState is required when checking a server item.');
    }

    return {
        opId: opId || createUniqueId('op'),
        module: SHOPPING_MODULE,
        seq,
        type: OP_TYPES.SET_CHECKED,
        targetServerItemId: hasServerId ? targetServerItemId : null,
        targetLocalItemId: hasLocalId ? targetLocalItemId.trim() : null,
        desiredChecked,
        expectedState: hasServerId ? expectedState : null,
        itemLabel: String(itemLabel || '').trim(),
        everSubmitted: everSubmitted === true ? true : false,
        createdAt: createdAt || new Date().toISOString()
    };
}

export function createSetUrgentOperation({
    targetServerItemId = null,
    targetLocalItemId = null,
    desiredUrgent,
    itemLabel = '',
    seq,
    opId,
    createdAt,
    everSubmitted = false
}) {
    const hasServerId = Number.isInteger(targetServerItemId) && targetServerItemId > 0;
    const hasLocalId = typeof targetLocalItemId === 'string' && targetLocalItemId.trim().length > 0;

    if (hasServerId === hasLocalId) {
        throw new Error('Exactly one of targetServerItemId or targetLocalItemId is required.');
    }
    if (typeof desiredUrgent !== 'boolean') {
        throw new Error('desiredUrgent must be a boolean.');
    }
    if (!Number.isInteger(seq) || seq < 1) {
        throw new Error('seq must be a positive integer.');
    }

    return {
        opId: opId || createUniqueId('op'),
        module: SHOPPING_MODULE,
        seq,
        type: OP_TYPES.SET_URGENT,
        targetServerItemId: hasServerId ? targetServerItemId : null,
        targetLocalItemId: hasLocalId ? targetLocalItemId.trim() : null,
        desiredUrgent,
        itemLabel: String(itemLabel || '').trim(),
        everSubmitted: everSubmitted === true ? true : false,
        createdAt: createdAt || new Date().toISOString()
    };
}

export function createAddItemOperation({ rawText, seq, opId, localItemId, createdAt, everSubmitted = false }) {
    const normalized = normalizeQuickAddText(rawText);
    if (!normalized) {
        throw new Error('rawText must be a non-empty string.');
    }
    if (!Number.isInteger(seq) || seq < 1) {
        throw new Error('seq must be a positive integer.');
    }
    return {
        opId: opId || createUniqueId('op'),
        module: SHOPPING_MODULE,
        seq,
        type: OP_TYPES.ADD_ITEM,
        localItemId: localItemId || createUniqueId('local'),
        rawText: normalized,
        itemLabel: normalized,
        everSubmitted: everSubmitted === true ? true : false,
        createdAt: createdAt || new Date().toISOString()
    };
}

export function createUpdateItemOperation({
    targetServerItemId = null,
    targetLocalItemId = null,
    rawText,
    itemLabel = '',
    seq,
    opId,
    createdAt,
    everSubmitted = false
}) {
    const hasServerId = Number.isInteger(targetServerItemId) && targetServerItemId > 0;
    const hasLocalId = typeof targetLocalItemId === 'string' && targetLocalItemId.trim().length > 0;
    if (hasServerId === hasLocalId) {
        throw new Error('Exactly one of targetServerItemId or targetLocalItemId is required.');
    }
    const normalized = normalizeQuickAddText(rawText);
    if (!normalized) {
        throw new Error('rawText must be a non-empty string.');
    }
    if (!Number.isInteger(seq) || seq < 1) {
        throw new Error('seq must be a positive integer.');
    }
    return {
        opId: opId || createUniqueId('op'),
        module: SHOPPING_MODULE,
        seq,
        type: OP_TYPES.UPDATE_ITEM,
        targetServerItemId: hasServerId ? targetServerItemId : null,
        targetLocalItemId: hasLocalId ? targetLocalItemId.trim() : null,
        rawText: normalized,
        itemLabel: String(itemLabel || normalized).trim(),
        everSubmitted: everSubmitted === true ? true : false,
        createdAt: createdAt || new Date().toISOString()
    };
}

export function createDeleteItemOperation({
    targetServerItemId = null,
    targetLocalItemId = null,
    itemLabel = '',
    seq,
    opId,
    createdAt,
    everSubmitted = false
}) {
    const hasServerId = Number.isInteger(targetServerItemId) && targetServerItemId > 0;
    const hasLocalId = typeof targetLocalItemId === 'string' && targetLocalItemId.trim().length > 0;
    if (hasServerId === hasLocalId) {
        throw new Error('Exactly one of targetServerItemId or targetLocalItemId is required.');
    }
    if (!Number.isInteger(seq) || seq < 1) {
        throw new Error('seq must be a positive integer.');
    }
    return {
        opId: opId || createUniqueId('op'),
        module: SHOPPING_MODULE,
        seq,
        type: OP_TYPES.DELETE_ITEM,
        targetServerItemId: hasServerId ? targetServerItemId : null,
        targetLocalItemId: hasLocalId ? targetLocalItemId.trim() : null,
        itemLabel: String(itemLabel || '').trim(),
        everSubmitted: everSubmitted === true ? true : false,
        createdAt: createdAt || new Date().toISOString()
    };
}

export function toSyncBatchOperation(op) {
    if (op.type === OP_TYPES.ADD_ITEM) {
        return {
            opId: op.opId,
            seq: op.seq,
            type: OP_TYPES.ADD_ITEM,
            localItemId: op.localItemId,
            rawText: op.rawText
        };
    }
    if (op.type === OP_TYPES.UPDATE_ITEM) {
        return {
            opId: op.opId,
            seq: op.seq,
            type: OP_TYPES.UPDATE_ITEM,
            targetServerItemId: op.targetServerItemId ?? null,
            targetLocalItemId: op.targetLocalItemId ?? null,
            rawText: op.rawText
        };
    }
    if (op.type === OP_TYPES.DELETE_ITEM) {
        return {
            opId: op.opId,
            seq: op.seq,
            type: OP_TYPES.DELETE_ITEM,
            targetServerItemId: op.targetServerItemId ?? null,
            targetLocalItemId: op.targetLocalItemId ?? null
        };
    }
    if (op.type === OP_TYPES.SET_URGENT) {
        return {
            opId: op.opId,
            seq: op.seq,
            type: OP_TYPES.SET_URGENT,
            targetServerItemId: op.targetServerItemId ?? null,
            targetLocalItemId: op.targetLocalItemId ?? null,
            desiredUrgent: Boolean(op.desiredUrgent)
        };
    }
    return {
        opId: op.opId,
        seq: op.seq,
        type: OP_TYPES.SET_CHECKED,
        targetServerItemId: op.targetServerItemId ?? null,
        targetLocalItemId: op.targetLocalItemId ?? null,
        desiredChecked: Boolean(op.desiredChecked),
        expectedState: op.expectedState ?? null
    };
}

export function normalizeServerSnapshot(rawSnapshot, downloadedAt = new Date().toISOString()) {
    if (!rawSnapshot || typeof rawSnapshot !== 'object' || !Array.isArray(rawSnapshot.items)) {
        return null;
    }
    if (typeof rawSnapshot.datasetId !== 'string' || !rawSnapshot.datasetId.trim()) {
        return null;
    }
    if (typeof rawSnapshot.syncEpoch !== 'string' || !rawSnapshot.syncEpoch.trim()) {
        return null;
    }
    const serverRevision = Number(rawSnapshot.serverRevision);
    if (!Number.isFinite(serverRevision) || serverRevision < 0) {
        return null;
    }

    return {
        module: SHOPPING_MODULE,
        contractVersion: Number(rawSnapshot.contractVersion) || SYNC_CONTRACT_VERSION,
        datasetId: rawSnapshot.datasetId.trim(),
        syncEpoch: rawSnapshot.syncEpoch.trim(),
        serverRevision,
        generatedAtUtc: rawSnapshot.generatedAtUtc || downloadedAt,
        downloadedAt,
        items: rawSnapshot.items
            .filter((item) => item && Number.isInteger(item.id) && item.id > 0)
            .map((item) => ({
                id: item.id,
                displayText: String(item.displayText ?? item.name ?? '').trim(),
                name: String(item.name ?? item.displayText ?? '').trim(),
                quantity: item.quantity ?? null,
                quantityMax: item.quantityMax ?? null,
                unit: item.unit ?? null,
                comment: item.comment ?? null,
                department: item.department ?? null,
                isChecked: Boolean(item.isChecked),
                isUrgent: Boolean(item.isUrgent),
                checkedOrder: Number.isSafeInteger(item.checkedOrder) && item.checkedOrder > 0 ? item.checkedOrder : null,
                sortOrder: Number.isFinite(item.sortOrder) ? item.sortOrder : 0,
                createdAtUtc: item.createdAtUtc || null
            }))
    };
}

export function canAcceptIncomingSnapshot(currentSnapshot, incomingSnapshot, { allowIdentityChange = false } = {}) {
    if (!incomingSnapshot || typeof incomingSnapshot !== 'object') {
        return false;
    }
    if (!currentSnapshot) {
        return true;
    }
    const sameIdentity =
        currentSnapshot.datasetId === incomingSnapshot.datasetId &&
        currentSnapshot.syncEpoch === incomingSnapshot.syncEpoch;

    if (!sameIdentity) {
        return Boolean(allowIdentityChange);
    }

    return incomingSnapshot.serverRevision >= currentSnapshot.serverRevision;
}

export function resolveEffectiveOutcome(result) {
    if (!result || typeof result !== 'object') {
        return null;
    }
    if (result.outcome === OUTCOMES.DUPLICATE) {
        return result.originalOutcome || OUTCOMES.APPLIED;
    }
    return result.outcome || null;
}

export function isTerminalOutcome(outcome) {
    return TERMINAL_CONFLICT_OUTCOMES.has(outcome);
}

function resolveOpTargetKey(op, mapByLocalId, serverKeyById) {
    if (Number.isInteger(op.targetServerItemId)) {
        return serverKeyById.get(op.targetServerItemId) || null;
    }
    if (typeof op.targetLocalItemId === 'string') {
        const mappedId = mapByLocalId.get(op.targetLocalItemId);
        if (mappedId && serverKeyById.has(mappedId)) {
            return serverKeyById.get(mappedId);
        }
        return `loc:${op.targetLocalItemId}`;
    }
    return null;
}

export function deriveShoppingListState(snapshot, pendingOps = [], mappings = [], conflicts = []) {
    if (!snapshot || typeof snapshot !== 'object' || !Array.isArray(snapshot.items)) {
        return {
            hasSnapshot: false,
            snapshot: null,
            uncheckedItems: [],
            checkedItems: [],
            pendingCount: Array.isArray(pendingOps) ? pendingOps.length : 0,
            conflictCount: Array.isArray(conflicts) ? conflicts.length : 0,
            conflicts: Array.isArray(conflicts) ? conflicts : []
        };
    }

    const orderedOps = (Array.isArray(pendingOps) ? pendingOps : [])
        .slice()
        .sort((a, b) => (a.seq || 0) - (b.seq || 0));

    const mapByLocalId = new Map();
    if (Array.isArray(mappings)) {
        for (const m of mappings) {
            if (m && typeof m.localItemId === 'string' && Number.isInteger(m.serverItemId)) {
                mapByLocalId.set(m.localItemId, m.serverItemId);
            }
        }
    }

    const itemsByKey = new Map();
    const serverKeyById = new Map();
    const orderedKeys = [];
    let maxLocalCheckedOrder = 0;

    for (const rawItem of snapshot.items) {
        if (!rawItem || !Number.isInteger(rawItem.id)) {
            continue;
        }
        const checkedOrder = Number.isSafeInteger(rawItem.checkedOrder) && rawItem.checkedOrder > 0
            ? rawItem.checkedOrder
            : null;
        if (checkedOrder && checkedOrder > maxLocalCheckedOrder) {
            maxLocalCheckedOrder = checkedOrder;
        }
        const key = `srv:${rawItem.id}`;
        const item = {
            key,
            serverItemId: rawItem.id,
            localItemId: null,
            displayText: String(rawItem.displayText ?? rawItem.name ?? '').trim(),
            name: String(rawItem.name ?? rawItem.displayText ?? '').trim(),
            quantity: rawItem.quantity ?? null,
            quantityMax: rawItem.quantityMax ?? null,
            unit: rawItem.unit ?? null,
            category: rawItem.department ? String(rawItem.department) : '',
            isChecked: Boolean(rawItem.isChecked),
            isUrgent: Boolean(rawItem.isUrgent),
            checkedOrder,
            isLocalOnly: false,
            canMutateLocally: false
        };
        itemsByKey.set(key, item);
        serverKeyById.set(rawItem.id, key);
        orderedKeys.push(key);
    }

    for (const op of orderedOps) {
        if (!op || typeof op !== 'object') {
            continue;
        }
        if (op.type === OP_TYPES.ADD_ITEM) {
            const text = normalizeQuickAddText(op.rawText);
            if (!text || typeof op.localItemId !== 'string') {
                continue;
            }
            const mappedServerId = mapByLocalId.get(op.localItemId);
            if (mappedServerId && serverKeyById.has(mappedServerId)) {
                continue;
            }
            const locKey = `loc:${op.localItemId}`;
            if (itemsByKey.has(locKey)) {
                continue;
            }
            itemsByKey.set(locKey, {
                key: locKey,
                serverItemId: null,
                localItemId: op.localItemId,
                displayText: text,
                name: text,
                quantity: null,
                quantityMax: null,
                unit: null,
                category: '',
                isChecked: false,
                isUrgent: false,
                checkedOrder: null,
                isLocalOnly: true,
                canMutateLocally: true
            });
            orderedKeys.push(locKey);
        } else if (op.type === OP_TYPES.SET_CHECKED) {
            const targetKey = resolveOpTargetKey(op, mapByLocalId, serverKeyById);
            if (targetKey && itemsByKey.has(targetKey)) {
                const targetItem = itemsByKey.get(targetKey);
                const desired = Boolean(op.desiredChecked);
                if (targetItem.isChecked !== desired) {
                    targetItem.isChecked = desired;
                    targetItem.checkedOrder = desired ? ++maxLocalCheckedOrder : null;
                }
            }
        } else if (op.type === OP_TYPES.SET_URGENT) {
            const targetKey = resolveOpTargetKey(op, mapByLocalId, serverKeyById);
            if (targetKey && itemsByKey.has(targetKey)) {
                const targetItem = itemsByKey.get(targetKey);
                targetItem.isUrgent = Boolean(op.desiredUrgent);
            }
        } else if (op.type === OP_TYPES.UPDATE_ITEM) {
            const targetKey = resolveOpTargetKey(op, mapByLocalId, serverKeyById);
            const text = normalizeQuickAddText(op.rawText);
            if (targetKey && text && itemsByKey.has(targetKey)) {
                const targetItem = itemsByKey.get(targetKey);
                targetItem.displayText = text;
                targetItem.name = text;
                targetItem.quantity = null;
                targetItem.quantityMax = null;
                targetItem.unit = null;
                targetItem.isLocalOnly = true;
                targetItem.canMutateLocally = true;
            }
        } else if (op.type === OP_TYPES.DELETE_ITEM) {
            const targetKey = resolveOpTargetKey(op, mapByLocalId, serverKeyById);
            if (targetKey && itemsByKey.has(targetKey)) {
                itemsByKey.delete(targetKey);
            }
        }
    }

    const uncheckedItems = [];
    const checkedItems = [];

    for (const key of orderedKeys) {
        const item = itemsByKey.get(key);
        if (!item) {
            continue;
        }
        if (item.isChecked) {
            checkedItems.push(item);
        } else {
            uncheckedItems.push(item);
        }
    }

    checkedItems.sort((a, b) => (b.checkedOrder ?? 0) - (a.checkedOrder ?? 0));

    return {
        hasSnapshot: true,
        snapshot: {
            datasetId: snapshot.datasetId,
            syncEpoch: snapshot.syncEpoch,
            serverRevision: snapshot.serverRevision,
            downloadedAt: snapshot.downloadedAt || null
        },
        uncheckedItems,
        checkedItems,
        pendingCount: orderedOps.length,
        conflictCount: Array.isArray(conflicts) ? conflicts.length : 0,
        conflicts: Array.isArray(conflicts) ? conflicts : []
    };
}

export function detectPartialStorageLoss(state) {
    if (!state || typeof state !== 'object') {
        return false;
    }
    const pending = Array.isArray(state.pendingOps) ? state.pendingOps : [];
    if (pending.length === 0) {
        return false;
    }
    const snapshot = state.snapshot;
    const meta = state.meta;
    return Boolean(
        !snapshot ||
        !Array.isArray(snapshot.items) ||
        !meta ||
        typeof meta.clientId !== 'string' ||
        !meta.clientId.trim() ||
        typeof meta.datasetId !== 'string' ||
        !meta.datasetId.trim() ||
        typeof meta.syncEpoch !== 'string' ||
        !meta.syncEpoch.trim()
    );
}

export function formatConflictMessageSv(conflict) {
    const rawLabel = typeof conflict?.itemLabel === 'string' && conflict.itemLabel.trim()
        ? conflict.itemLabel.trim()
        : (typeof conflict?.rawText === 'string' && conflict.rawText.trim() ? conflict.rawText.trim() : '');
    const label = rawLabel ? `"${rawLabel}"` : 'varan';
    switch (conflict?.outcome) {
        case OUTCOMES.CONFLICT_QUANTITY_CHANGED:
            return `Mängden eller namnet för ${label} ändrades på servern innan du hann bocka av den. Den uppdaterade varan behölls i listan.`;
        case OUTCOMES.CONFLICT_MERGED_ITEM:
            return `Varan ${label} slogs ihop med en befintlig vara på servern och markerades därför inte som klar automatiskt.`;
        case OUTCOMES.CONFLICT_DELETED:
            return `Varan ${label} togs bort från listan på en annan enhet innan din ändring kunde synkroniseras.`;
        case OUTCOMES.CONFLICT_MISSING_MAPPING:
            return `Kunde inte koppla avbockningen för ${label} till en vara på servern. Kontrollera varan i listan.`;
        case OUTCOMES.IDENTITY_RESET_PRESERVED:
            if (conflict?.type === OP_TYPES.ADD_ITEM) {
                return `Osparad offline-tilläggning (${label}) sparades för granskning när serverns lista återställdes.`;
            }
            return `Osparad offline-ändring för ${label} sparades för granskning när serverns lista återställdes.`;
        case OUTCOMES.REJECTED_INVALID:
            return `Ändringen för ${label} kunde inte tas emot av servern och sparades för granskning.`;
        default:
            return rawLabel
                ? `En ändring för ${label} kunde inte synkroniseras automatiskt och sparades för granskning.`
                : 'En ändring kunde inte synkroniseras automatiskt och sparades för granskning.';
    }
}

export function formatPendingCountText(count) {
    if (!Number.isFinite(count) || count <= 0) {
        return 'Inga väntande ändringar';
    }
    if (count === 1) {
        return '1 ändring väntar på synkronisering';
    }
    return `${count} ändringar väntar på synkronisering`;
}
