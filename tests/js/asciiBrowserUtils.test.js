const { loadModules } = require('./testHelpers');

describe('asciiBrowserUtils', () => {
    let studio;
    let originalFullscreenElementDesc;
    let originalWebkitFullscreenElementDesc;
    let originalExitFullscreen;
    let originalWebkitExitFullscreen;
    let originalClipboardDesc;
    let originalExecCommand;
    let originalCreateObjectURL;
    let originalRevokeObjectURL;

    function setDocumentProp(name, value) {
        Object.defineProperty(document, name, {
            configurable: true,
            writable: true,
            value
        });
    }

    beforeEach(() => {
        originalFullscreenElementDesc = Object.getOwnPropertyDescriptor(document, 'fullscreenElement');
        originalWebkitFullscreenElementDesc = Object.getOwnPropertyDescriptor(document, 'webkitFullscreenElement');
        originalExitFullscreen = document.exitFullscreen;
        originalWebkitExitFullscreen = document.webkitExitFullscreen;
        originalClipboardDesc = Object.getOwnPropertyDescriptor(navigator, 'clipboard');
        originalExecCommand = document.execCommand;
        originalCreateObjectURL = URL.createObjectURL;
        originalRevokeObjectURL = URL.revokeObjectURL;

        setDocumentProp('fullscreenElement', null);
        setDocumentProp('webkitFullscreenElement', null);
        document.exitFullscreen = undefined;
        document.webkitExitFullscreen = undefined;
        document.body.innerHTML = '';

        ({ studio } = loadModules(['asciiBrowserUtils']));
    });

    afterEach(() => {
        studio.browser.unregisterShortcuts();
        jest.useRealTimers();

        if (originalFullscreenElementDesc) {
            Object.defineProperty(document, 'fullscreenElement', originalFullscreenElementDesc);
        } else {
            delete document.fullscreenElement;
        }
        if (originalWebkitFullscreenElementDesc) {
            Object.defineProperty(document, 'webkitFullscreenElement', originalWebkitFullscreenElementDesc);
        } else {
            delete document.webkitFullscreenElement;
        }
        document.exitFullscreen = originalExitFullscreen;
        document.webkitExitFullscreen = originalWebkitExitFullscreen;

        if (originalClipboardDesc) {
            Object.defineProperty(navigator, 'clipboard', originalClipboardDesc);
        } else {
            delete navigator.clipboard;
        }
        document.execCommand = originalExecCommand;
        URL.createObjectURL = originalCreateObjectURL;
        URL.revokeObjectURL = originalRevokeObjectURL;
        document.body.innerHTML = '';
    });

    describe('toggleFullscreen', () => {
        test('returns false for null element or element without fullscreen APIs', async () => {
            expect(await studio.browser.toggleFullscreen(null)).toBe(false);

            const el = document.createElement('div');
            el.requestFullscreen = undefined;
            el.webkitRequestFullscreen = undefined;
            expect(await studio.browser.toggleFullscreen(el)).toBe(false);
        });

        test('enters and exits standard fullscreen', async () => {
            const el = document.createElement('div');
            el.requestFullscreen = jest.fn(() => {
                setDocumentProp('fullscreenElement', el);
                return Promise.resolve();
            });
            document.exitFullscreen = jest.fn(() => {
                setDocumentProp('fullscreenElement', null);
                return Promise.resolve();
            });

            expect(await studio.browser.toggleFullscreen(el)).toBe(true);
            expect(el.requestFullscreen).toHaveBeenCalledTimes(1);

            expect(await studio.browser.toggleFullscreen(el)).toBe(false);
            expect(document.exitFullscreen).toHaveBeenCalledTimes(1);
        });

        test('supports webkitRequestFullscreen and webkitExitFullscreen fallbacks', async () => {
            const el = document.createElement('div');
            el.requestFullscreen = undefined;
            el.webkitRequestFullscreen = jest.fn(() => {
                setDocumentProp('webkitFullscreenElement', el);
                return Promise.resolve();
            });
            document.exitFullscreen = undefined;
            document.webkitExitFullscreen = jest.fn(() => {
                setDocumentProp('webkitFullscreenElement', null);
                return Promise.resolve();
            });

            expect(await studio.browser.toggleFullscreen(el)).toBe(true);
            expect(el.webkitRequestFullscreen).toHaveBeenCalledTimes(1);

            expect(await studio.browser.toggleFullscreen(el)).toBe(false);
            expect(document.webkitExitFullscreen).toHaveBeenCalledTimes(1);
        });

        test('catches fullscreen policy errors and returns current fullscreen state', async () => {
            const el = document.createElement('div');
            el.requestFullscreen = jest.fn(() => Promise.reject(new Error('Permission denied')));
            expect(await studio.browser.toggleFullscreen(el)).toBe(false);

            setDocumentProp('fullscreenElement', el);
            document.exitFullscreen = jest.fn(() => Promise.reject(new Error('Exit failed')));
            expect(await studio.browser.toggleFullscreen(el)).toBe(true);
        });
    });

    describe('fullscreenchange sync and Escape behavior', () => {
        test('syncs HandleFullscreenChangedAsync on fullscreenchange including external exit', () => {
            const dotNetRef = { invokeMethodAsync: jest.fn(() => Promise.resolve()) };
            const el = document.createElement('div');

            studio.browser.registerShortcuts(dotNetRef);

            // Enter fullscreen
            setDocumentProp('fullscreenElement', el);
            document.dispatchEvent(new Event('fullscreenchange'));
            expect(dotNetRef.invokeMethodAsync).toHaveBeenCalledWith('HandleFullscreenChangedAsync', true);

            // Exit fullscreen externally (browser UI / Escape)
            setDocumentProp('fullscreenElement', null);
            document.dispatchEvent(new Event('fullscreenchange'));
            expect(dotNetRef.invokeMethodAsync).toHaveBeenCalledWith('HandleFullscreenChangedAsync', false);
        });

        test('syncs HandleFullscreenChangedAsync on webkitfullscreenchange', () => {
            const dotNetRef = { invokeMethodAsync: jest.fn(() => Promise.resolve()) };
            const el = document.createElement('div');

            studio.browser.registerShortcuts(dotNetRef);

            setDocumentProp('webkitFullscreenElement', el);
            document.dispatchEvent(new Event('webkitfullscreenchange'));
            expect(dotNetRef.invokeMethodAsync).toHaveBeenCalledWith('HandleFullscreenChangedAsync', true);

            setDocumentProp('webkitFullscreenElement', null);
            document.dispatchEvent(new Event('webkitfullscreenchange'));
            expect(dotNetRef.invokeMethodAsync).toHaveBeenCalledWith('HandleFullscreenChangedAsync', false);
        });

        test('Escape while fullscreen does not preventDefault and syncs on next tick if fullscreenchange does not fire', () => {
            jest.useFakeTimers();
            const dotNetRef = { invokeMethodAsync: jest.fn(() => Promise.resolve()) };
            const el = document.createElement('div');
            setDocumentProp('fullscreenElement', el);

            studio.browser.registerShortcuts(dotNetRef);

            const escEvent = new KeyboardEvent('keydown', { key: 'Escape', cancelable: true });
            window.dispatchEvent(escEvent);

            expect(escEvent.defaultPrevented).toBe(false);
            expect(dotNetRef.invokeMethodAsync).not.toHaveBeenCalled();

            // Simulate browser exiting fullscreen natively before next tick
            setDocumentProp('fullscreenElement', null);
            jest.advanceTimersByTime(0);

            expect(dotNetRef.invokeMethodAsync).toHaveBeenCalledTimes(1);
            expect(dotNetRef.invokeMethodAsync).toHaveBeenCalledWith('HandleFullscreenChangedAsync', false);
        });

        test('fullscreenchange cancels pending Escape fallback timer to prevent duplicate sync', () => {
            jest.useFakeTimers();
            const dotNetRef = { invokeMethodAsync: jest.fn(() => Promise.resolve()) };
            const el = document.createElement('div');
            setDocumentProp('fullscreenElement', el);

            studio.browser.registerShortcuts(dotNetRef);

            window.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', cancelable: true }));

            // Browser fires fullscreenchange right away
            setDocumentProp('fullscreenElement', null);
            document.dispatchEvent(new Event('fullscreenchange'));

            jest.runAllTimers();
            expect(dotNetRef.invokeMethodAsync).toHaveBeenCalledTimes(1);
            expect(dotNetRef.invokeMethodAsync).toHaveBeenCalledWith('HandleFullscreenChangedAsync', false);
        });

        test('Escape when not in fullscreen does not schedule fallback sync', () => {
            jest.useFakeTimers();
            const dotNetRef = { invokeMethodAsync: jest.fn(() => Promise.resolve()) };
            studio.browser.registerShortcuts(dotNetRef);

            window.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', cancelable: true }));
            jest.runAllTimers();

            expect(dotNetRef.invokeMethodAsync).not.toHaveBeenCalled();
        });
    });

    describe('copyText', () => {
        test('returns false for empty text', async () => {
            expect(await studio.browser.copyText('')).toBe(false);
            expect(await studio.browser.copyText(null)).toBe(false);
        });

        test('uses navigator.clipboard.writeText when available', async () => {
            const writeText = jest.fn(() => Promise.resolve());
            Object.defineProperty(navigator, 'clipboard', {
                configurable: true,
                value: { writeText }
            });

            expect(await studio.browser.copyText('ASCII ART')).toBe(true);
            expect(writeText).toHaveBeenCalledWith('ASCII ART');
        });

        test('falls back to textarea + execCommand("copy") when clipboard API fails or is absent', async () => {
            Object.defineProperty(navigator, 'clipboard', {
                configurable: true,
                value: { writeText: jest.fn(() => Promise.reject(new Error('not focused'))) }
            });
            document.execCommand = jest.fn(() => true);

            expect(await studio.browser.copyText('FALLBACK')).toBe(true);
            expect(document.execCommand).toHaveBeenCalledWith('copy');
            // Temporary textarea is cleaned up from DOM
            expect(document.body.querySelector('textarea')).toBeNull();

            // Returns false if execCommand returns false
            document.execCommand = jest.fn(() => false);
            expect(await studio.browser.copyText('FAIL')).toBe(false);

            // Returns false if execCommand throws
            document.execCommand = jest.fn(() => {
                throw new Error('unsupported');
            });
            expect(await studio.browser.copyText('THROW')).toBe(false);
        });
    });

    describe('downloadText', () => {
        test('no-ops on empty text', () => {
            URL.createObjectURL = jest.fn();
            studio.browser.downloadText('frame.txt', '');
            expect(URL.createObjectURL).not.toHaveBeenCalled();
        });

        test('creates Blob URL, clicks temporary anchor with trimmed or default filename, and revokes URL', () => {
            jest.useFakeTimers();
            URL.createObjectURL = jest.fn(() => 'blob:ascii-frame-1');
            URL.revokeObjectURL = jest.fn();

            const clickedLinks = [];
            const clickSpy = jest.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function () {
                clickedLinks.push({ href: this.href, download: this.download });
            });

            studio.browser.downloadText('  my-frame.txt  ', '@@@');
            studio.browser.downloadText('   ', '###');

            expect(URL.createObjectURL).toHaveBeenCalledTimes(2);
            expect(URL.createObjectURL.mock.calls[0][0]).toBeInstanceOf(Blob);
            expect(clickedLinks).toEqual([
                { href: 'blob:ascii-frame-1', download: 'my-frame.txt' },
                { href: 'blob:ascii-frame-1', download: 'ascii-frame.txt' }
            ]);
            expect(document.body.querySelector('a')).toBeNull();

            expect(URL.revokeObjectURL).not.toHaveBeenCalled();
            jest.advanceTimersByTime(1000);
            expect(URL.revokeObjectURL).toHaveBeenCalledTimes(2);
            expect(URL.revokeObjectURL).toHaveBeenCalledWith('blob:ascii-frame-1');
            clickSpy.mockRestore();
        });
    });

    describe('keyboard shortcuts and unregisterShortcuts', () => {
        test('maps Space, F/f, C/c, M/m to HandleShortcutAsync and calls preventDefault', () => {
            const dotNetRef = { invokeMethodAsync: jest.fn(() => Promise.resolve()) };
            studio.browser.registerShortcuts(dotNetRef);

            const cases = [
                [{ code: 'Space', key: ' ' }, 'togglePlay'],
                [{ key: 'f' }, 'fullscreen'],
                [{ key: 'F' }, 'fullscreen'],
                [{ key: 'c' }, 'copy'],
                [{ key: 'C' }, 'copy'],
                [{ key: 'm' }, 'toggleMute'],
                [{ key: 'M' }, 'toggleMute']
            ];

            for (const [init, expectedAction] of cases) {
                const evt = new KeyboardEvent('keydown', { ...init, cancelable: true });
                window.dispatchEvent(evt);
                expect(evt.defaultPrevented).toBe(true);
                expect(dotNetRef.invokeMethodAsync).toHaveBeenLastCalledWith('HandleShortcutAsync', expectedAction);
            }

            // Unmapped key is ignored
            const ignored = new KeyboardEvent('keydown', { key: 'x', cancelable: true });
            window.dispatchEvent(ignored);
            expect(ignored.defaultPrevented).toBe(false);
            expect(dotNetRef.invokeMethodAsync).toHaveBeenCalledTimes(cases.length);
        });

        test('ignores shortcuts when modifier keys are pressed or target is editable', () => {
            const dotNetRef = { invokeMethodAsync: jest.fn(() => Promise.resolve()) };
            studio.browser.registerShortcuts(dotNetRef);

            // Modifier keys
            for (const mod of [{ ctrlKey: true }, { metaKey: true }, { altKey: true }]) {
                const evt = new KeyboardEvent('keydown', { key: 'c', ...mod, cancelable: true });
                window.dispatchEvent(evt);
                expect(evt.defaultPrevented).toBe(false);
            }

            // Editable elements: INPUT, TEXTAREA, SELECT, contentEditable div
            const input = document.createElement('input');
            const textarea = document.createElement('textarea');
            const select = document.createElement('select');
            const editableDiv = document.createElement('div');
            Object.defineProperty(editableDiv, 'isContentEditable', { configurable: true, value: true });

            for (const target of [input, textarea, select, editableDiv]) {
                document.body.appendChild(target);
                const evt = new KeyboardEvent('keydown', { code: 'Space', key: ' ', bubbles: true, cancelable: true });
                target.dispatchEvent(evt);
                expect(evt.defaultPrevented).toBe(false);
            }

            expect(dotNetRef.invokeMethodAsync).not.toHaveBeenCalled();
        });

        test('unregisterShortcuts removes all listeners and cancels pending Escape timers', () => {
            jest.useFakeTimers();
            const dotNetRef = { invokeMethodAsync: jest.fn(() => Promise.resolve()) };
            const el = document.createElement('div');
            setDocumentProp('fullscreenElement', el);

            studio.browser.registerShortcuts(dotNetRef);

            // Trigger an Escape timer, then immediately unregister
            window.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', cancelable: true }));
            studio.browser.unregisterShortcuts();

            // Advancing timers should NOT fire the cancelled Escape sync
            jest.runAllTimers();

            // Subsequent keydown and fullscreenchange events should NOT fire
            window.dispatchEvent(new KeyboardEvent('keydown', { key: 'f', cancelable: true }));
            document.dispatchEvent(new Event('fullscreenchange'));
            document.dispatchEvent(new Event('webkitfullscreenchange'));

            expect(dotNetRef.invokeMethodAsync).not.toHaveBeenCalled();
        });

        test('registerShortcuts(null) unregisters previous ref and swallowed invoke rejections do not throw', async () => {
            const rejectingRef = { invokeMethodAsync: jest.fn(() => Promise.reject(new Error('disposed'))) };
            studio.browser.registerShortcuts(rejectingRef);

            window.dispatchEvent(new KeyboardEvent('keydown', { key: 'm', cancelable: true }));
            document.dispatchEvent(new Event('fullscreenchange'));
            await Promise.resolve();
            expect(rejectingRef.invokeMethodAsync).toHaveBeenCalledTimes(2);

            studio.browser.registerShortcuts(null);
            window.dispatchEvent(new KeyboardEvent('keydown', { key: 'm', cancelable: true }));
            expect(rejectingRef.invokeMethodAsync).toHaveBeenCalledTimes(2);
        });
    });
});
