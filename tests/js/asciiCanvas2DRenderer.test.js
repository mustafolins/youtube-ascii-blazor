const { loadModules, createMock2DContext } = require('./testHelpers');

describe('asciiCanvas2DRenderer', () => {
    let studio;

    beforeEach(() => {
        ({ studio } = loadModules(['asciiCore', 'asciiCanvas2DRenderer']));
    });

    test('render and clear safely no-op on null context or canvas', () => {
        expect(() => {
            studio.canvas2d.render(null, null, '@', null, false, 1, 1, 'terminal', 0.5, 12, 7, 12, 7, 12, 1);
            studio.canvas2d.clear(null, document.createElement('canvas'));
            studio.canvas2d.clear(createMock2DContext(), null);
        }).not.toThrow();
    });

    describe('background modes', () => {
        test('backlight mode blits offscreen ImageData with smoothing enabled and clears ambient backdrop', () => {
            const mainCtx = createMock2DContext();
            const offCtx = createMock2DContext();
            jest.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue(offCtx);

            const viewport = document.createElement('div');
            viewport.style.setProperty('--viewport-ambient-bg', 'rgb(10,20,30)');
            const rgb = new Uint8Array([
                200, 100, 50,
                10, 20, 30
            ]);

            studio.canvas2d.render(
                mainCtx, viewport, '@#', rgb, true,
                2, 1, 'backlight', 0.5, 12, 7.2, 12.48, 15, 13, 2
            );

            expect(mainCtx.setTransform).toHaveBeenCalledWith(2, 0, 0, 2, 0, 0);
            expect(viewport.style.getPropertyValue('--viewport-ambient-bg')).toBe('');
            expect(offCtx.putImageData).toHaveBeenCalledTimes(1);

            const imgData = offCtx.putImageData.mock.calls[0][0];
            // floor=[11,15,20], bgScale = 0.5 * 0.85 = 0.425
            expect(imgData.data[0]).toBe(Math.round(11 + (200 - 11) * 0.425));
            expect(imgData.data[1]).toBe(Math.round(15 + (100 - 15) * 0.425));
            expect(imgData.data[2]).toBe(Math.round(20 + (50 - 20) * 0.425));
            expect(imgData.data[3]).toBe(255);

            expect(mainCtx.imageSmoothingEnabled).toBe(true);
            expect(mainCtx.drawImage).toHaveBeenCalledWith(expect.any(HTMLCanvasElement), 0, 0, 15, 13);
        });

        test('celltint mode blits offscreen ImageData with imageSmoothingEnabled=false', () => {
            const mainCtx = createMock2DContext();
            const offCtx = createMock2DContext();
            jest.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue(offCtx);

            const rgb = new Uint8Array([100, 150, 200]);
            studio.canvas2d.render(
                mainCtx, null, '#', rgb, true,
                1, 1, 'celltint', 0.5, 12, 7, 12, 7, 12, 1
            );

            expect(mainCtx.imageSmoothingEnabled).toBe(false);
            expect(mainCtx.drawImage).toHaveBeenCalledTimes(1);
        });

        test('falls back to TERMINAL_BG fill if offscreen 2D context is unavailable', () => {
            const mainCtx = createMock2DContext();
            jest.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue(null);

            const rgb = new Uint8Array([100, 150, 200]);
            studio.canvas2d.render(
                mainCtx, null, '#', rgb, true,
                1, 1, 'backlight', 0.5, 12, 7, 12, 70, 40, 1
            );

            expect(mainCtx.fillRect).toHaveBeenCalledWith(0, 0, 70, 40);
            expect(mainCtx.drawImage).not.toHaveBeenCalled();
        });

        test('ambient mode fills computed ambient color and updates viewport CSS variable', () => {
            const mainCtx = createMock2DContext();
            const viewport = document.createElement('div');
            const rgb = new Uint8Array([120, 160, 200]);

            const fillStyles = [];
            Object.defineProperty(mainCtx, 'fillStyle', {
                set(v) { fillStyles.push(v); },
                get() { return fillStyles[fillStyles.length - 1] || ''; }
            });

            studio.canvas2d.render(
                mainCtx, viewport, '@', rgb, true,
                1, 1, 'ambient', 0.5, 12, 7, 12, 80, 40, 1
            );

            const expectedCss = viewport.style.getPropertyValue('--viewport-ambient-bg');
            expect(expectedCss).toMatch(/^rgb\(\d+,\d+,\d+\)$/);
            expect(fillStyles[0]).toBe(expectedCss);
            expect(mainCtx.fillRect).toHaveBeenCalledWith(0, 0, 80, 40);
        });

        test('terminal mode or zero mix fills TERMINAL_BG and clears ambient backdrop', () => {
            const mainCtx = createMock2DContext();
            const viewport = document.createElement('div');
            viewport.style.setProperty('--viewport-ambient-bg', 'rgb(50,50,50)');
            const rgb = new Uint8Array([255, 0, 0]);

            const fillStyles = [];
            Object.defineProperty(mainCtx, 'fillStyle', {
                set(v) { fillStyles.push(v); },
                get() { return fillStyles[fillStyles.length - 1] || ''; }
            });

            studio.canvas2d.render(
                mainCtx, viewport, '@', rgb, true,
                1, 1, 'terminal', 0.8, 12, 7, 12, 50, 30, 1
            );

            expect(viewport.style.getPropertyValue('--viewport-ambient-bg')).toBe('');
            expect(fillStyles[0]).toBe(studio.config.TERMINAL_BG);
            expect(mainCtx.fillRect).toHaveBeenCalledWith(0, 0, 50, 30);
        });
    });

    describe('foreground glyph rendering and highlight guard', () => {
        test('renders non-space glyphs in fallback mode using #e6edf3 without RGB bytes', () => {
            const mainCtx = createMock2DContext();

            studio.canvas2d.render(
                mainCtx, null, ' A\nB ', null, false,
                2, 2, 'terminal', 0.5, 10, 6, 10.4, 12, 21, 1
            );

            expect(mainCtx.fillStyle).toBe('#e6edf3');
            expect(mainCtx.fillText).toHaveBeenCalledTimes(2);
            expect(mainCtx.fillText).toHaveBeenNthCalledWith(1, 'A', 6, 0);
            expect(mainCtx.fillText).toHaveBeenNthCalledWith(2, 'B', 0, 10.4);
        });

        test('applies perceptual FG lift, 5-bit quantization, and highlight polarity guard when mix > 0.65', () => {
            const mainCtx = createMock2DContext();
            const offCtx = createMock2DContext();
            jest.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue(offCtx);

            const drawn = [];
            mainCtx.fillText = jest.fn((ch, x, y) => {
                drawn.push({ ch, x, y, fillStyle: mainCtx.fillStyle });
            });

            // Pixel 0: bright white (255,255,255) -> luma=255 > 204 -> etched dark ink (255>>2=63, quantized 63&0xF8=56)
            // Pixel 1: dark blue (0, 0, 100) -> lifted (44, 44, 166) -> quantized (40, 40, 160)
            const rgb = new Uint8Array([
                255, 255, 255,
                0, 0, 100
            ]);

            studio.canvas2d.render(
                mainCtx, null, '@#', rgb, true,
                2, 1, 'backlight', 0.8, 12, 7, 12, 14, 12, 1
            );

            expect(drawn).toEqual([
                { ch: '@', x: 0, y: 0, fillStyle: 'rgb(56,56,56)' },
                { ch: '#', x: 7, y: 0, fillStyle: 'rgb(40,40,160)' }
            ]);
        });

        test('uses lifted foreground (not highlight guard) on bright pixels when mix <= 0.65', () => {
            const mainCtx = createMock2DContext();
            const offCtx = createMock2DContext();
            jest.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue(offCtx);

            const drawn = [];
            mainCtx.fillText = jest.fn((ch) => {
                drawn.push({ ch, fillStyle: mainCtx.fillStyle });
            });

            const rgb = new Uint8Array([255, 255, 255]);
            studio.canvas2d.render(
                mainCtx, null, '@', rgb, true,
                1, 1, 'backlight', 0.6, 12, 7, 12, 7, 12, 1
            );

            // Lifted 255 -> 255, quantized 255 & 0xF8 = 248
            expect(drawn).toEqual([{ ch: '@', fillStyle: 'rgb(248,248,248)' }]);
        });
    });

    describe('clear', () => {
        test('resets transform and fills full backing canvas with TERMINAL_BG', () => {
            const ctx = createMock2DContext();
            const canvas = document.createElement('canvas');
            canvas.width = 640;
            canvas.height = 360;

            studio.canvas2d.clear(ctx, canvas);

            expect(ctx.setTransform).toHaveBeenCalledWith(1, 0, 0, 1, 0, 0);
            expect(ctx.fillStyle).toBe(studio.config.TERMINAL_BG);
            expect(ctx.fillRect).toHaveBeenCalledWith(0, 0, 640, 360);
        });
    });
});
