(() => {
    'use strict';

    const studio = (window.__asciiStudio = window.__asciiStudio || {});
    const {
        ATLAS_PAD,
        asciiGlyphLut,
        unicodeGlyphMap,
        registerGlyphCode,
        ensureGlyphAtlas
    } = studio.glyphAtlas;
    const { computeAmbientRgb, setAmbientBackdrop } = studio.color;

    // =========================================================================
    // WebGL2 Single-Pass TrueColor ASCII Shaders
    // =========================================================================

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

    // =========================================================================
    // Program Compilation, Texture Configuration & Context Lifecycle
    // =========================================================================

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

    function createState(canvasElement) {
        if (!canvasElement) return null;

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

        if (!gl) {
            return null;
        }

        const state = {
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
        return state;
    }

    function ensureResources(state) {
        if (state && state.backend === 'webgl2' && !state.contextLost && state.needsReinit && !state.webglFailed) {
            initWebGLResources(state);
        }
    }

    // =========================================================================
    // Single-Pass Frame Render & Clear
    // =========================================================================

    function render(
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

    function clear(state, canvasElement) {
        if (!state || !canvasElement || state.backend !== 'webgl2') {
            return;
        }
        if (!state.contextLost && state.gl && !state.gl.isContextLost()) {
            const gl = state.gl;
            gl.viewport(0, 0, canvasElement.width, canvasElement.height);
            gl.clearColor(5 / 255, 7 / 255, 10 / 255, 1.0);
            gl.clear(gl.COLOR_BUFFER_BIT);
        }
    }

    studio.webgl = {
        createState,
        ensureResources,
        render,
        clear
    };
})();
