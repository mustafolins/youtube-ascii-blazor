const { loadModules, createMock2DContext } = require('./testHelpers');

describe('asciiGlyphAtlas', () => {
    let studio;

    beforeEach(() => {
        ({ studio } = loadModules(['asciiCore', 'asciiGlyphAtlas']));
    });

    describe('character indexing and lookup', () => {
        test('pre-populates space at index 0 and preset ASCII & Unicode glyphs', () => {
            const { asciiGlyphLut, unicodeGlyphMap, ATLAS_PAD } = studio.glyphAtlas;

            expect(ATLAS_PAD).toBe(1);
            expect(asciiGlyphLut[32]).toBe(0);

            // Standard ramp ASCII characters are registered with unique positive indices
            const sampleAscii = ['.', ':', '-', '=', '+', '*', '#', '%', '@', '$', '0', '1'];
            const seen = new Set();
            for (const ch of sampleAscii) {
                const idx = asciiGlyphLut[ch.charCodeAt(0)];
                expect(idx).toBeGreaterThan(0);
                expect(seen.has(idx)).toBe(false);
                seen.add(idx);
            }

            // Unicode block characters from preset ramps are registered in unicodeGlyphMap
            for (const ch of ['░', '▒', '▓', '█']) {
                const idx = unicodeGlyphMap.get(ch.charCodeAt(0));
                expect(idx).toBeGreaterThan(0);
                expect(seen.has(idx)).toBe(false);
                seen.add(idx);
            }
        });

        test('registerGlyphCode returns 0 for space and reuses existing ASCII and Unicode indices', () => {
            const { registerGlyphCode, asciiGlyphLut, unicodeGlyphMap } = studio.glyphAtlas;

            expect(registerGlyphCode(32)).toBe(0);

            const atCode = '@'.charCodeAt(0);
            const atIdx = asciiGlyphLut[atCode];
            expect(registerGlyphCode(atCode)).toBe(atIdx);

            const blockCode = '█'.charCodeAt(0);
            const blockIdx = unicodeGlyphMap.get(blockCode);
            expect(registerGlyphCode(blockCode)).toBe(blockIdx);
        });

        test('registerGlyphCode registers new ASCII and Unicode characters', () => {
            const { registerGlyphCode, asciiGlyphLut, unicodeGlyphMap } = studio.glyphAtlas;

            // Control char 1 is not in any preset ramp
            expect(asciiGlyphLut[1]).toBe(-1);
            const newAsciiIdx = registerGlyphCode(1);
            expect(newAsciiIdx).toBeGreaterThan(0);
            expect(asciiGlyphLut[1]).toBe(newAsciiIdx);

            // Box-drawing Unicode character not in presets
            const boxCode = '╔'.charCodeAt(0);
            expect(unicodeGlyphMap.has(boxCode)).toBe(false);
            const newUniIdx = registerGlyphCode(boxCode);
            expect(newUniIdx).toBe(newAsciiIdx + 1);
            expect(unicodeGlyphMap.get(boxCode)).toBe(newUniIdx);
        });

        test('caps glyph table at 256 entries and falls back to question mark glyph', () => {
            const { registerGlyphCode, asciiGlyphLut } = studio.glyphAtlas;
            const questionIdx = asciiGlyphLut[63]; // '?'
            expect(questionIdx).toBeGreaterThan(0);

            // Fill remaining slots up to MAX_GLYPHS (256)
            let lastRegistered = 0;
            for (let code = 0x2500; code < 0x2700; code++) {
                lastRegistered = registerGlyphCode(code);
            }

            // Once full, any brand-new code falls back to '?' index rather than wrapping Uint8
            expect(lastRegistered).toBe(questionIdx);
            expect(registerGlyphCode(0x2800)).toBe(questionIdx);
        });
    });

    describe('ensureGlyphAtlas creation and caching', () => {
        test('returns null if offscreen canvas 2D context is unavailable', () => {
            jest.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue(null);
            expect(studio.glyphAtlas.ensureGlyphAtlas(12, 1, 8, 13)).toBeNull();
        });

        test('builds padded 16-column atlas, draws non-space glyphs clipped to tiles, and caches by key', () => {
            const mockCtx = createMock2DContext();
            jest.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue(mockCtx);

            const atlas1 = studio.glyphAtlas.ensureGlyphAtlas(12, 2, 15, 25);
            expect(atlas1).not.toBeNull();
            expect(atlas1.cellPxW).toBe(15);
            expect(atlas1.cellPxH).toBe(25);
            expect(atlas1.strideX).toBe(15 + 2);
            expect(atlas1.strideY).toBe(25 + 2);
            expect(atlas1.widthPx).toBe(16 * 17);
            expect(atlas1.heightPx).toBeGreaterThanOrEqual(27);
            expect(atlas1.canvas.width).toBe(atlas1.widthPx);
            expect(atlas1.canvas.height).toBe(atlas1.heightPx);
            expect(atlas1.uploadSerial).toBe(1);

            expect(mockCtx.font).toContain('24px');
            expect(mockCtx.textBaseline).toBe('top');
            expect(mockCtx.textAlign).toBe('left');
            expect(mockCtx.fillStyle).toBe('#ffffff');
            expect(mockCtx.fillText.mock.calls.length).toBeGreaterThan(70);
            expect(mockCtx.clip).toHaveBeenCalledTimes(mockCtx.fillText.mock.calls.length);
            // Index 0 (space) is never drawn
            expect(mockCtx.fillText.mock.calls.some(([ch]) => ch === ' ')).toBe(false);

            // Second call with identical parameters returns cached atlas with no redraw
            mockCtx.fillText.mockClear();
            const atlas2 = studio.glyphAtlas.ensureGlyphAtlas(12, 2, 15, 25);
            expect(atlas2).toBe(atlas1);
            expect(atlas2.uploadSerial).toBe(1);
            expect(mockCtx.fillText).not.toHaveBeenCalled();
        });

        test('rebuilds atlas and increments uploadSerial when size/DPR changes or a new glyph is registered', () => {
            const mockCtx = createMock2DContext();
            jest.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue(mockCtx);

            const atlas1 = studio.glyphAtlas.ensureGlyphAtlas(10, 1, 6, 11);
            expect(atlas1.uploadSerial).toBe(1);
            const initialWidth = atlas1.widthPx;
            const initialHeight = atlas1.heightPx;

            // Registering a new glyph invalidates version; if canvas dimensions stay identical, clearRect is called
            studio.glyphAtlas.registerGlyphCode('★'.charCodeAt(0));
            const atlas2 = studio.glyphAtlas.ensureGlyphAtlas(10, 1, 6, 11);
            expect(atlas2).toBe(atlas1);
            expect(atlas2.uploadSerial).toBe(2);
            if (atlas2.widthPx === initialWidth && atlas2.heightPx === initialHeight) {
                expect(mockCtx.clearRect).toHaveBeenCalledWith(0, 0, initialWidth, initialHeight);
            }
            expect(mockCtx.fillText.mock.calls.some(([ch]) => ch === '★')).toBe(true);

            // Changing DPR invalidates cache key and resizes canvas
            const atlas3 = studio.glyphAtlas.ensureGlyphAtlas(10, 2, 12, 22);
            expect(atlas3.uploadSerial).toBe(3);
            expect(atlas3.cellPxW).toBe(12);
            expect(atlas3.cellPxH).toBe(22);
        });
    });
});
