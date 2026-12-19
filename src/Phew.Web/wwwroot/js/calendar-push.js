(function (globalScope) {
    const boundButtons = new WeakMap();
    const PUSH_ENABLED_STORAGE_KEY = 'phew.push.enabled';
    let activeReconcilePromise = null;

    function readPushEnabledPreference() {
        try {
            if (!globalScope || !globalScope.localStorage) {
                return null;
            }
            const value = globalScope.localStorage.getItem(PUSH_ENABLED_STORAGE_KEY);
            if (value === 'true' || value === 'false') {
                return value;
            }
            return null;
        } catch {
            return null;
        }
    }

    function setEnabledPreference(enabled) {
        const value = enabled ? 'true' : 'false';
        try {
            if (globalScope && globalScope.localStorage) {
                globalScope.localStorage.setItem(PUSH_ENABLED_STORAGE_KEY, value);
            }
        } catch {
            // Ignore storage errors (e.g. private browsing restrictions)
        }
        return value;
    }

    function urlBase64ToUint8Array(base64String) {
        const padding = '='.repeat((4 - (base64String.length % 4)) % 4);
        const base64 = (base64String + padding)
            .replace(/-/g, '+')
            .replace(/_/g, '/');

        const rawData = window.atob(base64);
        const outputArray = new Uint8Array(rawData.length);
        for (let i = 0; i < rawData.length; ++i) {
            outputArray[i] = rawData.charCodeAt(i);
        }
        return outputArray;
    }

    function arrayBufferToBase64Url(buffer) {
        if (!buffer) return '';
        const bytes = new Uint8Array(buffer);
        let binary = '';
        for (let i = 0; i < bytes.byteLength; i++) {
            binary += String.fromCharCode(bytes[i]);
        }
        return window.btoa(binary)
            .replace(/\+/g, '-')
            .replace(/\//g, '_')
            .replace(/=+$/, '');
    }

    function isIosDevice() {
        const ua = navigator.userAgent || '';
        const isClassicIos = /iPad|iPhone|iPod/.test(ua);
        const isIpadOs = navigator.platform === 'MacIntel' && navigator.maxTouchPoints > 1;
        return isClassicIos || isIpadOs;
    }

    function isStandalonePwa() {
        return (window.matchMedia && window.matchMedia('(display-mode: standalone)').matches) ||
            window.navigator.standalone === true;
    }

    function detectDeviceLabel() {
        const ua = navigator.userAgent || '';
        if (/iPhone/.test(ua)) return 'iPhone';
        if (/iPad/.test(ua) || (navigator.platform === 'MacIntel' && navigator.maxTouchPoints > 1)) return 'iPad';
        if (/Android/.test(ua)) return 'Android';
        if (/Windows/.test(ua)) return 'Windows';
        if (/Macintosh/.test(ua)) return 'Mac';
        return 'Webbläsare';
    }

    async function getEnvironmentState(forReminder = false) {
        const isSupported = 'serviceWorker' in navigator &&
            'PushManager' in globalScope &&
            'Notification' in globalScope;
        const isIos = isIosDevice();
        const isStandalone = isStandalonePwa();
        const permission = typeof Notification !== 'undefined' ? Notification.permission : 'unsupported';
        const preference = readPushEnabledPreference();

        let endpoint = null;
        let auth = null;
        if (isSupported) {
            try {
                const reg = await navigator.serviceWorker.getRegistration('/') || (!forReminder && await navigator.serviceWorker.ready);
                if (reg && reg.pushManager) {
                    const sub = await reg.pushManager.getSubscription();
                    if (sub) {
                        endpoint = sub.endpoint;
                        if (forReminder) auth = arrayBufferToBase64Url(sub.getKey("auth"));
                    }
                }
            } catch {
                // Ignore if service worker is not ready yet
            }
        }

        return {
            isSupported: isSupported,
            isIos: isIos,
            isStandalone: isStandalone,
            permission: permission,
            endpoint: endpoint,
            ...(forReminder ? { auth } : {}),
            preference: preference
        };
    }

    async function reconcileSubscriptionInternal() {
        const preference = readPushEnabledPreference();
        if (preference !== 'true') {
            return {
                status: 'skipped',
                reason: preference === 'false' ? 'opted_out' : 'not_enabled'
            };
        }

        const isSupported = typeof navigator !== 'undefined' &&
            'serviceWorker' in navigator &&
            'PushManager' in globalScope &&
            'Notification' in globalScope;
        if (!isSupported) {
            return { status: 'skipped', reason: 'unsupported' };
        }

        if (Notification.permission !== 'granted') {
            return { status: 'skipped', reason: 'permission_' + Notification.permission };
        }

        if (typeof navigator.onLine === 'boolean' && !navigator.onLine) {
            return { status: 'transient_error', reason: 'offline' };
        }

        try {
            const registration = await navigator.serviceWorker.ready;
            if (!registration || !registration.pushManager) {
                return { status: 'missing_subscription' };
            }

            const subscription = await registration.pushManager.getSubscription();
            if (!subscription || !subscription.endpoint) {
                return { status: 'missing_subscription' };
            }

            const statusUrl = '/api/v1/push/status?endpoint=' + encodeURIComponent(subscription.endpoint);
            const statusResp = await globalScope.fetch(statusUrl, {
                method: 'GET',
                cache: 'no-store'
            });

            if (!statusResp.ok) {
                return { status: 'transient_error', httpStatus: statusResp.status };
            }

            const statusJson = await statusResp.json();
            if (statusJson && statusJson.isSubscribed === true) {
                return { status: 'active', endpoint: subscription.endpoint };
            }

            const p256dh = arrayBufferToBase64Url(subscription.getKey('p256dh'));
            const auth = arrayBufferToBase64Url(subscription.getKey('auth'));
            if (!p256dh || !auth) {
                return { status: 'invalid_subscription' };
            }

            const subscribeResp = await globalScope.fetch('/api/v1/push/subscribe', {
                method: 'POST',
                headers: {
                    'Content-Type': 'application/json'
                },
                body: JSON.stringify({
                    endpoint: subscription.endpoint,
                    p256dh: p256dh,
                    auth: auth,
                    deviceLabel: detectDeviceLabel()
                })
            });

            if (!subscribeResp.ok) {
                return { status: 'transient_error', httpStatus: subscribeResp.status };
            }

            const subscribeJson = await subscribeResp.json();
            if (subscribeJson && subscribeJson.success === false) {
                return {
                    status: 'error',
                    message: subscribeJson.error || subscribeJson.errorMessage || 'subscribe_failed'
                };
            }

            return { status: 'reconciled', endpoint: subscription.endpoint };
        } catch {
            return { status: 'transient_error' };
        }
    }

    function reconcileSubscription() {
        if (activeReconcilePromise) {
            return activeReconcilePromise;
        }
        activeReconcilePromise = reconcileSubscriptionInternal().finally(function () {
            activeReconcilePromise = null;
        });
        return activeReconcilePromise;
    }

    function bindEnableButton(buttonEl, dotNetRef, vapidPublicKey) {
        if (!buttonEl || !dotNetRef || !vapidPublicKey) {
            return;
        }

        unbindEnableButton(buttonEl);

        const handler = async function () {
            // IMPORTANT (iOS Safari requirement):
            // Notification.requestPermission() MUST be invoked directly inside the user click gesture
            // without any preceding async/SignalR roundtrip.
            let permissionPromise;
            try {
                if (typeof Notification === 'undefined') {
                    await dotNetRef.invokeMethodAsync('OnPushSubscribeErrorFromJs', 'Web Push stöds inte i den här webbläsaren.');
                    return;
                }
                permissionPromise = Notification.requestPermission();
            } catch (err) {
                await dotNetRef.invokeMethodAsync('OnPushSubscribeErrorFromJs', 'Kunde inte begära notisbehörighet.');
                return;
            }

            try {
                const permission = await permissionPromise;
                if (permission !== 'granted') {
                    await dotNetRef.invokeMethodAsync('OnPushPermissionDeniedFromJs', permission);
                    return;
                }

                const registration = await navigator.serviceWorker.ready;
                let subscription = await registration.pushManager.getSubscription();
                if (!subscription) {
                    subscription = await registration.pushManager.subscribe({
                        userVisibleOnly: true,
                        applicationServerKey: urlBase64ToUint8Array(vapidPublicKey)
                    });
                }

                const p256dh = arrayBufferToBase64Url(subscription.getKey('p256dh'));
                const auth = arrayBufferToBase64Url(subscription.getKey('auth'));

                await dotNetRef.invokeMethodAsync('OnPushSubscribedFromJs', {
                    endpoint: subscription.endpoint,
                    p256dh: p256dh,
                    auth: auth,
                    deviceLabel: detectDeviceLabel()
                });
            } catch (err) {
                const message = err && err.message ? err.message : 'Okänt fel vid aktivering av pushnotiser.';
                try {
                    await dotNetRef.invokeMethodAsync('OnPushSubscribeErrorFromJs', message);
                } catch {
                    // Circuit may be disposed
                }
            }
        };

        buttonEl.addEventListener('click', handler);
        boundButtons.set(buttonEl, handler);
    }

    function unbindEnableButton(buttonEl) {
        if (!buttonEl) return;
        const existing = boundButtons.get(buttonEl);
        if (existing) {
            buttonEl.removeEventListener('click', existing);
            boundButtons.delete(buttonEl);
        }
    }

    async function unsubscribeCurrentDevice() {
        if (!('serviceWorker' in navigator)) {
            return null;
        }

        const registration = await navigator.serviceWorker.getRegistration('/') || await navigator.serviceWorker.ready;
        if (!registration || !registration.pushManager) {
            return null;
        }

        const subscription = await registration.pushManager.getSubscription();
        if (!subscription) {
            return null;
        }

        const endpoint = subscription.endpoint;
        await subscription.unsubscribe();
        return endpoint;
    }

    const api = {
        getEnvironmentState: getEnvironmentState,
        getPreference: readPushEnabledPreference,
        setEnabledPreference: setEnabledPreference,
        reconcileSubscription: reconcileSubscription,
        bindEnableButton: bindEnableButton,
        unbindEnableButton: unbindEnableButton,
        unsubscribeCurrentDevice: unsubscribeCurrentDevice
    };

    globalScope.phewPush = api;

    if (typeof globalScope.addEventListener === 'function' && !globalScope.__phewDisableAutoPushReconcile) {
        globalScope.addEventListener('online', function () {
            reconcileSubscription();
        });

        if (typeof document !== 'undefined' && document.readyState === 'loading') {
            globalScope.addEventListener('load', function () {
                reconcileSubscription();
            });
        } else {
            queueMicrotask(function () {
                reconcileSubscription();
            });
        }
    }

    if (typeof module !== 'undefined' && module.exports) {
        module.exports = api;
    }
})(typeof window !== 'undefined' ? window : globalThis);
