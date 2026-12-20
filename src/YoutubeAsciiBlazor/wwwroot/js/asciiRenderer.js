(() => {
    'use strict';

    const MONO_FONT_STACK = "'JetBrains Mono', 'Fira Code', 'Cascadia Code', ui-monospace, SFMono-Regular, Menlo, Monaco, Consolas, monospace";
    const FONT_WEIGHT = '600';
    const TERMINAL_BG = '#05070a';
    const BACKLIGHT_FLOOR = [11, 15, 20]; // Subtle dark slate floor (#0b0f14) under backlit RGB
    const PAPER_BASE = [242, 239, 232];   // Warm cream paper (#f2efe8)
    const PAPER_SHADE = [196, 187, 171];  // Warm newsprint shadow tint
    const LINE_HEIGHT_RATIO = 1.04;
    const EMA_ALPHA = 0.10;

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

    const MONO_THEME_HUES = {
        phosphorgreen: { base: [6, 15, 10], tint: [46, 224, 96], ambientMax: [22, 68, 38] },
        ambercrt: { base: [16, 11, 5], tint: [235, 162, 24], ambientMax: [68, 44, 14] },
        classicwhite: { base: [12, 16, 22], tint: [195, 210, 226], ambientMax: [48, 58, 72] },
        lightpaper: { base: PAPER_BASE, tint: PAPER_SHADE, ambientMax: [231, 225, 213] }
    };

    let cachedCharWidthRatio = null;
    let shortcutDotNetRef = null;
    let shortcutHandler = null;
    let lastMonoRender = null;
    let resizeBound = false;

    // Reusable tiny offscreen canvas for O(1) GPU-scaled TrueColor Backlight / Cell Tint.
    let offscreenCanvas = null;
    let offscreenCtx = null;
    let offscreenImageData = null;

    // Cached ImageData for zero-allocation Mono underlay rendering, keyed by (canvas, cols, rows).
    let monoUnderlayImageDataCache = { canvas: null, cols: 0, rows: 0, imageData: null };

    // Cached ramp -> normalized intensity [0..1] map for zero-allocation Mono underlay rendering.
    let cachedRampKey = '';
    let cachedRampMap = null;

    // Per-canvas rendering backend state (WeakMap so detached canvases GC cleanly).
    // CRITICAL: Never call getContext('2d') on a canvas that will use WebGL2.
    const canvasStates = new WeakMap();

    // =========================================================================
    // WebGL2 Single-Pass TrueColor ASCII Renderer (Glyph Atlas + Shaders)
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

    const VERTEX_SHADER_SRC = `#version 300 es
precision highp float;

out vec2 vUv;

void main() {
    float x = (gl_VertexID == 1) ? 3.0 : -1.0;
    float y = (gl_VertexID == 2) ? 3.0 : -1.0;
    gl_Position = vec4(x, y, 0.0, 1.0);
    vUv = vec2((x + 1.0) * 0.5, 1.0 - (y + 1.0) * 0.5);
}
`;

    const FRAGMENT_SHADER_SRC = `#version 300 es
precision highp float;
precision highp sampler2D;

in vec2 vUv;

uniform sampler2D uAtlasTex;
uniform sampler2D uGlyphTex;
uniform sampler2D uRgbTex;

uniform vec2 uGridSize;
uniform vec2 uAtlasPxSize;
uniform vec2 uCellPxSize;
uniform vec2 uGlyphDrawPx;
uniform vec2 uTileStridePx;
uniform float uAtlasPadPx;

uniform int uBgMode;
uniform float uBgMix;
uniform vec3 uAmbientColor;
uniform float uHasRgb;
uniform float uHighlightGuard;

out vec4 fragColor;

const vec3 TERMINAL_BG = vec3(5.0 / 255.0, 7.0 / 255.0, 10.0 / 255.0);
const vec3 BACKLIGHT_FLOOR = vec3(11.0 / 255.0, 15.0 / 255.0, 20.0 / 255.0);
const vec3 FALLBACK_FG = vec3(230.0 / 255.0, 237.0 / 255.0, 243.0 / 255.0);
const vec3 LUMA_WEIGHTS = vec3(0.2126, 0.7152, 0.0722);

void main() {
    vec2 cellCoord = vUv * uGridSize;
    vec2 cellIdxF = clamp(floor(cellCoord), vec2(0.0), uGridSize - vec2(1.0));
    ivec2 cellIdx = ivec2(cellIdxF);
    vec2 cellFrac = fract(cellCoord);

    vec3 bg;
    if (uBgMode == 0) {
        vec3 bgSample = texture(uRgbTex, vUv).rgb;
        bg = mix(BACKLIGHT_FLOOR, bgSample, uBgMix * 0.85);
    } else if (uBgMode == 1) {
        vec3 bgSample = texelFetch(uRgbTex, cellIdx, 0).rgb;
        bg = mix(BACKLIGHT_FLOOR, bgSample, uBgMix * 0.85);
    } else if (uBgMode == 2) {
        bg = uAmbientColor;
    } else {
        bg = TERMINAL_BG;
    }

    float glyphNorm = texelFetch(uGlyphTex, cellIdx, 0).r;
    int glyphIdx = int(floor(glyphNorm * 255.0 + 0.5));
    if (glyphIdx <= 0) {
        fragColor = vec4(bg, 1.0);
        return;
    }

    vec3 fg;
    if (uHasRgb < 0.5) {
        fg = FALLBACK_FG;
    } else {
        vec3 rawRgb = texelFetch(uRgbTex, cellIdx, 0).rgb;
        float luma = dot(rawRgb, LUMA_WEIGHTS);
        if (uHighlightGuard > 0.5 && luma > (204.0 / 255.0)) {
            fg = rawRgb * 0.25;
        } else {
            fg = clamp(rawRgb * 1.22 + vec3(44.0 / 255.0), 0.0, 1.0);
        }
    }

    int tileCol = glyphIdx & 15;
    int tileRow = glyphIdx >> 4;
    vec2 tileOriginPx = vec2(float(tileCol) * uTileStridePx.x, float(tileRow) * uTileStridePx.y) + vec2(uAtlasPadPx);
    vec2 localPx = clamp(cellFrac * uGlyphDrawPx, vec2(0.5), uCellPxSize - vec2(0.5));
    vec2 atlasUv = (tileOriginPx + localPx) / uAtlasPxSize;
    float alpha = texture(uAtlasTex, atlasUv).a;

    fragColor = vec4(mix(bg, fg, alpha), 1.0);
}
`;

    function compileShader(gl, type, source) {
        const shader = gl.createShader(type);
        if (!shader) return null;
        gl.shaderSource(shader, source);
        gl.compileShader(shader);
        if (!gl.getShaderParameter(shader, gl.COMPILE_STATUS)) {
            if (!gl.isContextLost()) {
                console.warn('[asciiRenderer] WebGL2 shader compile failed:', gl.getShaderInfoLog(shader));
            }
            gl.deleteShader(shader);
            return null;
        }
        return shader;
    }

    function createProgram(gl) {
        const vs = compileShader(gl, gl.VERTEX_SHADER, VERTEX_SHADER_SRC);
        if (!vs) return null;
        const fs = compileShader(gl, gl.FRAGMENT_SHADER, FRAGMENT_SHADER_SRC);
        if (!fs) {
            gl.deleteShader(vs);
            return null;
        }
        const program = gl.createProgram();
        if (!program) {
            gl.deleteShader(vs);
            gl.deleteShader(fs);
            return null;
        }
        gl.attachShader(program, vs);
        gl.attachShader(program, fs);
        gl.linkProgram(program);
        gl.deleteShader(vs);
        gl.deleteShader(fs);
        if (!gl.getProgramParameter(program, gl.LINK_STATUS)) {
            if (!gl.isContextLost()) {
                console.warn('[asciiRenderer] WebGL2 program link failed:', gl.getProgramInfoLog(program));
            }
            gl.deleteProgram(program);
            return null;
        }
        return program;
    }

    function configureClampTexture(gl, tex, filter) {
        gl.bindTexture(gl.TEXTURE_2D, tex);
        gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
        gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);
        gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, filter);
        gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, filter);
    }

    function initWebGLResources(state) {
        const gl = state.gl;
        if (!gl || gl.isContextLost()) {
            state.contextLost = true;
            state.needsReinit = true;
            return false;
        }

        const program = createProgram(gl);
        if (!program) {
            if (gl.isContextLost()) {
                state.contextLost = true;
                state.needsReinit = true;
            } else {
                state.webglFailed = true;
            }
            return false;
        }

        const vao = gl.createVertexArray();
        const atlasTex = gl.createTexture();
        const glyphTex = gl.createTexture();
        const rgbTex = gl.createTexture();
        if (!vao || !atlasTex || !glyphTex || !rgbTex) {
            if (vao) gl.deleteVertexArray(vao);
            if (atlasTex) gl.deleteTexture(atlasTex);
            if (glyphTex) gl.deleteTexture(glyphTex);
            if (rgbTex) gl.deleteTexture(rgbTex);
            gl.deleteProgram(program);
            if (gl.isContextLost()) {
                state.contextLost = true;
                state.needsReinit = true;
            } else {
                state.webglFailed = true;
            }
            return false;
        }

        gl.pixelStorei(gl.UNPACK_FLIP_Y_WEBGL, false);
        gl.pixelStorei(gl.UNPACK_ALIGNMENT, 1);

        gl.activeTexture(gl.TEXTURE0);
        configureClampTexture(gl, atlasTex, gl.LINEAR);

        gl.activeTexture(gl.TEXTURE1);
        configureClampTexture(gl, glyphTex, gl.NEAREST);

        gl.activeTexture(gl.TEXTURE2);
        configureClampTexture(gl, rgbTex, gl.LINEAR);
        // Seed 1x1 dummy RGB pixel so uRgbTex is always texture-complete even when !hasRgb.
        gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGB8, 1, 1, 0, gl.RGB, gl.UNSIGNED_BYTE, new Uint8Array(3));

        gl.disable(gl.BLEND);
        gl.disable(gl.DEPTH_TEST);
        gl.disable(gl.CULL_FACE);

        const uniforms = {
            uAtlasTex: gl.getUniformLocation(program, 'uAtlasTex'),
            uGlyphTex: gl.getUniformLocation(program, 'uGlyphTex'),
            uRgbTex: gl.getUniformLocation(program, 'uRgbTex'),
            uGridSize: gl.getUniformLocation(program, 'uGridSize'),
            uAtlasPxSize: gl.getUniformLocation(program, 'uAtlasPxSize'),
            uCellPxSize: gl.getUniformLocation(program, 'uCellPxSize'),
            uGlyphDrawPx: gl.getUniformLocation(program, 'uGlyphDrawPx'),
            uTileStridePx: gl.getUniformLocation(program, 'uTileStridePx'),
            uAtlasPadPx: gl.getUniformLocation(program, 'uAtlasPadPx'),
            uBgMode: gl.getUniformLocation(program, 'uBgMode'),
            uBgMix: gl.getUniformLocation(program, 'uBgMix'),
            uAmbientColor: gl.getUniformLocation(program, 'uAmbientColor'),
            uHasRgb: gl.getUniformLocation(program, 'uHasRgb'),
            uHighlightGuard: gl.getUniformLocation(program, 'uHighlightGuard')
        };

        gl.useProgram(program);
        gl.uniform1i(uniforms.uAtlasTex, 0);
        gl.uniform1i(uniforms.uGlyphTex, 1);
        gl.uniform1i(uniforms.uRgbTex, 2);
        gl.uniform1f(uniforms.uAtlasPadPx, ATLAS_PAD);

        state.program = program;
        state.vao = vao;
        state.atlasTex = atlasTex;
        state.glyphTex = glyphTex;
        state.rgbTex = rgbTex;
        state.uniforms = uniforms;
        state.atlasUploadedSerial = -1;
        state.glyphTexW = 0;
        state.glyphTexH = 0;
        state.rgbTexW = 1;
        state.rgbTexH = 1;
        state.rgbFilter = gl.LINEAR;
        state.contextLost = false;
        state.needsReinit = false;
        state.webglFailed = false;
        return true;
    }

    function getOrInitCanvasState(canvasElement) {
        let state = canvasStates.get(canvasElement);
        if (state) {
            if (state.backend === 'webgl2' && !state.contextLost && state.needsReinit && !state.webglFailed) {
                initWebGLResources(state);
            }
            return state;
        }

        let gl = null;
        try {
            gl = canvasElement.getContext('webgl2', {
                alpha: false,
                antialias: false,
                depth: false,
                stencil: false,
                preserveDrawingBuffer: false,
                powerPreference: 'high-performance'
            });
        } catch {
            gl = null;
        }

        if (gl) {
            state = {
                backend: 'webgl2',
                gl,
                ctx2d: null,
                program: null,
                vao: null,
                atlasTex: null,
                glyphTex: null,
                rgbTex: null,
                uniforms: null,
                glyphBuffer: null,
                atlasUploadedSerial: -1,
                glyphTexW: 0,
                glyphTexH: 0,
                rgbTexW: 0,
                rgbTexH: 0,
                rgbFilter: 0,
                contextLost: false,
                needsReinit: true,
                webglFailed: false
            };

            canvasElement.addEventListener('webglcontextlost', (e) => {
                e.preventDefault();
                state.contextLost = true;
                state.needsReinit = true;
                state.program = null;
                state.vao = null;
                state.atlasTex = null;
                state.glyphTex = null;
                state.rgbTex = null;
                state.uniforms = null;
                state.atlasUploadedSerial = -1;
                state.glyphTexW = 0;
                state.glyphTexH = 0;
                state.rgbTexW = 0;
                state.rgbTexH = 0;
                state.rgbFilter = 0;
            }, false);

            canvasElement.addEventListener('webglcontextrestored', () => {
                state.contextLost = false;
                state.needsReinit = true;
                initWebGLResources(state);
            }, false);

            initWebGLResources(state);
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

    // Cached ResizeObserver bounds per viewport container (avoids per-frame forced layout reflow).
    const boundsCache = new WeakMap();
    const observedContainers = new WeakSet();
    let sharedResizeObserver = null;

    // Temporal EMA state for flicker-free Adaptive Ambient background transitions.
    let emaRgb = null;
    let emaMono = null;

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

    function setAmbientBackdrop(viewportScreen, cssColor) {
        if (!viewportScreen) return;
        if (cssColor) {
            viewportScreen.style.setProperty('--viewport-ambient-bg', cssColor);
        } else {
            viewportScreen.style.removeProperty('--viewport-ambient-bg');
        }
    }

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

        lastMonoRender = { el: preElement, viewport: viewportScreen, cols: safeCols, rows: safeRows };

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

    function renderColorWebGL2(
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
    ) {
        if (state.contextLost || state.webglFailed || !state.gl || !state.program) {
            return;
        }
        const gl = state.gl;
        if (gl.isContextLost()) {
            state.contextLost = true;
            state.needsReinit = true;
            return;
        }

        const pixelCount = safeCols * safeRows;

        // 1. Fill grow-only Uint8Array glyph buffer in one allocation-free linear scan.
        if (!state.glyphBuffer || state.glyphBuffer.length < pixelCount) {
            state.glyphBuffer = new Uint8Array(pixelCount);
        }
        const glyphView = state.glyphBuffer.subarray(0, pixelCount);

        let row = 0;
        let col = 0;
        const textLen = text.length;
        for (let i = 0; i < textLen && row < safeRows; i++) {
            const code = text.charCodeAt(i);
            if (code === 10) {
                if (col < safeCols) {
                    glyphView.fill(0, row * safeCols + col, (row + 1) * safeCols);
                }
                row++;
                col = 0;
                continue;
            }
            if (code === 13) {
                continue;
            }
            if (col < safeCols) {
                let gIdx;
                if (code === 32) {
                    gIdx = 0;
                } else if (code < 128) {
                    gIdx = asciiGlyphLut[code];
                    if (gIdx === -1) {
                        gIdx = registerGlyphCode(code);
                    }
                } else {
                    gIdx = unicodeGlyphMap.get(code);
                    if (gIdx === undefined) {
                        gIdx = registerGlyphCode(code);
                    }
                }
                glyphView[row * safeCols + col] = gIdx;
                col++;
            }
        }
        if (row < safeRows) {
            const startFill = row * safeCols + col;
            if (startFill < pixelCount) {
                glyphView.fill(0, startFill, pixelCount);
            }
        }

        // 2. Ensure DPR-aware glyph atlas is up-to-date (rebuilt only on size/DPR or new glyph).
        const exactCellPxW = cellW * dpr;
        const exactCellPxH = cellH * dpr;
        const cellPxW = Math.max(1, Math.ceil(exactCellPxW));
        const cellPxH = Math.max(1, Math.ceil(exactCellPxH));
        const atlas = ensureGlyphAtlas(fontSize, dpr, cellPxW, cellPxH);
        if (!atlas) return;

        if (state.atlasUploadedSerial !== atlas.uploadSerial) {
            gl.activeTexture(gl.TEXTURE0);
            gl.bindTexture(gl.TEXTURE_2D, state.atlasTex);
            gl.pixelStorei(gl.UNPACK_ALIGNMENT, 4);
            gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA8, gl.RGBA, gl.UNSIGNED_BYTE, atlas.canvas);
            state.atlasUploadedSerial = atlas.uploadSerial;
        }

        // 3. Upload R8 glyph index texture.
        gl.activeTexture(gl.TEXTURE1);
        gl.bindTexture(gl.TEXTURE_2D, state.glyphTex);
        gl.pixelStorei(gl.UNPACK_ALIGNMENT, 1);
        if (state.glyphTexW !== safeCols || state.glyphTexH !== safeRows) {
            gl.texImage2D(gl.TEXTURE_2D, 0, gl.R8, safeCols, safeRows, 0, gl.RED, gl.UNSIGNED_BYTE, glyphView);
            state.glyphTexW = safeCols;
            state.glyphTexH = safeRows;
        } else {
            gl.texSubImage2D(gl.TEXTURE_2D, 0, 0, 0, safeCols, safeRows, gl.RED, gl.UNSIGNED_BYTE, glyphView);
        }

        // 4. Upload RGB8 frame texture directly with zero CPU expansion.
        let bgMode = 3; // Terminal default
        let ambientR = 5 / 255;
        let ambientG = 7 / 255;
        let ambientB = 10 / 255;

        if (hasRgb) {
            const desiredFilter = (mode === 'backlight' && mix > 0.001) ? gl.LINEAR : gl.NEAREST;
            gl.activeTexture(gl.TEXTURE2);
            gl.bindTexture(gl.TEXTURE_2D, state.rgbTex);
            if (state.rgbFilter !== desiredFilter) {
                gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, desiredFilter);
                gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, desiredFilter);
                state.rgbFilter = desiredFilter;
            }
            const rgbView = bytes.subarray(0, pixelCount * 3);
            if (state.rgbTexW !== safeCols || state.rgbTexH !== safeRows) {
                gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGB8, safeCols, safeRows, 0, gl.RGB, gl.UNSIGNED_BYTE, rgbView);
                state.rgbTexW = safeCols;
                state.rgbTexH = safeRows;
            } else {
                gl.texSubImage2D(gl.TEXTURE_2D, 0, 0, 0, safeCols, safeRows, gl.RGB, gl.UNSIGNED_BYTE, rgbView);
            }

            if (mode === 'backlight' && mix > 0.001) {
                bgMode = 0;
                setAmbientBackdrop(viewportScreen, null);
            } else if (mode === 'celltint' && mix > 0.001) {
                bgMode = 1;
                setAmbientBackdrop(viewportScreen, null);
            } else if (mode === 'ambient' && mix > 0.001) {
                bgMode = 2;
                const ambient = computeAmbientRgb(bytes, pixelCount, mix);
                ambientR = ambient.r / 255;
                ambientG = ambient.g / 255;
                ambientB = ambient.b / 255;
                setAmbientBackdrop(viewportScreen, ambient.css);
            } else {
                bgMode = 3;
                setAmbientBackdrop(viewportScreen, null);
            }
        } else {
            setAmbientBackdrop(viewportScreen, null);
        }

        // 5. Single full-screen triangle pass.
        const u = state.uniforms;
        const enableHighlightGuard = (mode === 'backlight' || mode === 'celltint') && mix > 0.65;

        gl.viewport(0, 0, backingW, backingH);
        gl.useProgram(state.program);
        gl.bindVertexArray(state.vao);

        gl.uniform2f(u.uGridSize, safeCols, safeRows);
        gl.uniform2f(u.uAtlasPxSize, atlas.widthPx, atlas.heightPx);
        gl.uniform2f(u.uCellPxSize, atlas.cellPxW, atlas.cellPxH);
        gl.uniform2f(u.uGlyphDrawPx, Math.min(exactCellPxW, cellPxW), Math.min(exactCellPxH, cellPxH));
        gl.uniform2f(u.uTileStridePx, atlas.strideX, atlas.strideY);
        gl.uniform1i(u.uBgMode, bgMode);
        gl.uniform1f(u.uBgMix, mix);
        gl.uniform3f(u.uAmbientColor, ambientR, ambientG, ambientB);
        gl.uniform1f(u.uHasRgb, hasRgb ? 1.0 : 0.0);
        gl.uniform1f(u.uHighlightGuard, enableHighlightGuard ? 1.0 : 0.0);

        gl.drawArrays(gl.TRIANGLES, 0, 3);
    }

    function renderColor2D(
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

        const bounds = getContainerBounds(canvasElement, viewportScreen);
        const charWidthRatio = getCharWidthRatio();
        const fontSize = computeOptimalFontSize(bounds, safeCols, safeRows);

        const cellW = fontSize * charWidthRatio;
        const cellH = fontSize * LINE_HEIGHT_RATIO;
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
        const bytes = normalizeRgbBytes(rgbBytes);
        const pixelCount = safeCols * safeRows;
        const hasRgb = bytes !== null && bytes.length >= pixelCount * 3;

        if (state.backend === 'webgl2') {
            renderColorWebGL2(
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
            renderColor2D(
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

    function clear(preElement, underlayCanvas, canvasElement, viewportScreen) {
        lastMonoRender = null;
        emaRgb = null;
        emaMono = null;
        monoUnderlayImageDataCache = { canvas: null, cols: 0, rows: 0, imageData: null };
        setAmbientBackdrop(viewportScreen, null);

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
        if (canvasElement) {
            const state = canvasStates.get(canvasElement);
            if (!state) {
                // Never call getContext('2d') on an uninitialized canvas so WebGL2 remains available.
                return;
            }
            if (state.backend === 'webgl2') {
                if (!state.contextLost && state.gl && !state.gl.isContextLost()) {
                    const gl = state.gl;
                    gl.viewport(0, 0, canvasElement.width, canvasElement.height);
                    gl.clearColor(5 / 255, 7 / 255, 10 / 255, 1.0);
                    gl.clear(gl.COLOR_BUFFER_BIT);
                }
            } else if (state.backend === '2d' && state.ctx2d) {
                state.ctx2d.setTransform(1, 0, 0, 1, 0, 0);
                state.ctx2d.fillStyle = TERMINAL_BG;
                state.ctx2d.fillRect(0, 0, canvasElement.width, canvasElement.height);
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

    // =========================================================================
    // Synchronized Live Audio Player (single shared <audio> element)
    // =========================================================================

    const SILENT_WAV_DATA_URI = 'data:audio/wav;base64,UklGRigAAABXQVZFZm10IBIAAAABAAEARKwAAIhYAQACABAAAABkYXRhAgAAAAEA';

    let audioElement = null;
    let audioUnlocked = false;
    let audioAutoplayBlocked = false;
    let currentAudioUrl = null;
    let currentVolume = 0.8;
    let currentMuted = false;

    function clampVolume(volume) {
        const num = Number(volume);
        if (!Number.isFinite(num)) {
            return currentVolume;
        }
        return Math.max(0, Math.min(1, num));
    }

    function ensureAudioElement() {
        if (!audioElement) {
            audioElement = document.createElement('audio');
            audioElement.preload = 'none';
            audioElement.setAttribute('playsinline', '');
            audioElement.volume = currentVolume;
            audioElement.muted = currentMuted;
        }
        return audioElement;
    }

    function isAutoplayError(err) {
        if (!err) return false;
        if (err.name === 'NotAllowedError') return true;
        const msg = String(err.message || '');
        return /autoplay|user didn't interact|not allowed/i.test(msg);
    }

    function teardownAudioElement() {
        currentAudioUrl = null;
        audioAutoplayBlocked = false;
        if (!audioElement) {
            return;
        }
        try {
            audioElement.pause();
            audioElement.removeAttribute('src');
            audioElement.load();
        } catch {
            // Ignore teardown errors during navigation/dispose.
        }
    }

    function unlockAudio() {
        const audio = ensureAudioElement();
        audio.volume = currentVolume;
        audio.muted = currentMuted;

        if (audioUnlocked || currentAudioUrl) {
            return true;
        }

        try {
            audio.muted = true;
            audio.src = SILENT_WAV_DATA_URI;
            const playPromise = audio.play();
            if (playPromise && typeof playPromise.then === 'function') {
                playPromise.then(() => {
                    audioUnlocked = true;
                    if (!currentAudioUrl && audio.src === SILENT_WAV_DATA_URI) {
                        audio.pause();
                        audio.removeAttribute('src');
                        audio.load();
                        audio.muted = currentMuted;
                    }
                }).catch(() => {
                    if (!currentAudioUrl && audio.src === SILENT_WAV_DATA_URI) {
                        audio.removeAttribute('src');
                        audio.muted = currentMuted;
                    }
                });
            }
        } catch {
            audio.muted = currentMuted;
        }

        return true;
    }

    async function playAudio(url, volume, muted) {
        currentVolume = clampVolume(volume);
        currentMuted = Boolean(muted);

        if (!url || typeof url !== 'string') {
            teardownAudioElement();
            return { started: false, autoplayBlocked: false };
        }

        const audio = ensureAudioElement();
        const targetUrl = url;
        currentAudioUrl = targetUrl;
        audioAutoplayBlocked = false;

        try {
            audio.pause();
            audio.volume = currentVolume;
            audio.muted = currentMuted;
            audio.src = targetUrl;

            const playPromise = audio.play();
            if (playPromise && typeof playPromise.then === 'function') {
                await playPromise;
            }

            if (currentAudioUrl !== targetUrl) {
                return { started: false, autoplayBlocked: false };
            }

            audioUnlocked = true;
            audioAutoplayBlocked = false;
            return { started: true, autoplayBlocked: false };
        } catch (err) {
            if (currentAudioUrl !== targetUrl) {
                return { started: false, autoplayBlocked: false };
            }

            if (isAutoplayError(err)) {
                audioAutoplayBlocked = true;
                return { started: false, autoplayBlocked: true };
            }

            return { started: false, autoplayBlocked: false };
        }
    }

    function pauseAudio() {
        // Clearing src + load() immediately aborts the HTTP /api/audio stream so server ffmpeg exits cleanly.
        teardownAudioElement();
    }

    function stopAudio() {
        teardownAudioElement();
    }

    async function retryBlockedPlayback() {
        if (!audioElement || !currentAudioUrl || !audioAutoplayBlocked || currentMuted) {
            return {
                started: Boolean(audioElement && currentAudioUrl && !audioElement.paused && !audioAutoplayBlocked),
                autoplayBlocked: audioAutoplayBlocked
            };
        }

        const targetUrl = currentAudioUrl;
        try {
            const playPromise = audioElement.play();
            if (playPromise && typeof playPromise.then === 'function') {
                await playPromise;
            }
            if (currentAudioUrl !== targetUrl) {
                return { started: false, autoplayBlocked: false };
            }
            audioUnlocked = true;
            audioAutoplayBlocked = false;
            return { started: true, autoplayBlocked: false };
        } catch (err) {
            if (currentAudioUrl !== targetUrl) {
                return { started: false, autoplayBlocked: false };
            }
            if (isAutoplayError(err)) {
                audioAutoplayBlocked = true;
                return { started: false, autoplayBlocked: true };
            }
            return { started: false, autoplayBlocked: false };
        }
    }

    async function setAudioVolume(volume) {
        currentVolume = clampVolume(volume);
        if (audioElement) {
            audioElement.volume = currentVolume;
        }
        if (audioAutoplayBlocked && !currentMuted && currentVolume > 0 && currentAudioUrl) {
            return retryBlockedPlayback();
        }
        return {
            started: Boolean(audioElement && currentAudioUrl && !audioElement.paused && !audioAutoplayBlocked),
            autoplayBlocked: audioAutoplayBlocked
        };
    }

    async function setAudioMuted(muted) {
        currentMuted = Boolean(muted);
        if (audioElement) {
            audioElement.muted = currentMuted;
        }
        if (!currentMuted && audioAutoplayBlocked && currentAudioUrl) {
            return retryBlockedPlayback();
        }
        return {
            started: Boolean(audioElement && currentAudioUrl && !audioElement.paused && !audioAutoplayBlocked),
            autoplayBlocked: audioAutoplayBlocked
        };
    }

    window.asciiRenderer = {
        renderMono,
        renderColor,
        clear,
        getRendererBackend,
        toggleFullscreen,
        copyText,
        downloadText,
        registerShortcuts,
        unregisterShortcuts
    };

    window.asciiAudio = {
        unlock: unlockAudio,
        play: playAudio,
        pause: pauseAudio,
        stop: stopAudio,
        setVolume: setAudioVolume,
        setMuted: setAudioMuted
    };
})();
