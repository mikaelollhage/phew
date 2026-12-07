import { PhewOfflineDatabase, OFFLINE_STORES as STORE_NAMES, requestToPromise as idbRequest } from './phew-offline-db.js';

const db = new PhewOfflineDatabase();

export async function getTier2Snapshot(key) {
    try {
        const database = await db.open();
        const tx = database.transaction([STORE_NAMES.SNAPSHOTS], 'readonly');
        const record = await idbRequest(tx.objectStore(STORE_NAMES.SNAPSHOTS).get(key));
        return record ? record.data : null;
    } catch (_) {
        return null;
    }
}

export async function saveTier2Snapshot(key, data, throwOnError = false) {
    try {
        const database = await db.open();
        const tx = database.transaction([STORE_NAMES.SNAPSHOTS], 'readwrite');
        await idbRequest(tx.objectStore(STORE_NAMES.SNAPSHOTS).put({
            module: key,
            data,
            updatedAt: new Date().toISOString()
        }));
    } catch (err) {
        if (throwOnError) {
            throw err;
        }
        // Non-fatal: cache write failure should not break online UI
    }
}

if (typeof window !== 'undefined') {
    window.phewTier2Store = {
        getSnapshot: getTier2Snapshot,
        saveSnapshot: saveTier2Snapshot
    };
}
