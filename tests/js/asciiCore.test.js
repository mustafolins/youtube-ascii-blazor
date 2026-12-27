const { loadModules, createMock2DContext, mockElementBounds } = require('./testHelpers');

describe('asciiCore', () => {
    let studio;
    let originalResizeObserver;

    beforeEach(() => {
        originalResizeObserver = global.ResizeObserver;
        document.body.innerHTML = '';
        ({ studio } = loadModules(['asciiCore']));
    });

    afterEach(() => {
        global.ResizeObserver = originalResizeObserver;
        document.body.innerHTML = '';
    });

    describe('config constants', () => {
        test('exports expected shared typography, color, and smoothing constants', () => {
            expect(studio.config.MONO_FONT_STACK).toContain('JetBrains Mono');
            expect(studio.config.MONO_FONT_STACK).toContain('monospace');
            expect(studio.config.FONT_WEIGHT).toBe('600');
            expect(studio.config.TERMINAL_BG).toBe('#05070a');
            expect(studio.config.BACKLIGHT_FLOOR).toEqual([11, 15, 20]);
            expect(studio.config.PAPER_BASE).toEqual([242, 239, 232]);
            expect(studio.config.PAPER_SHADE).toEqual([196, 187, 171]);
            expect(studio.config.LINE_HEIGHT_RATIO).toBe(1.04);
            expect(studio.config.EMA_ALPHA).toBe(0.10);
        });
    });

    describe('color.normalizeRgbBytes', () => {
        test('returns null for nullish, empty, or unsupported inputs', () => {
            expect(studio.color.normalizeRgbBytes(null)).toBeNull();
            expect(studio.color.normalizeRgbBytes(undefined)).toBeNull();
            expect(studio.color.normalizeRgbBytes('')).toBeNull();
            expect(studio.color.normalizeRgbBytes(42)).toBeNull();
            expect(studio.color.normalizeRgbBytes({ r: 1, g: 2, b: 3 })).toBeNull();
        });

        test('returns the same Uint8Array instance unchanged', () => {
            const input = new Uint8Array([10, 20, 30]);
            const result = studio.color.normalizeRgbBytes(input);
            expect(result).toBe(input);
        });

        test('wraps other ArrayBufferView types preserving byteOffset and byteLength', () => {
            const backing = new ArrayBuffer(8);
            const full = new Uint8Array(backing);
            full.set([0, 1, 10, 20, 30, 40, 2, 3]);
            const slice = new Uint8ClampedArray(backing, 2, 4);

            const result = studio.color.normalizeRgbBytes(slice);
            expect(result).toBeInstanceOf(Uint8Array);
            expect(Array.from(result)).toEqual([10, 20, 30, 40]);
        });

        test('converts plain arrays to Uint8Array', () => {
            const result = studio.color.normalizeRgbBytes([255, 128, 0, 64]);
            expect(result).toBeInstanceOf(Uint8Array);
            expect(Array.from(result)).toEqual([255, 128, 0, 64]);
        });

        test('decodes valid base64 strings into Uint8Array', () => {
            const b64 = btoa(String.fromCharCode(1, 127, 255));
            const result = studio.color.normalizeRgbBytes(b64);
            expect(result).toBeInstanceOf(Uint8Array);
            expect(Array.from(result)).toEqual([1, 127, 255]);
        });

        test('returns null for malformed base64 strings', () => {
            expect(studio.color.normalizeRgbBytes('%%%not-base64%%%')).toBeNull();
        });
    });

    describe('color ambient RGB smoothing, reset, and backdrop', () => {
        test('computes initial ambient RGB with mix scaling and channel floor/ceiling clamping', () => {
            // Very dark frame -> clamped to floor (12, 14, 18)
            const darkBytes = new Uint8Array([0, 0, 0, 0, 0, 0]);
            const darkResult = studio.color.computeAmbientRgb(darkBytes, 2, 0.5);
            expect(darkResult).toEqual({ r: 12, g: 14, b: 18, css: 'rgb(12,14,18)' });

            studio.color.resetAmbientRgb();

            // Very bright frame at mix=1 -> ambientScale=0.52 -> 255*0.52=132.6 -> clamped to 96
            const brightBytes = new Uint8Array([255, 255, 255]);
            const brightResult = studio.color.computeAmbientRgb(brightBytes, 1, 1.0);
            expect(brightResult).toEqual({ r: 96, g: 96, b: 96, css: 'rgb(96,96,96)' });
        });

        test('applies EMA temporal smoothing across frames and resets cleanly', () => {
            // Frame 1: avg = (100, 100, 100), mix=0.5 -> ambientScale = 0.22 + 0.15 = 0.37 -> 37
            const frame1 = new Uint8Array([100, 100, 100]);
            const res1 = studio.color.computeAmbientRgb(frame1, 1, 0.5);
            expect(res1).toEqual({ r: 37, g: 37, b: 37, css: 'rgb(37,37,37)' });

            // Frame 2: avg = (200, 200, 200) -> EMA = 0.1*200 + 0.9*100 = 110 -> 110*0.37 = 40.7 -> 41
            const frame2 = new Uint8Array([200, 200, 200]);
            const res2 = studio.color.computeAmbientRgb(frame2, 1, 0.5);
            expect(res2).toEqual({ r: 41, g: 41, b: 41, css: 'rgb(41,41,41)' });

            // After reset, Frame 2 initializes EMA directly at 200 -> 200*0.37 = 74
            studio.color.resetAmbientRgb();
            const resReset = studio.color.computeAmbientRgb(frame2, 1, 0.5);
            expect(resReset).toEqual({ r: 74, g: 74, b: 74, css: 'rgb(74,74,74)' });
        });

        test('setAmbientBackdrop sets and removes --viewport-ambient-bg CSS variable', () => {
            const viewport = document.createElement('div');
            studio.color.setAmbientBackdrop(viewport, 'rgb(30,40,50)');
            expect(viewport.style.getPropertyValue('--viewport-ambient-bg')).toBe('rgb(30,40,50)');

            studio.color.setAmbientBackdrop(viewport, null);
            expect(viewport.style.getPropertyValue('--viewport-ambient-bg')).toBe('');

            // Null viewport is a safe no-op
            expect(() => studio.color.setAmbientBackdrop(null, 'rgb(1,2,3)')).not.toThrow();
        });
    });

    describe('layout measurement and responsive typography', () => {
        test('getCharWidthRatio measures canvas glyph width and caches the ratio', () => {
            const mockCtx = createMock2DContext({
                measureText: jest.fn(() => ({ width: 580 })) // 580 / 10 chars = 58 -> 0.58
            });
            const getContextSpy = jest
                .spyOn(HTMLCanvasElement.prototype, 'getContext')
                .mockReturnValue(mockCtx);

            expect(studio.layout.getCharWidthRatio()).toBeCloseTo(0.58, 5);
            // Second call uses cached value without creating/querying another context
            expect(studio.layout.getCharWidthRatio()).toBeCloseTo(0.58, 5);
            expect(getContextSpy).toHaveBeenCalledTimes(1);
        });

        test('getCharWidthRatio falls back to 0.6 when context unavailable or measurement out of range', () => {
            jest.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue(null);
            expect(studio.layout.getCharWidthRatio()).toBe(0.6);

            // Reload module to clear cached ratio and test out-of-range width
            ({ studio } = loadModules(['asciiCore']));
            const badCtx = createMock2DContext({
                measureText: jest.fn(() => ({ width: 950 })) // 95 >= 90 -> invalid
            });
            jest.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue(badCtx);
            expect(studio.layout.getCharWidthRatio()).toBe(0.6);

            // Reload module and test thrown error
            ({ studio } = loadModules(['asciiCore']));
            jest.spyOn(HTMLCanvasElement.prototype, 'getContext').mockImplementation(() => {
                throw new Error('canvas blocked');
            });
            expect(studio.layout.getCharWidthRatio()).toBe(0.6);
        });

        test('measureContainerBounds subtracts padding and 4px margin with minimum bounds', () => {
            const container = document.createElement('div');
            mockElementBounds(container, {
                width: 800,
                height: 600,
                paddingLeft: 16,
                paddingRight: 20,
                paddingTop: 10,
                paddingBottom: 14
            });

            const bounds = studio.layout.measureContainerBounds(container);
            expect(bounds).toEqual({
                width: 800 - 36 - 4,
                height: 600 - 24 - 4
            });

            // Small container clamps to 240x140
            mockElementBounds(container, { width: 100, height: 50 });
            expect(studio.layout.measureContainerBounds(container)).toEqual({
                width: 240,
                height: 140
            });
        });

        test('getContainerBounds prefers viewportScreen, caches result, and observes resizes', () => {
            let observerCallback = null;
            const observeMock = jest.fn();
            global.ResizeObserver = jest.fn((cb) => {
                observerCallback = cb;
                return { observe: observeMock };
            });

            const viewport = document.createElement('div');
            const pre = document.createElement('pre');
            viewport.appendChild(pre);
            document.body.appendChild(viewport);
            mockElementBounds(viewport, { width: 1000, height: 500 });

            jest.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue(createMock2DContext());

            const first = studio.layout.getContainerBounds(pre, viewport);
            expect(first).toEqual({ width: 996, height: 496 });
            expect(observeMock).toHaveBeenCalledTimes(1);
            expect(observeMock).toHaveBeenCalledWith(viewport);

            // Cached bounds are returned without re-reading getBoundingClientRect
            viewport.getBoundingClientRect.mockClear();
            const second = studio.layout.getContainerBounds(pre, viewport);
            expect(second).toBe(first);
            expect(viewport.getBoundingClientRect).not.toHaveBeenCalled();

            // Simulate ResizeObserver update with an active connected mono render
            studio.layout.setLastMonoRender(pre, viewport, 80, 24);
            studio.layout.applyMonoSizing(pre, viewport, 80, 24);
            const initialFontSize = pre.style.fontSize;

            mockElementBounds(viewport, { width: 500, height: 250 });
            observerCallback([{ target: viewport }]);

            expect(pre.style.fontSize).not.toBe(initialFontSize);
            expect(studio.layout.getContainerBounds(pre, viewport)).toEqual({ width: 496, height: 246 });
        });

        test('getContainerBounds falls back to parentElement and then element itself', () => {
            global.ResizeObserver = undefined;
            const parent = document.createElement('div');
            const child = document.createElement('canvas');
            parent.appendChild(child);
            mockElementBounds(parent, { width: 640, height: 360 });

            expect(studio.layout.getContainerBounds(child, null)).toEqual({ width: 636, height: 356 });

            const orphan = document.createElement('canvas');
            mockElementBounds(orphan, { width: 500, height: 300 });
            expect(studio.layout.getContainerBounds(orphan, null)).toEqual({ width: 496, height: 296 });
        });

        test('computeOptimalFontSize respects width/height limits, 0.25px floor, min 4, max 24, and defaults', () => {
            jest.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue(createMock2DContext());

            // Width-constrained: 600 / (100 * 0.6) = 10
            expect(studio.layout.computeOptimalFontSize({ width: 600, height: 1000 }, 100, 30)).toBe(10);

            // Height-constrained: 313 / (30 * 1.04) = 10.032 -> floored to 10
            expect(studio.layout.computeOptimalFontSize({ width: 2000, height: 313 }, 100, 30)).toBe(10);

            // Floors to 0.25px increments: 611 / (100 * 0.6) = 10.1833 -> 10
            expect(studio.layout.computeOptimalFontSize({ width: 611, height: 1000 }, 100, 30)).toBe(10);
            // 616 / (100 * 0.6) = 10.2666 -> 10.25
            expect(studio.layout.computeOptimalFontSize({ width: 616, height: 1000 }, 100, 30)).toBe(10.25);

            // Caps at max 24px
            expect(studio.layout.computeOptimalFontSize({ width: 5000, height: 5000 }, 20, 10)).toBe(24);

            // Clamps at min 4px
            expect(studio.layout.computeOptimalFontSize({ width: 240, height: 140 }, 300, 100)).toBe(4);

            // Defaults falsy cols/rows to 120/30 -> 720 / (120 * 0.6) = 10
            expect(studio.layout.computeOptimalFontSize({ width: 720, height: 1000 }, 0, 0)).toBe(10);
        });

        test('applyMonoSizing sets styles and skips redundant updates when sizing key matches', () => {
            global.ResizeObserver = undefined;
            jest.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue(createMock2DContext());

            const viewport = document.createElement('div');
            const pre = document.createElement('pre');
            mockElementBounds(viewport, { width: 724, height: 600 });

            studio.layout.applyMonoSizing(pre, viewport, 120, 30);
            expect(pre.style.fontSize).toBe('10px');
            expect(pre.style.lineHeight).toBe('1.04');
            expect(pre.style.fontWeight).toBe('600');
            expect(pre.dataset.asciiSizing).toBe('10:1.04:600');

            // Mutate fontSize manually while keeping dataset key -> should not overwrite
            pre.style.fontSize = '99px';
            studio.layout.applyMonoSizing(pre, viewport, 120, 30);
            expect(pre.style.fontSize).toBe('99px');

            // Null preElement is a safe no-op
            expect(() => studio.layout.applyMonoSizing(null, viewport, 120, 30)).not.toThrow();
        });

        test('ensureResizeListener binds once and re-applies sizing for connected lastMonoRender', () => {
            global.ResizeObserver = undefined;
            jest.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue(createMock2DContext());
            const addEventSpy = jest.spyOn(window, 'addEventListener');

            studio.layout.ensureResizeListener();
            studio.layout.ensureResizeListener();

            const resizeCalls = addEventSpy.mock.calls.filter(([event]) => event === 'resize');
            expect(resizeCalls).toHaveLength(1);
            const resizeHandler = resizeCalls[0][1];

            try {
                const viewport = document.createElement('div');
                const pre = document.createElement('pre');
                viewport.appendChild(pre);
                document.body.appendChild(viewport);
                mockElementBounds(viewport, { width: 724, height: 600 });

                studio.layout.setLastMonoRender(pre, viewport, 120, 30);
                studio.layout.applyMonoSizing(pre, viewport, 120, 30);
                expect(pre.style.fontSize).toBe('10px');

                mockElementBounds(viewport, { width: 364, height: 600 });
                resizeHandler();
                expect(pre.style.fontSize).toBe('5px');

                // After clearLastMonoRender, resize does nothing
                studio.layout.clearLastMonoRender();
                mockElementBounds(viewport, { width: 724, height: 600 });
                resizeHandler();
                expect(pre.style.fontSize).toBe('5px');
            } finally {
                window.removeEventListener('resize', resizeHandler);
            }
        });
    });
});
