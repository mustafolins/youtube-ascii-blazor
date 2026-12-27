const { loadModules, createMock2DContext, mockElementBounds } = require('./testHelpers');

describe('asciiMonoRenderer', () => {
    let studio;
    let originalResizeObserver;

    beforeEach(() => {
        originalResizeObserver = global.ResizeObserver;
        global.ResizeObserver = undefined;
        document.body.innerHTML = '';
        ({ studio } = loadModules(['asciiCore', 'asciiMonoRenderer']));
    });

    afterEach(() => {
        global.ResizeObserver = originalResizeObserver;
        document.body.innerHTML = '';
    });

    function createMonoDom() {
        const viewport = document.createElement('div');
        mockElementBounds(viewport, { width: 800, height: 480 });
        const pre = document.createElement('pre');
        const underlay = document.createElement('canvas');
        const uCtx = createMock2DContext();
        underlay.getContext = jest.fn(() => uCtx);
        viewport.appendChild(underlay);
        viewport.appendChild(pre);
        document.body.appendChild(viewport);
        return { viewport, pre, underlay, uCtx };
    }

    test('safely no-ops when preElement is null and handles missing underlayCanvas', () => {
        expect(() => {
            studio.mono.renderMono(null, null, null, '@', 10, 5, 'phosphorgreen', ' .@', 'backlight', 50);
        }).not.toThrow();

        jest.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue(createMock2DContext());
        const viewport = document.createElement('div');
        mockElementBounds(viewport, { width: 800, height: 480 });
        viewport.style.setProperty('--viewport-ambient-bg', 'rgb(10,20,30)');
        const pre = document.createElement('pre');

        studio.mono.renderMono(pre, null, viewport, 'HELLO', 10, 5, 'phosphorgreen', ' .@', 'backlight', 50);
        expect(pre.textContent).toBe('HELLO');
        expect(pre.style.fontSize).toMatch(/^\d+(\.\d+)?px$/);
        expect(viewport.style.getPropertyValue('--viewport-ambient-bg')).toBe('');
    });

    test('terminal mode, zero strength, and empty text hide underlay and clear ambient backdrop', () => {
        jest.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue(createMock2DContext());
        const { viewport, pre, underlay } = createMonoDom();

        viewport.style.setProperty('--viewport-ambient-bg', 'rgb(10,20,30)');
        studio.mono.renderMono(pre, underlay, viewport, '@#', 2, 1, 'phosphorgreen', ' .@#', 'terminal', 80);
        expect(underlay.classList.contains('is-hidden')).toBe(true);
        expect(viewport.style.getPropertyValue('--viewport-ambient-bg')).toBe('');

        underlay.classList.remove('is-hidden');
        studio.mono.renderMono(pre, underlay, viewport, '@#', 2, 1, 'phosphorgreen', ' .@#', 'backlight', 0);
        expect(underlay.classList.contains('is-hidden')).toBe(true);

        underlay.classList.remove('is-hidden');
        studio.mono.renderMono(pre, underlay, viewport, '', 2, 1, 'phosphorgreen', ' .@#', 'backlight', 50);
        expect(underlay.classList.contains('is-hidden')).toBe(true);
    });

    test('backlight and celltint modes render theme-tinted underlay pixels, pad short rows, and toggle is-pixelated', () => {
        jest.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue(createMock2DContext());
        const { viewport, pre, underlay, uCtx } = createMonoDom();

        // Ramp ' @' -> ' ' has intensity 0, '@' has intensity 1
        // Text has short first line '@' (col 1 padded with base) and missing second row (padded with base)
        studio.mono.renderMono(pre, underlay, viewport, '@\n', 2, 2, 'phosphorgreen', ' @', 'backlight', 100);

        expect(underlay.classList.contains('is-hidden')).toBe(false);
        expect(underlay.classList.contains('is-pixelated')).toBe(false);
        expect(underlay.width).toBe(2);
        expect(underlay.height).toBe(2);
        expect(uCtx.putImageData).toHaveBeenCalledTimes(1);

        const imgData = uCtx.putImageData.mock.calls[0][0];
        // phosphorgreen: base=[6,15,10], tint=[46,224,96], mix=1 -> scale=0.52
        // Pixel (0,0) = '@' (intensity 1)
        expect(imgData.data[0]).toBe(Math.round(6 + (46 - 6) * 0.52));
        expect(imgData.data[1]).toBe(Math.round(15 + (224 - 15) * 0.52));
        expect(imgData.data[2]).toBe(Math.round(10 + (96 - 10) * 0.52));
        expect(imgData.data[3]).toBe(255);
        // Pixel (1,0) padded with base
        expect(Array.from(imgData.data.slice(4, 8))).toEqual([6, 15, 10, 255]);
        // Row 1 trailing pixels padded with base
        expect(Array.from(imgData.data.slice(8, 12))).toEqual([6, 15, 10, 255]);
        expect(Array.from(imgData.data.slice(12, 16))).toEqual([6, 15, 10, 255]);

        // Re-rendering at same size reuses cached ImageData and switches to celltint (is-pixelated=true)
        expect(uCtx.createImageData).toHaveBeenCalledTimes(1);
        studio.mono.renderMono(pre, underlay, viewport, '@@\n@@', 2, 2, 'ambercrt', ' @', 'celltint', 50);
        expect(uCtx.createImageData).toHaveBeenCalledTimes(1);
        expect(underlay.classList.contains('is-pixelated')).toBe(true);

        // Changing dimensions creates a new ImageData buffer
        studio.mono.renderMono(pre, underlay, viewport, '@@@', 3, 1, 'classicwhite', ' @', 'backlight', 50);
        expect(uCtx.createImageData).toHaveBeenCalledTimes(2);
        expect(underlay.width).toBe(3);
        expect(underlay.height).toBe(1);
    });

    test('supports lightpaper theme scale and inverted ambient intensity with EMA smoothing', () => {
        jest.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue(createMock2DContext());
        const { viewport, pre, underlay, uCtx } = createMonoDom();

        // Backlight on lightpaper uses scale = mix * 0.55 and PAPER_BASE -> PAPER_SHADE
        studio.mono.renderMono(pre, underlay, viewport, '@', 1, 1, 'lightpaper', ' @', 'backlight', 100);
        const imgData = uCtx.putImageData.mock.calls[0][0];
        const [baseR, baseG, baseB] = studio.config.PAPER_BASE;
        const [shadeR, shadeG, shadeB] = studio.config.PAPER_SHADE;
        expect(imgData.data[0]).toBe(Math.round(baseR + (shadeR - baseR) * 0.55));
        expect(imgData.data[1]).toBe(Math.round(baseG + (shadeG - baseG) * 0.55));
        expect(imgData.data[2]).toBe(Math.round(baseB + (shadeB - baseB) * 0.55));

        // Ambient mode on lightpaper inverts intensity (space -> 1.0, '@' -> 0.0)
        // With all spaces: mean=1.0, emaMono=1.0, mix=1 -> t=min(1, 1.15)=1 -> ambientMax=[231, 225, 213]
        studio.mono.renderMono(pre, underlay, viewport, '  ', 2, 1, 'lightpaper', ' @', 'ambient', 100);
        expect(underlay.classList.contains('is-hidden')).toBe(true);
        expect(viewport.style.getPropertyValue('--viewport-ambient-bg')).toBe('rgb(231,225,213)');

        // Next frame with all '@' (inverted intensity=0): emaMono = 0.1*0 + 0.9*1 = 0.9 -> t=min(1, 0.9*0.5*1.15)=0.5175
        studio.mono.renderMono(pre, underlay, viewport, '@@', 2, 1, 'lightpaper', ' @', 'ambient', 50);
        const t = 0.9 * 0.5 * 1.15;
        const expR = Math.round(242 + (231 - 242) * t);
        const expG = Math.round(239 + (225 - 239) * t);
        const expB = Math.round(232 + (213 - 232) * t);
        expect(viewport.style.getPropertyValue('--viewport-ambient-bg')).toBe(`rgb(${expR},${expG},${expB})`);
    });

    test('falls back to phosphorgreen theme and default ramp for unknown theme or short ramp', () => {
        jest.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue(createMock2DContext());
        const { viewport, pre, underlay } = createMonoDom();

        // '@' is the max char in default ramp ' .:-=+*#%@' (intensity=1.0)
        studio.mono.renderMono(pre, underlay, viewport, '@', 1, 1, 'unknownTheme', '', 'ambient', 100);
        // phosphorgreen ambientMax is [22, 68, 38]
        expect(viewport.style.getPropertyValue('--viewport-ambient-bg')).toBe('rgb(22,68,38)');
    });

    test('clearMono resets pre text, sizing key, underlay visibility/fill, and EMA state', () => {
        jest.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue(createMock2DContext());
        const { viewport, pre, underlay, uCtx } = createMonoDom();

        studio.mono.renderMono(pre, underlay, viewport, '@@', 2, 1, 'phosphorgreen', ' @', 'backlight', 80);
        expect(pre.textContent).toBe('@@');
        expect(pre.dataset.asciiSizing).not.toBe('');
        expect(underlay.classList.contains('is-hidden')).toBe(false);

        studio.mono.clearMono(pre, underlay);

        expect(pre.textContent).toBe('');
        expect(pre.dataset.asciiSizing).toBe('');
        expect(underlay.classList.contains('is-hidden')).toBe(true);
        expect(uCtx.fillStyle).toBe(studio.config.TERMINAL_BG);
        expect(uCtx.fillRect).toHaveBeenCalledWith(0, 0, underlay.width, underlay.height);

        // Next ambient frame starts fresh without stale EMA
        studio.mono.renderMono(pre, underlay, viewport, '  ', 2, 1, 'phosphorgreen', ' @', 'ambient', 100);
        // intensity=0 -> base=[6,15,10]
        expect(viewport.style.getPropertyValue('--viewport-ambient-bg')).toBe('rgb(6,15,10)');
    });
});
