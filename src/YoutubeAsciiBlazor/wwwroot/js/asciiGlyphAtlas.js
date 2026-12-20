(() => {
    'use strict';

    const studio = (window.__asciiStudio = window.__asciiStudio || {});
    const { MONO_FONT_STACK, FONT_WEIGHT } = studio.config;

    // =========================================================================
    // DPR-Aware Shared Glyph Atlas & Lookup Table (WebGL2 Single-Pass Pipeline)
    // =========================================================================

    const PRESET_RAMPS = [
        ' .:-=+*#%@',
        " .'`^\",:;Il!i><~+_-?][}{1)(|\\/tfjrxnuvczXYUJCLQ0OZmwqpdbkhao*#MW&8%B@$",
        ' ░▒▓█',
        ' .:01',
        ' .+*#'
    ];

    const ATLAS_COLS = 16;
    const ATLAS_PAD = 1;
    const MAX_GLYPHS = 256;

    // Shared glyph lookup table (index 0 is always space / blank).
    const glyphChars = [' '];
    const asciiGlyphLut = new Int16Array(128);
    asciiGlyphLut.fill(-1);
    asciiGlyphLut[32] = 0;
    const unicodeGlyphMap = new Map();
    let glyphTableVersion = 0;

    function registerGlyphCode(code) {
        if (code === 32) return 0;
        if (code < 128) {
            const existing = asciiGlyphLut[code];
            if (existing !== -1) return existing;
        } else {
            const existing = unicodeGlyphMap.get(code);
            if (existing !== undefined) return existing;
        }
        if (glyphChars.length >= MAX_GLYPHS) {
            // Gracefully fall back to '?' if available, otherwise blank, preventing Uint8 wrap.
            return asciiGlyphLut[63] !== -1 ? asciiGlyphLut[63] : 0;
        }
        const idx = glyphChars.length;
        glyphChars.push(String.fromCharCode(code));
        if (code < 128) {
            asciiGlyphLut[code] = idx;
        } else {
            unicodeGlyphMap.set(code, idx);
        }
        glyphTableVersion++;
        return idx;
    }

    // Pre-populate all unique glyphs across all 5 built-in presets.
    for (let r = 0; r < PRESET_RAMPS.length; r++) {
        const ramp = PRESET_RAMPS[r];
        for (let i = 0; i < ramp.length; i++) {
            registerGlyphCode(ramp.charCodeAt(i));
        }
    }

    // Shared DPR-aware offscreen glyph atlas canvas.
    const sharedAtlas = {
        canvas: null,
        ctx: null,
        key: '',
        version: -1,
        uploadSerial: 0,
        widthPx: 0,
        heightPx: 0,
        cellPxW: 0,
        cellPxH: 0,
        strideX: 0,
        strideY: 0
    };

    function ensureGlyphAtlas(fontSize, dpr, cellPxW, cellPxH) {
        const key = `${fontSize}:${dpr}:${cellPxW}:${cellPxH}`;
        if (sharedAtlas.key === key && sharedAtlas.version === glyphTableVersion && sharedAtlas.canvas) {
            return sharedAtlas;
        }

        if (!sharedAtlas.canvas) {
            sharedAtlas.canvas = document.createElement('canvas');
            sharedAtlas.ctx = sharedAtlas.canvas.getContext('2d');
        }
        const ctx = sharedAtlas.ctx;
        if (!ctx) {
            return null;
        }

        const glyphCount = glyphChars.length;
        const atlasRows = Math.max(1, Math.ceil(glyphCount / ATLAS_COLS));
        const strideX = cellPxW + ATLAS_PAD * 2;
        const strideY = cellPxH + ATLAS_PAD * 2;
        const atlasW = ATLAS_COLS * strideX;
        const atlasH = atlasRows * strideY;

        if (sharedAtlas.canvas.width !== atlasW || sharedAtlas.canvas.height !== atlasH) {
            sharedAtlas.canvas.width = atlasW;
            sharedAtlas.canvas.height = atlasH;
        } else {
            ctx.clearRect(0, 0, atlasW, atlasH);
        }

        ctx.font = `${FONT_WEIGHT} ${fontSize * dpr}px ${MONO_FONT_STACK}`;
        ctx.textBaseline = 'top';
        ctx.textAlign = 'left';
        ctx.fillStyle = '#ffffff';

        // Index 0 is space (left blank). Draw glyphs 1..glyphCount-1 clipped to each padded tile.
        for (let i = 1; i < glyphCount; i++) {
            const tileCol = i & 15;
            const tileRow = i >> 4;
            const ox = tileCol * strideX + ATLAS_PAD;
            const oy = tileRow * strideY + ATLAS_PAD;
            ctx.save();
            ctx.beginPath();
            ctx.rect(ox, oy, cellPxW, cellPxH);
            ctx.clip();
            ctx.fillText(glyphChars[i], ox, oy);
            ctx.restore();
        }

        sharedAtlas.key = key;
        sharedAtlas.version = glyphTableVersion;
        sharedAtlas.uploadSerial++;
        sharedAtlas.widthPx = atlasW;
        sharedAtlas.heightPx = atlasH;
        sharedAtlas.cellPxW = cellPxW;
        sharedAtlas.cellPxH = cellPxH;
        sharedAtlas.strideX = strideX;
        sharedAtlas.strideY = strideY;
        return sharedAtlas;
    }

    studio.glyphAtlas = {
        ATLAS_PAD,
        asciiGlyphLut,
        unicodeGlyphMap,
        registerGlyphCode,
        ensureGlyphAtlas
    };
})();
