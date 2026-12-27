const { loadModules } = require('./testHelpers');

describe('asciiJitterBuffer', () => {
    let studio;
    let jitterBuffer;
    let fakeNow;
    let nextRafId;
    let rafCallbacks;
    let renderMonoMock;
    let renderColorMock;
    let origPerfNow;
    let origRaf;
    let origCancelRaf;

    function flushNextRaf(timestamp = fakeNow) {
        const entries = Array.from(rafCallbacks.entries());
        if (entries.length === 0) return false;
        const [id, cb] = entries[0];
        rafCallbacks.delete(id);
        cb(timestamp);
        return true;
    }

    beforeEach(() => {
        fakeNow = 1000;
        nextRafId = 1;
        rafCallbacks = new Map();

        origPerfNow = performance.now.bind(performance);
        jest.spyOn(performance, 'now').mockImplementation(() => fakeNow);

        origRaf = window.requestAnimationFrame;
        origCancelRaf = window.cancelAnimationFrame;

        window.requestAnimationFrame = jest.fn((cb) => {
            const id = nextRafId++;
            rafCallbacks.set(id, cb);
            return id;
        });

        window.cancelAnimationFrame = jest.fn((id) => {
            rafCallbacks.delete(id);
        });

        ({ studio } = loadModules(['asciiJitterBuffer']));
        jitterBuffer = studio.jitterBuffer;

        renderMonoMock = jest.fn();
        renderColorMock = jest.fn();
        window.asciiRenderer = {
            renderMono: renderMonoMock,
            renderColor: renderColorMock
        };
    });

    afterEach(() => {
        performance.now = origPerfNow;
        window.requestAnimationFrame = origRaf;
        window.cancelAnimationFrame = origCancelRaf;
        delete window.asciiAudio;
    });

    test('exposes the expected studio.jitterBuffer API', () => {
        expect(jitterBuffer).toEqual({
            enqueueMono: expect.any(Function),
            enqueueColor: expect.any(Function),
            flush: expect.any(Function),
            getStats: expect.any(Function)
        });
        expect(jitterBuffer.getStats()).toEqual({
            queuedFrames: 0,
            droppedFrames: 0,
            generation: 0
        });
    });

    test('paints the first mono frame of a generation immediately and queues subsequent frames for rAF', () => {
        const pre = document.createElement('pre');
        const underlay = document.createElement('canvas');
        const screen = document.createElement('div');

        // First frame paints immediately without scheduling rAF
        jitterBuffer.enqueueMono(pre, underlay, screen, 'FRAME-1', 80, 24, 'PhosphorGreen', ' .#', 'Backlight', 45, 0, 20, 1);

        expect(renderMonoMock).toHaveBeenCalledTimes(1);
        expect(renderMonoMock).toHaveBeenCalledWith(pre, underlay, screen, 'FRAME-1', 80, 24, 'PhosphorGreen', ' .#', 'Backlight', 45);
        expect(window.requestAnimationFrame).not.toHaveBeenCalled();
        expect(jitterBuffer.getStats()).toEqual({ queuedFrames: 0, droppedFrames: 0, generation: 1 });

        // Second frame (due at +50ms) is queued and schedules rAF
        jitterBuffer.enqueueMono(pre, underlay, screen, 'FRAME-2', 80, 24, 'PhosphorGreen', ' .#', 'Backlight', 45, 50, 20, 1);
        expect(renderMonoMock).toHaveBeenCalledTimes(1);
        expect(window.requestAnimationFrame).toHaveBeenCalledTimes(1);
        expect(jitterBuffer.getStats().queuedFrames).toBe(1);

        // rAF tick at +30ms: not due yet, re-schedules rAF
        fakeNow = 1030;
        flushNextRaf(fakeNow);
        expect(renderMonoMock).toHaveBeenCalledTimes(1);
        expect(jitterBuffer.getStats().queuedFrames).toBe(1);
        expect(rafCallbacks.size).toBe(1);

        // rAF tick at +50ms: due now, paints FRAME-2 and drains queue
        fakeNow = 1050;
        flushNextRaf(fakeNow);
        expect(renderMonoMock).toHaveBeenCalledTimes(2);
        expect(renderMonoMock).toHaveBeenLastCalledWith(pre, underlay, screen, 'FRAME-2', 80, 24, 'PhosphorGreen', ' .#', 'Backlight', 45);
        expect(jitterBuffer.getStats()).toEqual({ queuedFrames: 0, droppedFrames: 0, generation: 1 });
        expect(rafCallbacks.size).toBe(0);
    });

    test('paints the first color frame immediately and schedules subsequent color frames via rAF', () => {
        const canvas = document.createElement('canvas');
        const screen = document.createElement('div');
        const rgb1 = new Uint8Array([1, 2, 3]);
        const rgb2 = new Uint8Array([4, 5, 6]);

        jitterBuffer.enqueueColor(canvas, screen, 'C1', rgb1, 1, 1, 'Backlight', 50, 100, 20, 1);
        expect(renderColorMock).toHaveBeenCalledTimes(1);
        expect(renderColorMock).toHaveBeenCalledWith(canvas, screen, 'C1', rgb1, 1, 1, 'Backlight', 50);

        jitterBuffer.enqueueColor(canvas, screen, 'C2', rgb2, 1, 1, 'Backlight', 50, 150, 20, 1);
        expect(renderColorMock).toHaveBeenCalledTimes(1);

        fakeNow = 1055;
        flushNextRaf(fakeNow);
        expect(renderColorMock).toHaveBeenCalledTimes(2);
        expect(renderColorMock).toHaveBeenLastCalledWith(canvas, screen, 'C2', rgb2, 1, 1, 'Backlight', 50);
    });

    test('drops overdue intermediate frames and paints only the latest due frame', () => {
        const pre = document.createElement('pre');
        const screen = document.createElement('div');

        jitterBuffer.enqueueMono(pre, null, screen, 'F0', 10, 5, 'AmberCrt', ' .#', 'Terminal', 0, 0, 20, 1);
        jitterBuffer.enqueueMono(pre, null, screen, 'F1', 10, 5, 'AmberCrt', ' .#', 'Terminal', 0, 50, 20, 1);
        jitterBuffer.enqueueMono(pre, null, screen, 'F2', 10, 5, 'AmberCrt', ' .#', 'Terminal', 0, 100, 20, 1);
        jitterBuffer.enqueueMono(pre, null, screen, 'F3', 10, 5, 'AmberCrt', ' .#', 'Terminal', 0, 150, 20, 1);
        jitterBuffer.enqueueMono(pre, null, screen, 'F4', 10, 5, 'AmberCrt', ' .#', 'Terminal', 0, 250, 20, 1);

        // Jump clock to +160ms: F1, F2, F3 are all due -> F1 and F2 dropped, F3 painted, F4 stays queued
        fakeNow = 1160;
        flushNextRaf(fakeNow);

        expect(renderMonoMock).toHaveBeenCalledTimes(2);
        expect(renderMonoMock).toHaveBeenLastCalledWith(pre, null, screen, 'F3', 10, 5, 'AmberCrt', ' .#', 'Terminal', 0);
        expect(jitterBuffer.getStats()).toEqual({
            queuedFrames: 1,
            droppedFrames: 2,
            generation: 1
        });
    });

    test('caps queue size at 24 frames and drops oldest frames on overflow', () => {
        const pre = document.createElement('pre');
        const screen = document.createElement('div');

        // First frame paints immediately
        jitterBuffer.enqueueMono(pre, null, screen, 'F0', 10, 5, 'PhosphorGreen', ' .#', 'Terminal', 0, 0, 20, 1);

        // Enqueue 30 additional frames -> 6 oldest must be dropped, leaving 24 queued
        for (let i = 1; i <= 30; i++) {
            jitterBuffer.enqueueMono(pre, null, screen, `F${i}`, 10, 5, 'PhosphorGreen', ' .#', 'Terminal', 0, i * 50, 20, 1);
        }

        expect(jitterBuffer.getStats()).toEqual({
            queuedFrames: 24,
            droppedFrames: 6,
            generation: 1
        });

        // Advance time to F7 (350ms): F1..F6 were evicted, so F7 is now head of queue
        fakeNow = 1350;
        flushNextRaf(fakeNow);
        expect(renderMonoMock).toHaveBeenLastCalledWith(pre, null, screen, 'F7', 10, 5, 'PhosphorGreen', ' .#', 'Terminal', 0);
        expect(jitterBuffer.getStats().queuedFrames).toBe(23);
    });

    test('handles generation ordering: ignores stale frames and flushes on newer generation', () => {
        const pre = document.createElement('pre');
        const screen = document.createElement('div');

        jitterBuffer.enqueueMono(pre, null, screen, 'G2-F0', 10, 5, 'PhosphorGreen', ' .#', 'Terminal', 0, 0, 20, 2);
        jitterBuffer.enqueueMono(pre, null, screen, 'G2-F1', 10, 5, 'PhosphorGreen', ' .#', 'Terminal', 0, 50, 20, 2);

        expect(renderMonoMock).toHaveBeenCalledTimes(1);
        expect(jitterBuffer.getStats()).toEqual({ queuedFrames: 1, droppedFrames: 0, generation: 2 });

        // Stale generation 1 frame must be ignored completely
        jitterBuffer.enqueueMono(pre, null, screen, 'G1-STALE', 10, 5, 'PhosphorGreen', ' .#', 'Terminal', 0, 0, 20, 1);
        expect(renderMonoMock).toHaveBeenCalledTimes(1);
        expect(jitterBuffer.getStats()).toEqual({ queuedFrames: 1, droppedFrames: 0, generation: 2 });

        // Newer generation 3 flushes stale G2-F1, cancels pending rAF, and paints G3-F0 immediately
        jitterBuffer.enqueueMono(pre, null, screen, 'G3-F0', 10, 5, 'PhosphorGreen', ' .#', 'Terminal', 0, 5000, 20, 3);
        expect(window.cancelAnimationFrame).toHaveBeenCalledTimes(1);
        expect(renderMonoMock).toHaveBeenCalledTimes(2);
        expect(renderMonoMock).toHaveBeenLastCalledWith(pre, null, screen, 'G3-F0', 10, 5, 'PhosphorGreen', ' .#', 'Terminal', 0);
        expect(jitterBuffer.getStats()).toEqual({ queuedFrames: 0, droppedFrames: 0, generation: 3 });
    });

    test('flush clears queue, cancels rAF, and resets anchor so next frame paints immediately', () => {
        const pre = document.createElement('pre');
        const screen = document.createElement('div');

        jitterBuffer.enqueueMono(pre, null, screen, 'F0', 10, 5, 'PhosphorGreen', ' .#', 'Terminal', 0, 0, 20, 1);
        jitterBuffer.enqueueMono(pre, null, screen, 'F1', 10, 5, 'PhosphorGreen', ' .#', 'Terminal', 0, 50, 20, 1);

        expect(rafCallbacks.size).toBe(1);
        jitterBuffer.flush();

        expect(window.cancelAnimationFrame).toHaveBeenCalledTimes(1);
        expect(rafCallbacks.size).toBe(0);
        expect(jitterBuffer.getStats().queuedFrames).toBe(0);

        // Next frame in same generation paints immediately
        jitterBuffer.enqueueMono(pre, null, screen, 'F2', 10, 5, 'PhosphorGreen', ' .#', 'Terminal', 0, 2000, 20, 1);
        expect(renderMonoMock).toHaveBeenCalledTimes(2);
        expect(renderMonoMock).toHaveBeenLastCalledWith(pre, null, screen, 'F2', 10, 5, 'PhosphorGreen', ' .#', 'Terminal', 0);
    });

    describe('audio clock synchronization', () => {
        test('gently slews toward live audio clock and snaps on large drift', () => {
            const pre = document.createElement('pre');
            const screen = document.createElement('div');
            let audioClock = { isPlaying: true, currentTimeSeconds: 0.0 };
            window.asciiAudio = { getClock: jest.fn(() => audioClock) };

            jitterBuffer.enqueueMono(pre, null, screen, 'F0', 10, 5, 'PhosphorGreen', ' .#', 'Terminal', 0, 0, 20, 1);
            jitterBuffer.enqueueMono(pre, null, screen, 'F1', 10, 5, 'PhosphorGreen', ' .#', 'Terminal', 0, 100, 20, 1);
            jitterBuffer.enqueueMono(pre, null, screen, 'F2', 10, 5, 'PhosphorGreen', ' .#', 'Terminal', 0, 500, 20, 1);

            // Monotonic elapsed is 50ms, but audio is already at 200ms (drift = +150ms -> gentle slew adds 45ms => 95ms, then next tick reaches >100ms)
            audioClock = { isPlaying: true, currentTimeSeconds: 0.2 };
            fakeNow = 1050;
            flushNextRaf(fakeNow);
            expect(renderMonoMock).toHaveBeenCalledTimes(1); // 95ms < 100ms (gentle slew, not instant snap)

            fakeNow = 1066;
            flushNextRaf(fakeNow);
            expect(renderMonoMock).toHaveBeenCalledTimes(2);
            expect(renderMonoMock).toHaveBeenLastCalledWith(pre, null, screen, 'F1', 10, 5, 'PhosphorGreen', ' .#', 'Terminal', 0);

            // Large audio jump to 0.55s (drift > 300ms): snaps anchor immediately and paints F2
            audioClock = { isPlaying: true, currentTimeSeconds: 0.55 };
            fakeNow = 1082;
            flushNextRaf(fakeNow);
            expect(renderMonoMock).toHaveBeenCalledTimes(3);
            expect(renderMonoMock).toHaveBeenLastCalledWith(pre, null, screen, 'F2', 10, 5, 'PhosphorGreen', ' .#', 'Terminal', 0);
        });

        test('falls back to monotonic clock when audio is not playing or getClock throws', () => {
            const pre = document.createElement('pre');
            const screen = document.createElement('div');
            window.asciiAudio = {
                getClock: jest.fn(() => ({ isPlaying: false, currentTimeSeconds: 99 }))
            };

            jitterBuffer.enqueueMono(pre, null, screen, 'F0', 10, 5, 'PhosphorGreen', ' .#', 'Terminal', 0, 0, 20, 1);
            jitterBuffer.enqueueMono(pre, null, screen, 'F1', 10, 5, 'PhosphorGreen', ' .#', 'Terminal', 0, 50, 20, 1);

            // Audio is not playing, so monotonic clock (20ms) does not paint 50ms frame
            fakeNow = 1020;
            flushNextRaf(fakeNow);
            expect(renderMonoMock).toHaveBeenCalledTimes(1);

            // Even if getClock throws, monotonic clock still drives playback at 50ms
            window.asciiAudio.getClock.mockImplementation(() => {
                throw new Error('audio clock fault');
            });
            fakeNow = 1050;
            flushNextRaf(fakeNow);
            expect(renderMonoMock).toHaveBeenCalledTimes(2);
            expect(renderMonoMock).toHaveBeenLastCalledWith(pre, null, screen, 'F1', 10, 5, 'PhosphorGreen', ' .#', 'Terminal', 0);
        });
    });
});
