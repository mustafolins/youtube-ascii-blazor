(() => {
    'use strict';

    const studio = (window.__asciiStudio = window.__asciiStudio || {});

    // =========================================================================
    // Browser Utilities & Global Keyboard Shortcuts
    // =========================================================================

    let shortcutDotNetRef = null;
    let shortcutHandler = null;
    let fullscreenChangeHandler = null;
    let escapeSyncTimer = null;

    function isFullscreenActive() {
        return Boolean(document.fullscreenElement || document.webkitFullscreenElement);
    }

    function clearEscapeSyncTimer() {
        if (escapeSyncTimer !== null) {
            clearTimeout(escapeSyncTimer);
            escapeSyncTimer = null;
        }
    }

    function notifyFullscreenState() {
        if (!shortcutDotNetRef) return;
        shortcutDotNetRef
            .invokeMethodAsync('HandleFullscreenChangedAsync', isFullscreenActive())
            .catch(() => {});
    }

    async function toggleFullscreen(element) {
        if (!element) return false;
        try {
            if (isFullscreenActive()) {
                if (document.exitFullscreen) {
                    await document.exitFullscreen();
                    return false;
                }
                if (document.webkitExitFullscreen) {
                    await document.webkitExitFullscreen();
                    return false;
                }
            }
            if (element.requestFullscreen) {
                await element.requestFullscreen();
                return true;
            }
            if (element.webkitRequestFullscreen) {
                await element.webkitRequestFullscreen();
                return true;
            }
        } catch {
            // Fullscreen may be blocked by browser policy.
        }
        return isFullscreenActive();
    }

    async function copyText(text) {
        if (!text) return false;
        try {
            if (navigator.clipboard && navigator.clipboard.writeText) {
                await navigator.clipboard.writeText(text);
                return true;
            }
        } catch {
            // Fallback below.
        }

        try {
            const ta = document.createElement('textarea');
            ta.value = text;
            ta.setAttribute('readonly', '');
            ta.style.position = 'fixed';
            ta.style.opacity = '0';
            ta.style.pointerEvents = 'none';
            document.body.appendChild(ta);
            ta.select();
            const ok = document.execCommand('copy');
            document.body.removeChild(ta);
            return Boolean(ok);
        } catch {
            return false;
        }
    }

    function downloadText(filename, text) {
        if (!text) return;
        const safeName = filename && filename.trim() ? filename.trim() : 'ascii-frame.txt';
        const blob = new Blob([text], { type: 'text/plain;charset=utf-8' });
        const url = URL.createObjectURL(blob);
        const a = document.createElement('a');
        a.href = url;
        a.download = safeName;
        a.style.display = 'none';
        document.body.appendChild(a);
        a.click();
        document.body.removeChild(a);
        setTimeout(() => URL.revokeObjectURL(url), 1000);
    }

    function isEditableTarget(target) {
        if (!target) return false;
        const tag = (target.tagName || '').toUpperCase();
        if (tag === 'INPUT' || tag === 'TEXTAREA' || tag === 'SELECT') {
            return true;
        }
        return Boolean(target.isContentEditable);
    }

    function unregisterShortcuts() {
        clearEscapeSyncTimer();
        if (shortcutHandler) {
            window.removeEventListener('keydown', shortcutHandler);
            shortcutHandler = null;
        }
        if (fullscreenChangeHandler) {
            document.removeEventListener('fullscreenchange', fullscreenChangeHandler);
            document.removeEventListener('webkitfullscreenchange', fullscreenChangeHandler);
            fullscreenChangeHandler = null;
        }
        shortcutDotNetRef = null;
    }

    function registerShortcuts(dotNetRef) {
        unregisterShortcuts();
        if (!dotNetRef) return;

        shortcutDotNetRef = dotNetRef;
        fullscreenChangeHandler = () => {
            clearEscapeSyncTimer();
            notifyFullscreenState();
        };
        document.addEventListener('fullscreenchange', fullscreenChangeHandler);
        document.addEventListener('webkitfullscreenchange', fullscreenChangeHandler);

        shortcutHandler = (e) => {
            if (!shortcutDotNetRef) return;

            if (e.key === 'Escape' && isFullscreenActive()) {
                // Do not preventDefault: let the browser exit fullscreen natively,
                // then re-sync state on the next tick in case fullscreenchange is skipped.
                clearEscapeSyncTimer();
                escapeSyncTimer = setTimeout(() => {
                    escapeSyncTimer = null;
                    notifyFullscreenState();
                }, 0);
                return;
            }

            if (e.ctrlKey || e.metaKey || e.altKey) return;
            if (isEditableTarget(e.target)) return;

            let action = null;
            if (e.code === 'Space') {
                action = 'togglePlay';
            } else if (e.key === 'f' || e.key === 'F') {
                action = 'fullscreen';
            } else if (e.key === 'c' || e.key === 'C') {
                action = 'copy';
            } else if (e.key === 'm' || e.key === 'M') {
                action = 'toggleMute';
            }

            if (action) {
                e.preventDefault();
                shortcutDotNetRef.invokeMethodAsync('HandleShortcutAsync', action).catch(() => {});
            }
        };

        window.addEventListener('keydown', shortcutHandler);
    }

    studio.browser = {
        toggleFullscreen,
        copyText,
        downloadText,
        registerShortcuts,
        unregisterShortcuts
    };
})();
