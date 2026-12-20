(() => {
    'use strict';

    const studio = (window.__asciiStudio = window.__asciiStudio || {});

    // =========================================================================
    // Shared Configuration & Theme Constants
    // =========================================================================

    const MONO_FONT_STACK = "'JetBrains Mono', 'Fira Code', 'Cascadia Code', ui-monospace, SFMono-Regular, Menlo, Monaco, Consolas, monospace";
    const FONT_WEIGHT = '600';
    const TERMINAL_BG = '#05070a';
    const BACKLIGHT_FLOOR = [11, 15, 20]; // Subtle dark slate floor (#0b0f14) under backlit RGB
    const PAPER_BASE = [242, 239, 232];   // Warm cream paper (#f2efe8)
    const PAPER_SHADE = [196, 187, 171];  // Warm newsprint shadow tint
    const LINE_HEIGHT_RATIO = 1.04;
    const EMA_ALPHA = 0.10;

    // =========================================================================
    // Color & Adaptive Ambient Backdrop Helpers
    // =========================================================================

    // Temporal EMA state for flicker-free Adaptive Ambient background transitions.
    let emaRgb = null;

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

    function computeAmbientRgb(bytes, pixelCount, mix) {
        let sumR = 0;
        let sumG = 0;
        let sumB = 0;
        for (let i = 0, s = 0; i < pixelCount; i++, s += 3) {
            sumR += bytes[s];
            sumG += bytes[s + 1];
            sumB += bytes[s + 2];
        }
        const avgR = sumR / pixelCount;
        const avgG = sumG / pixelCount;
        const avgB = sumB / pixelCount;
        if (emaRgb === null) {
            emaRgb = [avgR, avgG, avgB];
        } else {
            emaRgb[0] = EMA_ALPHA * avgR + (1 - EMA_ALPHA) * emaRgb[0];
            emaRgb[1] = EMA_ALPHA * avgG + (1 - EMA_ALPHA) * emaRgb[1];
            emaRgb[2] = EMA_ALPHA * avgB + (1 - EMA_ALPHA) * emaRgb[2];
        }
        // Scale smoothed scene hue into a pleasant 12%–36% ambient backdrop range.
        const ambientScale = 0.22 + mix * 0.30;
        const ar = Math.min(96, Math.max(12, Math.round(emaRgb[0] * ambientScale)));
        const ag = Math.min(96, Math.max(14, Math.round(emaRgb[1] * ambientScale)));
        const ab = Math.min(96, Math.max(18, Math.round(emaRgb[2] * ambientScale)));
        return { r: ar, g: ag, b: ab, css: `rgb(${ar},${ag},${ab})` };
    }

    function resetAmbientRgb() {
        emaRgb = null;
    }

    function setAmbientBackdrop(viewportScreen, cssColor) {
        if (!viewportScreen) return;
        if (cssColor) {
            viewportScreen.style.setProperty('--viewport-ambient-bg', cssColor);
        } else {
            viewportScreen.style.removeProperty('--viewport-ambient-bg');
        }
    }

    // =========================================================================
    // Viewport Layout Measurement & Responsive Typography
    // =========================================================================

    let cachedCharWidthRatio = null;
    let lastMonoRender = null;
    let resizeBound = false;

    // Cached ResizeObserver bounds per viewport container (avoids per-frame forced layout reflow).
    const boundsCache = new WeakMap();
    const observedContainers = new WeakSet();
    let sharedResizeObserver = null;

    function getCharWidthRatio() {
        if (cachedCharWidthRatio !== null) {
            return cachedCharWidthRatio;
        }
        try {
            const canvas = document.createElement('canvas');
            const ctx = canvas.getContext('2d');
            if (ctx) {
                ctx.font = `${FONT_WEIGHT} 100px ${MONO_FONT_STACK}`;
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

    function measureContainerBounds(container) {
        const rect = container.getBoundingClientRect();
        const style = window.getComputedStyle(container);
        const padX = (parseFloat(style.paddingLeft) || 0) + (parseFloat(style.paddingRight) || 0);
        const padY = (parseFloat(style.paddingTop) || 0) + (parseFloat(style.paddingBottom) || 0);
        const bounds = {
            width: Math.max(240, rect.width - padX - 4),
            height: Math.max(140, rect.height - padY - 4)
        };
        boundsCache.set(container, bounds);
        return bounds;
    }

    function ensureBoundsObserver(container) {
        if (!container || observedContainers.has(container) || typeof ResizeObserver === 'undefined') {
            return;
        }
        if (!sharedResizeObserver) {
            sharedResizeObserver = new ResizeObserver((entries) => {
                for (const entry of entries) {
                    measureContainerBounds(entry.target);
                }
                if (lastMonoRender && lastMonoRender.el && lastMonoRender.el.isConnected) {
                    lastMonoRender.el.dataset.asciiSizing = '';
                    applyMonoSizing(lastMonoRender.el, lastMonoRender.viewport, lastMonoRender.cols, lastMonoRender.rows);
                }
            });
        }
        observedContainers.add(container);
        sharedResizeObserver.observe(container);
    }

    function getContainerBounds(element, viewportScreen) {
        const container = viewportScreen || element.parentElement || element;
        ensureBoundsObserver(container);
        const cached = boundsCache.get(container);
        if (cached && cached.width > 0 && cached.height > 0) {
            return cached;
        }
        return measureContainerBounds(container);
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

    function applyMonoSizing(preElement, viewportScreen, cols, rows) {
        if (!preElement) return;
        const bounds = getContainerBounds(preElement, viewportScreen);
        const fontSize = computeOptimalFontSize(bounds, cols, rows);
        const key = `${fontSize}:${LINE_HEIGHT_RATIO}:${FONT_WEIGHT}`;
        if (preElement.dataset.asciiSizing !== key) {
            preElement.style.fontSize = `${fontSize}px`;
            preElement.style.lineHeight = `${LINE_HEIGHT_RATIO}`;
            preElement.style.fontWeight = FONT_WEIGHT;
            preElement.dataset.asciiSizing = key;
        }
    }

    function ensureResizeListener() {
        if (resizeBound) return;
        resizeBound = true;
        window.addEventListener('resize', () => {
            if (lastMonoRender && lastMonoRender.el && lastMonoRender.el.isConnected) {
                if (lastMonoRender.viewport) {
                    measureContainerBounds(lastMonoRender.viewport);
                }
                lastMonoRender.el.dataset.asciiSizing = '';
                applyMonoSizing(lastMonoRender.el, lastMonoRender.viewport, lastMonoRender.cols, lastMonoRender.rows);
            }
        }, { passive: true });
    }

    function setLastMonoRender(el, viewport, cols, rows) {
        lastMonoRender = el ? { el, viewport, cols, rows } : null;
    }

    function clearLastMonoRender() {
        lastMonoRender = null;
    }

    // =========================================================================
    // Module Exports
    // =========================================================================

    studio.config = {
        MONO_FONT_STACK,
        FONT_WEIGHT,
        TERMINAL_BG,
        BACKLIGHT_FLOOR,
        PAPER_BASE,
        PAPER_SHADE,
        LINE_HEIGHT_RATIO,
        EMA_ALPHA
    };

    studio.color = {
        normalizeRgbBytes,
        computeAmbientRgb,
        resetAmbientRgb,
        setAmbientBackdrop
    };

    studio.layout = {
        getCharWidthRatio,
        measureContainerBounds,
        ensureBoundsObserver,
        getContainerBounds,
        computeOptimalFontSize,
        applyMonoSizing,
        ensureResizeListener,
        setLastMonoRender,
        clearLastMonoRender
    };
})();
