/**
 * Event-driven foreground synchronization engine for the offline shopping list.
 * Coordinates across tabs, prevents overlapping syncs, enforces bounded timeouts
 * and bounded retries, detects zero-progress batches, validates request contexts,
 * and distinguishes network failures from HTTP errors and rate limiting.
 */

import { withOfflineLock } from './phew-offline-db.js';
import {
    MAX_OPERATIONS_PER_BATCH,
    SYNC_CONTRACT_VERSION,
    detectPartialStorageLoss,
    toSyncBatchOperation
} from './shopping-sync-model.js';

export const SYNC_ENDPOINTS = Object.freeze({
    SNAPSHOT: '/api/v1/shopping-list/sync/snapshot',
    OPERATIONS: '/api/v1/shopping-list/sync/operations'
});

export const SYNC_EVENTS = Object.freeze({
    STARTED: 'sync_started',
    COMPLETED: 'sync_completed',
    IDLE: 'sync_idle',
    FAILED: 'sync_failed',
    RATE_LIMITED: 'sync_rate_limited',
    HTTP_ERROR: 'sync_http_error',
    BLOCKED: 'sync_blocked',
    IDENTITY_MISMATCH: 'identity_mismatch',
    PARTIAL_STORAGE_LOSS: 'partial_storage_loss',
    STALE_CONTEXT: 'sync_stale_context'
});

export const DEFAULT_RETRY_DELAYS_MS = [2000, 5000, 15000, 30000];
export const DEFAULT_REQUEST_TIMEOUT_MS = 6000;
export const DEFAULT_PROBE_TIMEOUT_MS = 2500;
export const MAX_RATE_LIMIT_DELAY_MS = 30000;

const SYNC_LOCK_NAME = 'phew_shopping_sync_lock';

class HttpResponseError extends Error {
    constructor(status, message, retryAfterMs = null) {
        super(message);
        this.name = 'HttpResponseError';
        this.httpStatus = status;
        this.retryAfterMs = retryAfterMs;
    }
}

function parseRetryAfterMs(headers) {
    if (!headers || typeof headers.get !== 'function') {
        return null;
    }
    const raw = headers.get('Retry-After');
    if (!raw) {
        return null;
    }
    const seconds = Number(raw);
    if (Number.isFinite(seconds) && seconds >= 0) {
        return Math.min(Math.max(seconds * 1000, 1000), MAX_RATE_LIMIT_DELAY_MS);
    }
    return null;
}

function isGatewayOrNetworkStatus(status) {
    return status === 502 || status === 503 || status === 504;
}

export class ShoppingSyncEngine {
    constructor(store, deps = {}) {
        this._store = store;
        this._fetch = deps.fetchFn || (typeof fetch === 'function' ? fetch.bind(globalThis) : null);
        this._navigator = deps.navigatorObj !== undefined
            ? deps.navigatorObj
            : (typeof navigator !== 'undefined' ? navigator : null);
        this._document = deps.documentObj !== undefined
            ? deps.documentObj
            : (typeof document !== 'undefined' ? document : null);
        this._window = deps.windowObj !== undefined
            ? deps.windowObj
            : (typeof window !== 'undefined' ? window : null);
        this._setTimeout = deps.setTimeoutFn || ((fn, ms) => setTimeout(fn, ms));
        this._clearTimeout = deps.clearTimeoutFn || ((id) => clearTimeout(id));
        this._retryDelays = Array.isArray(deps.retryDelaysMs) ? deps.retryDelaysMs : DEFAULT_RETRY_DELAYS_MS;
        this._requestTimeoutMs = deps.requestTimeoutMs || DEFAULT_REQUEST_TIMEOUT_MS;
        this._probeTimeoutMs = deps.probeTimeoutMs || DEFAULT_PROBE_TIMEOUT_MS;

        this._inFlightPromise = null;
        this._retryTimerId = null;
        this._retryIndex = 0;
        this._pendingRetryDelayOverrideMs = null;
        this._disposed = false;
        this._listeners = new Set();
    }

    subscribe(listener) {
        this._listeners.add(listener);
        return () => this._listeners.delete(listener);
    }

    _emit(event) {
        for (const listener of this._listeners) {
            try {
                listener(event);
            } catch (_) {
                // Isolate listener errors
            }
        }
    }

    _isHidden() {
        return Boolean(this._document && this._document.visibilityState === 'hidden');
    }

    _clearRetryTimer() {
        if (this._retryTimerId !== null) {
            this._clearTimeout(this._retryTimerId);
            this._retryTimerId = null;
        }
    }

    async _fetchWithTimeout(url, options = {}, timeoutMs = this._requestTimeoutMs) {
        if (!this._fetch) {
            throw new Error('fetch is not available');
        }
        const controller = typeof AbortController === 'function' ? new AbortController() : null;
        let timerId = null;
        if (controller) {
            timerId = this._setTimeout(() => controller.abort(), timeoutMs);
        }
        try {
            return await this._fetch(url, Object.assign({
                cache: 'no-store',
                credentials: 'same-origin'
            }, options, controller ? { signal: controller.signal } : {}));
        } finally {
            if (timerId !== null) {
                this._clearTimeout(timerId);
            }
        }
    }

    async checkServerReachability() {
        if (this._navigator && this._navigator.onLine === false) {
            return false;
        }
        try {
            const resp = await this._fetchWithTimeout(
                SYNC_ENDPOINTS.SNAPSHOT,
                { method: 'HEAD' },
                this._probeTimeoutMs
            );
            return resp.ok || resp.status === 405;
        } catch (_) {
            try {
                const resp = await this._fetchWithTimeout(
                    SYNC_ENDPOINTS.SNAPSHOT,
                    { method: 'GET' },
                    this._probeTimeoutMs
                );
                return resp.ok;
            } catch (_) {
                return false;
            }
        }
    }

    async refreshSnapshot({ allowIdentityReset = false, expectedContext = null } = {}) {
        const exec = async () => {
            const resp = await this._fetchWithTimeout(SYNC_ENDPOINTS.SNAPSHOT, { method: 'GET' });
            if (resp.status === 429) {
                throw new HttpResponseError(
                    429,
                    'För många förfrågningar till servern just nu. Försöker igen strax.',
                    parseRetryAfterMs(resp.headers)
                );
            }
            if (!resp.ok) {
                if (isGatewayOrNetworkStatus(resp.status)) {
                    throw new Error(`Servern är tillfälligt otillgänglig (HTTP ${resp.status}).`);
                }
                throw new HttpResponseError(resp.status, `Servern svarade med HTTP ${resp.status}.`);
            }
            const dto = await resp.json();
            return this._store.saveServerSnapshot(dto, { allowIdentityReset, expectedContext });
        };

        if (allowIdentityReset) {
            return withOfflineLock(SYNC_LOCK_NAME, exec, this._navigator);
        }
        return exec();
    }

    async syncNow({ forceSnapshotRefresh = false } = {}) {
        if (this._disposed) {
            return { status: 'disposed' };
        }
        if (this._inFlightPromise) {
            return this._inFlightPromise;
        }

        this._inFlightPromise = withOfflineLock(SYNC_LOCK_NAME, async () => {
            this._emit({ type: SYNC_EVENTS.STARTED });
            try {
                let state = await this._store.readState();

                if (detectPartialStorageLoss(state)) {
                    this._clearRetryTimer();
                    this._emit({
                        type: SYNC_EVENTS.PARTIAL_STORAGE_LOSS,
                        pendingOps: state.pendingOps
                    });
                    return {
                        status: 'partial_storage_loss',
                        pendingCount: state.pendingOps.length
                    };
                }

                if (!state.snapshot) {
                    if (forceSnapshotRefresh) {
                        const res = await this.refreshSnapshot();
                        this._retryIndex = 0;
                        this._clearRetryTimer();
                        this._emit({ type: SYNC_EVENTS.COMPLETED, serverReachable: true, conflicts: [] });
                        return { status: res.accepted ? 'synced' : res.reason, serverReachable: true };
                    }
                    this._emit({ type: SYNC_EVENTS.IDLE, serverReachable: true });
                    return { status: 'no_snapshot' };
                }

                if (state.meta?.identityMismatch) {
                    this._emit({
                        type: SYNC_EVENTS.IDENTITY_MISMATCH,
                        reason: state.meta.identityMismatch.reason,
                        serverReachable: true
                    });
                    return {
                        status: 'identity_mismatch',
                        reason: state.meta.identityMismatch.reason,
                        serverReachable: true
                    };
                }

                const collectedConflicts = [];
                let batches = 0;
                const MAX_BATCHES_PER_RUN = 10;

                while (state.pendingOps.length > 0 && batches < MAX_BATCHES_PER_RUN) {
                    batches++;
                    const prevCount = state.pendingOps.length;
                    const prevFirstOpId = state.pendingOps[0]?.opId;

                    const requestContext = {
                        clientId: state.meta.clientId,
                        datasetId: state.snapshot.datasetId,
                        syncEpoch: state.snapshot.syncEpoch,
                        contextGeneration: state.meta.contextGeneration || 1
                    };

                    const claim = await this._store.claimBatchForSubmission(
                        MAX_OPERATIONS_PER_BATCH,
                        requestContext
                    );
                    if (!claim.claimed) {
                        this._clearRetryTimer();
                        this._emit({ type: SYNC_EVENTS.STALE_CONTEXT, serverReachable: true });
                        return { status: 'stale_context', serverReachable: true };
                    }
                    const batchOps = claim.batchOps;
                    if (!batchOps || batchOps.length === 0) {
                        break;
                    }

                    const payload = {
                        contractVersion: SYNC_CONTRACT_VERSION,
                        clientId: requestContext.clientId,
                        datasetId: requestContext.datasetId,
                        syncEpoch: requestContext.syncEpoch,
                        lastKnownServerRevision: state.snapshot.serverRevision,
                        operations: batchOps.map(toSyncBatchOperation)
                    };

                    const resp = await this._fetchWithTimeout(SYNC_ENDPOINTS.OPERATIONS, {
                        method: 'POST',
                        headers: { 'Content-Type': 'application/json' },
                        body: JSON.stringify(payload)
                    });

                    if (resp.status === 409) {
                        const mismatchBody = await resp.json().catch(() => ({}));
                        if (mismatchBody && mismatchBody.status === 'identity_mismatch') {
                            await this._store.markIdentityMismatch(
                                mismatchBody.mismatchReason,
                                mismatchBody,
                                requestContext
                            );
                            this._clearRetryTimer();
                            this._emit({
                                type: SYNC_EVENTS.IDENTITY_MISMATCH,
                                reason: mismatchBody.mismatchReason,
                                serverReachable: true
                            });
                            return {
                                status: 'identity_mismatch',
                                reason: mismatchBody.mismatchReason,
                                serverReachable: true
                            };
                        }
                        throw new HttpResponseError(409, 'Synkroniseringen avvisades av servern (409).');
                    }

                    if (resp.status === 429) {
                        throw new HttpResponseError(
                            429,
                            'För många förfrågningar till servern just nu. Försöker igen strax.',
                            parseRetryAfterMs(resp.headers)
                        );
                    }

                    if (!resp.ok) {
                        if (isGatewayOrNetworkStatus(resp.status)) {
                            throw new Error(`Servern är tillfälligt otillgänglig (HTTP ${resp.status}).`);
                        }
                        throw new HttpResponseError(
                            resp.status,
                            `Servern kunde inte ta emot ändringarna (HTTP ${resp.status}).`
                        );
                    }

                    const batchResponse = await resp.json();
                    const applied = await this._store.applySyncBatchResponse(
                        batchOps,
                        batchResponse,
                        requestContext
                    );

                    if (!applied.applied) {
                        this._clearRetryTimer();
                        this._emit({ type: SYNC_EVENTS.STALE_CONTEXT, serverReachable: true });
                        return { status: 'stale_context', serverReachable: true };
                    }

                    if (applied.newConflicts.length > 0) {
                        collectedConflicts.push(...applied.newConflicts);
                    }

                    state = await this._store.readState();
                    if (detectPartialStorageLoss(state)) {
                        this._clearRetryTimer();
                        this._emit({ type: SYNC_EVENTS.PARTIAL_STORAGE_LOSS, pendingOps: state.pendingOps });
                        return { status: 'partial_storage_loss', pendingCount: state.pendingOps.length };
                    }

                    const madeProgress =
                        state.pendingOps.length < prevCount ||
                        (state.pendingOps[0]?.opId !== prevFirstOpId);

                    if (state.pendingOps.length > 0 && !madeProgress) {
                        this._clearRetryTimer();
                        this._emit({
                            type: SYNC_EVENTS.BLOCKED,
                            reason: 'no_progress',
                            pendingCount: state.pendingOps.length,
                            serverReachable: true
                        });
                        return {
                            status: 'blocked',
                            reason: 'no_progress',
                            pendingCount: state.pendingOps.length,
                            serverReachable: true,
                            conflicts: collectedConflicts
                        };
                    }

                    if (state.pendingOps.length === 0) {
                        break;
                    }
                }

                if (forceSnapshotRefresh && state.pendingOps.length === 0) {
                    const expectedContext = {
                        clientId: state.meta.clientId,
                        datasetId: state.snapshot.datasetId,
                        syncEpoch: state.snapshot.syncEpoch,
                        contextGeneration: state.meta.contextGeneration || 1
                    };
                    const snapRes = await this.refreshSnapshot({ expectedContext });
                    if (!snapRes.accepted && (snapRes.reason === 'dataset_mismatch' || snapRes.reason === 'epoch_mismatch')) {
                        this._emit({ type: SYNC_EVENTS.IDENTITY_MISMATCH, reason: snapRes.reason, serverReachable: true });
                        return { status: 'identity_mismatch', reason: snapRes.reason, serverReachable: true };
                    }
                }

                state = await this._store.readState();
                if (state.pendingOps.length > 0) {
                    this._emit({
                        type: SYNC_EVENTS.BLOCKED,
                        reason: 'batch_limit',
                        pendingCount: state.pendingOps.length,
                        serverReachable: true
                    });
                    return {
                        status: 'blocked',
                        reason: 'batch_limit',
                        pendingCount: state.pendingOps.length,
                        serverReachable: true,
                        conflicts: collectedConflicts
                    };
                }

                this._retryIndex = 0;
                this._pendingRetryDelayOverrideMs = null;
                this._clearRetryTimer();
                this._emit({
                    type: SYNC_EVENTS.COMPLETED,
                    serverReachable: true,
                    conflicts: collectedConflicts
                });
                return { status: 'synced', serverReachable: true, conflicts: collectedConflicts };
            } catch (err) {
                if (err instanceof HttpResponseError) {
                    if (err.httpStatus === 429) {
                        this._pendingRetryDelayOverrideMs = err.retryAfterMs;
                        this._emit({
                            type: SYNC_EVENTS.RATE_LIMITED,
                            httpStatus: 429,
                            serverReachable: true,
                            message: err.message
                        });
                        return {
                            status: 'rate_limited',
                            httpStatus: 429,
                            serverReachable: true,
                            error: err
                        };
                    }

                    this._clearRetryTimer();
                    this._emit({
                        type: SYNC_EVENTS.HTTP_ERROR,
                        httpStatus: err.httpStatus,
                        serverReachable: true,
                        message: err.message,
                        error: err
                    });
                    return {
                        status: 'http_error',
                        httpStatus: err.httpStatus,
                        serverReachable: true,
                        error: err
                    };
                }

                this._emit({
                    type: SYNC_EVENTS.FAILED,
                    serverReachable: false,
                    error: err
                });
                return { status: 'unreachable', serverReachable: false, error: err };
            } finally {
                this._inFlightPromise = null;
            }
        }, this._navigator);

        return this._inFlightPromise;
    }

    scheduleRetry() {
        this._clearRetryTimer();
        if (this._disposed || this._isHidden()) {
            return false;
        }
        if (this._retryIndex >= this._retryDelays.length) {
            return false;
        }
        const delayMs = this._pendingRetryDelayOverrideMs != null
            ? this._pendingRetryDelayOverrideMs
            : this._retryDelays[this._retryIndex];
        this._pendingRetryDelayOverrideMs = null;
        this._retryIndex += 1;
        this._retryTimerId = this._setTimeout(async () => {
            this._retryTimerId = null;
            if (this._disposed || this._isHidden()) {
                return;
            }
            const res = await this.syncNow();
            if (res.status === 'unreachable' || res.status === 'rate_limited') {
                this.scheduleRetry();
            }
        }, delayMs);
        return true;
    }

    resetRetryBudgetAndSync({ forceSnapshotRefresh = false } = {}) {
        this._retryIndex = 0;
        this._pendingRetryDelayOverrideMs = null;
        this._clearRetryTimer();
        return this.syncNow({ forceSnapshotRefresh }).then((res) => {
            if (res.status === 'unreachable' || res.status === 'rate_limited') {
                this.scheduleRetry();
            }
            return res;
        });
    }

    dispose() {
        this._disposed = true;
        this._clearRetryTimer();
        this._listeners.clear();
    }
}
