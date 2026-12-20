(() => {
    'use strict';

    const studio = (window.__asciiStudio = window.__asciiStudio || {});

    // =========================================================================
    // 2D Canvas Fallback TrueColor ASCII Renderer
    // =========================================================================

    // 256-entry foreground luminance lift LUT to break TrueColor L^2 double-attenuation.
    const FG_LIFT_LUT = new Uint8Array(256);
    for (let i = 0; i < 256; i++) {
        FG_LIFT_LUT[i] = Math.min(255, Math.round(i * 1.22 + 44));
    }

    // 5-bit quantized RGB -> CSS color string cache (cuts ctx.fillStyle string churn by ~40-70%).
    const colorStringCache = new Map();
    function getQuantizedRgbString(r, g, b) {
        const rq = r & 0xF8;
        const gq = g & 0xF8;
        const bq = b & 0xF8;
        const key = (rq << 16) | (gq << 8) | bq;
        let cached = colorStringCache.get(key);
        if (cached === undefined) {
            cached = `rgb(${rq},${gq},${bq})`;
            if (colorStringCache.size > 4096) {
                colorStringCache.clear();
            }
            colorStringCache.set(key, cached);
        }
        return cached;
    }

    // Reusable tiny offscreen canvas for O(1) GPU-scaled TrueColor Backlight / Cell Tint.
    let offscreenCanvas = null;
    let offscreenCtx = null;
    let offscreenImageData = null;

    function ensureOffscreen(cols, rows) {
        if (!offscreenCanvas) {
            offscreenCanvas = document.createElement('canvas');
        }
        if (offscreenCanvas.width !== cols || offscreenCanvas.height !== rows || !offscreenImageData) {
            offscreenCanvas.width = cols;
            offscreenCanvas.height = rows;
            offscreenCtx = offscreenCanvas.getContext('2d', { alpha: false });
            offscreenImageData = offscreenCtx ? offscreenCtx.createImageData(cols, rows) : null;
        }
        return { canvas: offscreenCanvas, ctx: offscreenCtx, imageData: offscreenImageData };
    }

    function render(
        ctx,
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
    ) {
        if (!ctx) return;

        const { MONO_FONT_STACK, FONT_WEIGHT, TERMINAL_BG, BACKLIGHT_FLOOR } = studio.config;
        const { computeAmbientRgb, setAmbientBackdrop } = studio.color;

        ctx.setTransform(dpr, 0, 0, dpr, 0, 0);

        const pixelCount = safeCols * safeRows;

        // 1. Background pass: offscreen ImageData blit (Backlight / CellTint), EMA scene hue (Ambient), or classic dark (Terminal).
        if (hasRgb && (mode === 'backlight' || mode === 'celltint') && mix > 0.001) {
            setAmbientBackdrop(viewportScreen, null);
            const { canvas: offCanvas, ctx: offCtx, imageData } = ensureOffscreen(safeCols, safeRows);
            if (offCtx && imageData) {
                const dst = imageData.data;
                const floorR = BACKLIGHT_FLOOR[0];
                const floorG = BACKLIGHT_FLOOR[1];
                const floorB = BACKLIGHT_FLOOR[2];
                // Cap effective bg lightness slightly at moderate mix so lifted glyphs always pop cleanly.
                const bgScale = mix * 0.85;
                for (let i = 0, s = 0, d = 0; i < pixelCount; i++, s += 3, d += 4) {
                    dst[d] = Math.round(floorR + (bytes[s] - floorR) * bgScale);
                    dst[d + 1] = Math.round(floorG + (bytes[s + 1] - floorG) * bgScale);
                    dst[d + 2] = Math.round(floorB + (bytes[s + 2] - floorB) * bgScale);
                    dst[d + 3] = 255;
                }
                offCtx.putImageData(imageData, 0, 0);
                ctx.imageSmoothingEnabled = mode === 'backlight';
                ctx.drawImage(offCanvas, 0, 0, cssWidth, cssHeight);
            } else {
                ctx.fillStyle = TERMINAL_BG;
                ctx.fillRect(0, 0, cssWidth, cssHeight);
            }
        } else if (hasRgb && mode === 'ambient' && mix > 0.001) {
            const ambient = computeAmbientRgb(bytes, pixelCount, mix);
            ctx.fillStyle = ambient.css;
            ctx.fillRect(0, 0, cssWidth, cssHeight);
            setAmbientBackdrop(viewportScreen, ambient.css);
        } else {
            setAmbientBackdrop(viewportScreen, null);
            ctx.fillStyle = TERMINAL_BG;
            ctx.fillRect(0, 0, cssWidth, cssHeight);
        }

        // 2. Foreground ASCII glyphs with perceptual FG lift & highlight polarity guard.
        ctx.font = `${FONT_WEIGHT} ${fontSize}px ${MONO_FONT_STACK}`;
        ctx.textBaseline = 'top';

        const lines = text.split('\n');
        const rowLimit = Math.min(safeRows, lines.length);
        const enableHighlightGuard = (mode === 'backlight' || mode === 'celltint') && mix > 0.65;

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
                    const rawR = bytes[idx];
                    const rawG = bytes[idx + 1];
                    const rawB = bytes[idx + 2];

                    let fill;
                    if (enableHighlightGuard && (0.2126 * rawR + 0.7152 * rawG + 0.0722 * rawB) > 204) {
                        // Etched dark ink over very bright backlit skies/clouds so glyphs stay legible.
                        fill = getQuantizedRgbString(rawR >> 2, rawG >> 2, rawB >> 2);
                    } else {
                        fill = getQuantizedRgbString(
                            FG_LIFT_LUT[rawR],
                            FG_LIFT_LUT[rawG],
                            FG_LIFT_LUT[rawB]
                        );
                    }

                    if (fill !== lastFill) {
                        ctx.fillStyle = fill;
                        lastFill = fill;
                    }
                }

                ctx.fillText(ch, c * cellW, y);
            }
        }
    }

    function clear(ctx2d, canvasElement) {
        if (!ctx2d || !canvasElement) return;
        const { TERMINAL_BG } = studio.config;
        ctx2d.setTransform(1, 0, 0, 1, 0, 0);
        ctx2d.fillStyle = TERMINAL_BG;
        ctx2d.fillRect(0, 0, canvasElement.width, canvasElement.height);
    }

    studio.canvas2d = {
        render,
        clear
    };
})();
