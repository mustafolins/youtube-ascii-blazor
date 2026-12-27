(() => {
    'use strict';

    const studio = (window.__asciiStudio = window.__asciiStudio || {});

    // =========================================================================
    // Browser rAF Jitter Buffer & Audio-Clock Presentation Scheduler
    // =========================================================================

    const MAX_QUEUE_SIZE = 24;
    const AUDIO_SYNC_DEADBAND_MS = 35;
    const AUDIO_SOFT_SLEW_ALPHA = 0.30;
    const AUDIO_HARD_SNAP_MS = 300;

    let queue = [];
    let activeGeneration = 0;
    let hasPaintedInGeneration = false;
    let anchorPerfMs = null;
    let anchorMediaMs = null;
    let lastTargetFps = 20;
    let rafId = null;
    let rafUsesTimeout = false;
    let droppedFrames = 0;

    function nowMs() {
        if (typeof performance !== 'undefined' && typeof performance.now === 'function') {
            return performance.now();
        }
        return Date.now();
    }

    function cancelScheduledTick() {
        if (rafId === null) {
            return;
        }
        if (rafUsesTimeout) {
            clearTimeout(rafId);
        } else if (typeof window.cancelAnimationFrame === 'function') {
            window.cancelAnimationFrame(rafId);
        }
        rafId = null;
        rafUsesTimeout = false;
    }

    function scheduleTick() {
        if (rafId !== null || queue.length === 0) {
            return;
        }

        if (typeof window.requestAnimationFrame === 'function') {
            rafUsesTimeout = false;
            rafId = window.requestAnimationFrame(onAnimationFrame);
        } else {
            rafUsesTimeout = true;
            rafId = setTimeout(() => onAnimationFrame(nowMs()), 16);
        }
    }

    function paintFrame(entry) {
        if (entry.kind === 'color') {
            const renderColor = window.asciiRenderer && window.asciiRenderer.renderColor;
            if (typeof renderColor === 'function') {
                renderColor(
                    entry.canvasElement,
                    entry.viewportScreen,
                    entry.text,
                    entry.rgbBytes,
                    entry.cols,
                    entry.rows,
                    entry.backgroundMode,
                    entry.backlightStrength
                );
            }
            return;
        }

        const renderMono =
            (window.asciiRenderer && window.asciiRenderer.renderMono) ||
            (studio.mono && studio.mono.renderMono);
        if (typeof renderMono === 'function') {
            renderMono(
                entry.preElement,
                entry.underlayCanvas,
                entry.viewportScreen,
                entry.text,
                entry.cols,
                entry.rows,
                entry.theme,
                entry.rampChars,
                entry.backgroundMode,
                entry.backlightStrength
            );
        }
    }

    function computeTargetMediaMs(now) {
        if (anchorPerfMs === null || anchorMediaMs === null) {
            anchorPerfMs = now;
            anchorMediaMs = queue.length > 0 ? queue[0].timestampMs : 0;
        }

        const monotonicMediaMs = anchorMediaMs + Math.max(0, now - anchorPerfMs);
        let targetMediaMs = monotonicMediaMs;

        const audioApi = window.asciiAudio;
        if (audioApi && typeof audioApi.getClock === 'function') {
            try {
                const clock = audioApi.getClock();
                if (clock && clock.isPlaying && Number.isFinite(clock.currentTimeSeconds)) {
                    const audioMediaMs = clock.currentTimeSeconds * 1000;
                    const driftMs = audioMediaMs - monotonicMediaMs;
                    if (Math.abs(driftMs) > AUDIO_HARD_SNAP_MS) {
                        anchorMediaMs = audioMediaMs;
                        anchorPerfMs = now;
                        targetMediaMs = audioMediaMs;
                    } else if (Math.abs(driftMs) > AUDIO_SYNC_DEADBAND_MS) {
                        const correction = driftMs * AUDIO_SOFT_SLEW_ALPHA;
                        anchorMediaMs += correction;
                        targetMediaMs = monotonicMediaMs + correction;
                    }
                }
            } catch {
                // Fall back cleanly to monotonic clock if audio clock probe throws.
            }
        }

        return targetMediaMs;
    }

    function onAnimationFrame(rafNow) {
        rafId = null;
        rafUsesTimeout = false;

        if (queue.length === 0) {
            return;
        }

        const now = typeof rafNow === 'number' && Number.isFinite(rafNow) ? rafNow : nowMs();
        const targetMediaMs = computeTargetMediaMs(now);

        let latestDue = null;
        while (queue.length > 0 && queue[0].timestampMs <= targetMediaMs) {
            const candidate = queue.shift();
            if (latestDue !== null) {
                droppedFrames++;
            }
            latestDue = candidate;
        }

        if (latestDue !== null) {
            paintFrame(latestDue);
        }

        if (queue.length > 0) {
            scheduleTick();
        }
    }

    function flush() {
        cancelScheduledTick();
        queue = [];
        hasPaintedInGeneration = false;
        anchorPerfMs = null;
        anchorMediaMs = null;
    }

    function enqueueEntry(entry, timestampMs, targetFps, generation) {
        const parsedGen = Number(generation);
        const gen = Number.isFinite(parsedGen) ? parsedGen : activeGeneration;

        if (gen < activeGeneration) {
            return;
        }

        if (gen > activeGeneration) {
            flush();
            activeGeneration = gen;
        }

        const parsedFps = Number(targetFps);
        if (Number.isFinite(parsedFps) && parsedFps > 0) {
            lastTargetFps = parsedFps;
        }

        const now = nowMs();
        const parsedTs = Number(timestampMs);
        const safeTimestampMs = Number.isFinite(parsedTs)
            ? parsedTs
            : (anchorMediaMs !== null && anchorPerfMs !== null
                ? anchorMediaMs + Math.max(0, now - anchorPerfMs)
                : 0);

        entry.timestampMs = safeTimestampMs;
        entry.targetFps = lastTargetFps;
        entry.generation = activeGeneration;

        // Paint the very first frame of a generation immediately for zero perceived startup lag.
        if (!hasPaintedInGeneration) {
            paintFrame(entry);
            hasPaintedInGeneration = true;
            anchorPerfMs = now;
            anchorMediaMs = safeTimestampMs;
            return;
        }

        queue.push(entry);

        while (queue.length > MAX_QUEUE_SIZE) {
            queue.shift();
            droppedFrames++;
        }

        scheduleTick();
    }

    function enqueueMono(
        preElement,
        underlayCanvas,
        viewportScreen,
        text,
        cols,
        rows,
        theme,
        rampChars,
        backgroundMode,
        backlightStrength,
        timestampMs,
        targetFps,
        generation
    ) {
        enqueueEntry(
            {
                kind: 'mono',
                preElement,
                underlayCanvas,
                viewportScreen,
                text,
                cols,
                rows,
                theme,
                rampChars,
                backgroundMode,
                backlightStrength
            },
            timestampMs,
            targetFps,
            generation
        );
    }

    function enqueueColor(
        canvasElement,
        viewportScreen,
        text,
        rgbBytes,
        cols,
        rows,
        backgroundMode,
        backlightStrength,
        timestampMs,
        targetFps,
        generation
    ) {
        enqueueEntry(
            {
                kind: 'color',
                canvasElement,
                viewportScreen,
                text,
                rgbBytes,
                cols,
                rows,
                backgroundMode,
                backlightStrength
            },
            timestampMs,
            targetFps,
            generation
        );
    }

    function getStats() {
        return {
            queuedFrames: queue.length,
            droppedFrames,
            generation: activeGeneration
        };
    }

    // =========================================================================
    // Module Exports
    // =========================================================================

    studio.jitterBuffer = {
        enqueueMono,
        enqueueColor,
        flush,
        getStats
    };
})();
