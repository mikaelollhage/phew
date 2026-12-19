// Screen Wake Lock API & File Download helper for PHEW!
window.phew = {
    wakeLockSentinel: null,

    requestWakeLock: async function () {
        try {
            if ('wakeLock' in navigator) {
                this.wakeLockSentinel = await navigator.wakeLock.request('screen');
                return true;
            }
        } catch (err) {
            console.debug('Screen Wake Lock kunde inte aktiveras:', err);
        }
        return false;
    },

    releaseWakeLock: async function () {
        try {
            if (this.wakeLockSentinel) {
                await this.wakeLockSentinel.release();
                this.wakeLockSentinel = null;
            }
        } catch (err) {
            console.debug('Screen Wake Lock kunde inte frigöras:', err);
        }
    },

    downloadFileFromBytes: function (fileName, contentType, base64Data) {
        const link = document.createElement('a');
        link.download = fileName;
        link.href = 'data:' + contentType + ';base64,' + base64Data;
        document.body.appendChild(link);
        link.click();
        document.body.removeChild(link);
    },

    copyToClipboard: async function (text, elementIdToSelectOnFailure) {
        let copied = false;

        // 1. Try navigator.clipboard (available on HTTPS or localhost)
        if (navigator.clipboard && typeof navigator.clipboard.writeText === 'function') {
            try {
                await navigator.clipboard.writeText(text);
                copied = true;
            } catch (err) {
                console.debug('navigator.clipboard.writeText misslyckades:', err);
            }
        }

        // 2. Fallback for HTTP (non-secure context) or if writeText was rejected
        if (!copied) {
            try {
                const textArea = document.createElement('textarea');
                textArea.value = text;
                textArea.style.position = 'fixed';
                textArea.style.top = '0';
                textArea.style.left = '-9999px';
                textArea.style.opacity = '0';
                textArea.setAttribute('readonly', '');
                document.body.appendChild(textArea);

                textArea.focus();
                textArea.select();
                textArea.setSelectionRange(0, text.length);

                copied = document.execCommand('copy');
                document.body.removeChild(textArea);
            } catch (fallbackErr) {
                console.debug('document.execCommand fallback misslyckades:', fallbackErr);
                copied = false;
            }
        }

        // 3. If automatic copying failed, select the element text so the user can copy manually with Ctrl+C
        if (!copied && elementIdToSelectOnFailure) {
            try {
                const el = document.getElementById(elementIdToSelectOnFailure);
                if (el) {
                    const range = document.createRange();
                    range.selectNodeContents(el);
                    const selection = window.getSelection();
                    if (selection) {
                        selection.removeAllRanges();
                        selection.addRange(range);
                    }
                }
            } catch (selectErr) {
                console.debug('Kunde inte markera koden manuellt:', selectErr);
            }
        }

        return copied;
    },

    trackCalendarViewport: function (enabled) {
        this._trackModalViewport('_calendarViewportEvents', enabled, '.calendar-form-backdrop', '.calendar-form-body');
    },

    trackExpenseViewport: function (enabled) {
        this._trackModalViewport('_expenseViewportEvents', enabled, '.finance-modal-backdrop', '.finance-form-body');
    },

    _trackModalViewport: function (stateKey, enabled, backdropSelector, bodySelector) {
        this[stateKey]?.abort();
        const viewport = window.visualViewport;
        const backdrop = document.querySelector(backdropSelector);
        if (!enabled || !viewport || !backdrop) return;

        const body = backdrop.querySelector(bodySelector);
        if (!body) return;

        const events = this[stateKey] = new AbortController();
        const update = () => {
            // Mobile keyboards can shrink and pan the visual viewport independently.
            backdrop.style.top = viewport.scale === 1 ? viewport.offsetTop + 'px' : '';
            backdrop.style.height = viewport.scale === 1 ? viewport.height + 'px' : '';
            const field = document.activeElement;
            if (viewport.scale !== 1 || !body.contains(field)) return;
            const bounds = body.getBoundingClientRect();
            const rect = field.getBoundingClientRect();
            if (rect.top < bounds.top) body.scrollTop += rect.top - bounds.top;
            else if (rect.bottom > bounds.bottom) body.scrollTop += rect.bottom - bounds.bottom;
        };
        viewport.addEventListener('resize', update, { signal: events.signal });
        viewport.addEventListener('scroll', update, { signal: events.signal });
        update();
    },

    trackImportViewport: function (enabled) {
        this._importViewportEvents?.abort();
        const viewport = window.visualViewport;
        const page = document.querySelector('.recipe-import');
        if (!enabled || !viewport || !page) return;

        const events = this._importViewportEvents = new AbortController();
        const update = () => {
            const inset = viewport.scale === 1
                ? Math.max(0, window.innerHeight - viewport.height - viewport.offsetTop) : 0;
            page.style.setProperty('--import-keyboard', inset + 'px');
            const bar = page.querySelector('.recipe-edit-bottom-actions');
            const field = document.activeElement;
            if (!bar || !bar.offsetHeight || !page.contains(field) || bar.contains(field)) return;
            if (!field.matches('input, textarea, fluent-text-field, fluent-number-field, fluent-text-area')) return;
            const bottom = bar.getBoundingClientRect().top - 8;
            const rect = field.getBoundingClientRect();
            if (rect.bottom > bottom && rect.height < bottom - viewport.offsetTop) {
                window.scrollBy(0, rect.bottom - bottom);
            }
        };
        viewport.addEventListener('resize', update, { signal: events.signal });
        viewport.addEventListener('scroll', update, { signal: events.signal });
        page.addEventListener('focusin', update, { signal: events.signal });
        update();
    },

    focusElement: function (elementId, fallbackElementId) {
        try {
            let el = elementId ? document.getElementById(elementId) : null;
            if ((!el || el.disabled || typeof el.focus !== 'function') && fallbackElementId) {
                el = document.getElementById(fallbackElementId);
            }
            if (el && !el.disabled && typeof el.focus === 'function') {
                el.focus();
                if (typeof el.scrollIntoView === 'function') {
                    el.scrollIntoView({ behavior: 'smooth', block: 'nearest' });
                }
            }
        } catch (err) {
            console.debug('focusElement misslyckades:', err);
        }
    },

    moveListboxFocus: function (listboxId, key) {
        try {
            const listbox = listboxId ? document.getElementById(listboxId) : null;
            if (!listbox) return;
            const options = Array.from(listbox.querySelectorAll('[role="option"]:not([disabled])'));
            if (options.length === 0) return;

            const currentIndex = options.indexOf(document.activeElement);
            let nextIndex = 0;
            if (key === 'ArrowDown') {
                nextIndex = currentIndex >= 0 ? (currentIndex + 1) % options.length : 0;
            } else if (key === 'ArrowUp') {
                nextIndex = currentIndex > 0 ? currentIndex - 1 : options.length - 1;
            } else if (key === 'Home') {
                nextIndex = 0;
            } else if (key === 'End') {
                nextIndex = options.length - 1;
            }

            options[nextIndex].focus();
        } catch (err) {
            console.debug('moveListboxFocus misslyckades:', err);
        }
    },

    scrollModalFieldIntoView: function (containerId, fieldId, errorId) {
        try {
            const container = containerId ? document.getElementById(containerId) : null;
            const fieldEl = fieldId ? document.getElementById(fieldId) : null;
            const errorEl = errorId ? document.getElementById(errorId) : null;
            const targetTopEl = fieldEl || errorEl;
            const targetBottomEl = errorEl || fieldEl;

            if (!container || !targetTopEl || !targetBottomEl ||
                typeof container.getBoundingClientRect !== 'function' ||
                typeof targetTopEl.getBoundingClientRect !== 'function' ||
                typeof targetBottomEl.getBoundingClientRect !== 'function') {
                return false;
            }

            const containerRect = container.getBoundingClientRect();
            const topRect = targetTopEl.getBoundingClientRect();
            const bottomRect = targetBottomEl.getBoundingClientRect();
            const margin = 16;

            let delta = 0;
            if (topRect.top - margin < containerRect.top) {
                delta = topRect.top - margin - containerRect.top;
            } else if (bottomRect.bottom + margin > containerRect.bottom) {
                delta = bottomRect.bottom + margin - containerRect.bottom;
                const projectedTop = topRect.top - delta;
                if (projectedTop - margin < containerRect.top) {
                    delta = topRect.top - margin - containerRect.top;
                }
            }

            if (Math.abs(delta) >= 1) {
                const maxScrollTop = Math.max(0, (container.scrollHeight || 0) - (container.clientHeight || 0));
                const nextScrollTop = Math.max(0, Math.min(maxScrollTop, (container.scrollTop || 0) + delta));
                const prefersReducedMotion = typeof window !== 'undefined' &&
                    typeof window.matchMedia === 'function' &&
                    window.matchMedia('(prefers-reduced-motion: reduce)').matches;

                if (typeof container.scrollTo === 'function') {
                    container.scrollTo({
                        top: nextScrollTop,
                        behavior: prefersReducedMotion ? 'auto' : 'smooth'
                    });
                } else {
                    container.scrollTop = nextScrollTop;
                }
            }

            return true;
        } catch (err) {
            console.debug('scrollModalFieldIntoView misslyckades:', err);
            return false;
        }
    },

    clearReconnectDirty: function () {
        try {
            if (typeof document !== 'undefined' && typeof document.dispatchEvent === 'function' && typeof Event === 'function') {
                document.dispatchEvent(new Event('phew:clear-dirty'));
            }
        } catch (err) {
            console.debug('clearReconnectDirty misslyckades:', err);
        }
    },

    readClipboardContent: async function () {
        try {
            if (navigator.clipboard && typeof navigator.clipboard.read === 'function') {
                const items = await navigator.clipboard.read();
                for (const item of items) {
                    if (item.types.includes('text/html')) {
                        const blob = await item.getType('text/html');
                        return await blob.text();
                    }
                }
                for (const item of items) {
                    if (item.types.includes('text/plain')) {
                        const blob = await item.getType('text/plain');
                        return await blob.text();
                    }
                }
            } else if (navigator.clipboard && typeof navigator.clipboard.readText === 'function') {
                return await navigator.clipboard.readText();
            }
        } catch (err) {
            console.debug('readClipboardContent misslyckades:', err);
        }
        return null;
    },

    getClientLocalDate: function () {
        try {
            const now = new Date();
            const year = now.getFullYear();
            const month = String(now.getMonth() + 1).padStart(2, '0');
            const day = String(now.getDate()).padStart(2, '0');
            return `${year}-${month}-${day}`;
        } catch (err) {
            return null;
        }
    },

    _themeStorageKey: 'phew.theme',
    _themeListenerRefs: new Set(),
    _themeMediaQuery: null,
    _themeMediaHandler: null,
    _themeStorageHandler: null,

    _normalizeThemePreference: function (raw) {
        if (typeof raw !== 'string') {
            return 'system';
        }
        const trimmed = raw.trim().toLowerCase();
        return (trimmed === 'light' || trimmed === 'dark' || trimmed === 'system')
            ? trimmed
            : 'system';
    },

    _getStoredThemePreference: function () {
        try {
            if (window.localStorage) {
                const raw = window.localStorage.getItem(this._themeStorageKey);
                if (raw !== null) {
                    return this._normalizeThemePreference(raw);
                }
            }
        } catch (err) {
            console.debug('Kunde inte läsa temaval från localStorage:', err);
        }
        const attr = document.documentElement.getAttribute('data-theme-preference');
        return attr ? this._normalizeThemePreference(attr) : 'system';
    },

    _resolveTheme: function (preference) {
        const pref = this._normalizeThemePreference(preference);
        if (pref === 'light') {
            return 'light';
        }
        if (pref === 'dark') {
            return 'dark';
        }
        try {
            if (window.matchMedia) {
                return window.matchMedia('(prefers-color-scheme: dark)').matches ? 'dark' : 'light';
            }
        } catch (_) {}
        return 'dark';
    },

    _applyThemeToDom: function (preference) {
        const pref = this._normalizeThemePreference(preference);
        const resolved = this._resolveTheme(pref);
        const root = document.documentElement;
        root.setAttribute('data-theme', resolved);
        root.setAttribute('data-theme-preference', pref);
        root.style.colorScheme = resolved;

        const meta = document.querySelector('meta[name="theme-color"]');
        if (meta) {
            meta.setAttribute('content', resolved === 'light' ? '#FFFFFF' : '#000000');
        }

        return {
            preference: pref,
            resolved: resolved
        };
    },

    _notifyThemeListeners: function (state) {
        if (!this._themeListenerRefs || this._themeListenerRefs.size === 0) {
            return;
        }
        const deadRefs = [];
        this._themeListenerRefs.forEach(ref => {
            try {
                ref.invokeMethodAsync('OnClientThemeChangedAsync', state.preference, state.resolved);
            } catch (_) {
                deadRefs.push(ref);
            }
        });
        deadRefs.forEach(ref => this._themeListenerRefs.delete(ref));
    },

    _ensureThemeSystemListeners: function () {
        if (!this._themeMediaHandler && window.matchMedia) {
            try {
                const mql = window.matchMedia('(prefers-color-scheme: dark)');
                this._themeMediaQuery = mql;
                this._themeMediaHandler = () => {
                    const currentPref = this._getStoredThemePreference();
                    if (currentPref === 'system') {
                        const state = this._applyThemeToDom('system');
                        this._notifyThemeListeners(state);
                    }
                };
                if (typeof mql.addEventListener === 'function') {
                    mql.addEventListener('change', this._themeMediaHandler);
                } else if (typeof mql.addListener === 'function') {
                    mql.addListener(this._themeMediaHandler);
                }
            } catch (err) {
                console.debug('Kunde inte registrera matchMedia-lyssnare för tema:', err);
            }
        }

        if (!this._themeStorageHandler) {
            this._themeStorageHandler = (event) => {
                if (!event || (event.key !== null && event.key !== this._themeStorageKey)) {
                    return;
                }
                const pref = this._getStoredThemePreference();
                const state = this._applyThemeToDom(pref);
                this._notifyThemeListeners(state);
            };
            window.addEventListener('storage', this._themeStorageHandler);
        }
    },

    getThemeState: function () {
        const pref = this._getStoredThemePreference();
        return this._applyThemeToDom(pref);
    },

    setThemePreference: function (preference) {
        const pref = this._normalizeThemePreference(preference);
        try {
            if (window.localStorage) {
                window.localStorage.setItem(this._themeStorageKey, pref);
            }
        } catch (err) {
            console.debug('Kunde inte spara temaval i localStorage:', err);
        }
        const state = this._applyThemeToDom(pref);
        this._notifyThemeListeners(state);
        return state;
    },

    registerThemeListener: function (dotNetRef) {
        this._ensureThemeSystemListeners();
        if (dotNetRef) {
            this._themeListenerRefs.add(dotNetRef);
        }
        return this.getThemeState();
    },

    unregisterThemeListener: function (dotNetRef) {
        if (dotNetRef && this._themeListenerRefs) {
            this._themeListenerRefs.delete(dotNetRef);
        }
    },

    syncOfflineShoppingSnapshot: function () {
        if (window.phewOfflineShopping && typeof window.phewOfflineShopping.syncAndRefreshSnapshot === 'function') {
            return window.phewOfflineShopping.syncAndRefreshSnapshot();
        }
        return new Promise(function (resolve) {
            var prev = window._onPhewOfflineShoppingReady;
            window._onPhewOfflineShoppingReady = function () {
                if (typeof prev === 'function') {
                    try { prev(); } catch (_) {}
                }
                if (window.phewOfflineShopping && typeof window.phewOfflineShopping.syncAndRefreshSnapshot === 'function') {
                    window.phewOfflineShopping.syncAndRefreshSnapshot().then(resolve, function () { resolve(null); });
                } else {
                    resolve(null);
                }
            };
        });
    },

    registerShoppingSyncListeners: function (dotNetRef) {
        try {
            this.unregisterShoppingSyncListeners();
            const notifyIfActive = () => {
                if (document.visibilityState === 'hidden') {
                    return;
                }
                try {
                    dotNetRef.invokeMethodAsync('OnClientResumedAsync');
                } catch (e) {
                    console.debug('OnClientResumedAsync kunde inte anropas:', e);
                }
            };

            const onReconnectStateChanged = (event) => {
                if (event && event.detail && event.detail.state === 'hide') {
                    notifyIfActive();
                }
            };

            this._shoppingVisibilityHandler = notifyIfActive;
            this._shoppingFocusHandler = notifyIfActive;
            this._shoppingOnlineHandler = notifyIfActive;
            this._shoppingReconnectHandler = onReconnectStateChanged;

            document.addEventListener('visibilitychange', this._shoppingVisibilityHandler);
            window.addEventListener('pageshow', this._shoppingFocusHandler);
            window.addEventListener('online', this._shoppingOnlineHandler);
            document.addEventListener('components-reconnect-state-changed', this._shoppingReconnectHandler);

            this._initShoppingTouchDrag(dotNetRef);
        } catch (err) {
            console.debug('registerShoppingSyncListeners misslyckades:', err);
        }
    },

    registerShoppingTouchDrag: function (dotNetRef) {
        try {
            this.unregisterShoppingSyncListeners();
            this._initShoppingTouchDrag(dotNetRef);
        } catch (err) {
            console.debug('registerShoppingTouchDrag misslyckades:', err);
        }
    },

    unregisterShoppingTouchDrag: function () {
        this.unregisterShoppingSyncListeners();
    },

    _initShoppingTouchDrag: function (dotNetRef) {
        const LONG_PRESS_MS = 350;
        const MOVE_THRESHOLD_PX = 9;

        // Touch State Machine: 'idle' | 'pendingLongPress' | 'dragging' | 'cancelled'
        let touchState = {
            mode: 'idle',
            timer: null,
            touchId: null,
            startX: 0,
            startY: 0,
            sourceRow: null,
            sourceItemId: 0,
            targetItemId: null,
            targetElement: null,
            handleElement: null
        };

        let isTouchActive = false;
        let suppressClickTarget = null;
        let suppressClickTimer = null;

        const clearPreviewClasses = () => {
            document.querySelectorAll('.shopping-unchecked-list .shopping-item-row').forEach(row => {
                row.classList.remove('is-dragging', 'drag-over', 'drag-over-above', 'drag-over-below');
            });
            document.body.classList.remove('shopping-touch-reordering');
        };

        const suppressNextClick = (element) => {
            if (suppressClickTimer) {
                clearTimeout(suppressClickTimer);
            }
            suppressClickTarget = element;
            suppressClickTimer = setTimeout(() => {
                suppressClickTarget = null;
                suppressClickTimer = null;
            }, 400);
        };

        const onTouchStart = (e) => {
            if (e.touches.length !== 1) {
                if (touchState.mode !== 'idle') {
                    cleanupTouchGesture(true);
                }
                return;
            }

            const touch = e.touches[0];
            const target = touch.target;

            // Only start touch drag from the dedicated drag handle
            const handle = target && target.closest ? target.closest('.shopping-drag-handle') : null;
            if (!handle) {
                return;
            }

            // The drag handle must belong to an unchecked row that is not in edit mode
            const row = handle.closest('.shopping-unchecked-list .shopping-item-row[data-item-id]');
            if (!row || row.classList.contains('is-editing')) {
                return;
            }

            const itemId = parseInt(row.getAttribute('data-item-id'), 10);
            if (!itemId) {
                return;
            }

            // Temporarily disable HTML5 draggable so mobile browsers never detach the button as a drag ghost
            handle.draggable = false;

            isTouchActive = true;
            if (touchState.timer) {
                clearTimeout(touchState.timer);
            }
            clearPreviewClasses();

            touchState = {
                mode: 'pendingLongPress',
                timer: null,
                touchId: touch.identifier,
                startX: touch.clientX,
                startY: touch.clientY,
                sourceRow: row,
                sourceItemId: itemId,
                targetItemId: null,
                targetElement: target,
                handleElement: handle
            };

            // Start long-press timer (350 ms). If finger remains still, row enters 'dragging' state.
            touchState.timer = setTimeout(() => {
                if (touchState.mode !== 'pendingLongPress') {
                    return;
                }

                // Long-press activated! Transition to 'dragging' state
                touchState.mode = 'dragging';
                touchState.timer = null;
                if (touchState.handleElement && touchState.handleElement === document.activeElement && typeof touchState.handleElement.blur === 'function') {
                    touchState.handleElement.blur();
                }
                touchState.sourceRow.classList.add('is-dragging');
                document.body.classList.add('shopping-touch-reordering');

                try {
                    if (navigator.vibrate) {
                        navigator.vibrate(25);
                    }
                } catch (_) {}

                try {
                    dotNetRef.invokeMethodAsync('OnTouchDragStartAsync', touchState.sourceItemId);
                } catch (_) {}
            }, LONG_PRESS_MS);
        };

        const onTouchMove = (e) => {
            if (touchState.mode === 'idle') {
                return;
            }

            const touch = Array.from(e.touches).find(t => t.identifier === touchState.touchId);
            if (!touch) {
                return;
            }

            if (touchState.mode === 'pendingLongPress') {
                const deltaX = Math.abs(touch.clientX - touchState.startX);
                const deltaY = Math.abs(touch.clientY - touchState.startY);
                const distance = Math.hypot(deltaX, deltaY);

                if (distance > MOVE_THRESHOLD_PX) {
                    // Finger moved > 9px before 350 ms: user is swiping vertically across the handle!
                    if (touchState.timer) {
                        clearTimeout(touchState.timer);
                        touchState.timer = null;
                    }
                    touchState.mode = 'cancelled';
                    suppressNextClick(touchState.handleElement);
                    // Do NOT call e.preventDefault(); let browser scroll smoothly
                }
                return;
            }

            if (touchState.mode === 'dragging') {
                // Drag is active! Prevent browser scroll
                if (e.cancelable) {
                    e.preventDefault();
                }

                // Smooth auto-scroll when dragging near top or bottom of mobile viewport
                const edgeThreshold = 65;
                if (touch.clientY < edgeThreshold) {
                    window.scrollBy(0, -10);
                } else if (touch.clientY > window.innerHeight - edgeThreshold) {
                    window.scrollBy(0, 10);
                }

                const elUnderTouch = document.elementFromPoint(touch.clientX, touch.clientY);
                const overRow = elUnderTouch && elUnderTouch.closest
                    ? elUnderTouch.closest('.shopping-unchecked-list .shopping-item-row[data-item-id]')
                    : null;

                document.querySelectorAll('.shopping-unchecked-list .shopping-item-row').forEach(r => {
                    r.classList.remove('drag-over', 'drag-over-above', 'drag-over-below');
                });

                if (overRow && overRow !== touchState.sourceRow) {
                    const overId = parseInt(overRow.getAttribute('data-item-id'), 10);
                    if (overId) {
                        touchState.targetItemId = overId;
                        const rows = Array.from(document.querySelectorAll('.shopping-unchecked-list .shopping-item-row[data-item-id]'));
                        const sourceIdx = rows.indexOf(touchState.sourceRow);
                        const targetIdx = rows.indexOf(overRow);
                        overRow.classList.add('drag-over');
                        if (sourceIdx > targetIdx) {
                            overRow.classList.add('drag-over-above');
                        } else {
                            overRow.classList.add('drag-over-below');
                        }
                    }
                } else if (overRow === touchState.sourceRow) {
                    touchState.targetItemId = touchState.sourceItemId;
                }
            }
        };

        const onTouchEnd = (e) => {
            isTouchActive = false;
            if (touchState.mode === 'idle') {
                return;
            }

            const state = touchState;

            if (state.timer) {
                clearTimeout(state.timer);
                state.timer = null;
            }

            if (state.handleElement) {
                state.handleElement.draggable = true;
            }

            clearPreviewClasses();

            if (state.mode === 'pendingLongPress') {
                // Short tap (< 350ms without movement):
                // Do NOT suppress click! Native click event fires and toggles Flytta upp / Flytta ned menu.
                touchState = { mode: 'idle', timer: null, touchId: null, startX: 0, startY: 0, sourceRow: null, sourceItemId: 0, targetItemId: null, targetElement: null, handleElement: null };
                return;
            }

            if (state.mode === 'cancelled') {
                // User was scrolling over handle: suppress accidental click on finger release
                suppressNextClick(state.handleElement);
                touchState = { mode: 'idle', timer: null, touchId: null, startX: 0, startY: 0, sourceRow: null, sourceItemId: 0, targetItemId: null, targetElement: null, handleElement: null };
                return;
            }

            if (state.mode === 'dragging') {
                // Completed drag: suppress trailing click event so menu is not opened upon release
                suppressNextClick(state.handleElement);
                touchState = { mode: 'idle', timer: null, touchId: null, startX: 0, startY: 0, sourceRow: null, sourceItemId: 0, targetItemId: null, targetElement: null, handleElement: null };

                try {
                    if (state.targetItemId && state.targetItemId !== state.sourceItemId) {
                        dotNetRef.invokeMethodAsync('OnTouchDropAsync', state.sourceItemId, state.targetItemId);
                    } else {
                        dotNetRef.invokeMethodAsync('OnTouchDragCancelAsync');
                    }
                } catch (_) {}
            }
        };

        const onTouchCancel = () => {
            isTouchActive = false;
            cleanupTouchGesture(true);
        };

        const cleanupTouchGesture = (notifyBlazorCancel) => {
            isTouchActive = false;
            const wasDragging = touchState.mode === 'dragging';
            if (touchState.timer) {
                clearTimeout(touchState.timer);
            }
            if (touchState.handleElement) {
                touchState.handleElement.draggable = true;
            }
            clearPreviewClasses();
            touchState = { mode: 'idle', timer: null, touchId: null, startX: 0, startY: 0, sourceRow: null, sourceItemId: 0, targetItemId: null, targetElement: null, handleElement: null };

            if (wasDragging && notifyBlazorCancel) {
                try {
                    dotNetRef.invokeMethodAsync('OnTouchDragCancelAsync');
                } catch (_) {}
            }
        };

        // Capturing click blocker: suppresses synthetic click after drag or scroll
        const onClickCapture = (e) => {
            if (suppressClickTarget) {
                const target = e.target;
                if (suppressClickTarget === target ||
                    (suppressClickTarget.contains && suppressClickTarget.contains(target)) ||
                    (target && target.closest && target.closest('.shopping-drag-handle') === suppressClickTarget)) {
                    e.stopPropagation();
                    e.preventDefault();
                    suppressClickTarget = null;
                    if (suppressClickTimer) {
                        clearTimeout(suppressClickTimer);
                        suppressClickTimer = null;
                    }
                }
            }
        };

        // On mouse drag: set drag image to the entire item row so the whole row follows the cursor
        // On touch: prevent mobile browser from detaching buttons as HTML5 drag ghosts
        const onDragStartCapture = (e) => {
            if (isTouchActive || touchState.mode !== 'idle') {
                e.preventDefault();
                return false;
            }

            // Real mouse drag from desktop:
            const handle = e.target && e.target.closest ? e.target.closest('.shopping-drag-handle') : null;
            if (handle) {
                if (handle === document.activeElement && typeof handle.blur === 'function') {
                    handle.blur();
                }
                const row = handle.closest('.shopping-item-row');
                if (row && e.dataTransfer) {
                    e.dataTransfer.effectAllowed = 'move';
                    try {
                        e.dataTransfer.setData('text/plain', row.getAttribute('data-item-id') || '');
                    } catch (_) {}

                    if (e.dataTransfer.setDragImage) {
                        const rect = row.getBoundingClientRect();
                        const handleRect = handle.getBoundingClientRect();
                        const offsetX = (handleRect.left + handleRect.width / 2) - rect.left;
                        const offsetY = (handleRect.top + handleRect.height / 2) - rect.top;
                        e.dataTransfer.setDragImage(row, offsetX, offsetY);
                    }
                }
            }
        };

        // Prevent long-press context menu on rows
        const onContextMenuCapture = (e) => {
            if (touchState.mode === 'dragging' || touchState.mode === 'pendingLongPress') {
                e.preventDefault();
                return false;
            }
        };

        const onMouseDownCapture = () => {
            isTouchActive = false;
        };

        const onKeyDownCapture = (e) => {
            if (this._isActiveReorderHandleKeyDown(e)) {
                e.preventDefault();
            }
        };

        this._shoppingTouchStart = onTouchStart;
        this._shoppingTouchMove = onTouchMove;
        this._shoppingTouchEnd = onTouchEnd;
        this._shoppingTouchCancel = onTouchCancel;
        this._shoppingClickCapture = onClickCapture;
        this._shoppingDragStartCapture = onDragStartCapture;
        this._shoppingContextMenuCapture = onContextMenuCapture;
        this._shoppingMouseDownCapture = onMouseDownCapture;
        this._shoppingKeyDownCapture = onKeyDownCapture;

        document.addEventListener('touchstart', this._shoppingTouchStart, { passive: true });
        document.addEventListener('touchmove', this._shoppingTouchMove, { passive: false });
        document.addEventListener('touchend', this._shoppingTouchEnd, { passive: false });
        document.addEventListener('touchcancel', this._shoppingTouchCancel, { passive: true });
        document.addEventListener('click', this._shoppingClickCapture, true);
        document.addEventListener('dragstart', this._shoppingDragStartCapture, true);
        document.addEventListener('contextmenu', this._shoppingContextMenuCapture, true);
        window.addEventListener('mousedown', this._shoppingMouseDownCapture, true);
        document.addEventListener('keydown', this._shoppingKeyDownCapture, false);
    },

    unregisterShoppingSyncListeners: function () {
        try {
            if (this._shoppingVisibilityHandler) {
                document.removeEventListener('visibilitychange', this._shoppingVisibilityHandler);
                this._shoppingVisibilityHandler = null;
            }
            if (this._shoppingFocusHandler) {
                window.removeEventListener('pageshow', this._shoppingFocusHandler);
                this._shoppingFocusHandler = null;
            }
            if (this._shoppingOnlineHandler) {
                window.removeEventListener('online', this._shoppingOnlineHandler);
                this._shoppingOnlineHandler = null;
            }
            if (this._shoppingReconnectHandler) {
                document.removeEventListener('components-reconnect-state-changed', this._shoppingReconnectHandler);
                this._shoppingReconnectHandler = null;
            }
            if (this._shoppingTouchStart) {
                document.removeEventListener('touchstart', this._shoppingTouchStart);
                this._shoppingTouchStart = null;
            }
            if (this._shoppingTouchMove) {
                document.removeEventListener('touchmove', this._shoppingTouchMove);
                this._shoppingTouchMove = null;
            }
            if (this._shoppingTouchEnd) {
                document.removeEventListener('touchend', this._shoppingTouchEnd);
                this._shoppingTouchEnd = null;
            }
            if (this._shoppingTouchCancel) {
                document.removeEventListener('touchcancel', this._shoppingTouchCancel);
                this._shoppingTouchCancel = null;
            }
            if (this._shoppingClickCapture) {
                document.removeEventListener('click', this._shoppingClickCapture, true);
                this._shoppingClickCapture = null;
            }
            if (this._shoppingDragStartCapture) {
                document.removeEventListener('dragstart', this._shoppingDragStartCapture, true);
                this._shoppingDragStartCapture = null;
            }
            if (this._shoppingContextMenuCapture) {
                document.removeEventListener('contextmenu', this._shoppingContextMenuCapture, true);
                this._shoppingContextMenuCapture = null;
            }
            if (this._shoppingMouseDownCapture) {
                window.removeEventListener('mousedown', this._shoppingMouseDownCapture, true);
                this._shoppingMouseDownCapture = null;
            }
            if (this._shoppingKeyDownCapture) {
                document.removeEventListener('keydown', this._shoppingKeyDownCapture, false);
                this._shoppingKeyDownCapture = null;
            }
        } catch (err) {
            console.debug('unregisterShoppingSyncListeners misslyckades:', err);
        }
    },

    registerWeeklyMenuTouchDrag: function (dotNetRef) {
        try {
            this.unregisterWeeklyMenuTouchDrag();
            this._initWeeklyMenuTouchDrag(dotNetRef);
        } catch (err) {
            console.debug('registerWeeklyMenuTouchDrag misslyckades:', err);
        }
    },

    unregisterWeeklyMenuTouchDrag: function () {
        try {
            if (this._weeklyTouchStart) {
                document.removeEventListener('touchstart', this._weeklyTouchStart);
                this._weeklyTouchStart = null;
            }
            if (this._weeklyTouchMove) {
                document.removeEventListener('touchmove', this._weeklyTouchMove);
                this._weeklyTouchMove = null;
            }
            if (this._weeklyTouchEnd) {
                document.removeEventListener('touchend', this._weeklyTouchEnd);
                this._weeklyTouchEnd = null;
            }
            if (this._weeklyTouchCancel) {
                document.removeEventListener('touchcancel', this._weeklyTouchCancel);
                this._weeklyTouchCancel = null;
            }
            if (this._weeklyClickCapture) {
                document.removeEventListener('click', this._weeklyClickCapture, true);
                this._weeklyClickCapture = null;
            }
            if (this._weeklyDragStartCapture) {
                document.removeEventListener('dragstart', this._weeklyDragStartCapture, true);
                this._weeklyDragStartCapture = null;
            }
            if (this._weeklyContextMenuCapture) {
                document.removeEventListener('contextmenu', this._weeklyContextMenuCapture, true);
                this._weeklyContextMenuCapture = null;
            }
            if (this._weeklyMouseDownCapture) {
                window.removeEventListener('mousedown', this._weeklyMouseDownCapture, true);
                this._weeklyMouseDownCapture = null;
            }
            if (this._weeklyKeyDownCapture) {
                document.removeEventListener('keydown', this._weeklyKeyDownCapture, false);
                this._weeklyKeyDownCapture = null;
            }
        } catch (err) {
            console.debug('unregisterWeeklyMenuTouchDrag misslyckades:', err);
        }
    },

    _initWeeklyMenuTouchDrag: function (dotNetRef) {
        const LONG_PRESS_MS = 350;
        const MOVE_THRESHOLD_PX = 9;

        let touchState = {
            mode: 'idle',
            timer: null,
            touchId: null,
            startX: 0,
            startY: 0,
            sourceCard: null,
            sourceDayIndex: -1,
            targetDayIndex: null,
            handleElement: null
        };

        let isTouchActive = false;
        let suppressClickTarget = null;
        let suppressClickTimer = null;

        const clearPreviewClasses = () => {
            document.querySelectorAll('.weekly-day-card').forEach(card => {
                card.classList.remove('is-dragging', 'drag-over');
            });
            document.body.classList.remove('weekly-touch-reordering');
        };

        const suppressNextClick = (element) => {
            if (suppressClickTimer) {
                clearTimeout(suppressClickTimer);
            }
            suppressClickTarget = element;
            suppressClickTimer = setTimeout(() => {
                suppressClickTarget = null;
                suppressClickTimer = null;
            }, 400);
        };

        const onTouchStart = (e) => {
            if (e.touches.length !== 1) {
                if (touchState.mode !== 'idle') {
                    cleanupTouchGesture(true);
                }
                return;
            }

            const touch = e.touches[0];
            const target = touch.target;

            const handle = target && target.closest ? target.closest('.weekly-drag-handle') : null;
            if (!handle) {
                return;
            }

            const card = handle.closest('.weekly-day-card[data-day-index]');
            if (!card) {
                return;
            }

            const dayIndexAttr = card.getAttribute('data-day-index');
            if (dayIndexAttr === null) {
                return;
            }
            const dayIndex = parseInt(dayIndexAttr, 10);
            if (isNaN(dayIndex)) {
                return;
            }

            // Temporarily disable HTML5 draggable so mobile browsers never detach the button as a drag ghost
            handle.draggable = false;
            isTouchActive = true;

            if (touchState.timer) {
                clearTimeout(touchState.timer);
            }
            clearPreviewClasses();

            touchState = {
                mode: 'pendingLongPress',
                timer: null,
                touchId: touch.identifier,
                startX: touch.clientX,
                startY: touch.clientY,
                sourceCard: card,
                sourceDayIndex: dayIndex,
                targetDayIndex: null,
                handleElement: handle
            };

            touchState.timer = setTimeout(() => {
                if (touchState.mode !== 'pendingLongPress') {
                    return;
                }

                touchState.mode = 'dragging';
                touchState.timer = null;
                if (touchState.handleElement && touchState.handleElement === document.activeElement && typeof touchState.handleElement.blur === 'function') {
                    touchState.handleElement.blur();
                }
                touchState.sourceCard.classList.add('is-dragging');
                document.body.classList.add('weekly-touch-reordering');

                try {
                    if (navigator.vibrate) {
                        navigator.vibrate(25);
                    }
                } catch (_) {}

                try {
                    dotNetRef.invokeMethodAsync('OnTouchDragStartDayAsync', touchState.sourceDayIndex);
                } catch (_) {}
            }, LONG_PRESS_MS);
        };

        const onTouchMove = (e) => {
            if (touchState.mode === 'idle') {
                return;
            }

            const touch = Array.from(e.touches).find(t => t.identifier === touchState.touchId);
            if (!touch) {
                return;
            }

            if (touchState.mode === 'pendingLongPress') {
                const deltaX = Math.abs(touch.clientX - touchState.startX);
                const deltaY = Math.abs(touch.clientY - touchState.startY);
                const distance = Math.hypot(deltaX, deltaY);

                if (distance > MOVE_THRESHOLD_PX) {
                    if (touchState.timer) {
                        clearTimeout(touchState.timer);
                        touchState.timer = null;
                    }
                    touchState.mode = 'cancelled';
                    suppressNextClick(touchState.handleElement);
                }
                return;
            }

            if (touchState.mode === 'dragging') {
                if (e.cancelable) {
                    e.preventDefault();
                }

                const edgeThreshold = 65;
                if (touch.clientY < edgeThreshold) {
                    window.scrollBy(0, -10);
                } else if (touch.clientY > window.innerHeight - edgeThreshold) {
                    window.scrollBy(0, 10);
                }

                const elUnderTouch = document.elementFromPoint(touch.clientX, touch.clientY);
                const overCard = elUnderTouch && elUnderTouch.closest
                    ? elUnderTouch.closest('.weekly-day-card[data-day-index]')
                    : null;

                document.querySelectorAll('.weekly-day-card').forEach(c => {
                    c.classList.remove('drag-over');
                });

                if (overCard && overCard !== touchState.sourceCard) {
                    const overDayIndexAttr = overCard.getAttribute('data-day-index');
                    if (overDayIndexAttr !== null) {
                        const overIndex = parseInt(overDayIndexAttr, 10);
                        if (!isNaN(overIndex)) {
                            touchState.targetDayIndex = overIndex;
                            overCard.classList.add('drag-over');
                        }
                    }
                } else if (overCard === touchState.sourceCard) {
                    touchState.targetDayIndex = touchState.sourceDayIndex;
                }
            }
        };

        const onTouchEnd = (e) => {
            isTouchActive = false;
            if (touchState.mode === 'idle') {
                return;
            }

            const state = touchState;

            if (state.timer) {
                clearTimeout(state.timer);
                state.timer = null;
            }

            if (state.handleElement) {
                state.handleElement.draggable = true;
            }

            clearPreviewClasses();

            if (state.mode === 'pendingLongPress') {
                // Short tap (< 350ms): allow native click to fire
                touchState = { mode: 'idle', timer: null, touchId: null, startX: 0, startY: 0, sourceCard: null, sourceDayIndex: -1, targetDayIndex: null, handleElement: null };
                return;
            }

            if (state.mode === 'cancelled') {
                suppressNextClick(state.handleElement);
                touchState = { mode: 'idle', timer: null, touchId: null, startX: 0, startY: 0, sourceCard: null, sourceDayIndex: -1, targetDayIndex: null, handleElement: null };
                return;
            }

            if (state.mode === 'dragging') {
                suppressNextClick(state.handleElement);
                touchState = { mode: 'idle', timer: null, touchId: null, startX: 0, startY: 0, sourceCard: null, sourceDayIndex: -1, targetDayIndex: null, handleElement: null };

                try {
                    if (state.targetDayIndex !== null && state.targetDayIndex !== state.sourceDayIndex) {
                        dotNetRef.invokeMethodAsync('OnTouchDropDayAsync', state.sourceDayIndex, state.targetDayIndex);
                    } else {
                        dotNetRef.invokeMethodAsync('OnTouchDragCancelDayAsync');
                    }
                } catch (_) {}
            }
        };

        const onTouchCancel = () => {
            isTouchActive = false;
            cleanupTouchGesture(true);
        };

        const cleanupTouchGesture = (notifyBlazorCancel) => {
            isTouchActive = false;
            const wasDragging = touchState.mode === 'dragging';
            if (touchState.timer) {
                clearTimeout(touchState.timer);
            }
            if (touchState.handleElement) {
                touchState.handleElement.draggable = true;
            }
            clearPreviewClasses();
            touchState = { mode: 'idle', timer: null, touchId: null, startX: 0, startY: 0, sourceCard: null, sourceDayIndex: -1, targetDayIndex: null, handleElement: null };

            if (wasDragging && notifyBlazorCancel) {
                try {
                    dotNetRef.invokeMethodAsync('OnTouchDragCancelDayAsync');
                } catch (_) {}
            }
        };

        const onClickCapture = (e) => {
            if (suppressClickTarget) {
                const target = e.target;
                if (suppressClickTarget === target ||
                    (suppressClickTarget.contains && suppressClickTarget.contains(target)) ||
                    (target && target.closest && target.closest('.weekly-drag-handle') === suppressClickTarget)) {
                    e.stopPropagation();
                    e.preventDefault();
                    suppressClickTarget = null;
                    if (suppressClickTimer) {
                        clearTimeout(suppressClickTimer);
                        suppressClickTimer = null;
                    }
                }
            }
        };

        const onDragStartCapture = (e) => {
            if (isTouchActive || touchState.mode !== 'idle') {
                e.preventDefault();
                return false;
            }

            const handle = e.target && e.target.closest ? e.target.closest('.weekly-drag-handle') : null;
            if (handle) {
                if (handle === document.activeElement && typeof handle.blur === 'function') {
                    handle.blur();
                }
                const card = handle.closest('.weekly-day-card');
                if (card && e.dataTransfer) {
                    e.dataTransfer.effectAllowed = 'move';
                    try {
                        e.dataTransfer.setData('text/plain', card.getAttribute('data-day-index') || '');
                    } catch (_) {}

                    if (e.dataTransfer.setDragImage) {
                        const rect = card.getBoundingClientRect();
                        const handleRect = handle.getBoundingClientRect();
                        const offsetX = (handleRect.left + handleRect.width / 2) - rect.left;
                        const offsetY = (handleRect.top + handleRect.height / 2) - rect.top;
                        e.dataTransfer.setDragImage(card, offsetX, offsetY);
                    }
                }
            }
        };

        const onContextMenuCapture = (e) => {
            if (touchState.mode === 'dragging' || touchState.mode === 'pendingLongPress') {
                e.preventDefault();
                return false;
            }
        };

        const onMouseDownCapture = () => {
            isTouchActive = false;
        };

        const onKeyDownCapture = (e) => {
            if (this._isActiveReorderHandleKeyDown(e)) {
                e.preventDefault();
            }
        };

        this._weeklyTouchStart = onTouchStart;
        this._weeklyTouchMove = onTouchMove;
        this._weeklyTouchEnd = onTouchEnd;
        this._weeklyTouchCancel = onTouchCancel;
        this._weeklyClickCapture = onClickCapture;
        this._weeklyDragStartCapture = onDragStartCapture;
        this._weeklyContextMenuCapture = onContextMenuCapture;
        this._weeklyMouseDownCapture = onMouseDownCapture;
        this._weeklyKeyDownCapture = onKeyDownCapture;

        document.addEventListener('touchstart', this._weeklyTouchStart, { passive: true });
        document.addEventListener('touchmove', this._weeklyTouchMove, { passive: false });
        document.addEventListener('touchend', this._weeklyTouchEnd, { passive: false });
        document.addEventListener('touchcancel', this._weeklyTouchCancel, { passive: true });
        document.addEventListener('click', this._weeklyClickCapture, true);
        document.addEventListener('dragstart', this._weeklyDragStartCapture, true);
        document.addEventListener('contextmenu', this._weeklyContextMenuCapture, true);
        window.addEventListener('mousedown', this._weeklyMouseDownCapture, true);
        document.addEventListener('keydown', this._weeklyKeyDownCapture, false);
    },

    _isActiveReorderHandleKeyDown: function (e) {
        if (!e || (e.key !== 'ArrowUp' && e.key !== 'ArrowDown')) {
            return false;
        }
        const target = e.target;
        if (!target || typeof target.closest !== 'function') {
            return false;
        }
        return !!target.closest('.weekly-drag-handle.is-reorder-active, .shopping-drag-handle.is-reorder-active, .ingredient-drag-handle.is-reorder-active');
    },

    _scrollElementIntoViewIfNeeded: function (el) {
        if (!el) return;

        const rect = el.getBoundingClientRect();
        const headerOffset = 74; // Accommodates 56-64px sticky header + safety margin
        const viewportHeight = window.innerHeight || document.documentElement.clientHeight;

        const isAbove = rect.top < headerOffset;
        const isBelow = rect.bottom > viewportHeight;

        if (isAbove) {
            window.scrollBy({
                top: rect.top - headerOffset - 12,
                behavior: 'smooth'
            });
        } else if (isBelow) {
            const availableHeight = viewportHeight - headerOffset;
            if (rect.height > availableHeight) {
                window.scrollBy({
                    top: rect.top - headerOffset - 12,
                    behavior: 'smooth'
                });
            } else {
                window.scrollBy({
                    top: rect.bottom - viewportHeight + 16,
                    behavior: 'smooth'
                });
            }
        }
    },

    scrollWeeklyCardIntoViewIfNeeded: function (dayIndex) {
        try {
            const card = document.querySelector(`.weekly-day-card[data-day-index="${dayIndex}"]`);
            this._scrollElementIntoViewIfNeeded(card);
        } catch (err) {
            console.debug('scrollWeeklyCardIntoViewIfNeeded misslyckades:', err);
        }
    },

    focusAndScrollWeeklyDayHandle: function (dayIndex) {
        try {
            const card = document.querySelector(`.weekly-day-card[data-day-index="${dayIndex}"]`);
            if (!card) return;

            const handle = card.querySelector('.weekly-drag-handle');
            if (handle) {
                handle.focus({ preventScroll: true });
            }

            this._scrollElementIntoViewIfNeeded(card);
        } catch (err) {
            console.debug('focusAndScrollWeeklyDayHandle misslyckades:', err);
        }
    },

    scrollShoppingItemIntoViewIfNeeded: function (itemId) {
        try {
            const row = document.querySelector(`.shopping-unchecked-list .shopping-item-row[data-item-id="${itemId}"]`);
            this._scrollElementIntoViewIfNeeded(row);
        } catch (err) {
            console.debug('scrollShoppingItemIntoViewIfNeeded misslyckades:', err);
        }
    },

    focusAndScrollShoppingItemHandle: function (itemId) {
        try {
            const row = document.querySelector(`.shopping-unchecked-list .shopping-item-row[data-item-id="${itemId}"]`);
            if (!row) return;

            const handle = row.querySelector('.shopping-drag-handle');
            if (handle) {
                handle.focus({ preventScroll: true });
            }

            this._scrollElementIntoViewIfNeeded(row);
        } catch (err) {
            console.debug('focusAndScrollShoppingItemHandle misslyckades:', err);
        }
    },

    _rowMenuHosts: [],
    _rowMenuKeyDownHandler: null,

    _isSameDotNetRef: function (a, b) {
        if (!a || !b) return false;
        if (typeof a._id !== 'undefined' && typeof b._id !== 'undefined') {
            return a._id === b._id;
        }
        return a === b;
    },

    registerRowMenuHost: function (dotNetRef) {
        if (!dotNetRef) return;
        try {
            if (!this._rowMenuHosts.some(h => this._isSameDotNetRef(h, dotNetRef))) {
                this._rowMenuHosts.push(dotNetRef);
            }
            if (!this._rowMenuKeyDownHandler) {
                this._rowMenuKeyDownHandler = (e) => {
                    if (e && e.key === 'Escape' && document.querySelector('.ingredient-row-menu-popover')) {
                        this._rowMenuHosts.forEach(host => {
                            try {
                                host.invokeMethodAsync('CloseRowMenuAsync');
                            } catch (_) {}
                        });
                    }
                };
                document.addEventListener('keydown', this._rowMenuKeyDownHandler, false);
            }
        } catch (err) {
            console.debug('registerRowMenuHost misslyckades:', err);
        }
    },

    unregisterRowMenuHost: function (dotNetRef) {
        if (!dotNetRef) return;
        try {
            this._rowMenuHosts = this._rowMenuHosts.filter(h => !this._isSameDotNetRef(h, dotNetRef));
            if (this._rowMenuHosts.length === 0 && this._rowMenuKeyDownHandler) {
                document.removeEventListener('keydown', this._rowMenuKeyDownHandler, false);
                this._rowMenuKeyDownHandler = null;
            }
        } catch (err) {
            console.debug('unregisterRowMenuHost misslyckades:', err);
        }
    },

    closeOtherRowMenus: function (activeDotNetRef) {
        try {
            this._rowMenuHosts.forEach(host => {
                if (!this._isSameDotNetRef(host, activeDotNetRef)) {
                    try {
                        host.invokeMethodAsync('CloseRowMenuAsync');
                    } catch (_) {}
                }
            });
        } catch (err) {
            console.debug('closeOtherRowMenus misslyckades:', err);
        }
    },

    registerIngredientEditorTouchDrag: function (dotNetRef) {
        try {
            this.unregisterIngredientEditorTouchDrag();
            this._ingredientMenuDotNetRef = dotNetRef;
            this.registerRowMenuHost(dotNetRef);
            this._initIngredientEditorTouchDrag(dotNetRef);
        } catch (err) {
            console.debug('registerIngredientEditorTouchDrag misslyckades:', err);
        }
    },

    unregisterIngredientEditorTouchDrag: function () {
        try {
            if (this._ingredientMenuDotNetRef) {
                this.unregisterRowMenuHost(this._ingredientMenuDotNetRef);
                this._ingredientMenuDotNetRef = null;
            }
            if (this._ingredientTouchStart) {
                document.removeEventListener('touchstart', this._ingredientTouchStart);
                this._ingredientTouchStart = null;
            }
            if (this._ingredientTouchMove) {
                document.removeEventListener('touchmove', this._ingredientTouchMove);
                this._ingredientTouchMove = null;
            }
            if (this._ingredientTouchEnd) {
                document.removeEventListener('touchend', this._ingredientTouchEnd);
                this._ingredientTouchEnd = null;
            }
            if (this._ingredientTouchCancel) {
                document.removeEventListener('touchcancel', this._ingredientTouchCancel);
                this._ingredientTouchCancel = null;
            }
            if (this._ingredientClickCapture) {
                document.removeEventListener('click', this._ingredientClickCapture, true);
                this._ingredientClickCapture = null;
            }
            if (this._ingredientDragStartCapture) {
                document.removeEventListener('dragstart', this._ingredientDragStartCapture, true);
                this._ingredientDragStartCapture = null;
            }
            if (this._ingredientContextMenuCapture) {
                document.removeEventListener('contextmenu', this._ingredientContextMenuCapture, true);
                this._ingredientContextMenuCapture = null;
            }
            if (this._ingredientMouseDownCapture) {
                window.removeEventListener('mousedown', this._ingredientMouseDownCapture, true);
                this._ingredientMouseDownCapture = null;
            }
            if (this._ingredientKeyDownCapture) {
                document.removeEventListener('keydown', this._ingredientKeyDownCapture, false);
                this._ingredientKeyDownCapture = null;
            }
        } catch (err) {
            console.debug('unregisterIngredientEditorTouchDrag misslyckades:', err);
        }
    },

    _initIngredientEditorTouchDrag: function (dotNetRef) {
        const LONG_PRESS_MS = 350;
        const MOVE_THRESHOLD_PX = 9;

        let touchState = {
            mode: 'idle',
            timer: null,
            touchId: null,
            startX: 0,
            startY: 0,
            sourceRow: null,
            sourceItemId: 0,
            targetItemId: null,
            handleElement: null
        };

        let isTouchActive = false;
        let suppressClickTarget = null;
        let suppressClickTimer = null;

        const clearPreviewClasses = () => {
            document.querySelectorAll('.ingredient-editor-list .ingredient-editor-item').forEach(row => {
                row.classList.remove('is-dragging', 'drag-over', 'drag-over-above', 'drag-over-below');
            });
            document.body.classList.remove('ingredient-touch-reordering');
        };

        const suppressNextClick = (element) => {
            if (suppressClickTimer) {
                clearTimeout(suppressClickTimer);
            }
            suppressClickTarget = element;
            suppressClickTimer = setTimeout(() => {
                suppressClickTarget = null;
                suppressClickTimer = null;
            }, 400);
        };

        const cleanupTouchGesture = (notifyBlazorCancel) => {
            isTouchActive = false;
            const wasDragging = touchState.mode === 'dragging';
            if (touchState.timer) {
                clearTimeout(touchState.timer);
            }
            if (touchState.handleElement) {
                touchState.handleElement.draggable = true;
            }
            clearPreviewClasses();
            touchState = { mode: 'idle', timer: null, touchId: null, startX: 0, startY: 0, sourceRow: null, sourceItemId: 0, targetItemId: null, handleElement: null };

            if (wasDragging && notifyBlazorCancel) {
                try {
                    dotNetRef.invokeMethodAsync('OnTouchDragCancelAsync');
                } catch (_) {}
            }
        };

        const onTouchStart = (e) => {
            if (e.touches.length !== 1) {
                if (touchState.mode !== 'idle') {
                    cleanupTouchGesture(true);
                }
                return;
            }

            const touch = e.touches[0];
            const target = touch.target;
            const handle = target && target.closest ? target.closest('.ingredient-drag-handle') : null;
            if (!handle) {
                return;
            }

            const row = handle.closest('.ingredient-editor-list .ingredient-editor-item[data-editor-item-id]');
            if (!row) {
                return;
            }

            const itemId = parseInt(row.getAttribute('data-editor-item-id'), 10);
            if (!itemId) {
                return;
            }

            handle.draggable = false;
            isTouchActive = true;
            if (touchState.timer) {
                clearTimeout(touchState.timer);
            }
            clearPreviewClasses();

            touchState = {
                mode: 'pendingLongPress',
                timer: null,
                touchId: touch.identifier,
                startX: touch.clientX,
                startY: touch.clientY,
                sourceRow: row,
                sourceItemId: itemId,
                targetItemId: null,
                handleElement: handle
            };

            touchState.timer = setTimeout(() => {
                if (touchState.mode !== 'pendingLongPress') {
                    return;
                }

                touchState.mode = 'dragging';
                touchState.timer = null;
                if (touchState.handleElement && touchState.handleElement === document.activeElement && typeof touchState.handleElement.blur === 'function') {
                    touchState.handleElement.blur();
                }
                touchState.sourceRow.classList.add('is-dragging');
                document.body.classList.add('ingredient-touch-reordering');

                try {
                    if (navigator.vibrate) {
                        navigator.vibrate(25);
                    }
                } catch (_) {}

                try {
                    dotNetRef.invokeMethodAsync('OnTouchDragStartAsync', touchState.sourceItemId);
                } catch (_) {}
            }, LONG_PRESS_MS);
        };

        const onTouchMove = (e) => {
            if (touchState.mode === 'idle') {
                return;
            }

            const touch = Array.from(e.touches).find(t => t.identifier === touchState.touchId);
            if (!touch) {
                return;
            }

            if (touchState.mode === 'pendingLongPress') {
                const deltaX = Math.abs(touch.clientX - touchState.startX);
                const deltaY = Math.abs(touch.clientY - touchState.startY);
                if (Math.hypot(deltaX, deltaY) > MOVE_THRESHOLD_PX) {
                    if (touchState.timer) {
                        clearTimeout(touchState.timer);
                        touchState.timer = null;
                    }
                    touchState.mode = 'cancelled';
                    suppressNextClick(touchState.handleElement);
                }
                return;
            }

            if (touchState.mode === 'dragging') {
                if (e.cancelable) {
                    e.preventDefault();
                }

                const edgeThreshold = 65;
                if (touch.clientY < edgeThreshold) {
                    window.scrollBy(0, -10);
                } else if (touch.clientY > window.innerHeight - edgeThreshold) {
                    window.scrollBy(0, 10);
                }

                const elUnderTouch = document.elementFromPoint(touch.clientX, touch.clientY);
                const overRow = elUnderTouch && elUnderTouch.closest
                    ? elUnderTouch.closest('.ingredient-editor-list .ingredient-editor-item[data-editor-item-id]')
                    : null;

                document.querySelectorAll('.ingredient-editor-list .ingredient-editor-item').forEach(r => {
                    r.classList.remove('drag-over', 'drag-over-above', 'drag-over-below');
                });

                if (overRow && overRow !== touchState.sourceRow) {
                    const overId = parseInt(overRow.getAttribute('data-editor-item-id'), 10);
                    if (overId) {
                        touchState.targetItemId = overId;
                        const rows = Array.from(document.querySelectorAll('.ingredient-editor-list .ingredient-editor-item[data-editor-item-id]'));
                        const sourceIdx = rows.indexOf(touchState.sourceRow);
                        const targetIdx = rows.indexOf(overRow);
                        overRow.classList.add('drag-over', sourceIdx > targetIdx ? 'drag-over-above' : 'drag-over-below');
                    }
                } else if (overRow === touchState.sourceRow) {
                    touchState.targetItemId = touchState.sourceItemId;
                }
            }
        };

        const onTouchEnd = () => {
            isTouchActive = false;
            if (touchState.mode === 'idle') {
                return;
            }

            const state = touchState;
            if (state.timer) {
                clearTimeout(state.timer);
                state.timer = null;
            }
            if (state.handleElement) {
                state.handleElement.draggable = true;
            }
            clearPreviewClasses();

            if (state.mode === 'pendingLongPress') {
                touchState = { mode: 'idle', timer: null, touchId: null, startX: 0, startY: 0, sourceRow: null, sourceItemId: 0, targetItemId: null, handleElement: null };
                return;
            }

            if (state.mode === 'cancelled') {
                suppressNextClick(state.handleElement);
                touchState = { mode: 'idle', timer: null, touchId: null, startX: 0, startY: 0, sourceRow: null, sourceItemId: 0, targetItemId: null, handleElement: null };
                return;
            }

            if (state.mode === 'dragging') {
                suppressNextClick(state.handleElement);
                touchState = { mode: 'idle', timer: null, touchId: null, startX: 0, startY: 0, sourceRow: null, sourceItemId: 0, targetItemId: null, handleElement: null };

                try {
                    if (state.targetItemId && state.targetItemId !== state.sourceItemId) {
                        dotNetRef.invokeMethodAsync('OnTouchDropAsync', state.sourceItemId, state.targetItemId);
                    } else {
                        dotNetRef.invokeMethodAsync('OnTouchDragCancelAsync');
                    }
                } catch (_) {}
            }
        };

        const onTouchCancel = () => {
            isTouchActive = false;
            cleanupTouchGesture(true);
        };

        const onClickCapture = (e) => {
            if (suppressClickTarget) {
                const target = e.target;
                if (suppressClickTarget === target ||
                    (suppressClickTarget.contains && suppressClickTarget.contains(target)) ||
                    (target && target.closest && target.closest('.ingredient-drag-handle') === suppressClickTarget)) {
                    e.stopPropagation();
                    e.preventDefault();
                    suppressClickTarget = null;
                    if (suppressClickTimer) {
                        clearTimeout(suppressClickTimer);
                        suppressClickTimer = null;
                    }
                }
            }
        };

        const onDragStartCapture = (e) => {
            if (isTouchActive || touchState.mode !== 'idle') {
                e.preventDefault();
                return false;
            }

            const handle = e.target && e.target.closest ? e.target.closest('.ingredient-drag-handle') : null;
            if (handle) {
                if (handle === document.activeElement && typeof handle.blur === 'function') {
                    handle.blur();
                }
                const row = handle.closest('.ingredient-editor-item');
                if (row && e.dataTransfer) {
                    e.dataTransfer.effectAllowed = 'move';
                    try {
                        e.dataTransfer.setData('text/plain', row.getAttribute('data-editor-item-id') || '');
                    } catch (_) {}

                    if (e.dataTransfer.setDragImage) {
                        const rect = row.getBoundingClientRect();
                        const handleRect = handle.getBoundingClientRect();
                        const offsetX = (handleRect.left + handleRect.width / 2) - rect.left;
                        const offsetY = (handleRect.top + handleRect.height / 2) - rect.top;
                        e.dataTransfer.setDragImage(row, offsetX, offsetY);
                    }
                }
            }
        };

        const onContextMenuCapture = (e) => {
            if (touchState.mode === 'dragging' || touchState.mode === 'pendingLongPress') {
                e.preventDefault();
                return false;
            }
        };

        const onMouseDownCapture = () => {
            isTouchActive = false;
        };

        const onKeyDownCapture = (e) => {
            if (this._isActiveReorderHandleKeyDown(e)) {
                e.preventDefault();
            }
        };

        this._ingredientTouchStart = onTouchStart;
        this._ingredientTouchMove = onTouchMove;
        this._ingredientTouchEnd = onTouchEnd;
        this._ingredientTouchCancel = onTouchCancel;
        this._ingredientClickCapture = onClickCapture;
        this._ingredientDragStartCapture = onDragStartCapture;
        this._ingredientContextMenuCapture = onContextMenuCapture;
        this._ingredientMouseDownCapture = onMouseDownCapture;
        this._ingredientKeyDownCapture = onKeyDownCapture;

        document.addEventListener('touchstart', this._ingredientTouchStart, { passive: true });
        document.addEventListener('touchmove', this._ingredientTouchMove, { passive: false });
        document.addEventListener('touchend', this._ingredientTouchEnd, { passive: false });
        document.addEventListener('touchcancel', this._ingredientTouchCancel, { passive: true });
        document.addEventListener('click', this._ingredientClickCapture, true);
        document.addEventListener('dragstart', this._ingredientDragStartCapture, true);
        document.addEventListener('contextmenu', this._ingredientContextMenuCapture, true);
        window.addEventListener('mousedown', this._ingredientMouseDownCapture, true);
        document.addEventListener('keydown', this._ingredientKeyDownCapture, false);
    },

    focusAndScrollIngredientEditorHandle: function (itemKey) {
        try {
            const row = document.querySelector(`.ingredient-editor-list .ingredient-editor-item[data-editor-item-id="${itemKey}"]`);
            if (!row) return;

            const handle = row.querySelector('.ingredient-drag-handle');
            if (handle) {
                handle.focus({ preventScroll: true });
            }

            this._scrollElementIntoViewIfNeeded(row);
        } catch (err) {
            console.debug('focusAndScrollIngredientEditorHandle misslyckades:', err);
        }
    },

    _navDrawerMediaQuery: null,
    _navDrawerMediaHandler: null,
    _navDrawerDotNetRef: null,
    _navDrawerBack: null,
    _navDrawerIsOpen: false,

    _watchBack: function (dismiss) {
        const events = new AbortController();
        const { signal } = events;
        const back = {
            signal,
            url: null,
            dispose() {
                this.watcher?.destroy();
                events.abort();
            }
        };
        // Android can issue a native close request even on the first PWA page.
        if (window.CloseWatcher) {
            back.watcher = new window.CloseWatcher();
            back.watcher.onclose = dismiss;
        }

        // Do not push an entry: that would discard any existing Forward history.
        const position = () => window.navigation?.currentEntry?.index ?? window.history.state?._index ?? 0;
        const openedAt = position();
        const onTraversal = event => {
            if (event.navigationType !== 'traverse') return;
            window.navigation.removeEventListener('navigate', onTraversal);
            if (event.cancelable && event.destination.index < openedAt) {
                event.preventDefault();
                dismiss();
            }
        };
        window.navigation?.addEventListener('navigate', onTraversal, { signal });

        // For non-cancelable or legacy traversals let Blazor prevent navigation.
        // Observe only the first popstate, before Blazor restores the original entry.
        window.addEventListener('popstate', () => {
            if (position() < openedAt) back.url = window.location.href;
        }, { capture: true, once: true, signal });
        return back;
    },

    setCalendarFormState: function (dotNetRef) {
        this._calendarFormBack?.dispose();
        this._calendarFormBack = dotNetRef
            ? this._watchBack(() => dotNetRef.invokeMethodAsync('DismissCalendarFormAsync'))
            : null;
        this.trackCalendarViewport(Boolean(dotNetRef));
    },

    isCalendarFormBack: function (target) {
        return this._calendarFormBack?.url === target;
    },

    setExpenseFormState: function (dotNetRef) {
        this._expenseFormBack?.dispose();
        this._expenseFormBack = dotNetRef
            ? this._watchBack(() => dotNetRef.invokeMethodAsync('DismissExpenseFormAsync'))
            : null;
        this.trackExpenseViewport(Boolean(dotNetRef));
    },

    isExpenseFormBack: function (target) {
        return this._expenseFormBack?.url === target;
    },

    isDrawerBack: function (target) {
        return this._navDrawerIsOpen && this._navDrawerBack?.url === target;
    },

    registerNavDrawerListener: function (dotNetRef) {
        this.unregisterNavDrawerListener();
        this._navDrawerDotNetRef = dotNetRef || null;

        try {
            if (window.matchMedia) {
                const mql = window.matchMedia('(max-width: 1023.98px), (max-height: 500px) and (pointer: coarse)');
                this._navDrawerMediaQuery = mql;
                this._navDrawerMediaHandler = (event) => {
                    if (this._navDrawerDotNetRef) {
                        try {
                            this._navDrawerDotNetRef.invokeMethodAsync('OnNavigationModeChangedAsync', Boolean(event.matches));
                        } catch (_) {}
                    }
                };
                if (typeof mql.addEventListener === 'function') {
                    mql.addEventListener('change', this._navDrawerMediaHandler);
                } else if (typeof mql.addListener === 'function') {
                    mql.addListener(this._navDrawerMediaHandler);
                }
                return Boolean(mql.matches);
            }
        } catch (err) {
            console.debug('registerNavDrawerListener misslyckades:', err);
        }

        return window.innerWidth < 1024;
    },

    unregisterNavDrawerListener: function () {
        if (this._navDrawerMediaQuery && this._navDrawerMediaHandler) {
            try {
                if (typeof this._navDrawerMediaQuery.removeEventListener === 'function') {
                    this._navDrawerMediaQuery.removeEventListener('change', this._navDrawerMediaHandler);
                } else if (typeof this._navDrawerMediaQuery.removeListener === 'function') {
                    this._navDrawerMediaQuery.removeListener(this._navDrawerMediaHandler);
                }
            } catch (_) {}
        }
        this._navDrawerMediaQuery = null;
        this._navDrawerMediaHandler = null;
        this._navDrawerDotNetRef = null;
        this.setNavDrawerState(false, false);
    },

    _getDrawerFocusableElements: function (drawer) {
        if (!drawer) return [];
        const selector = 'a[href], button:not([disabled]), [tabindex]:not([tabindex="-1"])';
        return Array.from(drawer.querySelectorAll(selector)).filter((el) => {
            const style = window.getComputedStyle(el);
            return style.display !== 'none' && style.visibility !== 'hidden' && el.offsetParent !== null;
        });
    },

    setNavDrawerState: function (isOpen, restoreFocus) {
        const root = document.documentElement;
        const body = document.body;
        this._navDrawerIsOpen = Boolean(isOpen);

        if (isOpen) {
            root.classList.add('phew-drawer-open');
            body.classList.add('phew-drawer-open');

            if (!this._navDrawerBack) {
                const dismiss = () => this._navDrawerDotNetRef?.invokeMethodAsync('DismissDrawerAsync');
                this._navDrawerBack = this._watchBack(dismiss);
                const { signal } = this._navDrawerBack;

                document.addEventListener('keydown', (event) => {
                    if (!this._navDrawerIsOpen) return;

                    if (event.key === 'Escape') {
                        event.preventDefault();
                        dismiss();
                        return;
                    }

                    if (event.key === 'Tab') {
                        const drawer = document.getElementById('app-navigation-drawer');
                        const focusables = this._getDrawerFocusableElements(drawer);
                        if (focusables.length === 0) {
                            event.preventDefault();
                            if (drawer) drawer.focus();
                            return;
                        }

                        const first = focusables[0];
                        const last = focusables[focusables.length - 1];
                        const active = document.activeElement;

                        if (event.shiftKey) {
                            if (active === first || !drawer.contains(active)) {
                                event.preventDefault();
                                last.focus();
                            }
                        } else {
                            if (active === last || !drawer.contains(active)) {
                                event.preventDefault();
                                first.focus();
                            }
                        }
                    }
                }, { signal });
            }

            window.requestAnimationFrame(() => {
                if (!this._navDrawerIsOpen) return;
                const menu = document.getElementById('app-navigation-drawer')?.querySelector('.sidebar-nav');
                if (menu) menu.scrollTop = 0;
                const closeBtn = document.getElementById('mobile-drawer-close-btn');
                if (closeBtn) {
                    closeBtn.focus({ preventScroll: true });
                } else {
                    const drawer = document.getElementById('app-navigation-drawer');
                    if (drawer) drawer.focus({ preventScroll: true });
                }
            });
        } else {
            root.classList.remove('phew-drawer-open');
            body.classList.remove('phew-drawer-open');

            this._navDrawerBack?.dispose();
            this._navDrawerBack = null;

            if (restoreFocus) {
                window.requestAnimationFrame(() => {
                    if (this._navDrawerIsOpen) return;
                    const toggleBtn = document.getElementById('mobile-nav-toggle-btn');
                    if (toggleBtn && toggleBtn.offsetParent !== null) {
                        toggleBtn.focus({ preventScroll: true });
                    }
                });
            }
        }
    },

    _calendarFilterStorageKey: 'phew.calendar.memberFilter',
    _todoSelectedListStorageKey: 'phew.todo.selectedListId',

    getTodoSelectedListId: function () {
        try {
            if (window.localStorage) {
                return window.localStorage.getItem(this._todoSelectedListStorageKey);
            }
        } catch (err) {
            console.debug('Kunde inte läsa vald att göra-lista från localStorage:', err);
        }
        return null;
    },

    setTodoSelectedListId: function (listId) {
        try {
            if (window.localStorage) {
                if (listId === null || listId === undefined) {
                    window.localStorage.removeItem(this._todoSelectedListStorageKey);
                } else {
                    window.localStorage.setItem(this._todoSelectedListStorageKey, String(listId));
                }
                return true;
            }
        } catch (err) {
            console.debug('Kunde inte spara vald att göra-lista i localStorage:', err);
        }
        return false;
    },

    registerTodoSyncListeners: function (dotNetRef) {
        try {
            this.unregisterTodoSyncListeners();
            if (!dotNetRef) {
                return;
            }

            const notifyIfActive = () => {
                if (document.visibilityState === 'hidden') {
                    return;
                }
                if (typeof navigator !== 'undefined' && navigator.onLine === false) {
                    return;
                }
                try {
                    dotNetRef.invokeMethodAsync('OnClientResumedAsync');
                } catch (e) {
                    console.debug('Todo OnClientResumedAsync kunde inte anropas:', e);
                }
            };

            const onReconnectStateChanged = (event) => {
                if (event && event.detail && event.detail.state === 'hide') {
                    notifyIfActive();
                }
            };

            this._todoVisibilityHandler = notifyIfActive;
            this._todoPageShowHandler = notifyIfActive;
            this._todoOnlineHandler = notifyIfActive;
            this._todoReconnectHandler = onReconnectStateChanged;

            document.addEventListener('visibilitychange', this._todoVisibilityHandler);
            window.addEventListener('pageshow', this._todoPageShowHandler);
            window.addEventListener('online', this._todoOnlineHandler);
            document.addEventListener('components-reconnect-state-changed', this._todoReconnectHandler);
        } catch (err) {
            console.debug('registerTodoSyncListeners misslyckades:', err);
        }
    },

    unregisterTodoSyncListeners: function () {
        try {
            if (this._todoVisibilityHandler) {
                document.removeEventListener('visibilitychange', this._todoVisibilityHandler);
                this._todoVisibilityHandler = null;
            }
            if (this._todoPageShowHandler) {
                window.removeEventListener('pageshow', this._todoPageShowHandler);
                this._todoPageShowHandler = null;
            }
            if (this._todoOnlineHandler) {
                window.removeEventListener('online', this._todoOnlineHandler);
                this._todoOnlineHandler = null;
            }
            if (this._todoReconnectHandler) {
                document.removeEventListener('components-reconnect-state-changed', this._todoReconnectHandler);
                this._todoReconnectHandler = null;
            }
        } catch (err) {
            console.debug('unregisterTodoSyncListeners misslyckades:', err);
        }
    },

    registerTodoTouchDrag: function (dotNetRef) {
        try {
            this.unregisterTodoTouchDrag();
            this._initTodoTouchDrag(dotNetRef);
        } catch (err) {
            console.debug('registerTodoTouchDrag misslyckades:', err);
        }
    },

    unregisterTodoTouchDrag: function () {
        try {
            if (this._todoTouchStart) {
                document.removeEventListener('touchstart', this._todoTouchStart);
                this._todoTouchStart = null;
            }
            if (this._todoTouchMove) {
                document.removeEventListener('touchmove', this._todoTouchMove);
                this._todoTouchMove = null;
            }
            if (this._todoTouchEnd) {
                document.removeEventListener('touchend', this._todoTouchEnd);
                this._todoTouchEnd = null;
            }
            if (this._todoTouchCancel) {
                document.removeEventListener('touchcancel', this._todoTouchCancel);
                this._todoTouchCancel = null;
            }
            if (this._todoClickCapture) {
                document.removeEventListener('click', this._todoClickCapture, true);
                this._todoClickCapture = null;
            }
            if (this._todoDragStartCapture) {
                document.removeEventListener('dragstart', this._todoDragStartCapture, true);
                this._todoDragStartCapture = null;
            }
            if (this._todoContextMenuCapture) {
                document.removeEventListener('contextmenu', this._todoContextMenuCapture, true);
                this._todoContextMenuCapture = null;
            }
            if (this._todoMouseDownCapture) {
                window.removeEventListener('mousedown', this._todoMouseDownCapture, true);
                this._todoMouseDownCapture = null;
            }
            document.querySelectorAll('.todo-overview-list-row, .todo-task-row').forEach((row) => {
                row.classList.remove('is-dragging', 'drag-over', 'drag-over-above', 'drag-over-below');
            });
            document.body.classList.remove('shopping-touch-reordering');
        } catch (err) {
            console.debug('unregisterTodoTouchDrag misslyckades:', err);
        }
    },

    _initTodoTouchDrag: function (dotNetRef) {
        const LONG_PRESS_MS = 350;
        const MOVE_THRESHOLD_PX = 9;

        let touchState = {
            mode: 'idle',
            kind: null, // 'list' | 'item'
            timer: null,
            touchId: null,
            startX: 0,
            startY: 0,
            sourceRow: null,
            sourceId: 0,
            targetId: null,
            handleElement: null
        };

        let isTouchActive = false;
        let suppressClickTarget = null;
        let suppressClickTimer = null;

        const clearPreviewClasses = () => {
            document.querySelectorAll('.todo-overview-list-row, .todo-task-row').forEach((row) => {
                row.classList.remove('is-dragging', 'drag-over', 'drag-over-above', 'drag-over-below');
            });
            document.body.classList.remove('shopping-touch-reordering');
        };

        const suppressNextClick = (element) => {
            if (suppressClickTimer) {
                clearTimeout(suppressClickTimer);
            }
            suppressClickTarget = element;
            suppressClickTimer = setTimeout(() => {
                suppressClickTarget = null;
                suppressClickTimer = null;
            }, 400);
        };

        const cleanupTouchGesture = (notifyBlazorCancel) => {
            const wasDragging = touchState.mode === 'dragging';
            const wasKind = touchState.kind;
            if (touchState.timer) {
                clearTimeout(touchState.timer);
            }
            if (touchState.handleElement) {
                touchState.handleElement.draggable = !touchState.handleElement.disabled;
            }
            clearPreviewClasses();
            touchState = { mode: 'idle', kind: null, timer: null, touchId: null, startX: 0, startY: 0, sourceRow: null, sourceId: 0, targetId: null, handleElement: null };
            isTouchActive = false;
            if (wasDragging && notifyBlazorCancel) {
                try {
                    const method = wasKind === 'list' ? 'OnTodoListTouchDragCancelAsync' : 'OnTodoItemTouchDragCancelAsync';
                    dotNetRef.invokeMethodAsync(method);
                } catch (_) {}
            }
        };

        const onTouchStart = (e) => {
            if (e.touches.length !== 1) {
                if (touchState.mode !== 'idle') {
                    cleanupTouchGesture(true);
                }
                return;
            }
            const touch = e.touches[0];
            const target = touch.target;
            const listHandle = target && target.closest ? target.closest('.todo-list-drag-handle') : null;
            const taskHandle = !listHandle && target && target.closest ? target.closest('.todo-task-drag-handle') : null;
            const handle = listHandle || taskHandle;
            if (!handle || handle.disabled) return;

            const kind = listHandle ? 'list' : 'item';
            const row = kind === 'list'
                ? handle.closest('.todo-overview-list-row[data-todo-list-id]')
                : handle.closest('.todo-unchecked-list .todo-task-row[data-todo-item-id]');
            if (!row || row.classList.contains('is-editing')) return;

            const idAttr = kind === 'list' ? 'data-todo-list-id' : 'data-todo-item-id';
            const sourceId = parseInt(row.getAttribute(idAttr), 10);
            if (!sourceId || sourceId < 0) return;

            handle.draggable = false;
            isTouchActive = true;
            if (touchState.timer) clearTimeout(touchState.timer);
            clearPreviewClasses();

            touchState = {
                mode: 'pendingLongPress',
                kind,
                timer: null,
                touchId: touch.identifier,
                startX: touch.clientX,
                startY: touch.clientY,
                sourceRow: row,
                sourceId,
                targetId: null,
                handleElement: handle
            };

            touchState.timer = setTimeout(() => {
                if (touchState.mode !== 'pendingLongPress') return;
                touchState.mode = 'dragging';
                touchState.timer = null;
                document.body.classList.add('shopping-touch-reordering');
                touchState.sourceRow.classList.add('is-dragging');
                if (navigator.vibrate) {
                    try { navigator.vibrate(25); } catch (_) {}
                }
                try {
                    const method = touchState.kind === 'list' ? 'OnTodoListTouchDragStartAsync' : 'OnTodoItemTouchDragStartAsync';
                    dotNetRef.invokeMethodAsync(method, touchState.sourceId);
                } catch (_) {}
            }, LONG_PRESS_MS);
        };

        const onTouchMove = (e) => {
            if (touchState.mode === 'idle' || touchState.mode === 'cancelled') return;
            const touch = Array.from(e.touches).find((t) => t.identifier === touchState.touchId);
            if (!touch) return;

            if (touchState.mode === 'pendingLongPress') {
                const dx = Math.abs(touch.clientX - touchState.startX);
                const dy = Math.abs(touch.clientY - touchState.startY);
                if (dx > MOVE_THRESHOLD_PX || dy > MOVE_THRESHOLD_PX) {
                    cleanupTouchGesture(false);
                }
                return;
            }

            if (touchState.mode === 'dragging') {
                e.preventDefault();
                const edgeZone = 75;
                if (touch.clientY < edgeZone) {
                    window.scrollBy(0, -10);
                } else if (touch.clientY > window.innerHeight - edgeZone) {
                    window.scrollBy(0, 10);
                }

                const elUnder = document.elementFromPoint(touch.clientX, touch.clientY);
                const rowSelector = touchState.kind === 'list'
                    ? '.todo-overview-list-row[data-todo-list-id]'
                    : '.todo-unchecked-list .todo-task-row[data-todo-item-id]';
                const idAttr = touchState.kind === 'list' ? 'data-todo-list-id' : 'data-todo-item-id';
                const overRow = elUnder && elUnder.closest ? elUnder.closest(rowSelector) : null;

                document.querySelectorAll(rowSelector).forEach((r) => {
                    r.classList.remove('drag-over', 'drag-over-above', 'drag-over-below');
                });

                if (overRow) {
                    const targetId = parseInt(overRow.getAttribute(idAttr), 10);
                    if (targetId > 0 && targetId !== touchState.sourceId) {
                        touchState.targetId = targetId;
                        overRow.classList.add('drag-over');
                        const allRows = Array.from(document.querySelectorAll(rowSelector));
                        const sourceIdx = allRows.indexOf(touchState.sourceRow);
                        const targetIdx = allRows.indexOf(overRow);
                        if (sourceIdx >= 0 && targetIdx >= 0) {
                            overRow.classList.add(sourceIdx > targetIdx ? 'drag-over-above' : 'drag-over-below');
                        }
                    } else {
                        touchState.targetId = null;
                    }
                } else {
                    touchState.targetId = null;
                }
            }
        };

        const onTouchEnd = (e) => {
            if (touchState.mode === 'idle') return;
            const changedTouch = Array.from(e.changedTouches).find((t) => t.identifier === touchState.touchId);
            if (!changedTouch) return;

            const state = { ...touchState };
            if (state.timer) clearTimeout(state.timer);
            if (state.handleElement) {
                state.handleElement.draggable = !state.handleElement.disabled;
            }
            clearPreviewClasses();
            touchState = { mode: 'idle', kind: null, timer: null, touchId: null, startX: 0, startY: 0, sourceRow: null, sourceId: 0, targetId: null, handleElement: null };
            isTouchActive = false;

            if (state.mode === 'dragging') {
                suppressNextClick(state.handleElement);
                e.preventDefault();
                try {
                    if (state.targetId && state.targetId !== state.sourceId) {
                        const method = state.kind === 'list' ? 'OnTodoListTouchDropAsync' : 'OnTodoItemTouchDropAsync';
                        dotNetRef.invokeMethodAsync(method, state.sourceId, state.targetId);
                    } else {
                        const method = state.kind === 'list' ? 'OnTodoListTouchDragCancelAsync' : 'OnTodoItemTouchDragCancelAsync';
                        dotNetRef.invokeMethodAsync(method);
                    }
                } catch (_) {}
            }
        };

        const onTouchCancel = () => {
            if (touchState.mode !== 'idle') {
                cleanupTouchGesture(true);
            }
        };

        const onClickCapture = (e) => {
            if (suppressClickTarget) {
                const target = e.target;
                if (target === suppressClickTarget ||
                    (target && target.closest && target.closest('.todo-list-drag-handle, .todo-task-drag-handle') === suppressClickTarget)) {
                    e.preventDefault();
                    e.stopPropagation();
                    suppressClickTarget = null;
                    return false;
                }
            }
        };

        const onDragStartCapture = (e) => {
            const handle = e.target && e.target.closest ? e.target.closest('.todo-list-drag-handle, .todo-task-drag-handle') : null;
            if (!handle) return;
            if (isTouchActive || touchState.mode === 'dragging' || touchState.mode === 'pendingLongPress') {
                e.preventDefault();
                e.stopPropagation();
                return false;
            }
            const row = handle.closest('.todo-overview-list-row, .todo-task-row');
            if (row && e.dataTransfer && e.dataTransfer.setDragImage) {
                const rect = row.getBoundingClientRect();
                const offsetX = Math.max(0, Math.min(rect.width, (e.clientX || rect.left + 20) - rect.left));
                const offsetY = Math.max(0, Math.min(rect.height, (e.clientY || rect.top + rect.height / 2) - rect.top));
                e.dataTransfer.setDragImage(row, offsetX, offsetY);
            }
        };

        const onContextMenuCapture = (e) => {
            if (touchState.mode === 'dragging' || touchState.mode === 'pendingLongPress') {
                e.preventDefault();
                return false;
            }
        };

        const onMouseDownCapture = () => {
            isTouchActive = false;
        };

        this._todoTouchStart = onTouchStart;
        this._todoTouchMove = onTouchMove;
        this._todoTouchEnd = onTouchEnd;
        this._todoTouchCancel = onTouchCancel;
        this._todoClickCapture = onClickCapture;
        this._todoDragStartCapture = onDragStartCapture;
        this._todoContextMenuCapture = onContextMenuCapture;
        this._todoMouseDownCapture = onMouseDownCapture;

        document.addEventListener('touchstart', this._todoTouchStart, { passive: true });
        document.addEventListener('touchmove', this._todoTouchMove, { passive: false });
        document.addEventListener('touchend', this._todoTouchEnd, { passive: false });
        document.addEventListener('touchcancel', this._todoTouchCancel, { passive: true });
        document.addEventListener('click', this._todoClickCapture, true);
        document.addEventListener('dragstart', this._todoDragStartCapture, true);
        document.addEventListener('contextmenu', this._todoContextMenuCapture, true);
        window.addEventListener('mousedown', this._todoMouseDownCapture, true);
    },

    getCalendarMemberFilter: function () {
        try {
            if (window.localStorage) {
                return window.localStorage.getItem(this._calendarFilterStorageKey);
            }
        } catch (err) {
            console.debug('Kunde inte läsa kalenderfilter från localStorage:', err);
        }
        return null;
    },

    setCalendarMemberFilter: function (serializedState) {
        try {
            if (window.localStorage) {
                if (serializedState === null || serializedState === undefined) {
                    window.localStorage.removeItem(this._calendarFilterStorageKey);
                } else {
                    window.localStorage.setItem(this._calendarFilterStorageKey, String(serializedState));
                }
                return true;
            }
        } catch (err) {
            console.debug('Kunde inte spara kalenderfilter i localStorage:', err);
        }
        return false;
    },

    _activeCalendarMemberStorageKey: 'phew.calendar.activeFamilyMember.v1',

    getActiveCalendarMember: function () {
        try {
            if (window.localStorage) {
                return window.localStorage.getItem(this._activeCalendarMemberStorageKey);
            }
        } catch (err) {
            console.debug('Kunde inte läsa aktiv familjemedlem från localStorage:', err);
        }
        return null;
    },

    setActiveCalendarMember: function (serializedState) {
        try {
            if (window.localStorage) {
                if (serializedState === null || serializedState === undefined) {
                    window.localStorage.removeItem(this._activeCalendarMemberStorageKey);
                } else {
                    window.localStorage.setItem(this._activeCalendarMemberStorageKey, String(serializedState));
                }
                return true;
            }
        } catch (err) {
            console.debug('Kunde inte spara aktiv familjemedlem i localStorage:', err);
        }
        return false;
    },

    _contextualMenuObserver: null,
    _contextualMenuRepositionHandler: null,

    computeContextualMenuPlacement: function (triggerRect, menuSize, viewportBounds, gap = 4) {
        const spaceBelow = viewportBounds.bottom - (triggerRect.bottom + gap);
        const spaceAbove = (triggerRect.top - gap) - viewportBounds.top;
        const naturalHeight = Math.max(0, menuSize.height || 0);
        const naturalWidth = Math.max(0, menuSize.width || 0);

        let placement = 'bottom';
        let top = triggerRect.bottom + gap;
        let maxHeight = null;

        if (spaceBelow >= naturalHeight) {
            placement = 'bottom';
            top = triggerRect.bottom + gap;
        } else if (spaceAbove >= naturalHeight) {
            placement = 'top';
            top = triggerRect.top - gap - naturalHeight;
        } else if (spaceAbove > spaceBelow) {
            placement = 'top';
            const available = Math.max(88, Math.floor(spaceAbove));
            maxHeight = available;
            top = Math.max(viewportBounds.top, triggerRect.top - gap - available);
        } else {
            placement = 'bottom';
            const available = Math.max(88, Math.floor(spaceBelow));
            maxHeight = available;
            top = Math.min(triggerRect.bottom + gap, Math.max(viewportBounds.top, viewportBounds.bottom - available));
        }

        const maxWidth = Math.max(160, Math.floor(viewportBounds.right - viewportBounds.left));
        const effectiveWidth = Math.min(naturalWidth, maxWidth);
        let left = triggerRect.right - effectiveWidth;
        left = Math.min(left, viewportBounds.right - effectiveWidth);
        left = Math.max(viewportBounds.left, left);

        return {
            top: Math.round(top),
            left: Math.round(left),
            maxHeight,
            maxWidth,
            placement
        };
    },

    _getContextualMenuViewportBounds: function (popover) {
        const margin = 8;
        const vv = window.visualViewport;
        const vvLeft = vv ? vv.offsetLeft : 0;
        const vvTop = vv ? vv.offsetTop : 0;
        const vvWidth = vv ? vv.width : window.innerWidth;
        const vvHeight = vv ? vv.height : window.innerHeight;

        let top = vvTop + margin;
        let bottom = vvTop + vvHeight - margin;
        const isInDialog = Boolean(popover && popover.closest('.modal-dialog-custom, [role="dialog"]'));
        if (!isInDialog) {
            const topChrome = document.querySelector('.app-top-chrome');
            if (topChrome) {
                const r = topChrome.getBoundingClientRect();
                if (r.height > 0 && r.bottom > 0 && r.top <= 4) {
                    top = Math.max(top, r.bottom + margin);
                }
            }
            const mobileHeader = document.querySelector('.app-mobile-header');
            if (mobileHeader && getComputedStyle(mobileHeader).display !== 'none') {
                const r = mobileHeader.getBoundingClientRect();
                if (r.height > 0 && r.bottom > 0 && r.top <= 4) {
                    top = Math.max(top, r.bottom + margin);
                }
            }
            const stickySaveBar = document.querySelector('.recipe-edit-bottom-actions');
            if (stickySaveBar && ['fixed', 'sticky'].includes(getComputedStyle(stickySaveBar).position)) {
                const r = stickySaveBar.getBoundingClientRect();
                if (r.height > 0 && r.top < bottom) {
                    bottom = Math.min(bottom, r.top - margin);
                }
            }
        }

        return {
            left: vvLeft + margin,
            top,
            right: vvLeft + vvWidth - margin,
            bottom: Math.max(top + 44, bottom)
        };
    },

    _resetContextualMenuStyles: function (popover) {
        if (!popover) return;
        popover.style.position = '';
        popover.style.top = '';
        popover.style.left = '';
        popover.style.right = '';
        popover.style.bottom = '';
        popover.style.maxHeight = '';
        popover.style.maxWidth = '';
        popover.style.overflowY = '';
        popover.style.zIndex = '';
        popover.removeAttribute('data-popover-placement');
    },

    positionContextualMenu: function (popover) {
        if (!popover || !popover.isConnected) return;
        if (popover.classList.contains('weekly-more-actions-menu') && !popover.classList.contains('is-open')) {
            this._resetContextualMenuStyles(popover);
            return;
        }

        const anchor = popover.closest('.ingredient-row-menu-anchor, .shopping-header-more, .weekly-more-actions') || popover.parentElement;
        const trigger = anchor
            ? anchor.querySelector('button[aria-haspopup="menu"], .ingredient-row-menu-btn, .shopping-header-more-btn, .weekly-more-actions-toggle, .todo-list-menu-btn')
            : popover.previousElementSibling;
        if (!trigger || !trigger.isConnected) return;

        popover.style.position = 'fixed';
        popover.style.top = '0px';
        popover.style.left = '0px';
        popover.style.right = 'auto';
        popover.style.bottom = 'auto';
        popover.style.maxHeight = '';
        popover.style.overflowY = '';
        popover.style.zIndex = '1100';

        const bounds = this._getContextualMenuViewportBounds(popover);
        const maxWidth = Math.max(160, Math.floor(bounds.right - bounds.left));
        popover.style.maxWidth = `${maxWidth}px`;

        const triggerRect = trigger.getBoundingClientRect();
        const menuSize = {
            width: popover.offsetWidth,
            height: popover.scrollHeight
        };

        const placement = this.computeContextualMenuPlacement(triggerRect, menuSize, bounds, 4);
        popover.style.top = `${placement.top}px`;
        popover.style.left = `${placement.left}px`;
        popover.style.maxWidth = `${placement.maxWidth}px`;
        if (placement.maxHeight !== null) {
            popover.style.maxHeight = `${placement.maxHeight}px`;
            popover.style.overflowY = 'auto';
        } else {
            popover.style.maxHeight = '';
            popover.style.overflowY = '';
        }
        popover.setAttribute('data-popover-placement', placement.placement);
    },

    positionAllOpenContextualMenus: function () {
        if (typeof document === 'undefined') return;
        const menus = document.querySelectorAll('.ingredient-row-menu-popover, .weekly-more-actions-menu.is-open');
        menus.forEach((menu) => this.positionContextualMenu(menu));
    },

    initContextualMenuPositioner: function () {
        if (typeof document === 'undefined' || typeof MutationObserver === 'undefined' || this._contextualMenuObserver) return;

        const schedulePosition = (el) => {
            this.positionContextualMenu(el);
            if (typeof requestAnimationFrame === 'function') {
                requestAnimationFrame(() => this.positionContextualMenu(el));
            }
        };

        this._contextualMenuObserver = new MutationObserver((mutations) => {
            for (const m of mutations) {
                if (m.type === 'childList') {
                    for (const node of m.addedNodes) {
                        if (node.nodeType !== 1) continue;
                        if (node.matches && node.matches('.ingredient-row-menu-popover, .weekly-more-actions-menu.is-open')) {
                            schedulePosition(node);
                        } else if (node.querySelectorAll) {
                            node.querySelectorAll('.ingredient-row-menu-popover, .weekly-more-actions-menu.is-open')
                                .forEach(schedulePosition);
                        }
                    }
                } else if (m.type === 'attributes' && m.target && m.target.classList) {
                    if (m.target.classList.contains('weekly-more-actions-menu')) {
                        if (m.target.classList.contains('is-open')) {
                            schedulePosition(m.target);
                        } else {
                            this._resetContextualMenuStyles(m.target);
                        }
                    }
                }
            }
        });

        const startObserving = () => {
            if (!document.body) return;
            this._contextualMenuObserver.observe(document.body, {
                childList: true,
                subtree: true,
                attributes: true,
                attributeFilter: ['class']
            });
            this.positionAllOpenContextualMenus();
        };

        if (document.body) {
            startObserving();
        } else {
            document.addEventListener('DOMContentLoaded', startObserving, { once: true });
        }

        this._contextualMenuRepositionHandler = () => {
            this.positionAllOpenContextualMenus();
        };
        window.addEventListener('resize', this._contextualMenuRepositionHandler, { passive: true });
        window.addEventListener('scroll', this._contextualMenuRepositionHandler, { capture: true, passive: true });
        if (window.visualViewport) {
            window.visualViewport.addEventListener('resize', this._contextualMenuRepositionHandler, { passive: true });
            window.visualViewport.addEventListener('scroll', this._contextualMenuRepositionHandler, { passive: true });
        }
    },

    autoResizeInstructionTextareas: function () {
        if (typeof document === 'undefined') return;
        try {
            const hosts = document.querySelectorAll('fluent-text-area.instruction-auto-textarea, textarea.instruction-auto-textarea, fluent-text-area.phew-auto-textarea, textarea.phew-auto-textarea');
            hosts.forEach(host => {
                const textarea = host.tagName === 'TEXTAREA'
                    ? host
                    : (host.shadowRoot && host.shadowRoot.querySelector('textarea')) || host.querySelector('textarea');
                if (!textarea) return;

                const resize = () => {
                    textarea.style.height = 'auto';
                    textarea.style.overflowY = 'hidden';
                    const nextHeight = Math.max(60, textarea.scrollHeight);
                    textarea.style.height = nextHeight + 'px';
                };

                if (!textarea.dataset.phewAutoResizeBound) {
                    textarea.dataset.phewAutoResizeBound = 'true';
                    textarea.addEventListener('input', resize);
                }

                resize();
                if (typeof requestAnimationFrame === 'function') {
                    requestAnimationFrame(resize);
                }
            });
        } catch (err) {
            console.debug('autoResizeInstructionTextareas misslyckades:', err);
        }
    }
};

if (typeof document !== 'undefined' && window.phew && typeof window.phew.initContextualMenuPositioner === 'function') {
    window.phew.initContextualMenuPositioner();
}

