const { loadModules } = require('./testHelpers');

describe('asciiAudio', () => {
    let asciiAudio;
    let fakeAudio;

    function createFakeAudioElement() {
        const attrs = new Map();
        const el = {
            preload: '',
            volume: 1,
            muted: false,
            paused: true,
            ended: false,
            currentTime: 0,
            readyState: 0,
            buffered: { length: 0, start: () => 0, end: () => 0 },
            _src: '',
            get src() {
                return this._src;
            },
            set src(val) {
                this._src = val;
                attrs.set('src', val);
            },
            setAttribute: jest.fn((k, v) => attrs.set(k, v)),
            removeAttribute: jest.fn((k) => {
                attrs.delete(k);
                if (k === 'src') el._src = '';
            }),
            hasAttribute: (k) => attrs.has(k),
            play: jest.fn(() => {
                el.paused = false;
                return Promise.resolve();
            }),
            pause: jest.fn(() => {
                el.paused = true;
            }),
            load: jest.fn()
        };
        return el;
    }

    beforeEach(() => {
        fakeAudio = createFakeAudioElement();
        const originalCreateElement = document.createElement.bind(document);
        jest.spyOn(document, 'createElement').mockImplementation((tagName, options) => {
            if (String(tagName).toLowerCase() === 'audio') {
                return fakeAudio;
            }
            return originalCreateElement(tagName, options);
        });
        ({ asciiAudio } = loadModules(['asciiAudio']));
    });

    test('exposes the public window.asciiAudio API', () => {
        expect(asciiAudio).toEqual({
            unlock: expect.any(Function),
            play: expect.any(Function),
            pause: expect.any(Function),
            stop: expect.any(Function),
            setVolume: expect.any(Function),
            setMuted: expect.any(Function),
            getClock: expect.any(Function)
        });
    });

    describe('unlock', () => {
        test('plays silent WAV muted and cleans up audio src after resolving', async () => {
            expect(asciiAudio.unlock()).toBe(true);
            expect(fakeAudio.preload).toBe('none');
            expect(fakeAudio.setAttribute).toHaveBeenCalledWith('playsinline', '');
            expect(fakeAudio.muted).toBe(true);
            expect(fakeAudio.src).toMatch(/^data:audio\/wav;base64,/);
            expect(fakeAudio.play).toHaveBeenCalledTimes(1);

            await Promise.resolve();

            expect(fakeAudio.pause).toHaveBeenCalledTimes(1);
            expect(fakeAudio.removeAttribute).toHaveBeenCalledWith('src');
            expect(fakeAudio.load).toHaveBeenCalledTimes(1);
            expect(fakeAudio.muted).toBe(false);

            // Second unlock call is a no-op once already unlocked
            fakeAudio.play.mockClear();
            expect(asciiAudio.unlock()).toBe(true);
            expect(fakeAudio.play).not.toHaveBeenCalled();
        });

        test('restores muted state and clears src if unlock play rejects', async () => {
            fakeAudio.play.mockRejectedValueOnce(new Error('blocked'));

            expect(asciiAudio.unlock()).toBe(true);
            await Promise.resolve();
            await Promise.resolve();

            expect(fakeAudio.removeAttribute).toHaveBeenCalledWith('src');
            expect(fakeAudio.muted).toBe(false);
        });
    });

    describe('play, pause, and stop', () => {
        test('plays valid audio URL with clamped volume and muted flag', async () => {
            const result = await asciiAudio.play('/api/audio/session-1', 1.5, true);

            expect(result).toEqual({ started: true, autoplayBlocked: false });
            expect(fakeAudio.volume).toBe(1);
            expect(fakeAudio.muted).toBe(true);
            expect(fakeAudio.src).toBe('/api/audio/session-1');
            expect(fakeAudio.pause).toHaveBeenCalledTimes(1);
            expect(fakeAudio.play).toHaveBeenCalledTimes(1);
        });

        test('clamps negative volumes to 0 and keeps previous volume on NaN', async () => {
            await asciiAudio.play('/api/audio/1', -0.4, false);
            expect(fakeAudio.volume).toBe(0);

            await asciiAudio.play('/api/audio/2', 'not-a-number', false);
            expect(fakeAudio.volume).toBe(0);
        });

        test('empty or invalid URL tears down audio and returns not started', async () => {
            await asciiAudio.play('/api/audio/1', 0.5, false);
            fakeAudio.pause.mockClear();
            fakeAudio.removeAttribute.mockClear();
            fakeAudio.load.mockClear();

            const res = await asciiAudio.play('', 0.5, false);
            expect(res).toEqual({ started: false, autoplayBlocked: false });
            expect(fakeAudio.pause).toHaveBeenCalledTimes(1);
            expect(fakeAudio.removeAttribute).toHaveBeenCalledWith('src');
            expect(fakeAudio.load).toHaveBeenCalledTimes(1);
        });

        test('pause and stop abort the audio stream cleanly', async () => {
            await asciiAudio.play('/api/audio/live', 0.7, false);
            fakeAudio.pause.mockClear();
            fakeAudio.removeAttribute.mockClear();
            fakeAudio.load.mockClear();

            asciiAudio.pause();
            expect(fakeAudio.pause).toHaveBeenCalledTimes(1);
            expect(fakeAudio.removeAttribute).toHaveBeenCalledWith('src');
            expect(fakeAudio.load).toHaveBeenCalledTimes(1);

            await asciiAudio.play('/api/audio/live-2', 0.7, false);
            fakeAudio.pause.mockClear();
            fakeAudio.removeAttribute.mockClear();
            fakeAudio.load.mockClear();

            asciiAudio.stop();
            expect(fakeAudio.pause).toHaveBeenCalledTimes(1);
            expect(fakeAudio.removeAttribute).toHaveBeenCalledWith('src');
            expect(fakeAudio.load).toHaveBeenCalledTimes(1);
        });

        test('ignores superseded play promise when stop or newer play runs concurrently', async () => {
            let resolveFirst;
            fakeAudio.play.mockImplementationOnce(() => new Promise((resolve) => {
                resolveFirst = resolve;
            }));

            const firstPromise = asciiAudio.play('/api/audio/old', 0.8, false);
            asciiAudio.stop();
            resolveFirst();

            expect(await firstPromise).toEqual({ started: false, autoplayBlocked: false });
        });
    });

    describe('autoplay-blocked detection and recovery', () => {
        test('reports autoplayBlocked=true on NotAllowedError and autoplay message errors', async () => {
            const notAllowed = new Error('Playback prevented');
            notAllowed.name = 'NotAllowedError';
            fakeAudio.play.mockRejectedValueOnce(notAllowed);

            const res1 = await asciiAudio.play('/api/audio/1', 0.8, false);
            expect(res1).toEqual({ started: false, autoplayBlocked: true });

            const msgErr = new Error("play() failed because the user didn't interact with the document first");
            fakeAudio.play.mockRejectedValueOnce(msgErr);

            const res2 = await asciiAudio.play('/api/audio/2', 0.8, false);
            expect(res2).toEqual({ started: false, autoplayBlocked: true });
        });

        test('reports autoplayBlocked=false on non-autoplay errors', async () => {
            const netErr = new Error('Network connection lost');
            netErr.name = 'AbortError';
            fakeAudio.play.mockRejectedValueOnce(netErr);

            const res = await asciiAudio.play('/api/audio/1', 0.8, false);
            expect(res).toEqual({ started: false, autoplayBlocked: false });
        });

        test('setVolume retries blocked playback when unmuted and volume > 0', async () => {
            const notAllowed = new Error('not allowed');
            notAllowed.name = 'NotAllowedError';
            fakeAudio.play.mockRejectedValueOnce(notAllowed);

            const initial = await asciiAudio.play('/api/audio/1', 0.8, false);
            expect(initial).toEqual({ started: false, autoplayBlocked: true });

            // Setting volume to 0 does not retry
            fakeAudio.play.mockClear();
            const zeroRes = await asciiAudio.setVolume(0);
            expect(fakeAudio.volume).toBe(0);
            expect(fakeAudio.play).not.toHaveBeenCalled();
            expect(zeroRes).toEqual({ started: false, autoplayBlocked: true });

            // Setting volume > 0 retries and recovers
            const recovered = await asciiAudio.setVolume(0.6);
            expect(fakeAudio.volume).toBe(0.6);
            expect(fakeAudio.play).toHaveBeenCalledTimes(1);
            expect(recovered).toEqual({ started: true, autoplayBlocked: false });
        });

        test('setMuted(false) retries blocked playback while setMuted(true) does not', async () => {
            const notAllowed = new Error('autoplay blocked');
            notAllowed.name = 'NotAllowedError';
            fakeAudio.play.mockRejectedValueOnce(notAllowed);

            await asciiAudio.play('/api/audio/1', 0.8, true);

            // Muting again does not retry
            fakeAudio.play.mockClear();
            const mutedRes = await asciiAudio.setMuted(true);
            expect(fakeAudio.muted).toBe(true);
            expect(fakeAudio.play).not.toHaveBeenCalled();
            expect(mutedRes).toEqual({ started: false, autoplayBlocked: true });

            // Unmuting retries and recovers
            const unmutedRes = await asciiAudio.setMuted(false);
            expect(fakeAudio.muted).toBe(false);
            expect(fakeAudio.play).toHaveBeenCalledTimes(1);
            expect(unmutedRes).toEqual({ started: true, autoplayBlocked: false });
        });

        test('retryBlockedPlayback stays autoplayBlocked=true if retry is also rejected with NotAllowedError', async () => {
            const notAllowed = new Error('not allowed');
            notAllowed.name = 'NotAllowedError';
            fakeAudio.play
                .mockRejectedValueOnce(notAllowed)
                .mockRejectedValueOnce(notAllowed);

            await asciiAudio.play('/api/audio/1', 0.8, false);
            const retryRes = await asciiAudio.setVolume(0.9);
            expect(retryRes).toEqual({ started: false, autoplayBlocked: true });
        });
    });

    describe('getClock and ?t= start offset', () => {
        function createTimeRanges(ranges) {
            return {
                length: ranges.length,
                start: (i) => ranges[i][0],
                end: (i) => ranges[i][1]
            };
        }

        test('returns zeroed inactive snapshot before playback and after stop', async () => {
            expect(asciiAudio.getClock()).toEqual({
                currentTimeSeconds: 0,
                isPlaying: false,
                isBuffering: false,
                bufferedSeconds: 0
            });

            await asciiAudio.play('/api/audio/tok?t=42.5&g=1', 0.8, false);
            fakeAudio.currentTime = 3.25;
            fakeAudio.readyState = 4;
            fakeAudio.buffered = createTimeRanges([[0, 15.25]]);

            expect(asciiAudio.getClock()).toEqual({
                currentTimeSeconds: 45.75,
                isPlaying: true,
                isBuffering: false,
                bufferedSeconds: 12
            });

            asciiAudio.stop();
            expect(asciiAudio.getClock()).toEqual({
                currentTimeSeconds: 0,
                isPlaying: false,
                isBuffering: false,
                bufferedSeconds: 0
            });
        });

        test('defaults start offset to 0 when ?t= is missing, negative, or invalid', async () => {
            await asciiAudio.play('/api/audio/tok?g=2', 0.8, false);
            fakeAudio.currentTime = 4.5;
            fakeAudio.readyState = 3;
            expect(asciiAudio.getClock().currentTimeSeconds).toBe(4.5);

            await asciiAudio.play('/api/audio/tok?t=notanumber', 0.8, false);
            fakeAudio.currentTime = 2;
            expect(asciiAudio.getClock().currentTimeSeconds).toBe(2);

            await asciiAudio.play('/api/audio/tok?t=-5', 0.8, false);
            fakeAudio.currentTime = 1.5;
            expect(asciiAudio.getClock().currentTimeSeconds).toBe(1.5);
        });

        test('reports isPlaying and isBuffering accurately from readyState, paused, and ended', async () => {
            await asciiAudio.play('/api/audio/tok?t=10', 0.8, false);
            fakeAudio.paused = false;
            fakeAudio.ended = false;

            // readyState 1 (HAVE_METADATA): buffering, not playing
            fakeAudio.readyState = 1;
            expect(asciiAudio.getClock()).toMatchObject({ isPlaying: false, isBuffering: true });

            // readyState 2 (HAVE_CURRENT_DATA): playing and still buffering
            fakeAudio.readyState = 2;
            expect(asciiAudio.getClock()).toMatchObject({ isPlaying: true, isBuffering: true });

            // readyState 3 (HAVE_FUTURE_DATA): playing, not buffering
            fakeAudio.readyState = 3;
            expect(asciiAudio.getClock()).toMatchObject({ isPlaying: true, isBuffering: false });

            // Ended: neither playing nor buffering
            fakeAudio.ended = true;
            expect(asciiAudio.getClock()).toMatchObject({ isPlaying: false, isBuffering: false });

            // Paused: neither playing nor buffering
            fakeAudio.ended = false;
            fakeAudio.paused = true;
            fakeAudio.readyState = 1;
            expect(asciiAudio.getClock()).toMatchObject({ isPlaying: false, isBuffering: false });
        });

        test('computes bufferedSeconds from the TimeRange covering currentTime', async () => {
            await asciiAudio.play('/api/audio/tok?t=5', 0.8, false);
            fakeAudio.readyState = 4;
            fakeAudio.currentTime = 3;
            fakeAudio.buffered = createTimeRanges([[0, 8.5], [15, 25]]);

            expect(asciiAudio.getClock().bufferedSeconds).toBeCloseTo(5.5, 5);

            // When currentTime is at or beyond buffered end, returns 0
            fakeAudio.currentTime = 9;
            expect(asciiAudio.getClock().bufferedSeconds).toBe(0);
        });
    });
});
