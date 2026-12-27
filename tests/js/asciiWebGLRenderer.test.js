const { loadModules, createMock2DContext, createMockWebGL2Context } = require('./testHelpers');

describe('asciiWebGLRenderer', () => {
    let studio;

    beforeEach(() => {
        ({ studio } = loadModules(['asciiCore', 'asciiGlyphAtlas', 'asciiWebGLRenderer']));
    });

    function createWebGLCanvas(gl) {
        const canvas = document.createElement('canvas');
        canvas.width = 320;
        canvas.height = 180;
        canvas.getContext = jest.fn((type) => (type === 'webgl2' ? gl : null));
        return canvas;
    }

    describe('WebGL2 detection and fallback', () => {
        test('returns null when canvas is null, webgl2 is unavailable, or getContext throws', () => {
            expect(studio.webgl.createState(null)).toBeNull();

            const noGlCanvas = document.createElement('canvas');
            noGlCanvas.getContext = jest.fn(() => null);
            expect(studio.webgl.createState(noGlCanvas)).toBeNull();

            const throwingCanvas = document.createElement('canvas');
            throwingCanvas.getContext = jest.fn(() => {
                throw new Error('WebGL disabled');
            });
            expect(studio.webgl.createState(throwingCanvas)).toBeNull();
        });

        test('requests webgl2 with high-performance non-alpha options', () => {
            const gl = createMockWebGL2Context();
            const canvas = createWebGLCanvas(gl);

            const state = studio.webgl.createState(canvas);
            expect(state).not.toBeNull();
            expect(state.backend).toBe('webgl2');
            expect(canvas.getContext).toHaveBeenCalledWith('webgl2', {
                alpha: false,
                antialias: false,
                depth: false,
                stencil: false,
                preserveDrawingBuffer: false,
                powerPreference: 'high-performance'
            });
        });
    });

    describe('resource initialization and lifecycle', () => {
        test('compiles shaders, links program, configures 3 textures, and binds uniforms', () => {
            const gl = createMockWebGL2Context();
            const canvas = createWebGLCanvas(gl);

            const state = studio.webgl.createState(canvas);
            expect(state.program).not.toBeNull();
            expect(state.vao).not.toBeNull();
            expect(state.atlasTex).not.toBeNull();
            expect(state.glyphTex).not.toBeNull();
            expect(state.rgbTex).not.toBeNull();
            expect(state.needsReinit).toBe(false);
            expect(state.webglFailed).toBe(false);
            expect(state.contextLost).toBe(false);

            expect(gl.compileShader).toHaveBeenCalledTimes(2);
            expect(gl.linkProgram).toHaveBeenCalledTimes(1);
            expect(gl.createTexture).toHaveBeenCalledTimes(3);
            expect(gl.disable).toHaveBeenCalledWith(gl.BLEND);
            expect(gl.disable).toHaveBeenCalledWith(gl.DEPTH_TEST);
            expect(gl.disable).toHaveBeenCalledWith(gl.CULL_FACE);

            // Sampler unit bindings and atlas pad uniform
            expect(gl.uniform1i).toHaveBeenCalledWith(state.uniforms.uAtlasTex, 0);
            expect(gl.uniform1i).toHaveBeenCalledWith(state.uniforms.uGlyphTex, 1);
            expect(gl.uniform1i).toHaveBeenCalledWith(state.uniforms.uRgbTex, 2);
            expect(gl.uniform1f).toHaveBeenCalledWith(state.uniforms.uAtlasPadPx, studio.glyphAtlas.ATLAS_PAD);

            // Dummy 1x1 RGB texture seeded
            expect(gl.texImage2D).toHaveBeenCalledWith(
                gl.TEXTURE_2D,
                0,
                gl.RGB8,
                1,
                1,
                0,
                gl.RGB,
                gl.UNSIGNED_BYTE,
                expect.any(Uint8Array)
            );
        });

        test('marks webglFailed on shader compile or program link error', () => {
            const warnSpy = jest.spyOn(console, 'warn').mockImplementation(() => {});

            const badShaderGl = createMockWebGL2Context({
                getShaderParameter: jest.fn(() => false),
                getShaderInfoLog: jest.fn(() => 'syntax error')
            });
            const state1 = studio.webgl.createState(createWebGLCanvas(badShaderGl));
            expect(state1.webglFailed).toBe(true);
            expect(state1.program).toBeNull();
            expect(warnSpy).toHaveBeenCalledWith(
                '[asciiRenderer] WebGL2 shader compile failed:',
                'syntax error'
            );

            const badLinkGl = createMockWebGL2Context({
                getProgramParameter: jest.fn(() => false),
                getProgramInfoLog: jest.fn(() => 'link error')
            });
            const state2 = studio.webgl.createState(createWebGLCanvas(badLinkGl));
            expect(state2.webglFailed).toBe(true);
            expect(state2.program).toBeNull();
            expect(warnSpy).toHaveBeenCalledWith(
                '[asciiRenderer] WebGL2 program link failed:',
                'link error'
            );
        });

        test('cleans up partial resources if VAO or texture creation fails', () => {
            const gl = createMockWebGL2Context({
                createTexture: jest.fn(() => null)
            });
            const state = studio.webgl.createState(createWebGLCanvas(gl));
            expect(state.webglFailed).toBe(true);
            expect(gl.deleteVertexArray).toHaveBeenCalledTimes(1);
            expect(gl.deleteProgram).toHaveBeenCalledTimes(1);
        });

        test('handles webglcontextlost and webglcontextrestored events and ensureResources', () => {
            const gl = createMockWebGL2Context();
            const canvas = createWebGLCanvas(gl);
            const state = studio.webgl.createState(canvas);

            const lostEvent = new Event('webglcontextlost', { cancelable: true });
            canvas.dispatchEvent(lostEvent);
            expect(lostEvent.defaultPrevented).toBe(true);
            expect(state.contextLost).toBe(true);
            expect(state.needsReinit).toBe(true);
            expect(state.program).toBeNull();

            // ensureResources should NOT reinit while contextLost is true
            gl.createProgram.mockClear();
            studio.webgl.ensureResources(state);
            expect(gl.createProgram).not.toHaveBeenCalled();

            // Restoring context re-initializes resources
            canvas.dispatchEvent(new Event('webglcontextrestored'));
            expect(state.contextLost).toBe(false);
            expect(state.needsReinit).toBe(false);
            expect(state.program).not.toBeNull();
            expect(gl.createProgram).toHaveBeenCalledTimes(1);

            // Manual needsReinit triggers ensureResources
            state.needsReinit = true;
            studio.webgl.ensureResources(state);
            expect(gl.createProgram).toHaveBeenCalledTimes(2);
            expect(state.needsReinit).toBe(false);
        });
    });

    describe('render and clear', () => {
        test('uploads atlas, glyph texture, RGB texture and draws full-screen triangle across modes', () => {
            const mock2d = createMock2DContext();
            jest.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue(mock2d);

            const gl = createMockWebGL2Context();
            const canvas = createWebGLCanvas(gl);
            const state = studio.webgl.createState(canvas);
            const viewport = document.createElement('div');
            const rgb = new Uint8Array([
                255, 0, 0, 0, 255, 0,
                0, 0, 255, 255, 255, 0
            ]);

            gl.texImage2D.mockClear();
            gl.texSubImage2D.mockClear();

            // 1. Backlight mode with high mix (>0.65 triggers highlight guard)
            studio.webgl.render(
                state, viewport, '@#\r\n ★', rgb, true,
                2, 2, 'backlight', 0.8, 12, 7.2, 12.48, 2, 30, 50
            );

            expect(gl.viewport).toHaveBeenCalledWith(0, 0, 30, 50);
            expect(gl.useProgram).toHaveBeenCalledWith(state.program);
            expect(gl.bindVertexArray).toHaveBeenCalledWith(state.vao);
            expect(gl.uniform1i).toHaveBeenCalledWith(state.uniforms.uBgMode, 0);
            expect(gl.uniform1f).toHaveBeenCalledWith(state.uniforms.uHasRgb, 1.0);
            expect(gl.uniform1f).toHaveBeenCalledWith(state.uniforms.uHighlightGuard, 1.0);
            expect(gl.drawArrays).toHaveBeenCalledWith(gl.TRIANGLES, 0, 3);
            expect(viewport.style.getPropertyValue('--viewport-ambient-bg')).toBe('');

            // First frame uses texImage2D for atlas, glyph, and RGB
            expect(gl.texImage2D).toHaveBeenCalledTimes(3);
            expect(gl.texSubImage2D).not.toHaveBeenCalled();

            // 2. Celltint mode on same dimensions -> reuses atlas and uses texSubImage2D + NEAREST filter
            gl.texImage2D.mockClear();
            gl.texSubImage2D.mockClear();
            studio.webgl.render(
                state, viewport, '@#\n+:', rgb, true,
                2, 2, 'celltint', 0.5, 12, 7.2, 12.48, 2, 30, 50
            );

            expect(gl.texImage2D).not.toHaveBeenCalled();
            expect(gl.texSubImage2D).toHaveBeenCalledTimes(2);
            expect(gl.texParameteri).toHaveBeenCalledWith(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.NEAREST);
            expect(gl.texParameteri).toHaveBeenCalledWith(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.NEAREST);
            expect(gl.uniform1i).toHaveBeenCalledWith(state.uniforms.uBgMode, 1);
            expect(gl.uniform1f).toHaveBeenCalledWith(state.uniforms.uHighlightGuard, 0.0);

            // 3. Ambient mode updates viewport backdrop CSS variable and uBgMode = 2
            studio.webgl.render(
                state, viewport, '@#\n+:', rgb, true,
                2, 2, 'ambient', 0.6, 12, 7.2, 12.48, 2, 30, 50
            );
            expect(gl.uniform1i).toHaveBeenCalledWith(state.uniforms.uBgMode, 2);
            expect(viewport.style.getPropertyValue('--viewport-ambient-bg')).toMatch(/^rgb\(\d+,\d+,\d+\)$/);

            // 4. Terminal mode (or !hasRgb) sets uBgMode = 3 and clears ambient backdrop
            studio.webgl.render(
                state, viewport, '@', null, false,
                2, 2, 'terminal', 0.6, 12, 7.2, 12.48, 2, 30, 50
            );
            expect(gl.uniform1i).toHaveBeenCalledWith(state.uniforms.uBgMode, 3);
            expect(gl.uniform1f).toHaveBeenCalledWith(state.uniforms.uHasRgb, 0.0);
            expect(viewport.style.getPropertyValue('--viewport-ambient-bg')).toBe('');
        });

        test('skips rendering when context is lost or webglFailed', () => {
            const gl = createMockWebGL2Context();
            const canvas = createWebGLCanvas(gl);
            const state = studio.webgl.createState(canvas);

            gl.isContextLost.mockReturnValue(true);
            studio.webgl.render(state, null, '@', null, false, 1, 1, 'terminal', 0, 12, 7, 12, 1, 10, 10);
            expect(state.contextLost).toBe(true);
            expect(state.needsReinit).toBe(true);
            expect(gl.drawArrays).not.toHaveBeenCalled();
        });

        test('clear sets terminal clearColor and clears COLOR_BUFFER_BIT, ignoring invalid states', () => {
            const gl = createMockWebGL2Context();
            const canvas = createWebGLCanvas(gl);
            const state = studio.webgl.createState(canvas);

            studio.webgl.clear(state, canvas);
            expect(gl.viewport).toHaveBeenCalledWith(0, 0, 320, 180);
            expect(gl.clearColor).toHaveBeenCalledWith(5 / 255, 7 / 255, 10 / 255, 1.0);
            expect(gl.clear).toHaveBeenCalledWith(gl.COLOR_BUFFER_BIT);

            // Safe no-ops for null, 2d backend, or lost context
            gl.clear.mockClear();
            studio.webgl.clear(null, canvas);
            studio.webgl.clear({ backend: '2d' }, canvas);
            state.contextLost = true;
            studio.webgl.clear(state, canvas);
            expect(gl.clear).not.toHaveBeenCalled();
        });
    });
});
