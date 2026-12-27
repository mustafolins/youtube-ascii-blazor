(() => {
    'use strict';

    // =========================================================================
    // Synchronized Live Audio Player (single shared <audio> element)
    // =========================================================================

    const SILENT_WAV_DATA_URI = 'data:audio/wav;base64,UklGRigAAABXQVZFZm10IBIAAAABAAEARKwAAIhYAQACABAAAABkYXRhAgAAAAEA';

    let audioElement = null;
    let audioUnlocked = false;
    let audioAutoplayBlocked = false;
    let currentAudioUrl = null;
    let currentStartOffsetSeconds = 0;
    let currentVolume = 0.8;
    let currentMuted = false;

    function parseStartOffsetSeconds(url) {
        if (!url || typeof url !== 'string') {
            return 0;
        }
        try {
            const base = (typeof window !== 'undefined' && window.location && window.location.origin && window.location.origin !== 'null')
                ? window.location.origin
                : 'http://localhost';
            const parsed = new URL(url, base);
            const raw = parsed.searchParams.get('t');
            if (raw !== null && raw !== '') {
                const value = Number(raw);
                if (Number.isFinite(value) && value >= 0) {
                    return value;
                }
            }
        } catch {
            const match = /[?&]t=([^&]+)/.exec(url);
            if (match) {
                const value = Number(decodeURIComponent(match[1]));
                if (Number.isFinite(value) && value >= 0) {
                    return value;
                }
            }
        }
        return 0;
    }

    function clampVolume(volume) {
        const num = Number(volume);
        if (!Number.isFinite(num)) {
            return currentVolume;
        }
        return Math.max(0, Math.min(1, num));
    }

    function ensureAudioElement() {
        if (!audioElement) {
            audioElement = document.createElement('audio');
            audioElement.preload = 'none';
            audioElement.setAttribute('playsinline', '');
            audioElement.volume = currentVolume;
            audioElement.muted = currentMuted;
        }
        return audioElement;
    }

    function isAutoplayError(err) {
        if (!err) return false;
        if (err.name === 'NotAllowedError') return true;
        const msg = String(err.message || '');
        return /autoplay|user didn't interact|not allowed/i.test(msg);
    }

    function teardownAudioElement() {
        currentAudioUrl = null;
        currentStartOffsetSeconds = 0;
        audioAutoplayBlocked = false;
        if (!audioElement) {
            return;
        }
        try {
            audioElement.pause();
            audioElement.removeAttribute('src');
            audioElement.load();
        } catch {
            // Ignore teardown errors during navigation/dispose.
        }
    }

    function unlockAudio() {
        const audio = ensureAudioElement();
        audio.volume = currentVolume;
        audio.muted = currentMuted;

        if (audioUnlocked || currentAudioUrl) {
            return true;
        }

        try {
            audio.muted = true;
            audio.src = SILENT_WAV_DATA_URI;
            const playPromise = audio.play();
            if (playPromise && typeof playPromise.then === 'function') {
                playPromise.then(() => {
                    audioUnlocked = true;
                    if (!currentAudioUrl && audio.src === SILENT_WAV_DATA_URI) {
                        audio.pause();
                        audio.removeAttribute('src');
                        audio.load();
                        audio.muted = currentMuted;
                    }
                }).catch(() => {
                    if (!currentAudioUrl && audio.src === SILENT_WAV_DATA_URI) {
                        audio.removeAttribute('src');
                        audio.muted = currentMuted;
                    }
                });
            }
        } catch {
            audio.muted = currentMuted;
        }

        return true;
    }

    async function playAudio(url, volume, muted) {
        currentVolume = clampVolume(volume);
        currentMuted = Boolean(muted);

        if (!url || typeof url !== 'string') {
            teardownAudioElement();
            return { started: false, autoplayBlocked: false };
        }

        const audio = ensureAudioElement();
        const targetUrl = url;
        currentAudioUrl = targetUrl;
        currentStartOffsetSeconds = parseStartOffsetSeconds(targetUrl);
        audioAutoplayBlocked = false;

        try {
            audio.pause();
            audio.volume = currentVolume;
            audio.muted = currentMuted;
            audio.src = targetUrl;

            const playPromise = audio.play();
            if (playPromise && typeof playPromise.then === 'function') {
                await playPromise;
            }

            if (currentAudioUrl !== targetUrl) {
                return { started: false, autoplayBlocked: false };
            }

            audioUnlocked = true;
            audioAutoplayBlocked = false;
            return { started: true, autoplayBlocked: false };
        } catch (err) {
            if (currentAudioUrl !== targetUrl) {
                return { started: false, autoplayBlocked: false };
            }

            if (isAutoplayError(err)) {
                audioAutoplayBlocked = true;
                return { started: false, autoplayBlocked: true };
            }

            return { started: false, autoplayBlocked: false };
        }
    }

    function pauseAudio() {
        // Clearing src + load() immediately aborts the HTTP /api/audio stream so server ffmpeg exits cleanly.
        teardownAudioElement();
    }

    function stopAudio() {
        teardownAudioElement();
    }

    async function retryBlockedPlayback() {
        if (!audioElement || !currentAudioUrl || !audioAutoplayBlocked || currentMuted) {
            return {
                started: Boolean(audioElement && currentAudioUrl && !audioElement.paused && !audioAutoplayBlocked),
                autoplayBlocked: audioAutoplayBlocked
            };
        }

        const targetUrl = currentAudioUrl;
        try {
            const playPromise = audioElement.play();
            if (playPromise && typeof playPromise.then === 'function') {
                await playPromise;
            }
            if (currentAudioUrl !== targetUrl) {
                return { started: false, autoplayBlocked: false };
            }
            audioUnlocked = true;
            audioAutoplayBlocked = false;
            return { started: true, autoplayBlocked: false };
        } catch (err) {
            if (currentAudioUrl !== targetUrl) {
                return { started: false, autoplayBlocked: false };
            }
            if (isAutoplayError(err)) {
                audioAutoplayBlocked = true;
                return { started: false, autoplayBlocked: true };
            }
            return { started: false, autoplayBlocked: false };
        }
    }

    async function setAudioVolume(volume) {
        currentVolume = clampVolume(volume);
        if (audioElement) {
            audioElement.volume = currentVolume;
        }
        if (audioAutoplayBlocked && !currentMuted && currentVolume > 0 && currentAudioUrl) {
            return retryBlockedPlayback();
        }
        return {
            started: Boolean(audioElement && currentAudioUrl && !audioElement.paused && !audioAutoplayBlocked),
            autoplayBlocked: audioAutoplayBlocked
        };
    }

    async function setAudioMuted(muted) {
        currentMuted = Boolean(muted);
        if (audioElement) {
            audioElement.muted = currentMuted;
        }
        if (!currentMuted && audioAutoplayBlocked && currentAudioUrl) {
            return retryBlockedPlayback();
        }
        return {
            started: Boolean(audioElement && currentAudioUrl && !audioElement.paused && !audioAutoplayBlocked),
            autoplayBlocked: audioAutoplayBlocked
        };
    }

    function getClock() {
        if (!audioElement || !currentAudioUrl) {
            return {
                currentTimeSeconds: 0,
                isPlaying: false,
                isBuffering: false,
                bufferedSeconds: 0
            };
        }

        const rawTime = Number(audioElement.currentTime);
        const mediaTime = Number.isFinite(rawTime) && rawTime > 0 ? rawTime : 0;
        const currentTimeSeconds = currentStartOffsetSeconds + mediaTime;
        const readyState = Number(audioElement.readyState) || 0;
        const isPlaying = Boolean(!audioElement.paused && !audioElement.ended && readyState >= 2);
        const isBuffering = Boolean(!audioElement.paused && !audioElement.ended && readyState < 3);

        let bufferedSeconds = 0;
        const buffered = audioElement.buffered;
        if (buffered && typeof buffered.length === 'number' && buffered.length > 0) {
            for (let i = 0; i < buffered.length; i++) {
                try {
                    const start = buffered.start(i);
                    const end = buffered.end(i);
                    if (Number.isFinite(start) && Number.isFinite(end) && start <= mediaTime + 0.25 && end > mediaTime) {
                        bufferedSeconds = Math.max(bufferedSeconds, end - mediaTime);
                    }
                } catch {
                    // Ignore out-of-range TimeRanges errors during stream teardown.
                }
            }
        }

        return {
            currentTimeSeconds,
            isPlaying,
            isBuffering,
            bufferedSeconds
        };
    }

    window.asciiAudio = {
        unlock: unlockAudio,
        play: playAudio,
        pause: pauseAudio,
        stop: stopAudio,
        setVolume: setAudioVolume,
        setMuted: setAudioMuted,
        getClock
    };
})();
