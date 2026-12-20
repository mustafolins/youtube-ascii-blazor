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
    let currentVolume = 0.8;
    let currentMuted = false;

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

    window.asciiAudio = {
        unlock: unlockAudio,
        play: playAudio,
        pause: pauseAudio,
        stop: stopAudio,
        setVolume: setAudioVolume,
        setMuted: setAudioMuted
    };
})();
