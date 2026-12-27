const {
    loadModules,
    createMock2DContext,
    createMockWebGL2Context,
    mockElementBounds
} = require('./testHelpers');

describe('asciiRenderer facade', () => {
    let studio;
    let asciiRenderer;
    let originalResizeObserver;
    let originalDpr;

    beforeEach(() => {
        originalResizeObserver = global.ResizeObserver;
        originalDpr = window.devicePixelRatio;
        global.ResizeObserver = undefined;
        Object.defineProperty(window, 'devicePixelRatio', {
            configurable: true,
            value: 2
        });

        ({ studio, asciiRenderer } = loadModules([
            'asciiCore',
            'asciiGlyphAtlas',
            'asciiWebGLRenderer',
            'asciiCanvas2DRenderer',
            'asciiMonoRenderer',
            'asciiBrowserUtils',
            'asciiJitterBuffer',
            'asciiRenderer'
        ]));
    });

    afterEach(() => {
        global.ResizeObserver = originalResizeObserver;
        Object.defineProperty(window, 'devicePixelRatio', {
            configurable: true,
            value: originalDpr
        });
    });

    test('exposes the expected public window.asciiRenderer facade methods', () => {
        expect(asciiRenderer).toEqual({
            renderMono: studio.mono.renderMono,
            renderColor: expect.any(Function),
            enqueueMono: expect.any(Function),
            enqueueColor: expect.any(Function),
            flushBuffer: expect.any(Function),
            getBufferStats: expect.any(Function),
            clear: expect.any(Function),
            getRendererBackend: expect.any(Function),
            toggleFullscreen: studio.browser.toggleFullscreen,
            copyText: studio.browser.copyText,
            downloadText: studio.browser.downloadText,
            registerShortcuts: studio.browser.registerShortcuts,
            unregisterShortcuts: studio.browser.unregisterShortcuts
        });
    });

    test('getRendererBackend returns "none" for null or uninitialized canvas', () => {
        expect(asciiRenderer.getRendererBackend(null)).toBe('none');
        expect(asciiRenderer.getRendererBackend(document.createElement('canvas'))).toBe('none');
    });

    test('selects WebGL2 backend first without calling getContext("2d") on the render canvas', () => {
        const mockAtlas2d = createMock2DContext();
        jest.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue(mockAtlas2d);

        const gl = createMockWebGL2Context();
        const canvas = document.createElement('canvas');
        canvas.getContext = jest.fn((type) => (type === 'webgl2' ? gl : null));

        const viewport = document.createElement('div');
        mockElementBounds(viewport, { width: 800, height: 480 });
        const rgb = new Uint8Array([255, 0, 0, 0, 255, 0]);

        asciiRenderer.renderColor(canvas, viewport, '@#', rgb, 2, 1, 'backlight', 50);

        expect(asciiRenderer.getRendererBackend(canvas)).toBe('webgl2');
        expect(canvas.getContext).toHaveBeenCalledWith('webgl2', expect.any(Object));
        expect(canvas.getContext).not.toHaveBeenCalledWith('2d', expect.anything());
        expect(canvas.getContext).not.toHaveBeenCalledWith('2d');
        expect(gl.drawArrays).toHaveBeenCalledWith(gl.TRIANGLES, 0, 3);

        // Backing dimensions scale by capped DPR (2)
        const cssW = parseInt(canvas.style.width, 10);
        const cssH = parseInt(canvas.style.height, 10);
        expect(canvas.width).toBe(cssW * 2);
        expect(canvas.height).toBe(cssH * 2);

        // Subsequent render reuses state and calls webgl.ensureResources
        const ensureSpy = jest.spyOn(studio.webgl, 'ensureResources');
        asciiRenderer.renderColor(canvas, viewport, '##', rgb, 2, 1, 'terminal', 0);
        expect(ensureSpy).toHaveBeenCalledTimes(1);
    });

    test('falls back to 2D canvas backend when WebGL2 is unavailable', () => {
        const mockMeasure2d = createMock2DContext();
        jest.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue(mockMeasure2d);

        const render2dCtx = createMock2DContext();
        const canvas = document.createElement('canvas');
        canvas.getContext = jest.fn((type) => (type === '2d' ? render2dCtx : null));

        const viewport = document.createElement('div');
        mockElementBounds(viewport, { width: 640, height: 360 });
        const rgb = [10, 20, 30, 40, 50, 60];

        asciiRenderer.renderColor(canvas, viewport, 'AB', rgb, 2, 1, 'terminal', 0);

        expect(asciiRenderer.getRendererBackend(canvas)).toBe('2d');
        expect(render2dCtx.fillText).toHaveBeenCalledTimes(2);
    });

    test('handles neither WebGL2 nor 2D context available cleanly with backend "none"', () => {
        jest.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue(null);

        const canvas = document.createElement('canvas');
        canvas.getContext = jest.fn(() => null);
        const viewport = document.createElement('div');
        mockElementBounds(viewport, { width: 640, height: 360 });

        expect(() => {
            asciiRenderer.renderColor(canvas, viewport, '@', null, 1, 1, 'terminal', 0);
        }).not.toThrow();
        expect(asciiRenderer.getRendererBackend(canvas)).toBe('none');
    });

    test('renderColor no-ops when canvas or text is missing and caps DPR at 2', () => {
        Object.defineProperty(window, 'devicePixelRatio', { configurable: true, value: 4 });
        jest.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue(createMock2DContext());

        const canvas = document.createElement('canvas');
        canvas.getContext = jest.fn((type) => (type === '2d' ? createMock2DContext() : null));
        const viewport = document.createElement('div');
        mockElementBounds(viewport, { width: 640, height: 360 });

        asciiRenderer.renderColor(null, viewport, '@', null, 1, 1, 'terminal', 0);
        asciiRenderer.renderColor(canvas, viewport, '', null, 1, 1, 'terminal', 0);
        expect(asciiRenderer.getRendererBackend(canvas)).toBe('none');

        asciiRenderer.renderColor(canvas, viewport, '@', null, 1, 1, 'terminal', 0);
        const cssW = parseInt(canvas.style.width, 10);
        // DPR 4 is capped at 2
        expect(canvas.width).toBe(cssW * 2);
    });

    describe('clear', () => {
        test('does NOT call getContext("2d") on an uninitialized canvas so WebGL2 stays available', () => {
            const pre = document.createElement('pre');
            pre.textContent = 'old';
            const underlay = document.createElement('canvas');
            const uCtx = createMock2DContext();
            underlay.getContext = jest.fn(() => uCtx);
            const canvas = document.createElement('canvas');
            canvas.getContext = jest.fn();
            const viewport = document.createElement('div');
            viewport.style.setProperty('--viewport-ambient-bg', 'rgb(10,20,30)');

            asciiRenderer.clear(pre, underlay, canvas, viewport);

            expect(canvas.getContext).not.toHaveBeenCalled();
            expect(pre.textContent).toBe('');
            expect(viewport.style.getPropertyValue('--viewport-ambient-bg')).toBe('');
            expect(asciiRenderer.getRendererBackend(canvas)).toBe('none');
        });

        test('clears initialized WebGL2 canvas via webgl.clear and 2D canvas via canvas2d.clear', () => {
            jest.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue(createMock2DContext());
            const viewport = document.createElement('div');
            mockElementBounds(viewport, { width: 640, height: 360 });

            // WebGL2 canvas
            const gl = createMockWebGL2Context();
            const glCanvas = document.createElement('canvas');
            glCanvas.getContext = jest.fn((type) => (type === 'webgl2' ? gl : null));
            asciiRenderer.renderColor(glCanvas, viewport, '@', null, 1, 1, 'terminal', 0);

            asciiRenderer.clear(null, null, glCanvas, viewport);
            expect(gl.clear).toHaveBeenCalledWith(gl.COLOR_BUFFER_BIT);

            // 2D canvas
            const ctx2d = createMock2DContext();
            const c2dCanvas = document.createElement('canvas');
            c2dCanvas.getContext = jest.fn((type) => (type === '2d' ? ctx2d : null));
            asciiRenderer.renderColor(c2dCanvas, viewport, '@', null, 1, 1, 'terminal', 0);

            ctx2d.fillRect.mockClear();
            asciiRenderer.clear(null, null, c2dCanvas, viewport);
            expect(ctx2d.setTransform).toHaveBeenCalledWith(1, 0, 0, 1, 0, 0);
            expect(ctx2d.fillRect).toHaveBeenCalledWith(0, 0, c2dCanvas.width, c2dCanvas.height);
        });

        test('flushes the jitter buffer when clear is called', () => {
            jest.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue(createMock2DContext());
            const flushSpy = jest.spyOn(studio.jitterBuffer, 'flush');
            const pre = document.createElement('pre');
            const viewport = document.createElement('div');
            mockElementBounds(viewport, { width: 640, height: 360 });

            asciiRenderer.enqueueMono(pre, null, viewport, 'F1', 10, 5, 'PhosphorGreen', ' .#', 'Terminal', 0, 0, 20, 1);
            asciiRenderer.enqueueMono(pre, null, viewport, 'F2', 10, 5, 'PhosphorGreen', ' .#', 'Terminal', 0, 50, 20, 1);
            expect(asciiRenderer.getBufferStats().queuedFrames).toBe(1);

            asciiRenderer.clear(pre, null, null, viewport);
            expect(flushSpy).toHaveBeenCalledTimes(1);
            expect(asciiRenderer.getBufferStats().queuedFrames).toBe(0);
        });
    });

    describe('jitter buffer facade wiring', () => {
        test('enqueueMono, enqueueColor, flushBuffer, and getBufferStats delegate to studio.jitterBuffer', () => {
            const enqueueMonoSpy = jest.spyOn(studio.jitterBuffer, 'enqueueMono');
            const enqueueColorSpy = jest.spyOn(studio.jitterBuffer, 'enqueueColor');
            const flushSpy = jest.spyOn(studio.jitterBuffer, 'flush');

            const pre = document.createElement('pre');
            const canvas = document.createElement('canvas');
            canvas.getContext = jest.fn((type) => (type === '2d' ? createMock2DContext() : null));
            jest.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue(createMock2DContext());
            const viewport = document.createElement('div');
            mockElementBounds(viewport, { width: 640, height: 360 });

            asciiRenderer.enqueueMono(pre, null, viewport, 'M1', 10, 5, 'AmberCrt', ' .#', 'Terminal', 0, 0, 20, 1);
            expect(enqueueMonoSpy).toHaveBeenCalledWith(pre, null, viewport, 'M1', 10, 5, 'AmberCrt', ' .#', 'Terminal', 0, 0, 20, 1);
            expect(pre.textContent).toBe('M1');

            const rgb = new Uint8Array([255, 0, 0]);
            asciiRenderer.enqueueColor(canvas, viewport, '@', rgb, 1, 1, 'Terminal', 0, 50, 20, 2);
            expect(enqueueColorSpy).toHaveBeenCalledWith(canvas, viewport, '@', rgb, 1, 1, 'Terminal', 0, 50, 20, 2);
            expect(asciiRenderer.getBufferStats().generation).toBe(2);

            asciiRenderer.flushBuffer();
            expect(flushSpy).toHaveBeenCalledTimes(1);
        });
    });
});
