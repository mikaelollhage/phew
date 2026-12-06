(function (globalScope) {
    'use strict';

    const RECONNECT_BACKOFF_MS = [2000, 5000, 10000, 20000, 30000];
    const LAST_SYNCED_STORAGE_KEY = 'phew.lastSyncedAt';

    let dotNetRef = null;
    let eventSource = null;
    let reconnectTimer = null;
    let reconnectAttempt = 0;
    let wasDisconnected = false;
    let initialized = false;

    function clearReconnectTimer() {
        if (reconnectTimer !== null) {
            clearTimeout(reconnectTimer);
            reconnectTimer = null;
        }
    }

    function closeStream() {
        if (eventSource) {
            try {
                eventSource.close();
            } catch (_) {
                // Ignore
            }
            eventSource = null;
        }
    }

    function invokeDotNet(method, ...args) {
        if (!dotNetRef) {
            return;
        }
        try {
            dotNetRef.invokeMethodAsync(method, ...args).catch(() => {});
        } catch (_) {
            // Ignore
        }
    }

    function scheduleReconnect() {
        if (!initialized || reconnectTimer !== null) {
            return;
        }
        if (typeof document !== 'undefined' && document.visibilityState === 'hidden') {
            return;
        }
        if (typeof navigator !== 'undefined' && navigator.onLine === false) {
            return;
        }
        const delay = RECONNECT_BACKOFF_MS[Math.min(reconnectAttempt, RECONNECT_BACKOFF_MS.length - 1)];
        reconnectAttempt += 1;
        reconnectTimer = setTimeout(() => {
            reconnectTimer = null;
            connectStream();
        }, delay);
    }

    function connectStream() {
        if (!initialized || eventSource) {
            return;
        }
        if (typeof document !== 'undefined' && document.visibilityState === 'hidden') {
            return;
        }
        if (typeof navigator !== 'undefined' && navigator.onLine === false) {
            wasDisconnected = true;
            invokeDotNet('OnBrowserOnlineChanged', false);
            return;
        }
        if (typeof EventSource !== 'function') {
            return;
        }

        clearReconnectTimer();

        try {
            const es = new EventSource('/api/v1/events/stream');
            eventSource = es;

            es.addEventListener('connected', () => {
                const reconnected = wasDisconnected;
                wasDisconnected = false;
                reconnectAttempt = 0;
                invokeDotNet('OnStreamConnected', reconnected);
            });

            es.addEventListener('changed', (ev) => {
                try {
                    const payload = JSON.parse(ev.data || '{}');
                    if (payload && typeof payload.module === 'string') {
                        invokeDotNet('OnServerEvent', payload.module, Number(payload.version || 0));
                    }
                } catch (_) {
                    // Ignore malformed payload
                }
            });

            es.onerror = () => {
                wasDisconnected = true;
                closeStream();
                invokeDotNet('OnStreamDisconnected');
                scheduleReconnect();
            };
        } catch (_) {
            wasDisconnected = true;
            closeStream();
            invokeDotNet('OnStreamDisconnected');
            scheduleReconnect();
        }
    }

    function handleVisibilityChange() {
        if (typeof document !== 'undefined' && document.visibilityState === 'hidden') {
            clearReconnectTimer();
            closeStream();
            return;
        }
        reconnectAttempt = 0;
        connectStream();
    }

    function getNetworkConnection() {
        if (typeof navigator === 'undefined') {
            return null;
        }
        return navigator.connection || navigator.mozConnection || navigator.webkitConnection || null;
    }

    function handleOnline() {
        reconnectAttempt = 0;
        invokeDotNet('OnBrowserOnlineChanged', true);
        connectStream();
    }

    function handleConnectionChange() {
        if (typeof navigator !== 'undefined' && navigator.onLine === false) {
            handleOffline();
            return;
        }
        reconnectAttempt = 0;
        if (!eventSource) {
            connectStream();
        }
    }

    function handleOffline() {
        wasDisconnected = true;
        clearReconnectTimer();
        closeStream();
        invokeDotNet('OnBrowserOnlineChanged', false);
    }

    globalScope.phewRealtime = {
        init(ref) {
            dotNetRef = ref || null;
            if (!initialized) {
                initialized = true;
                if (typeof document !== 'undefined') {
                    document.addEventListener('visibilitychange', handleVisibilityChange);
                }
                if (typeof window !== 'undefined') {
                    window.addEventListener('online', handleOnline);
                    window.addEventListener('offline', handleOffline);
                    window.addEventListener('pageshow', handleVisibilityChange);
                }
                const conn = getNetworkConnection();
                if (conn && typeof conn.addEventListener === 'function') {
                    conn.addEventListener('change', handleConnectionChange);
                }
            }
            if (typeof navigator !== 'undefined') {
                const online = navigator.onLine !== false;
                if (!online) {
                    wasDisconnected = true;
                }
                invokeDotNet('OnBrowserOnlineChanged', online);
            }
            connectStream();
        },
        getLastSyncedAt() {
            try {
                if (typeof window !== 'undefined' && window.localStorage) {
                    const raw = window.localStorage.getItem(LAST_SYNCED_STORAGE_KEY);
                    return raw && typeof raw === 'string' ? raw : null;
                }
            } catch (_) {
                // Ignore storage errors
            }
            return null;
        },
        setLastSyncedAt(isoString) {
            if (!isoString || typeof isoString !== 'string') {
                return;
            }
            try {
                if (typeof window !== 'undefined' && window.localStorage) {
                    const existing = window.localStorage.getItem(LAST_SYNCED_STORAGE_KEY);
                    if (!existing || Date.parse(isoString) >= Date.parse(existing)) {
                        window.localStorage.setItem(LAST_SYNCED_STORAGE_KEY, isoString);
                    }
                }
            } catch (_) {
                // Ignore storage errors
            }
        },
        dispose() {
            initialized = false;
            dotNetRef = null;
            clearReconnectTimer();
            closeStream();
            if (typeof document !== 'undefined') {
                document.removeEventListener('visibilitychange', handleVisibilityChange);
            }
            if (typeof window !== 'undefined') {
                window.removeEventListener('online', handleOnline);
                window.removeEventListener('offline', handleOffline);
                window.removeEventListener('pageshow', handleVisibilityChange);
            }
            const conn = getNetworkConnection();
            if (conn && typeof conn.removeEventListener === 'function') {
                conn.removeEventListener('change', handleConnectionChange);
            }
        }
    };
})(typeof globalThis !== 'undefined' ? globalThis : window);
