// Production PWA service worker registration, automatic update lifecycle, and diagnostics.
// Preserves IndexedDB and pending offline operations across updates; never requires reinstallation.
(function () {
    if (!('serviceWorker' in navigator)) {
        return;
    }

    let currentRegistration = null;
    let isReloadingForUpdate = false;
    const hadControllerAtBoot = Boolean(navigator.serviceWorker.controller);

    function triggerUpdateCheck() {
        if (!currentRegistration || typeof currentRegistration.update !== 'function') {
            return;
        }
        currentRegistration.update().catch(function () {
            // Offline or server unreachable; ignore until next resume/online
        });
    }

    navigator.serviceWorker.addEventListener('controllerchange', function () {
        if (!hadControllerAtBoot || isReloadingForUpdate) {
            return;
        }
        isReloadingForUpdate = true;
        window.location.reload();
    });

    document.addEventListener('visibilitychange', function () {
        if (document.visibilityState === 'visible') {
            triggerUpdateCheck();
        }
    });

    window.addEventListener('online', function () {
        triggerUpdateCheck();
    });

    window.addEventListener('load', function () {
        navigator.serviceWorker.register('/sw.js', { scope: '/', updateViaCache: 'none' })
            .then(function (reg) {
                currentRegistration = reg;
                triggerUpdateCheck();
            })
            .catch(function (err) {
                console.debug('Service worker registration failed:', err);
            });
    });

    window.phewPwa = {
        checkForUpdate: async function () {
            if (!currentRegistration) {
                currentRegistration = await navigator.serviceWorker.getRegistration('/');
            }
            if (currentRegistration && typeof currentRegistration.update === 'function') {
                await currentRegistration.update();
                return true;
            }
            return false;
        },

        getServiceWorkerStatus: async function () {
            const registrations = await navigator.serviceWorker.getRegistrations();
            const cacheNames = ('caches' in window) ? await caches.keys() : [];
            return {
                registrations: registrations.map(function (reg) {
                    return {
                        scope: reg.scope,
                        active: reg.active ? { scriptURL: reg.active.scriptURL, state: reg.active.state } : null,
                        waiting: reg.waiting ? { scriptURL: reg.waiting.scriptURL, state: reg.waiting.state } : null,
                        installing: reg.installing ? { scriptURL: reg.installing.scriptURL, state: reg.installing.state } : null
                    };
                }),
                cacheNames: cacheNames
            };
        },

        unregisterServiceWorkers: async function () {
            const registrations = await navigator.serviceWorker.getRegistrations();
            const results = await Promise.all(registrations.map(function (reg) {
                return reg.unregister();
            }));
            return results.every(Boolean);
        }
    };
})();
