(() => {
    'use strict';

    const studio = window.__asciiStudio;
    const { config, color, layout, webgl, canvas2d, mono, browser } = studio;

    // =========================================================================
    // Per-Canvas Backend Selection & Lifecycle
    // =========================================================================

    // Per-canvas rendering backend state (WeakMap so detached canvases GC cleanly).
    // CRITICAL: Never call getContext('2d') on a canvas that will use WebGL2.
    const canvasStates = new WeakMap();

    function getOrInitCanvasState(canvasElement) {
        let state = canvasStates.get(canvasElement);
        if (state) {
            if (state.backend === 'webgl2') {
                webgl.ensureResources(state);
            }
            return state;
        }

        state = webgl.createState(canvasElement);
        if (state) {
            canvasStates.set(canvasElement, state);
            return state;
        }

        // WebGL2 unavailable: fall back cleanly to 2D Canvas.
        let ctx2d = null;
        try {
            ctx2d = canvasElement.getContext('2d', { alpha: false });
        } catch {
            ctx2d = null;
        }
        state = {
            backend: ctx2d ? '2d' : 'none',
            gl: null,
            ctx2d
        };
        canvasStates.set(canvasElement, state);
        return state;
    }

    function getRendererBackend(canvasElement) {
        if (!canvasElement) return 'none';
        const state = canvasStates.get(canvasElement);
        return state ? state.backend : 'none';
    }

    // =========================================================================
    // TrueColor Canvas Orchestration & Clear
    // =========================================================================

    function renderColor(
        canvasElement,
        viewportScreen,
        text,
        rgbBytes,
        cols,
        rows,
        backgroundMode,
        backlightStrength
    ) {
        if (!canvasElement || !text) return;

        const safeCols = Math.max(1, cols || 120);
        const safeRows = Math.max(1, rows || 30);
        const mode = (backgroundMode || 'backlight').toLowerCase();
        const mix = Math.max(0, Math.min(1, (backlightStrength ?? 45) / 100));

        const bounds = layout.getContainerBounds(canvasElement, viewportScreen);
        const charWidthRatio = layout.getCharWidthRatio();
        const fontSize = layout.computeOptimalFontSize(bounds, safeCols, safeRows);

        const cellW = fontSize * charWidthRatio;
        const cellH = fontSize * config.LINE_HEIGHT_RATIO;
        const cssWidth = Math.max(1, Math.ceil(safeCols * cellW));
        const cssHeight = Math.max(1, Math.ceil(safeRows * cellH));
        const dpr = Math.min(window.devicePixelRatio || 1, 2);
        const backingW = Math.max(1, Math.round(cssWidth * dpr));
        const backingH = Math.max(1, Math.round(cssHeight * dpr));

        const cssWidthStr = `${cssWidth}px`;
        const cssHeightStr = `${cssHeight}px`;
        if (canvasElement.width !== backingW || canvasElement.height !== backingH) {
            canvasElement.width = backingW;
            canvasElement.height = backingH;
        }
        if (canvasElement.style.width !== cssWidthStr) {
            canvasElement.style.width = cssWidthStr;
        }
        if (canvasElement.style.height !== cssHeightStr) {
            canvasElement.style.height = cssHeightStr;
        }

        const state = getOrInitCanvasState(canvasElement);
        const bytes = color.normalizeRgbBytes(rgbBytes);
        const pixelCount = safeCols * safeRows;
        const hasRgb = bytes !== null && bytes.length >= pixelCount * 3;

        if (state.backend === 'webgl2') {
            webgl.render(
                state,
                viewportScreen,
                text,
                bytes,
                hasRgb,
                safeCols,
                safeRows,
                mode,
                mix,
                fontSize,
                cellW,
                cellH,
                dpr,
                backingW,
                backingH
            );
            return;
        }

        if (state.backend === '2d') {
            canvas2d.render(
                state.ctx2d,
                viewportScreen,
                text,
                bytes,
                hasRgb,
                safeCols,
                safeRows,
                mode,
                mix,
                fontSize,
                cellW,
                cellH,
                cssWidth,
                cssHeight,
                dpr
            );
        }
    }

    function enqueueMono(
        preElement,
        underlayCanvas,
        viewportScreen,
        text,
        cols,
        rows,
        theme,
        rampChars,
        backgroundMode,
        backlightStrength,
        timestampMs,
        targetFps,
        generation
    ) {
        const jb = studio.jitterBuffer;
        if (jb && typeof jb.enqueueMono === 'function') {
            jb.enqueueMono(
                preElement,
                underlayCanvas,
                viewportScreen,
                text,
                cols,
                rows,
                theme,
                rampChars,
                backgroundMode,
                backlightStrength,
                timestampMs,
                targetFps,
                generation
            );
            return;
        }
        mono.renderMono(
            preElement,
            underlayCanvas,
            viewportScreen,
            text,
            cols,
            rows,
            theme,
            rampChars,
            backgroundMode,
            backlightStrength
        );
    }

    function enqueueColor(
        canvasElement,
        viewportScreen,
        text,
        rgbBytes,
        cols,
        rows,
        backgroundMode,
        backlightStrength,
        timestampMs,
        targetFps,
        generation
    ) {
        const jb = studio.jitterBuffer;
        if (jb && typeof jb.enqueueColor === 'function') {
            jb.enqueueColor(
                canvasElement,
                viewportScreen,
                text,
                rgbBytes,
                cols,
                rows,
                backgroundMode,
                backlightStrength,
                timestampMs,
                targetFps,
                generation
            );
            return;
        }
        renderColor(
            canvasElement,
            viewportScreen,
            text,
            rgbBytes,
            cols,
            rows,
            backgroundMode,
            backlightStrength
        );
    }

    function flushBuffer() {
        const jb = studio.jitterBuffer;
        if (jb && typeof jb.flush === 'function') {
            jb.flush();
        }
    }

    function getBufferStats() {
        const jb = studio.jitterBuffer;
        if (jb && typeof jb.getStats === 'function') {
            return jb.getStats();
        }
        return { queuedFrames: 0, droppedFrames: 0, generation: 0 };
    }

    function clear(preElement, underlayCanvas, canvasElement, viewportScreen) {
        flushBuffer();
        color.resetAmbientRgb();
        color.setAmbientBackdrop(viewportScreen, null);
        mono.clearMono(preElement, underlayCanvas);

        if (canvasElement) {
            const state = canvasStates.get(canvasElement);
            if (!state) {
                // Never call getContext('2d') on an uninitialized canvas so WebGL2 remains available.
                return;
            }
            if (state.backend === 'webgl2') {
                webgl.clear(state, canvasElement);
            } else if (state.backend === '2d' && state.ctx2d) {
                canvas2d.clear(state.ctx2d, canvasElement);
            }
        }
    }

    // =========================================================================
    // Public Facade
    // =========================================================================

    window.asciiRenderer = {
        renderMono: mono.renderMono,
        renderColor,
        enqueueMono,
        enqueueColor,
        flushBuffer,
        getBufferStats,
        clear,
        getRendererBackend,
        toggleFullscreen: browser.toggleFullscreen,
        copyText: browser.copyText,
        downloadText: browser.downloadText,
        registerShortcuts: browser.registerShortcuts,
        unregisterShortcuts: browser.unregisterShortcuts
    };
})();
