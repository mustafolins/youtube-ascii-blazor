using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using YoutubeAsciiBlazor.Models;

namespace YoutubeAsciiBlazor.Services;

/// <summary>
/// Bundles the DOM element references owned by the ASCII viewport for browser-side rendering and fullscreen toggling.
/// </summary>
/// <param name="ViewportContainer">Outer monitor container element used for fullscreen toggling.</param>
/// <param name="ViewportScreen">Inner screen container element used for layout measurement and ambient tinting.</param>
/// <param name="PreElement">Monochrome <c>&lt;pre&gt;</c> element displaying ASCII characters.</param>
/// <param name="UnderlayCanvasElement">Underlay <c>&lt;canvas&gt;</c> rendered behind monochrome ASCII text for Backlight and Cell Tint modes.</param>
/// <param name="CanvasElement">HiDPI <c>&lt;canvas&gt;</c> used for True Color RGB rendering.</param>
public readonly record struct ViewportSurfaces(
    ElementReference ViewportContainer,
    ElementReference ViewportScreen,
    ElementReference PreElement,
    ElementReference UnderlayCanvasElement,
    ElementReference CanvasElement);

/// <summary>
/// Result returned by browser audio playback commands indicating whether playback started or was blocked by autoplay policy.
/// </summary>
/// <param name="Started"><see langword="true"/> if audio playback is actively running.</param>
/// <param name="AutoplayBlocked"><see langword="true"/> if the browser blocked playback due to autoplay restrictions.</param>
public sealed record AudioPlayResult(bool Started, bool AutoplayBlocked);

/// <summary>
/// Snapshot of the browser <c>&lt;audio&gt;</c> element's live playback clock and buffer depth.
/// </summary>
/// <param name="CurrentTimeSeconds">Current media playback position in seconds (including stream seek offset).</param>
/// <param name="IsPlaying"><see langword="true"/> if audio is actively playing with decoded data ready.</param>
/// <param name="IsBuffering"><see langword="true"/> if the audio element is waiting for more media data.</param>
/// <param name="BufferedSeconds">Seconds of audio currently buffered ahead of <paramref name="CurrentTimeSeconds"/>.</param>
public sealed record AudioClockSnapshot(
    double CurrentTimeSeconds,
    bool IsPlaying,
    bool IsBuffering,
    double BufferedSeconds);

/// <summary>
/// Abstracts all browser JavaScript interop calls (<c>asciiRenderer.*</c> and <c>asciiAudio.*</c>)
/// so studio view models remain decoupled from <see cref="IJSRuntime"/> and fully unit-testable.
/// </summary>
public interface IStudioBrowserInterop
{
    /// <summary>
    /// Registers global keyboard shortcut listeners targeting the supplied .NET callback object.
    /// </summary>
    /// <typeparam name="T">Type exposing a <c>[JSInvokable]</c> <c>HandleShortcutAsync</c> method.</typeparam>
    /// <param name="dotNetRef">Object reference invoked when a shortcut key is pressed.</param>
    Task RegisterShortcutsAsync<T>(DotNetObjectReference<T> dotNetRef) where T : class;

    /// <summary>
    /// Unregisters global keyboard shortcut listeners.
    /// </summary>
    Task UnregisterShortcutsAsync();

    /// <summary>
    /// Renders a True Color RGB ASCII frame onto the viewport canvas.
    /// </summary>
    /// <param name="surfaces">Viewport DOM element references.</param>
    /// <param name="text">Newline-delimited ASCII frame text.</param>
    /// <param name="rgbBytes">Packed RGB24 color bytes for each character cell.</param>
    /// <param name="columns">Character grid width in columns.</param>
    /// <param name="rows">Character grid height in rows.</param>
    /// <param name="backgroundMode">Viewport background rendering mode.</param>
    /// <param name="backlightStrength">Background intensity percentage (0–100).</param>
    Task RenderColorFrameAsync(
        ViewportSurfaces surfaces,
        string text,
        byte[] rgbBytes,
        int columns,
        int rows,
        BackgroundMode backgroundMode,
        int backlightStrength);

    /// <summary>
    /// Renders a monochrome ASCII frame onto the viewport <c>&lt;pre&gt;</c> and optional underlay canvas.
    /// </summary>
    /// <param name="surfaces">Viewport DOM element references.</param>
    /// <param name="text">Newline-delimited ASCII frame text.</param>
    /// <param name="columns">Character grid width in columns.</param>
    /// <param name="rows">Character grid height in rows.</param>
    /// <param name="theme">Active monochrome color theme.</param>
    /// <param name="rampChars">Ordered dark-to-bright character ramp string.</param>
    /// <param name="backgroundMode">Viewport background rendering mode.</param>
    /// <param name="backlightStrength">Background intensity percentage (0–100).</param>
    Task RenderMonoFrameAsync(
        ViewportSurfaces surfaces,
        string text,
        int columns,
        int rows,
        ColorTheme theme,
        string rampChars,
        BackgroundMode backgroundMode,
        int backlightStrength);

    /// <summary>
    /// Clears the rendered ASCII content and canvas surfaces inside the viewport.
    /// </summary>
    /// <param name="surfaces">Viewport DOM element references.</param>
    Task ClearViewportAsync(ViewportSurfaces surfaces);

    /// <summary>
    /// Copies the specified text to the browser clipboard.
    /// </summary>
    /// <param name="text">Plain text to copy.</param>
    /// <returns><see langword="true"/> if copying succeeded; otherwise <see langword="false"/>.</returns>
    Task<bool> CopyTextAsync(string text);

    /// <summary>
    /// Triggers a client-side text file download in the browser.
    /// </summary>
    /// <param name="filename">Suggested download filename.</param>
    /// <param name="text">File content to download.</param>
    Task DownloadTextAsync(string filename, string text);

    /// <summary>
    /// Toggles fullscreen mode on the viewport container element.
    /// </summary>
    /// <param name="viewportContainer">Outer viewport container element.</param>
    /// <returns><see langword="true"/> if the viewport is now fullscreen; otherwise <see langword="false"/>.</returns>
    Task<bool> ToggleFullscreenAsync(ElementReference viewportContainer);

    /// <summary>
    /// Unlocks browser audio playback within a user gesture context.
    /// </summary>
    Task UnlockAudioAsync();

    /// <summary>
    /// Starts streaming synchronized audio from the specified endpoint URL.
    /// </summary>
    /// <param name="url">Server audio proxy endpoint URL.</param>
    /// <param name="normalizedVolume">Volume level in the range <c>0.0</c> to <c>1.0</c>.</param>
    /// <param name="muted">Whether playback should start muted.</param>
    /// <returns>The browser playback result, or <see langword="null"/> if interop was unavailable.</returns>
    Task<AudioPlayResult?> PlayAudioAsync(string url, double normalizedVolume, bool muted);

    /// <summary>
    /// Pauses active browser audio playback.
    /// </summary>
    Task PauseAudioAsync();

    /// <summary>
    /// Stops browser audio playback and releases the audio element source.
    /// </summary>
    Task StopAudioAsync();

    /// <summary>
    /// Updates the browser audio volume level.
    /// </summary>
    /// <param name="normalizedVolume">Volume level in the range <c>0.0</c> to <c>1.0</c>.</param>
    /// <returns>The resulting audio playback state, or <see langword="null"/> if interop was unavailable.</returns>
    Task<AudioPlayResult?> SetAudioVolumeAsync(double normalizedVolume);

    /// <summary>
    /// Updates the browser audio muted state.
    /// </summary>
    /// <param name="muted"><see langword="true"/> to mute audio; <see langword="false"/> to unmute.</param>
    /// <returns>The resulting audio playback state, or <see langword="null"/> if interop was unavailable.</returns>
    Task<AudioPlayResult?> SetAudioMutedAsync(bool muted);

    /// <summary>
    /// Enqueues a timestamped True Color RGB frame into the browser jitter buffer for smooth <c>requestAnimationFrame</c> presentation.
    /// </summary>
    Task EnqueueColorFrameAsync(
        ViewportSurfaces surfaces,
        string text,
        byte[] rgbBytes,
        int columns,
        int rows,
        BackgroundMode backgroundMode,
        int backlightStrength,
        double timestampMs,
        int targetFps,
        int generation) =>
        RenderColorFrameAsync(surfaces, text, rgbBytes, columns, rows, backgroundMode, backlightStrength);

    /// <summary>
    /// Enqueues a timestamped monochrome frame into the browser jitter buffer for smooth <c>requestAnimationFrame</c> presentation.
    /// </summary>
    Task EnqueueMonoFrameAsync(
        ViewportSurfaces surfaces,
        string text,
        int columns,
        int rows,
        ColorTheme theme,
        string rampChars,
        BackgroundMode backgroundMode,
        int backlightStrength,
        double timestampMs,
        int targetFps,
        int generation) =>
        RenderMonoFrameAsync(surfaces, text, columns, rows, theme, rampChars, backgroundMode, backlightStrength);

    /// <summary>
    /// Flushes any queued frames in the browser jitter buffer (e.g. on pause, stop, seek, or source change).
    /// </summary>
    Task FlushFrameBufferAsync() => Task.CompletedTask;

    /// <summary>
    /// Queries the browser <c>&lt;audio&gt;</c> element's live playback clock for audio-video synchronization.
    /// </summary>
    Task<AudioClockSnapshot?> GetAudioClockAsync() => Task.FromResult<AudioClockSnapshot?>(null);
}
