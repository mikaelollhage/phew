(function (globalScope) {
    'use strict';

    const MIDNIGHT_BUFFER_MS = 50;

    function computeLocalDateInfo(nowMs, explicitTimeZone) {
        const currentMs = typeof nowMs === 'number' ? nowMs : Date.now();
        const now = new Date(currentMs);
        const year = now.getFullYear();
        const month = now.getMonth();
        const day = now.getDate();
        const dateStr = `${year}-${String(month + 1).padStart(2, '0')}-${String(day).padStart(2, '0')}`;

        const nextMidnight = new Date(year, month, day + 1, 0, 0, 0, MIDNIGHT_BUFFER_MS);
        let msUntilNextMidnight = nextMidnight.getTime() - now.getTime();
        if (!Number.isFinite(msUntilNextMidnight) || msUntilNextMidnight < MIDNIGHT_BUFFER_MS) {
            msUntilNextMidnight = MIDNIGHT_BUFFER_MS;
        }

        let timeZone = explicitTimeZone ?? null;
        if (timeZone === null && typeof Intl !== 'undefined' && typeof Intl.DateTimeFormat === 'function') {
            try {
                timeZone = Intl.DateTimeFormat().resolvedOptions().timeZone || null;
            } catch (_) {
                timeZone = null;
            }
        }

        return {
            dateStr,
            timeZone,
            msUntilNextMidnight
        };
    }

    function createLocalDateController(customDeps) {
        const deps = Object.assign({
            windowObj: typeof window !== 'undefined' ? window : null,
            documentObj: typeof document !== 'undefined' ? document : null,
            setTimeoutFn: setTimeout,
            clearTimeoutFn: clearTimeout,
            nowFn: function () { return Date.now(); },
            getDateInfoFn: null
        }, customDeps || {});

        const win = deps.windowObj;
        const doc = deps.documentObj;
        const setTimer = deps.setTimeoutFn;
        const clearTimer = deps.clearTimeoutFn;

        let dotNetRef = null;
        let midnightTimerId = null;
        let isCircuitConnected = true;
        let lastReportedDate = null;
        let lastReportedTimeZone = null;
        let inFlight = false;
        let pendingInfo = null;
        let initialized = false;
        let disposed = false;

        function getDateInfo() {
            if (typeof deps.getDateInfoFn === 'function') {
                return deps.getDateInfoFn();
            }
            return computeLocalDateInfo(deps.nowFn());
        }

        function isHidden() {
            if (!doc) {
                return false;
            }
            if (typeof doc.visibilityState === 'string') {
                return doc.visibilityState === 'hidden';
            }
            return Boolean(doc.hidden);
        }

        function getReconnectModal() {
            return doc ? doc.getElementById('components-reconnect-modal') : null;
        }

        function clearMidnightTimer() {
            if (midnightTimerId !== null) {
                clearTimer(midnightTimerId);
                midnightTimerId = null;
            }
        }

        function scheduleMidnightTimer(delayMs) {
            clearMidnightTimer();
            if (disposed || isHidden() || !isCircuitConnected) {
                return;
            }
            midnightTimerId = setTimer(function () {
                midnightTimerId = null;
                if (disposed || isHidden() || !isCircuitConnected) {
                    return;
                }
                reconcile();
            }, delayMs);
        }

        function notifyDotNet(info) {
            if (disposed || !dotNetRef || isHidden() || !isCircuitConnected) {
                return;
            }
            if (inFlight) {
                pendingInfo = info;
                return;
            }

            inFlight = true;
            const targetDate = info.dateStr;
            const targetTz = info.timeZone;

            Promise.resolve(dotNetRef.invokeMethodAsync('OnClientLocalDateChangedAsync', targetDate, targetTz))
                .then(function () {
                    lastReportedDate = targetDate;
                    lastReportedTimeZone = targetTz;
                })
                .catch(function () {
                    // Ignore transient disconnect; next foreground or reconnect event will reconcile.
                })
                .finally(function () {
                    inFlight = false;
                    const queued = pendingInfo;
                    pendingInfo = null;
                    if (queued && !disposed && !isHidden() && isCircuitConnected &&
                        (queued.dateStr !== lastReportedDate || queued.timeZone !== lastReportedTimeZone)) {
                        notifyDotNet(queued);
                    }
                });
        }

        function reconcile() {
            if (disposed || isHidden() || !isCircuitConnected) {
                return;
            }

            const info = getDateInfo();
            scheduleMidnightTimer(info.msUntilNextMidnight);

            if (info.dateStr !== lastReportedDate || info.timeZone !== lastReportedTimeZone) {
                notifyDotNet(info);
            }
        }

        function handleVisibilityOrForeground() {
            if (disposed) {
                return;
            }
            if (isHidden()) {
                clearMidnightTimer();
                return;
            }
            reconcile();
        }

        function handleReconnectStateChanged(event) {
            if (disposed) {
                return;
            }
            const state = event && event.detail ? event.detail.state : null;
            if (!state) {
                return;
            }

            if (state === 'hide') {
                isCircuitConnected = true;
                if (!isHidden()) {
                    reconcile();
                }
            } else if (state === 'show' || state === 'retrying' || state === 'paused' || state === 'failed' || state === 'rejected') {
                isCircuitConnected = false;
                clearMidnightTimer();
            }
        }

        function attachListeners() {
            if (doc && typeof doc.addEventListener === 'function') {
                doc.addEventListener('visibilitychange', handleVisibilityOrForeground);
            }
            if (win && typeof win.addEventListener === 'function') {
                win.addEventListener('pageshow', handleVisibilityOrForeground);
                win.addEventListener('online', handleVisibilityOrForeground);
            }
            const modal = getReconnectModal();
            if (modal && typeof modal.addEventListener === 'function') {
                modal.addEventListener('components-reconnect-state-changed', handleReconnectStateChanged);
            }
        }

        function detachListeners() {
            if (doc && typeof doc.removeEventListener === 'function') {
                doc.removeEventListener('visibilitychange', handleVisibilityOrForeground);
            }
            if (win && typeof win.removeEventListener === 'function') {
                win.removeEventListener('pageshow', handleVisibilityOrForeground);
                win.removeEventListener('online', handleVisibilityOrForeground);
            }
            const modal = getReconnectModal();
            if (modal && typeof modal.removeEventListener === 'function') {
                modal.removeEventListener('components-reconnect-state-changed', handleReconnectStateChanged);
            }
        }

        function init(newDotNetRef) {
            if (initialized) {
                dispose();
            }

            disposed = false;
            initialized = true;
            dotNetRef = newDotNetRef || null;
            inFlight = false;
            pendingInfo = null;
            isCircuitConnected = !(doc && doc.body && doc.body.classList &&
                typeof doc.body.classList.contains === 'function' &&
                doc.body.classList.contains('phew-circuit-disconnected'));

            const info = getDateInfo();
            lastReportedDate = info.dateStr;
            lastReportedTimeZone = info.timeZone;

            attachListeners();
            if (!isHidden() && isCircuitConnected) {
                scheduleMidnightTimer(info.msUntilNextMidnight);
            }

            return {
                date: info.dateStr,
                timeZone: info.timeZone
            };
        }

        function dispose() {
            disposed = true;
            initialized = false;
            clearMidnightTimer();
            detachListeners();
            dotNetRef = null;
            inFlight = false;
            pendingInfo = null;
        }

        return {
            init,
            dispose,
            reconcile,
            getState: function () {
                return {
                    initialized,
                    disposed,
                    isCircuitConnected,
                    lastReportedDate,
                    lastReportedTimeZone,
                    hasPendingTimer: midnightTimerId !== null,
                    inFlight
                };
            }
        };
    }

    if (typeof window !== 'undefined') {
        const controller = createLocalDateController();
        window.phewLocalDate = {
            init: function (dotNetRef) {
                return controller.init(dotNetRef);
            },
            dispose: function () {
                controller.dispose();
            }
        };
    }

    if (typeof module !== 'undefined' && module.exports) {
        module.exports = {
            MIDNIGHT_BUFFER_MS,
            computeLocalDateInfo,
            createLocalDateController
        };
    }
})(typeof window !== 'undefined' ? window : globalThis);
