(function (globalScope) {
    'use strict';

    const DEFAULT_OPTIONS = {
        minHorizontalPx: 60,
        horizontalToVerticalRatio: 1.5,
        edgeGuardPx: 24,
        clickSuppressMs: 400
    };

    const EXCLUDED_TARGET_SELECTOR = [
        'input',
        'textarea',
        'select',
        'option',
        '[contenteditable="true"]',
        '.calendar-day-add-btn',
        '.calendar-event-action-btn',
        '.calendar-event-edit-btn',
        '.calendar-event-delete-btn',
        '.calendar-week-nav-btn',
        '.calendar-today-week-btn',
        '.calendar-member-filter-bar',
        '[role="dialog"]',
        '#components-reconnect-modal'
    ].join(', ');

    function createSwipeController(customDeps) {
        const deps = Object.assign({
            windowObj: typeof window !== 'undefined' ? window : null,
            documentObj: typeof document !== 'undefined' ? document : null,
            nowFn: function () { return Date.now(); }
        }, customDeps || {});

        const win = deps.windowObj;
        const doc = deps.documentObj;
        const now = deps.nowFn;

        const attachments = new Map();
        let nextHandleId = 1;

        function getViewportWidth() {
            if (win && typeof win.innerWidth === 'number' && win.innerWidth > 0) {
                return win.innerWidth;
            }
            if (doc && doc.documentElement && typeof doc.documentElement.clientWidth === 'number') {
                return doc.documentElement.clientWidth;
            }
            return 0;
        }

        function isCircuitDisconnected() {
            if (!doc) {
                return false;
            }
            if (doc.documentElement && doc.documentElement.classList &&
                doc.documentElement.classList.contains('phew-circuit-disconnected')) {
                return true;
            }
            if (typeof doc.getElementById === 'function') {
                const modal = doc.getElementById('components-reconnect-modal');
                if (modal) {
                    const uiState = typeof modal.getAttribute === 'function'
                        ? modal.getAttribute('data-phew-reconnect-ui-state')
                        : null;
                    if (uiState && uiState !== 'connected') {
                        return true;
                    }
                    if (modal.classList && (
                        modal.classList.contains('components-reconnect-show') ||
                        modal.classList.contains('components-reconnect-failed') ||
                        modal.classList.contains('components-reconnect-rejected')
                    )) {
                        return true;
                    }
                }
            }
            return false;
        }

        function hasOpenBlockingDialog() {
            if (!doc || typeof doc.querySelectorAll !== 'function') {
                return false;
            }
            const dialogs = doc.querySelectorAll('[role="dialog"][aria-modal="true"]');
            for (let i = 0; i < dialogs.length; i++) {
                const el = dialogs[i];
                if (el.id === 'components-reconnect-modal') {
                    continue;
                }
                if (el.id === 'app-navigation-drawer') {
                    const isOpen = (el.classList && el.classList.contains('is-open')) ||
                        (typeof el.getAttribute === 'function' && el.getAttribute('aria-hidden') === 'false');
                    if (!isOpen) {
                        continue;
                    }
                }
                return true;
            }
            return false;
        }

        function isExcludedTarget(target) {
            if (!target) {
                return false;
            }
            if (typeof target.closest === 'function') {
                return Boolean(target.closest(EXCLUDED_TARGET_SELECTOR));
            }
            return false;
        }

        function findTouchById(touchList, id) {
            if (!touchList) {
                return null;
            }
            for (let i = 0; i < touchList.length; i++) {
                if (touchList[i].identifier === id) {
                    return touchList[i];
                }
            }
            return null;
        }

        function detach(handleId) {
            if (!handleId || !attachments.has(handleId)) {
                return false;
            }
            const entry = attachments.get(handleId);
            attachments.delete(handleId);

            if (entry.element && typeof entry.element.removeEventListener === 'function') {
                entry.element.removeEventListener('touchstart', entry.onTouchStart, { passive: true });
                entry.element.removeEventListener('touchmove', entry.onTouchMove, { passive: true });
                entry.element.removeEventListener('touchend', entry.onTouchEnd, { passive: true });
                entry.element.removeEventListener('touchcancel', entry.onTouchCancel, { passive: true });
                entry.element.removeEventListener('click', entry.onClickCapture, true);
            }
            entry.activeGesture = null;
            entry.disposed = true;
            return true;
        }

        function attach(element, dotNetRef, options, existingHandleId) {
            if (!element || !dotNetRef || typeof element.addEventListener !== 'function') {
                return null;
            }

            if (existingHandleId && attachments.has(existingHandleId)) {
                const existing = attachments.get(existingHandleId);
                if (existing.element === element && existing.dotNetRef === dotNetRef) {
                    return existingHandleId;
                }
                detach(existingHandleId);
            }

            // Prevent duplicate listeners on the exact same DOM element
            for (const [id, existing] of attachments.entries()) {
                if (existing.element === element) {
                    if (existing.dotNetRef === dotNetRef) {
                        return id;
                    }
                    detach(id);
                    break;
                }
            }

            const cfg = Object.assign({}, DEFAULT_OPTIONS, options || {});
            const handleId = String(nextHandleId++);

            const entry = {
                handleId: handleId,
                element: element,
                dotNetRef: dotNetRef,
                activeGesture: null,
                suppressClickUntil: 0,
                inFlight: false,
                disposed: false,
                onTouchStart: null,
                onTouchMove: null,
                onTouchEnd: null,
                onTouchCancel: null,
                onClickCapture: null
            };

            entry.onTouchStart = function (e) {
                // Responsive controls can opt into swiping only while visible.
                if (entry.disposed || entry.inFlight ||
                    (cfg.controlsSelector && !element.querySelector(cfg.controlsSelector)?.offsetWidth)) {
                    entry.activeGesture = null;
                    return;
                }
                if (!e || !e.touches || e.touches.length !== 1) {
                    entry.activeGesture = null;
                    return;
                }
                if (isCircuitDisconnected() || hasOpenBlockingDialog() || isExcludedTarget(e.target)) {
                    entry.activeGesture = null;
                    return;
                }

                const touch = e.touches[0];
                const viewportWidth = getViewportWidth();
                if (viewportWidth > 0 && cfg.edgeGuardPx > 0) {
                    if (touch.clientX < cfg.edgeGuardPx || touch.clientX > (viewportWidth - cfg.edgeGuardPx)) {
                        entry.activeGesture = null;
                        return;
                    }
                }

                entry.activeGesture = {
                    identifier: touch.identifier,
                    startX: touch.clientX,
                    startY: touch.clientY,
                    lastX: touch.clientX,
                    lastY: touch.clientY,
                    cancelled: false
                };
            };

            entry.onTouchMove = function (e) {
                if (!entry.activeGesture) {
                    return;
                }
                if (!e || !e.touches || e.touches.length !== 1) {
                    entry.activeGesture = null;
                    return;
                }
                const touch = findTouchById(e.touches, entry.activeGesture.identifier);
                if (!touch) {
                    entry.activeGesture = null;
                    return;
                }
                entry.activeGesture.lastX = touch.clientX;
                entry.activeGesture.lastY = touch.clientY;
            };

            entry.onTouchCancel = function () {
                entry.activeGesture = null;
            };

            entry.onTouchEnd = function (e) {
                const gesture = entry.activeGesture;
                entry.activeGesture = null;

                if (!gesture || gesture.cancelled || entry.disposed || entry.inFlight) {
                    return;
                }
                // If another finger is still touching, treat as multi-touch and do not navigate
                if (e && e.touches && e.touches.length > 0) {
                    return;
                }
                if (isCircuitDisconnected() || hasOpenBlockingDialog()) {
                    return;
                }

                const changedTouch = e && e.changedTouches
                    ? findTouchById(e.changedTouches, gesture.identifier)
                    : null;
                const endX = changedTouch ? changedTouch.clientX : gesture.lastX;
                const endY = changedTouch ? changedTouch.clientY : gesture.lastY;

                const dx = endX - gesture.startX;
                const dy = endY - gesture.startY;
                const absDx = Math.abs(dx);
                const absDy = Math.abs(dy);

                if (absDx < cfg.minHorizontalPx) {
                    return;
                }
                if (absDy > 0 && absDx < absDy * cfg.horizontalToVerticalRatio) {
                    return;
                }

                // Suppress the synthetic click event that mobile browsers may fire after a horizontal swipe
                entry.suppressClickUntil = now() + cfg.clickSuppressMs;

                // Swipe left (dx < 0) => next week (1); Swipe right (dx > 0) => previous week (-1)
                const direction = dx < 0 ? 1 : -1;
                entry.inFlight = true;

                try {
                    const result = entry.dotNetRef.invokeMethodAsync('OnSwipeWeekAsync', direction);
                    if (result && typeof result.then === 'function') {
                        result.then(
                            function () { entry.inFlight = false; },
                            function () { entry.inFlight = false; }
                        );
                    } else {
                        entry.inFlight = false;
                    }
                } catch (_) {
                    entry.inFlight = false;
                }
            };

            entry.onClickCapture = function (e) {
                if (entry.suppressClickUntil > 0 && now() <= entry.suppressClickUntil) {
                    entry.suppressClickUntil = 0;
                    if (e) {
                        if (typeof e.preventDefault === 'function') {
                            e.preventDefault();
                        }
                        if (typeof e.stopPropagation === 'function') {
                            e.stopPropagation();
                        }
                    }
                    return;
                }
                entry.suppressClickUntil = 0;
            };

            element.addEventListener('touchstart', entry.onTouchStart, { passive: true });
            element.addEventListener('touchmove', entry.onTouchMove, { passive: true });
            element.addEventListener('touchend', entry.onTouchEnd, { passive: true });
            element.addEventListener('touchcancel', entry.onTouchCancel, { passive: true });
            element.addEventListener('click', entry.onClickCapture, true);

            attachments.set(handleId, entry);
            return handleId;
        }

        function getActiveCount() {
            return attachments.size;
        }

        return {
            attach: attach,
            detach: detach,
            getActiveCount: getActiveCount,
            isCircuitDisconnected: isCircuitDisconnected
        };
    }

    if (typeof module !== 'undefined' && module.exports) {
        module.exports = {
            DEFAULT_OPTIONS: DEFAULT_OPTIONS,
            EXCLUDED_TARGET_SELECTOR: EXCLUDED_TARGET_SELECTOR,
            createSwipeController: createSwipeController
        };
    }

    if (globalScope && typeof globalScope.document !== 'undefined') {
        globalScope.phewSwipe = createSwipeController();
    }
})(typeof window !== 'undefined' ? window : globalThis);
