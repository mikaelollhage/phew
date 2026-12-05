(function (globalScope) {
    'use strict';

    const RETRY_DELAYS_MS = [0, 2000, 5000, 10000];
    const BANNER_GRACE_MS = 400;
    const RELOAD_HISTORY_KEY = 'phew.reconnect.reloadHistory';
    const RELOAD_WINDOW_MS = 30000;
    const MAX_RELOADS_IN_WINDOW = 2;
    const STABLE_CONNECTION_CLEAR_MS = 5000;
    const OFFLINE_GRACE_MS = 1500;
    const RECONNECT_REACHABILITY_GRACE_MS = 2000;
    const OFFLINE_AUTO_SWITCH_RETRY_INDEX = 2;
    const OFFLINE_TRANSITION_HISTORY_KEY = 'phew.offline.transitionHistory';
    const OFFLINE_TRANSITION_WINDOW_MS = 60000;
    const MAX_OFFLINE_TRANSITIONS_IN_WINDOW = 2;
    const OFFLINE_TRANSITION_COOLDOWN_MS = 10000;

    function createReconnectController(customDeps) {
        const deps = Object.assign({
            windowObj: typeof window !== 'undefined' ? window : null,
            documentObj: typeof document !== 'undefined' ? document : null,
            navigatorObj: typeof navigator !== 'undefined' ? navigator : null,
            storageObj: typeof sessionStorage !== 'undefined' ? sessionStorage : null,
            blazorObj: typeof Blazor !== 'undefined' ? Blazor : null,
            setTimeoutFn: setTimeout,
            clearTimeoutFn: clearTimeout,
            nowFn: function () { return Date.now(); },
            reloadFn: null,
            hasOfflineShoppingFn: null,
            checkServerReachabilityFn: null,
            navigateOfflineFn: null,
            confirmFn: null
        }, customDeps || {});

        const win = deps.windowObj;
        const doc = deps.documentObj;
        const nav = deps.navigatorObj;
        const storage = deps.storageObj;
        const setTimer = deps.setTimeoutFn;
        const clearTimer = deps.clearTimeoutFn;
        const now = deps.nowFn;

        let circuitState = 'connected'; // 'connected' | 'reconnecting' | 'paused' | 'failed' | 'rejected' | 'reloading'
        let retryIndex = 0;
        let retryTimerId = null;
        let bannerGraceTimerId = null;
        let stabilityTimerId = null;
        let offlineGraceTimerId = null;
        let reconnectingProbeTimerId = null;
        let inFlightRecovery = false;
        let autoOfflineInFlight = false;
        let dirtyByInput = false;
        let disposed = false;
        let lastUiSignature = null;
        let offlineCheckToken = 0;

        function isShoppingRoute() {
            if (!win || !win.location || typeof win.location.pathname !== 'string') {
                return false;
            }
            const normalized = win.location.pathname.replace(/\/+$/, '').toLowerCase();
            return normalized === '/inkopslista';
        }

        function getHasOfflineShoppingFn() {
            if (typeof deps.hasOfflineShoppingFn === 'function') {
                return deps.hasOfflineShoppingFn;
            }
            if (win && win.phewOfflineShopping && typeof win.phewOfflineShopping.hasUsableSnapshot === 'function') {
                return function () { return win.phewOfflineShopping.hasUsableSnapshot(); };
            }
            return null;
        }

        function getCheckServerReachabilityFn() {
            if (typeof deps.checkServerReachabilityFn === 'function') {
                return deps.checkServerReachabilityFn;
            }
            if (win && win.phewOfflineShopping && typeof win.phewOfflineShopping.checkServerReachability === 'function') {
                return function () { return win.phewOfflineShopping.checkServerReachability(); };
            }
            return null;
        }

        function readOfflineTransitionHistory() {
            if (!storage) {
                return [];
            }
            const ts = now();
            try {
                const raw = storage.getItem(OFFLINE_TRANSITION_HISTORY_KEY);
                if (!raw) {
                    return [];
                }
                const parsed = JSON.parse(raw);
                if (!Array.isArray(parsed)) {
                    return [];
                }
                return parsed.filter(function (entry) {
                    return entry &&
                        typeof entry.type === 'string' &&
                        typeof entry.ts === 'number' &&
                        (ts - entry.ts) >= 0 &&
                        (ts - entry.ts) <= OFFLINE_TRANSITION_WINDOW_MS;
                });
            } catch (_) {
                return [];
            }
        }

        function canAutoTransitionOffline() {
            if (!storage) {
                return true;
            }
            const ts = now();
            const history = readOfflineTransitionHistory();
            if (history.length >= MAX_OFFLINE_TRANSITIONS_IN_WINDOW) {
                return false;
            }
            for (let i = 0; i < history.length; i++) {
                if (history[i].type === 'to_online' && (ts - history[i].ts) < OFFLINE_TRANSITION_COOLDOWN_MS) {
                    return false;
                }
            }
            return true;
        }

        function recordOfflineTransition(type) {
            if (!storage) {
                return;
            }
            const history = readOfflineTransitionHistory();
            history.push({ type: type, ts: now() });
            try {
                storage.setItem(OFFLINE_TRANSITION_HISTORY_KEY, JSON.stringify(history));
            } catch (_) {
                // Ignore storage quota errors
            }
        }

        function navigateOfflineReplace() {
            if (typeof deps.navigateOfflineFn === 'function') {
                deps.navigateOfflineFn('replace');
                return;
            }
            if (win && win.location && typeof win.location.replace === 'function') {
                win.location.replace('/offline-shopping.html');
                return;
            }
            if (win && win.location) {
                win.location.href = '/offline-shopping.html';
            }
        }

        function clearOfflineGraceTimer() {
            if (offlineGraceTimerId !== null) {
                clearTimer(offlineGraceTimerId);
                offlineGraceTimerId = null;
            }
        }

        function clearReconnectingProbeTimer() {
            if (reconnectingProbeTimerId !== null) {
                clearTimer(reconnectingProbeTimerId);
                reconnectingProbeTimerId = null;
            }
        }

        async function tryAutoTransitionToOffline(reason) {
            if (disposed || autoOfflineInFlight || !isShoppingRoute() || isHidden()) {
                return false;
            }
            if (circuitState === 'connected' || circuitState === 'reloading') {
                return false;
            }
            if (!getReloadSafetyResult().safe || !canAutoTransitionOffline()) {
                return false;
            }
            const hasSnapshotFn = getHasOfflineShoppingFn();
            if (!hasSnapshotFn) {
                return false;
            }

            autoOfflineInFlight = true;
            try {
                const hasSnapshot = await Promise.resolve().then(function () { return hasSnapshotFn(); });
                if (!hasSnapshot || disposed || !isShoppingRoute() || isHidden()) {
                    return false;
                }
                if (circuitState === 'connected' || circuitState === 'reloading') {
                    return false;
                }
                if (!getReloadSafetyResult().safe || !canAutoTransitionOffline()) {
                    return false;
                }

                if (reason === 'rejected' || reason === 'reconnecting_unreachable') {
                    const probeFn = getCheckServerReachabilityFn();
                    if (probeFn) {
                        let reachable = false;
                        try {
                            reachable = Boolean(await Promise.resolve().then(function () { return probeFn(); }));
                        } catch (_) {
                            reachable = false;
                        }
                        if (reachable) {
                            return false;
                        }
                    } else if (reason === 'reconnecting_unreachable') {
                        return false;
                    }
                }

                if (reason === 'offline' && isOnline()) {
                    return false;
                }

                if (disposed || !isShoppingRoute() || isHidden() ||
                    circuitState === 'connected' || circuitState === 'reloading' ||
                    !getReloadSafetyResult().safe || !canAutoTransitionOffline()) {
                    return false;
                }

                circuitState = 'reloading';
                clearRetryTimer();
                clearBannerGraceTimer();
                clearOfflineGraceTimer();
                clearReconnectingProbeTimer();
                recordOfflineTransition('to_offline');
                navigateOfflineReplace();
                return true;
            } catch (_) {
                return false;
            } finally {
                autoOfflineInFlight = false;
            }
        }

        function scheduleReconnectingReachabilityCheck() {
            if (disposed || reconnectingProbeTimerId !== null || !isShoppingRoute() || isHidden() || !isOnline()) {
                return;
            }
            if (circuitState !== 'reconnecting') {
                return;
            }
            if (!getCheckServerReachabilityFn()) {
                return;
            }
            if (!getReloadSafetyResult().safe || !canAutoTransitionOffline()) {
                return;
            }
            reconnectingProbeTimerId = setTimer(function () {
                reconnectingProbeTimerId = null;
                if (disposed || circuitState !== 'reconnecting' || isHidden() || !isShoppingRoute()) {
                    return;
                }
                if (!isOnline()) {
                    tryAutoTransitionToOffline('offline');
                    return;
                }
                tryAutoTransitionToOffline('reconnecting_unreachable');
            }, RECONNECT_REACHABILITY_GRACE_MS);
        }

        function scheduleOfflineGraceTransition() {
            if (disposed || offlineGraceTimerId !== null || !isShoppingRoute() || isHidden() || isOnline()) {
                return;
            }
            if (circuitState === 'connected' || circuitState === 'reloading') {
                return;
            }
            if (!getReloadSafetyResult().safe || !canAutoTransitionOffline()) {
                return;
            }
            offlineGraceTimerId = setTimer(function () {
                offlineGraceTimerId = null;
                if (!isOnline()) {
                    tryAutoTransitionToOffline('offline');
                }
            }, OFFLINE_GRACE_MS);
        }

        function setOfflineButtonsVisible(show) {
            const modal = getModal();
            if (!modal || typeof modal.querySelectorAll !== 'function') {
                return;
            }
            const btns = modal.querySelectorAll('[data-reconnect-action="offline-shopping"]');
            for (let i = 0; i < btns.length; i++) {
                btns[i].hidden = !show;
            }
        }

        function refreshOfflineButtonAvailability(visible, uiState) {
            const eligible = Boolean(visible) &&
                (uiState === 'retrying' || uiState === 'offline' || uiState === 'failed' || uiState === 'rejected');
            if (!eligible) {
                offlineCheckToken += 1;
                setOfflineButtonsVisible(false);
                return;
            }

            const checkFn = typeof deps.hasOfflineShoppingFn === 'function'
                ? deps.hasOfflineShoppingFn
                : (win && win.phewOfflineShopping && typeof win.phewOfflineShopping.hasUsableSnapshot === 'function'
                    ? function () { return win.phewOfflineShopping.hasUsableSnapshot(); }
                    : null);

            if (!checkFn) {
                setOfflineButtonsVisible(false);
                return;
            }

            const token = ++offlineCheckToken;
            Promise.resolve()
                .then(function () { return checkFn(); })
                .then(function (hasSnapshot) {
                    if (disposed || token !== offlineCheckToken) {
                        return;
                    }
                    setOfflineButtonsVisible(Boolean(hasSnapshot));
                })
                .catch(function () {
                    if (!disposed && token === offlineCheckToken) {
                        setOfflineButtonsVisible(false);
                    }
                });
        }

        function handleOfflineShoppingClick() {
            const safety = getReloadSafetyResult();
            if (!safety.safe) {
                const confirmDialog = typeof deps.confirmFn === 'function'
                    ? deps.confirmFn
                    : (win && typeof win.confirm === 'function' ? function (msg) { return win.confirm(msg); } : null);
                if (confirmDialog && !confirmDialog('Du har osparade ändringar eller en pågående åtgärd som kan gå förlorad om du lämnar sidan. Vill du ändå fortsätta till offline-inköpslistan?')) {
                    return;
                }
            }

            if (typeof deps.navigateOfflineFn === 'function') {
                deps.navigateOfflineFn();
                return;
            }
            if (win && win.location) {
                win.location.href = '/offline-shopping.html';
            }
        }

        function getBlazor() {
            if (deps.blazorObj) {
                return deps.blazorObj;
            }
            if (win && win.Blazor) {
                return win.Blazor;
            }
            if (typeof Blazor !== 'undefined') {
                return Blazor;
            }
            return null;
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

        function isOnline() {
            if (!nav || typeof nav.onLine !== 'boolean') {
                return true;
            }
            return nav.onLine;
        }

        function getModal() {
            return doc ? doc.getElementById('components-reconnect-modal') : null;
        }

        function getCurrentUrlKey() {
            if (!win || !win.location) {
                return '/';
            }
            return (win.location.pathname || '/') + (win.location.search || '');
        }

        function performReload() {
            if (typeof deps.reloadFn === 'function') {
                deps.reloadFn();
                return;
            }
            if (win && win.location && typeof win.location.reload === 'function') {
                win.location.reload();
            }
        }

        function clearRetryTimer() {
            if (retryTimerId !== null) {
                clearTimer(retryTimerId);
                retryTimerId = null;
            }
        }

        function clearBannerGraceTimer() {
            if (bannerGraceTimerId !== null) {
                clearTimer(bannerGraceTimerId);
                bannerGraceTimerId = null;
            }
        }

        function clearStabilityTimer() {
            if (stabilityTimerId !== null) {
                clearTimer(stabilityTimerId);
                stabilityTimerId = null;
            }
        }

        function clearReloadHistory() {
            if (!storage) {
                return;
            }
            try {
                storage.removeItem(RELOAD_HISTORY_KEY);
            } catch (_) {
                // Ignore storage errors in restricted contexts
            }
        }

        function scheduleStabilityCleanup() {
            clearStabilityTimer();
            stabilityTimerId = setTimer(function () {
                stabilityTimerId = null;
                if (circuitState === 'connected') {
                    clearReloadHistory();
                }
            }, STABLE_CONNECTION_CLEAR_MS);
        }

        function canConsumeAutoReloadBudget() {
            if (!storage) {
                return true;
            }
            const currentUrl = getCurrentUrlKey();
            const ts = now();
            let history = [];
            try {
                const raw = storage.getItem(RELOAD_HISTORY_KEY);
                if (raw) {
                    const parsed = JSON.parse(raw);
                    if (Array.isArray(parsed)) {
                        history = parsed.filter(function (entry) {
                            return entry &&
                                typeof entry.url === 'string' &&
                                typeof entry.ts === 'number' &&
                                (ts - entry.ts) >= 0 &&
                                (ts - entry.ts) <= RELOAD_WINDOW_MS;
                        });
                    }
                }
            } catch (_) {
                history = [];
            }

            const recentForUrl = history.filter(function (entry) {
                return entry.url === currentUrl;
            });

            if (recentForUrl.length >= MAX_RELOADS_IN_WINDOW) {
                return false;
            }

            history.push({ url: currentUrl, ts: ts });
            try {
                storage.setItem(RELOAD_HISTORY_KEY, JSON.stringify(history));
            } catch (_) {
                // Ignore storage quota errors
            }
            return true;
        }

        function hasOpenBlockingDialog() {
            if (!doc || typeof doc.querySelectorAll !== 'function') {
                return false;
            }
            const dialogs = doc.querySelectorAll('[role="dialog"][aria-modal="true"]');
            for (let i = 0; i < dialogs.length; i++) {
                const el = dialogs[i];
                if (el.id === 'app-navigation-drawer' || el.id === 'components-reconnect-modal') {
                    continue;
                }
                return true;
            }
            return false;
        }

        function getReloadSafetyResult() {
            if (!doc) {
                return { safe: true, reason: null };
            }

            if (typeof doc.querySelector === 'function') {
                if (doc.querySelector('[data-phew-unsaved="true"]')) {
                    return { safe: false, reason: 'unsaved' };
                }
                if (doc.querySelector('[data-phew-pending="true"]')) {
                    return { safe: false, reason: 'pending' };
                }
                if (doc.querySelector('[data-phew-cooking-active="true"]')) {
                    return { safe: false, reason: 'cooking' };
                }
                if (dirtyByInput && doc.querySelector('[data-phew-dirty-on-input]')) {
                    return { safe: false, reason: 'unsaved' };
                }
                const newMemberInput = doc.getElementById('settings-new-member-input');
                if (newMemberInput && typeof newMemberInput.value === 'string' && newMemberInput.value.trim().length > 0) {
                    return { safe: false, reason: 'unsaved' };
                }
            }

            if (hasOpenBlockingDialog()) {
                return { safe: false, reason: 'dialog' };
            }

            return { safe: true, reason: null };
        }

        function setDisconnectedInteractionLock(locked) {
            if (!doc || !doc.documentElement || !doc.documentElement.classList) {
                return;
            }
            if (locked) {
                doc.documentElement.classList.add('phew-circuit-disconnected');
            } else {
                doc.documentElement.classList.remove('phew-circuit-disconnected');
            }
        }

        function updateBannerUi(visible, uiState, messageOverride, showRetryButton, subtextOverride) {
            const modal = getModal();
            if (!modal) {
                return;
            }

            const nextVisible = visible ? 'true' : 'false';
            const nextState = uiState || 'connected';
            const nextMessage = messageOverride || '';
            const nextSubtext = subtextOverride === undefined ? undefined : (subtextOverride || '');
            const nextRetryDisplay = showRetryButton === false ? 'none' : '';
            const signature = nextVisible + '|' + nextState + '|' + nextMessage + '|' + String(nextSubtext) + '|' + nextRetryDisplay;

            if (signature === lastUiSignature) {
                return;
            }
            lastUiSignature = signature;

            modal.setAttribute('data-phew-reconnect-managed', 'true');
            modal.setAttribute('data-phew-reconnect-visible', nextVisible);
            modal.setAttribute('data-phew-reconnect-ui-state', nextState);

            if (typeof modal.querySelector === 'function') {
                if (uiState && messageOverride) {
                    const textEl = modal.querySelector('[data-reconnect-text="' + uiState + '"]');
                    if (textEl && textEl.textContent !== messageOverride) {
                        textEl.textContent = messageOverride;
                    }
                }
                if (uiState && subtextOverride !== undefined) {
                    const subtextEl = modal.querySelector('[data-reconnect-subtext="' + uiState + '"]');
                    if (subtextEl) {
                        const textVal = subtextOverride || '';
                        if (subtextEl.textContent !== textVal) {
                            subtextEl.textContent = textVal;
                        }
                        subtextEl.hidden = textVal.length === 0;
                    }
                }
                const retryBtn = modal.querySelector('[data-reconnect-action="retry"]');
                if (retryBtn) {
                    retryBtn.style.display = nextRetryDisplay;
                }
            }

            setDisconnectedInteractionLock(Boolean(visible));
            refreshOfflineButtonAvailability(visible, uiState);
        }

        function hideBanner() {
            clearBannerGraceTimer();
            updateBannerUi(false, 'connected', null, true);
        }

        function showRetryingBannerWithGrace() {
            clearBannerGraceTimer();
            bannerGraceTimerId = setTimer(function () {
                bannerGraceTimerId = null;
                if (circuitState === 'reconnecting') {
                    updateBannerUi(true, 'retrying', 'Återansluter…', true);
                }
            }, BANNER_GRACE_MS);
        }

        async function attemptRecovery(source) {
            if (disposed || inFlightRecovery) {
                return false;
            }

            if (circuitState === 'connected' || circuitState === 'reloading') {
                return false;
            }

            if (isHidden()) {
                return false;
            }

            if (circuitState === 'rejected') {
                handleRejectedState();
                return false;
            }

            if (!isOnline()) {
                updateBannerUi(true, 'offline', 'Ingen nätverksanslutning', false, 'Vi försöker igen när nätverket återkommer.');
                scheduleOfflineGraceTransition();
                return false;
            }

            const blazor = getBlazor();
            if (!blazor) {
                return false;
            }

            inFlightRecovery = true;
            try {
                if (circuitState === 'paused' && typeof blazor.resumeCircuit === 'function') {
                    updateBannerUi(true, 'paused', 'Återställer sessionen…', false);
                    const resumed = await blazor.resumeCircuit();
                    if (resumed) {
                        handleConnectedState();
                        return true;
                    }
                    // If resumeCircuit returned false without firing rejected, fall through to reconnect/rejected handling
                }

                if (typeof blazor.reconnect === 'function') {
                    if (circuitState === 'failed') {
                        updateBannerUi(true, 'retrying', 'Återansluter…', true);
                    }
                    const reconnected = await blazor.reconnect();
                    if (reconnected) {
                        handleConnectedState();
                        return true;
                    }
                }
            } catch (_) {
                // Handled by subsequent state transition or retry schedule
            } finally {
                inFlightRecovery = false;
            }

            if (circuitState === 'failed') {
                scheduleNextFailedRetry();
            }
            return false;
        }

        function scheduleNextFailedRetry() {
            clearRetryTimer();

            if (disposed || circuitState !== 'failed') {
                return;
            }

            if (!isOnline()) {
                updateBannerUi(true, 'offline', 'Ingen nätverksanslutning', false, 'Vi försöker igen när nätverket återkommer.');
                scheduleOfflineGraceTransition();
                return;
            }

            if (isHidden()) {
                return;
            }

            if (isShoppingRoute() && retryIndex >= OFFLINE_AUTO_SWITCH_RETRY_INDEX) {
                tryAutoTransitionToOffline('failed').then(function (didNavigate) {
                    if (!didNavigate && !disposed && circuitState === 'failed' && !isHidden()) {
                        scheduleFailedRetryAfterAutoCheck();
                    }
                });
                return;
            }

            scheduleFailedRetryAfterAutoCheck();
        }

        function scheduleFailedRetryAfterAutoCheck() {
            if (disposed || circuitState !== 'failed' || isHidden() || !isOnline()) {
                return;
            }

            if (retryIndex >= RETRY_DELAYS_MS.length) {
                updateBannerUi(true, 'failed', 'Kunde inte återansluta', true, 'Du kan försöka igen eller ladda om sidan.');
                return;
            }

            const delayMs = RETRY_DELAYS_MS[retryIndex];
            retryIndex += 1;
            updateBannerUi(true, 'retrying', 'Återansluter…', true);

            retryTimerId = setTimer(function () {
                retryTimerId = null;
                attemptRecovery('retry-timer');
            }, delayMs);
        }

        function handleConnectedState() {
            circuitState = 'connected';
            retryIndex = 0;
            inFlightRecovery = false;
            clearRetryTimer();
            clearOfflineGraceTimer();
            clearReconnectingProbeTimer();
            hideBanner();
            clearReloadHistory();
        }

        function handleRejectedState() {
            circuitState = 'rejected';
            clearRetryTimer();
            clearBannerGraceTimer();
            clearReconnectingProbeTimer();

            if (isHidden()) {
                return;
            }

            const safety = getReloadSafetyResult();
            if (!safety.safe) {
                let blockedSubtext = '';
                if (safety.reason === 'unsaved') {
                    blockedSubtext = 'Osparade ändringar kan gå förlorade vid omladdning.';
                } else if (safety.reason === 'cooking') {
                    blockedSubtext = 'Matlagningsläget var aktivt, så sidan laddades inte om automatiskt.';
                } else if (safety.reason === 'pending') {
                    blockedSubtext = 'En pågående åtgärd hindrade automatisk omladdning.';
                } else if (safety.reason === 'dialog') {
                    blockedSubtext = 'En öppen dialog hindrade automatisk omladdning.';
                }
                updateBannerUi(true, 'rejected', 'Sessionen har upphört. Ladda om sidan för att fortsätta.', false, blockedSubtext);
                return;
            }

            if (isShoppingRoute()) {
                tryAutoTransitionToOffline('rejected').then(function (didNavigate) {
                    if (!didNavigate && !disposed && circuitState === 'rejected' && !isHidden()) {
                        performSafeRejectedReload();
                    }
                });
                return;
            }

            performSafeRejectedReload();
        }

        function performSafeRejectedReload() {
            if (!canConsumeAutoReloadBudget()) {
                updateBannerUi(true, 'rejected', 'Kunde inte återansluta', false, 'Automatisk omladdning pausades. Du kan ladda om sidan manuellt.');
                return;
            }

            circuitState = 'reloading';
            updateBannerUi(true, 'paused', 'Återställer sessionen…', false);
            performReload();
        }

        function handleReconnectStateChanged(event) {
            const state = event && event.detail ? event.detail.state : null;
            if (!state) {
                return;
            }

            switch (state) {
                case 'show':
                case 'retrying':
                    circuitState = 'reconnecting';
                    clearRetryTimer();
                    showRetryingBannerWithGrace();
                    if (!isOnline()) {
                        scheduleOfflineGraceTransition();
                    } else {
                        scheduleReconnectingReachabilityCheck();
                    }
                    break;

                case 'paused':
                    circuitState = 'paused';
                    clearRetryTimer();
                    clearBannerGraceTimer();
                    if (!isHidden()) {
                        attemptRecovery('paused');
                    }
                    break;

                case 'hide':
                    handleConnectedState();
                    break;

                case 'failed':
                    circuitState = 'failed';
                    clearBannerGraceTimer();
                    scheduleNextFailedRetry();
                    break;

                case 'rejected':
                    handleRejectedState();
                    break;
            }
        }

        function handleVisibilityChange() {
            if (isHidden()) {
                clearRetryTimer();
                clearOfflineGraceTimer();
                clearReconnectingProbeTimer();
                return;
            }

            if (circuitState === 'connected' || circuitState === 'reloading') {
                return;
            }

            if (circuitState === 'rejected') {
                handleRejectedState();
                return;
            }

            if (circuitState === 'paused' || circuitState === 'failed') {
                if (isOnline()) {
                    retryIndex = 0;
                    attemptRecovery('visibilitychange');
                } else {
                    updateBannerUi(true, 'offline', 'Ingen nätverksanslutning', false, 'Vi försöker igen när nätverket återkommer.');
                }
            }
        }

        function handlePageShow(event) {
            if (isHidden() || circuitState === 'connected' || circuitState === 'reloading') {
                return;
            }

            if (event && event.persisted) {
                if (circuitState === 'rejected') {
                    handleRejectedState();
                    return;
                }
                if (circuitState === 'paused' || circuitState === 'failed') {
                    retryIndex = 0;
                    attemptRecovery('pageshow');
                }
            }
        }

        function handleOnline() {
            clearOfflineGraceTimer();
            if (circuitState === 'connected' || circuitState === 'reloading') {
                return;
            }

            if (circuitState === 'rejected') {
                if (!isHidden()) {
                    handleRejectedState();
                }
                return;
            }

            if (circuitState === 'failed' || circuitState === 'paused') {
                retryIndex = 0;
                if (!isHidden()) {
                    attemptRecovery('online');
                }
            }
        }

        function handleOffline() {
            clearRetryTimer();
            clearReconnectingProbeTimer();
            if (circuitState === 'failed' || circuitState === 'reconnecting' || circuitState === 'paused') {
                clearBannerGraceTimer();
                updateBannerUi(true, 'offline', 'Ingen nätverksanslutning', false, 'Vi försöker igen när nätverket återkommer.');
                scheduleOfflineGraceTransition();
            }
        }

        function handleDocumentInput(event) {
            const target = event && event.target;
            if (!target || typeof target.closest !== 'function') {
                return;
            }
            if (target.closest('[data-phew-dirty-on-input]')) {
                dirtyByInput = true;
            }
        }

        function handleClearDirty() {
            dirtyByInput = false;
        }

        function handleManualRetryClick() {
            if (circuitState === 'rejected') {
                performReload();
                return;
            }
            retryIndex = 0;
            attemptRecovery('manual-retry');
        }

        const modalEl = getModal();
        const retryBtnEl = modalEl && typeof modalEl.querySelector === 'function'
            ? modalEl.querySelector('[data-reconnect-action="retry"]')
            : null;
        const offlineBtnEls = modalEl && typeof modalEl.querySelectorAll === 'function'
            ? modalEl.querySelectorAll('[data-reconnect-action="offline-shopping"]')
            : [];

        if (modalEl && typeof modalEl.addEventListener === 'function') {
            modalEl.addEventListener('components-reconnect-state-changed', handleReconnectStateChanged);
            modalEl.setAttribute('data-phew-reconnect-managed', 'true');
        }
        if (retryBtnEl && typeof retryBtnEl.addEventListener === 'function') {
            retryBtnEl.addEventListener('click', handleManualRetryClick);
        }
        for (let i = 0; i < offlineBtnEls.length; i++) {
            if (typeof offlineBtnEls[i].addEventListener === 'function') {
                offlineBtnEls[i].addEventListener('click', handleOfflineShoppingClick);
            }
        }
        if (doc && typeof doc.addEventListener === 'function') {
            doc.addEventListener('visibilitychange', handleVisibilityChange);
            doc.addEventListener('input', handleDocumentInput, true);
            doc.addEventListener('change', handleDocumentInput, true);
            doc.addEventListener('phew:clear-dirty', handleClearDirty);
        }
        if (win && typeof win.addEventListener === 'function') {
            win.addEventListener('pageshow', handlePageShow);
            win.addEventListener('online', handleOnline);
            win.addEventListener('offline', handleOffline);
        }

        scheduleStabilityCleanup();

        return {
            handleReconnectStateChanged: handleReconnectStateChanged,
            handleVisibilityChange: handleVisibilityChange,
            handlePageShow: handlePageShow,
            handleOnline: handleOnline,
            handleOffline: handleOffline,
            handleManualRetryClick: handleManualRetryClick,
            getReloadSafetyResult: getReloadSafetyResult,
            getModalElement: function () { return modalEl; },
            setDirtyByInput: function (value) { dirtyByInput = Boolean(value); },
            getSnapshot: function () {
                return {
                    circuitState: circuitState,
                    retryIndex: retryIndex,
                    inFlightRecovery: inFlightRecovery,
                    hasRetryTimer: retryTimerId !== null,
                    hasBannerGraceTimer: bannerGraceTimerId !== null,
                    dirtyByInput: dirtyByInput
                };
            },
            dispose: function () {
                disposed = true;
                clearRetryTimer();
                clearBannerGraceTimer();
                clearStabilityTimer();
                clearOfflineGraceTimer();
                clearReconnectingProbeTimer();
                setDisconnectedInteractionLock(false);

                if (modalEl && typeof modalEl.removeEventListener === 'function') {
                    modalEl.removeEventListener('components-reconnect-state-changed', handleReconnectStateChanged);
                }
                if (retryBtnEl && typeof retryBtnEl.removeEventListener === 'function') {
                    retryBtnEl.removeEventListener('click', handleManualRetryClick);
                }
                for (let i = 0; i < offlineBtnEls.length; i++) {
                    if (typeof offlineBtnEls[i].removeEventListener === 'function') {
                        offlineBtnEls[i].removeEventListener('click', handleOfflineShoppingClick);
                    }
                }
                if (doc && typeof doc.removeEventListener === 'function') {
                    doc.removeEventListener('visibilitychange', handleVisibilityChange);
                    doc.removeEventListener('input', handleDocumentInput, true);
                    doc.removeEventListener('change', handleDocumentInput, true);
                    doc.removeEventListener('phew:clear-dirty', handleClearDirty);
                }
                if (win && typeof win.removeEventListener === 'function') {
                    win.removeEventListener('pageshow', handlePageShow);
                    win.removeEventListener('online', handleOnline);
                    win.removeEventListener('offline', handleOffline);
                }
            }
        };
    }

    let activeController = null;

    function initBrowserController() {
        if (typeof document === 'undefined') {
            return null;
        }
        const currentModal = document.getElementById('components-reconnect-modal');
        if (!currentModal) {
            return null;
        }
        if (activeController) {
            if (activeController.getModalElement && activeController.getModalElement() === currentModal) {
                return activeController;
            }
            activeController.dispose();
            activeController = null;
        }
        activeController = createReconnectController();
        return activeController;
    }

    if (typeof document !== 'undefined') {
        if (document.readyState === 'loading') {
            document.addEventListener('DOMContentLoaded', initBrowserController);
        } else {
            initBrowserController();
        }
    }

    if (globalScope) {
        globalScope.phewReconnect = {
            RETRY_DELAYS_MS: RETRY_DELAYS_MS.slice(),
            BANNER_GRACE_MS: BANNER_GRACE_MS,
            RELOAD_WINDOW_MS: RELOAD_WINDOW_MS,
            MAX_RELOADS_IN_WINDOW: MAX_RELOADS_IN_WINDOW,
            OFFLINE_GRACE_MS: OFFLINE_GRACE_MS,
            OFFLINE_TRANSITION_HISTORY_KEY: OFFLINE_TRANSITION_HISTORY_KEY,
            OFFLINE_TRANSITION_WINDOW_MS: OFFLINE_TRANSITION_WINDOW_MS,
            MAX_OFFLINE_TRANSITIONS_IN_WINDOW: MAX_OFFLINE_TRANSITIONS_IN_WINDOW,
            OFFLINE_TRANSITION_COOLDOWN_MS: OFFLINE_TRANSITION_COOLDOWN_MS,
            createController: createReconnectController,
            init: initBrowserController,
            getController: function () { return activeController; }
        };
    }

    if (typeof module !== 'undefined' && module.exports) {
        module.exports = {
            RETRY_DELAYS_MS: RETRY_DELAYS_MS.slice(),
            BANNER_GRACE_MS: BANNER_GRACE_MS,
            RELOAD_WINDOW_MS: RELOAD_WINDOW_MS,
            MAX_RELOADS_IN_WINDOW: MAX_RELOADS_IN_WINDOW,
            OFFLINE_GRACE_MS: OFFLINE_GRACE_MS,
            OFFLINE_TRANSITION_HISTORY_KEY: OFFLINE_TRANSITION_HISTORY_KEY,
            OFFLINE_TRANSITION_WINDOW_MS: OFFLINE_TRANSITION_WINDOW_MS,
            MAX_OFFLINE_TRANSITIONS_IN_WINDOW: MAX_OFFLINE_TRANSITIONS_IN_WINDOW,
            OFFLINE_TRANSITION_COOLDOWN_MS: OFFLINE_TRANSITION_COOLDOWN_MS,
            createReconnectController: createReconnectController
        };
    }
})(typeof window !== 'undefined' ? window : globalThis);
