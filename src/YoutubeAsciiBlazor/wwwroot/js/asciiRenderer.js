(() => {
    'use strict';

    const MONO_FONT_STACK = "'JetBrains Mono', 'Fira Code', 'Cascadia Code', ui-monospace, SFMono-Regular, Menlo, Monaco, Consolas, monospace";
    const BG_COLOR = '#05070a';
    const LINE_HEIGHT_RATIO = 1.18;

    let cachedCharWidthRatio = null;
    let shortcutDotNetRef = null;
    let shortcutHandler = null;
    let lastMonoRender = null;
    let resizeBound = false;

    function getCharWidthRatio() {
        if (cachedCharWidthRatio !== null) {
            return cachedCharWidthRatio;
        }
        try {
            const canvas = document.createElement('canvas');
            const ctx = canvas.getContext('2d');
            if (ctx) {
                ctx.font = `100px ${MONO_FONT_STACK}`;
                const sample = 'MMMMMMMMMM';
                const measured = ctx.measureText(sample).width / sample.length;
                if (measured > 20 && measured < 90) {
                    cachedCharWidthRatio = measured / 100;
                    return cachedCharWidthRatio;
                }
            }
        } catch {
            // Fall through to standard monospace glyph aspect ratio.
        }
        cachedCharWidthRatio = 0.6;
        return cachedCharWidthRatio;
    }

    function getContainerBounds(element) {
        const container = element.parentElement || element;
        const rect = container.getBoundingClientRect();
        const style = window.getComputedStyle(container);
        const padX = (parseFloat(style.paddingLeft) || 0) + (parseFloat(style.paddingRight) || 0);
        const padY = (parseFloat(style.paddingTop) || 0) + (parseFloat(style.paddingBottom) || 0);
        return {
            width: Math.max(240, rect.width - padX - 4),
            height: Math.max(140, rect.height - padY - 4)
        };
    }

    function computeOptimalFontSize(bounds, cols, rows) {
        const safeCols = Math.max(1, cols || 120);
        const safeRows = Math.max(1, rows || 30);
        const charWidthRatio = getCharWidthRatio();

        const byWidth = bounds.width / (safeCols * charWidthRatio);
        const byHeight = bounds.height / (safeRows * LINE_HEIGHT_RATIO);
        const raw = Math.min(byWidth, byHeight, 24);
        // Floor to 0.25px increments so horizontal overflow never happens.
        return Math.max(4, Math.floor(raw * 4) / 4);
    }

    function applyMonoSizing(preElement, cols, rows) {
        if (!preElement) return;
        const bounds = getContainerBounds(preElement);
        const fontSize = computeOptimalFontSize(bounds, cols, rows);
        const key = `${fontSize}:${LINE_HEIGHT_RATIO}`;
        if (preElement.dataset.asciiSizing !== key) {
            preElement.style.fontSize = `${fontSize}px`;
            preElement.style.lineHeight = `${LINE_HEIGHT_RATIO}`;
            preElement.dataset.asciiSizing = key;
        }
    }

    function ensureResizeListener() {
        if (resizeBound) return;
        resizeBound = true;
        window.addEventListener('resize', () => {
            if (lastMonoRender && lastMonoRender.el && lastMonoRender.el.isConnected) {
                lastMonoRender.el.dataset.asciiSizing = '';
                applyMonoSizing(lastMonoRender.el, lastMonoRender.cols, lastMonoRender.rows);
            }
        }, { passive: true });
    }

    function renderMono(preElement, text, cols, rows) {
        if (!preElement) return;
        ensureResizeListener();

        const safeCols = cols || 120;
        const safeRows = rows || 30;
        lastMonoRender = { el: preElement, cols: safeCols, rows: safeRows };

        applyMonoSizing(preElement, safeCols, safeRows);
        preElement.textContent = text || '';
    }

    function normalizeRgbBytes(rgbBytes) {
        if (!rgbBytes) return null;
        if (rgbBytes instanceof Uint8Array) return rgbBytes;
        if (ArrayBuffer.isView(rgbBytes)) {
            return new Uint8Array(rgbBytes.buffer, rgbBytes.byteOffset, rgbBytes.byteLength);
        }
        if (Array.isArray(rgbBytes)) {
            return Uint8Array.from(rgbBytes);
        }
        if (typeof rgbBytes === 'string' && rgbBytes.length > 0) {
            // Fallback if ever serialized as base64 string.
            try {
                const bin = atob(rgbBytes);
                const out = new Uint8Array(bin.length);
                for (let i = 0; i < bin.length; i++) {
                    out[i] = bin.charCodeAt(i);
                }
                return out;
            } catch {
                return null;
            }
        }
        return null;
    }

    function renderColor(canvasElement, text, rgbBytes, cols, rows) {
        if (!canvasElement || !text) return;

        const safeCols = Math.max(1, cols || 120);
        const safeRows = Math.max(1, rows || 30);
        const bounds = getContainerBounds(canvasElement);
        const charWidthRatio = getCharWidthRatio();
        const fontSize = computeOptimalFontSize(bounds, safeCols, safeRows);

        const cellW = fontSize * charWidthRatio;
        const cellH = fontSize * LINE_HEIGHT_RATIO;
        const cssWidth = Math.max(1, Math.ceil(safeCols * cellW));
        const cssHeight = Math.max(1, Math.ceil(safeRows * cellH));
        const dpr = Math.min(window.devicePixelRatio || 1, 2);
        const backingW = Math.max(1, Math.round(cssWidth * dpr));
        const backingH = Math.max(1, Math.round(cssHeight * dpr));

        if (canvasElement.width !== backingW || canvasElement.height !== backingH) {
            canvasElement.width = backingW;
            canvasElement.height = backingH;
            canvasElement.style.width = `${cssWidth}px`;
            canvasElement.style.height = `${cssHeight}px`;
        }

        const ctx = canvasElement.getContext('2d', { alpha: false });
        if (!ctx) return;

        ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
        ctx.fillStyle = BG_COLOR;
        ctx.fillRect(0, 0, cssWidth, cssHeight);

        ctx.font = `${fontSize}px ${MONO_FONT_STACK}`;
        ctx.textBaseline = 'top';

        const bytes = normalizeRgbBytes(rgbBytes);
        const hasRgb = bytes !== null && bytes.length >= safeCols * safeRows * 3;
        const lines = text.split('\n');
        const rowLimit = Math.min(safeRows, lines.length);

        let lastFill = '';
        if (!hasRgb) {
            ctx.fillStyle = '#e6edf3';
            lastFill = '#e6edf3';
        }

        for (let r = 0; r < rowLimit; r++) {
            const line = lines[r];
            const colLimit = Math.min(safeCols, line.length);
            const y = r * cellH;
            const rowBase = r * safeCols;

            for (let c = 0; c < colLimit; c++) {
                const ch = line.charAt(c);
                if (ch === ' ') continue;

                if (hasRgb) {
                    const idx = (rowBase + c) * 3;
                    const fill = `rgb(${bytes[idx]},${bytes[idx + 1]},${bytes[idx + 2]})`;
                    if (fill !== lastFill) {
                        ctx.fillStyle = fill;
                        lastFill = fill;
                    }
                }

                ctx.fillText(ch, c * cellW, y);
            }
        }
    }

    function clear(preElement, canvasElement) {
        lastMonoRender = null;
        if (preElement) {
            preElement.textContent = '';
            preElement.dataset.asciiSizing = '';
        }
        if (canvasElement) {
            const ctx = canvasElement.getContext('2d', { alpha: false });
            if (ctx) {
                ctx.setTransform(1, 0, 0, 1, 0, 0);
                ctx.fillStyle = BG_COLOR;
                ctx.fillRect(0, 0, canvasElement.width, canvasElement.height);
            }
        }
    }

    async function toggleFullscreen(element) {
        if (!element) return false;
        try {
            if (document.fullscreenElement) {
                await document.exitFullscreen();
                return false;
            }
            if (element.requestFullscreen) {
                await element.requestFullscreen();
                return true;
            }
        } catch {
            // Fullscreen may be blocked by browser policy.
        }
        return Boolean(document.fullscreenElement);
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
        if (shortcutHandler) {
            window.removeEventListener('keydown', shortcutHandler);
            shortcutHandler = null;
        }
        shortcutDotNetRef = null;
    }

    function registerShortcuts(dotNetRef) {
        unregisterShortcuts();
        if (!dotNetRef) return;

        shortcutDotNetRef = dotNetRef;
        shortcutHandler = (e) => {
            if (!shortcutDotNetRef) return;
            if (e.ctrlKey || e.metaKey || e.altKey) return;
            if (isEditableTarget(e.target)) return;

            let action = null;
            if (e.code === 'Space') {
                action = 'togglePlay';
            } else if (e.key === 'f' || e.key === 'F') {
                action = 'fullscreen';
            } else if (e.key === 'c' || e.key === 'C') {
                action = 'copy';
            }

            if (action) {
                e.preventDefault();
                shortcutDotNetRef.invokeMethodAsync('HandleShortcutAsync', action).catch(() => {});
            }
        };

        window.addEventListener('keydown', shortcutHandler);
    }

    window.asciiRenderer = {
        renderMono,
        renderColor,
        clear,
        toggleFullscreen,
        copyText,
        downloadText,
        registerShortcuts,
        unregisterShortcuts
    };
})();
