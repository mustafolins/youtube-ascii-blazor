(() => {
    'use strict';

    const studio = (window.__asciiStudio = window.__asciiStudio || {});
    const { TERMINAL_BG, PAPER_BASE, PAPER_SHADE, EMA_ALPHA } = studio.config;
    const { setAmbientBackdrop } = studio.color;
    const { applyMonoSizing, ensureResizeListener, setLastMonoRender, clearLastMonoRender } = studio.layout;

    // =========================================================================
    // Monochrome Palettes & Reusable Underlay State
    // =========================================================================

    const MONO_THEME_HUES = {
        phosphorgreen: { base: [6, 15, 10], tint: [46, 224, 96], ambientMax: [22, 68, 38] },
        ambercrt: { base: [16, 11, 5], tint: [235, 162, 24], ambientMax: [68, 44, 14] },
        classicwhite: { base: [12, 16, 22], tint: [195, 210, 226], ambientMax: [48, 58, 72] },
        lightpaper: { base: PAPER_BASE, tint: PAPER_SHADE, ambientMax: [231, 225, 213] }
    };

    // Cached ImageData for zero-allocation Mono underlay rendering, keyed by (canvas, cols, rows).
    let monoUnderlayImageDataCache = { canvas: null, cols: 0, rows: 0, imageData: null };

    // Cached ramp -> normalized intensity [0..1] map for zero-allocation Mono underlay rendering.
    let cachedRampKey = '';
    let cachedRampMap = null;

    // Temporal EMA state for flicker-free monochrome Adaptive Ambient transitions.
    let emaMono = null;

    function getRampIntensityMap(rampChars) {
        const safeRamp = rampChars && rampChars.length > 1 ? rampChars : ' .:-=+*#%@';
        if (cachedRampKey === safeRamp && cachedRampMap) {
            return cachedRampMap;
        }
        const map = new Map();
        const maxIdx = safeRamp.length - 1;
        for (let i = 0; i < safeRamp.length; i++) {
            map.set(safeRamp.charCodeAt(i), i / maxIdx);
        }
        cachedRampKey = safeRamp;
        cachedRampMap = map;
        return map;
    }

    // =========================================================================
    // Monochrome Text & Underlay Renderer
    // =========================================================================

    function renderMono(
        preElement,
        underlayCanvas,
        viewportScreen,
        text,
        cols,
        rows,
        themeName,
        rampChars,
        backgroundMode,
        backlightStrength
    ) {
        if (!preElement) return;
        ensureResizeListener();

        const safeCols = Math.max(1, cols || 120);
        const safeRows = Math.max(1, rows || 30);
        const mode = (backgroundMode || 'backlight').toLowerCase();
        const themeKey = (themeName || 'phosphorgreen').toLowerCase();
        const mix = Math.max(0, Math.min(1, (backlightStrength ?? 45) / 100));
        const palette = MONO_THEME_HUES[themeKey] || MONO_THEME_HUES.phosphorgreen;
        const isLightPaper = themeKey === 'lightpaper';

        setLastMonoRender(preElement, viewportScreen, safeCols, safeRows);

        applyMonoSizing(preElement, viewportScreen, safeCols, safeRows);
        preElement.textContent = text || '';

        if (!underlayCanvas) {
            setAmbientBackdrop(viewportScreen, null);
            return;
        }

        if (mode === 'terminal' || mix <= 0.001 || !text) {
            underlayCanvas.classList.add('is-hidden');
            setAmbientBackdrop(viewportScreen, null);
            return;
        }

        const rampMap = getRampIntensityMap(rampChars);

        if (mode === 'ambient') {
            underlayCanvas.classList.add('is-hidden');

            let sum = 0;
            let count = 0;
            for (let i = 0; i < text.length; i++) {
                const code = text.charCodeAt(i);
                if (code === 10) continue;
                const intensity = rampMap.get(code) ?? 0;
                sum += isLightPaper ? (1 - intensity) : intensity;
                count++;
            }
            const mean = count > 0 ? sum / count : 0;
            emaMono = emaMono === null ? mean : (EMA_ALPHA * mean + (1 - EMA_ALPHA) * emaMono);
            const t = Math.max(0, Math.min(1, emaMono * mix * 1.15));
            const r = Math.round(palette.base[0] + (palette.ambientMax[0] - palette.base[0]) * t);
            const g = Math.round(palette.base[1] + (palette.ambientMax[1] - palette.base[1]) * t);
            const b = Math.round(palette.base[2] + (palette.ambientMax[2] - palette.base[2]) * t);
            setAmbientBackdrop(viewportScreen, `rgb(${r},${g},${b})`);
            return;
        }

        // Backlight (smooth phosphor bloom / soft paper shading) or Cell Tint (crisp ANSI blocks).
        setAmbientBackdrop(viewportScreen, null);
        underlayCanvas.classList.remove('is-hidden');
        underlayCanvas.classList.toggle('is-pixelated', mode === 'celltint');

        let resized = false;
        if (underlayCanvas.width !== safeCols || underlayCanvas.height !== safeRows) {
            underlayCanvas.width = safeCols;
            underlayCanvas.height = safeRows;
            resized = true;
        }

        const uCtx = underlayCanvas.getContext('2d', { alpha: false });
        if (!uCtx) return;

        if (
            resized ||
            monoUnderlayImageDataCache.canvas !== underlayCanvas ||
            monoUnderlayImageDataCache.cols !== safeCols ||
            monoUnderlayImageDataCache.rows !== safeRows ||
            !monoUnderlayImageDataCache.imageData
        ) {
            monoUnderlayImageDataCache.canvas = underlayCanvas;
            monoUnderlayImageDataCache.cols = safeCols;
            monoUnderlayImageDataCache.rows = safeRows;
            monoUnderlayImageDataCache.imageData = uCtx.createImageData(safeCols, safeRows);
        }

        const imgData = monoUnderlayImageDataCache.imageData;
        const data = imgData.data;
        const baseR = palette.base[0];
        const baseG = palette.base[1];
        const baseB = palette.base[2];
        const tintR = palette.tint[0];
        const tintG = palette.tint[1];
        const tintB = palette.tint[2];
        const scale = isLightPaper ? (mix * 0.55) : (mix * 0.52);

        let row = 0;
        let col = 0;
        for (let i = 0; i < text.length && row < safeRows; i++) {
            const code = text.charCodeAt(i);
            if (code === 10) {
                // Pad any remaining cells on this row with base color.
                while (col < safeCols) {
                    const p = (row * safeCols + col) * 4;
                    data[p] = baseR;
                    data[p + 1] = baseG;
                    data[p + 2] = baseB;
                    data[p + 3] = 255;
                    col++;
                }
                row++;
                col = 0;
                continue;
            }
            if (col < safeCols) {
                const intensity = rampMap.get(code) ?? 0;
                const w = intensity * scale;
                const p = (row * safeCols + col) * 4;
                data[p] = Math.round(baseR + (tintR - baseR) * w);
                data[p + 1] = Math.round(baseG + (tintG - baseG) * w);
                data[p + 2] = Math.round(baseB + (tintB - baseB) * w);
                data[p + 3] = 255;
                col++;
            }
        }
        // Fill any trailing pixels cleanly.
        for (let rIdx = row; rIdx < safeRows; rIdx++) {
            for (let cIdx = (rIdx === row ? col : 0); cIdx < safeCols; cIdx++) {
                const p = (rIdx * safeCols + cIdx) * 4;
                data[p] = baseR;
                data[p + 1] = baseG;
                data[p + 2] = baseB;
                data[p + 3] = 255;
            }
        }

        uCtx.putImageData(imgData, 0, 0);
    }

    function clearMono(preElement, underlayCanvas) {
        clearLastMonoRender();
        emaMono = null;
        monoUnderlayImageDataCache = { canvas: null, cols: 0, rows: 0, imageData: null };

        if (preElement) {
            preElement.textContent = '';
            preElement.dataset.asciiSizing = '';
        }
        if (underlayCanvas) {
            underlayCanvas.classList.add('is-hidden');
            const uCtx = underlayCanvas.getContext('2d', { alpha: false });
            if (uCtx) {
                uCtx.fillStyle = TERMINAL_BG;
                uCtx.fillRect(0, 0, underlayCanvas.width, underlayCanvas.height);
            }
        }
    }

    // =========================================================================
    // Module Exports
    // =========================================================================

    studio.mono = {
        renderMono,
        clearMono
    };
})();
