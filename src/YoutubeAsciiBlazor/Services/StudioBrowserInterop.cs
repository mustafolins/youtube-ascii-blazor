using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using YoutubeAsciiBlazor.Models;

namespace YoutubeAsciiBlazor.Services;

/// <summary>
/// Default <see cref="IStudioBrowserInterop"/> implementation wrapping Blazor <see cref="IJSRuntime"/> calls
/// to <c>window.asciiRenderer</c> and <c>window.asciiAudio</c> with teardown-safe exception handling.
/// </summary>
public sealed class StudioBrowserInterop : IStudioBrowserInterop
{
    private readonly IJSRuntime _js;

    /// <summary>
    /// Initializes a new instance of <see cref="StudioBrowserInterop"/>.
    /// </summary>
    /// <param name="jsRuntime">Scoped Blazor JavaScript runtime.</param>
    public StudioBrowserInterop(IJSRuntime jsRuntime)
    {
        _js = jsRuntime ?? throw new ArgumentNullException(nameof(jsRuntime));
    }

    /// <inheritdoc />
    public Task RegisterShortcutsAsync<T>(DotNetObjectReference<T> dotNetRef) where T : class =>
        InvokeVoidSafeAsync("asciiRenderer.registerShortcuts", dotNetRef);

    /// <inheritdoc />
    public Task UnregisterShortcutsAsync() =>
        InvokeVoidSafeAsync("asciiRenderer.unregisterShortcuts");

    /// <inheritdoc />
    public Task RenderColorFrameAsync(
        ViewportSurfaces surfaces,
        string text,
        byte[] rgbBytes,
        int columns,
        int rows,
        BackgroundMode backgroundMode,
        int backlightStrength) =>
        InvokeVoidSafeAsync(
            "asciiRenderer.renderColor",
            surfaces.CanvasElement,
            surfaces.ViewportScreen,
            text,
            rgbBytes,
            columns,
            rows,
            backgroundMode.ToString(),
            backlightStrength);

    /// <inheritdoc />
    public Task RenderMonoFrameAsync(
        ViewportSurfaces surfaces,
        string text,
        int columns,
        int rows,
        ColorTheme theme,
        string rampChars,
        BackgroundMode backgroundMode,
        int backlightStrength) =>
        InvokeVoidSafeAsync(
            "asciiRenderer.renderMono",
            surfaces.PreElement,
            surfaces.UnderlayCanvasElement,
            surfaces.ViewportScreen,
            text,
            columns,
            rows,
            theme.ToString(),
            rampChars,
            backgroundMode.ToString(),
            backlightStrength);

    /// <inheritdoc />
    public Task ClearViewportAsync(ViewportSurfaces surfaces) =>
        InvokeVoidSafeAsync(
            "asciiRenderer.clear",
            surfaces.PreElement,
            surfaces.UnderlayCanvasElement,
            surfaces.CanvasElement,
            surfaces.ViewportScreen);

    /// <inheritdoc />
    public Task<bool> CopyTextAsync(string text) =>
        InvokeSafeAsync("asciiRenderer.copyText", false, text);

    /// <inheritdoc />
    public Task DownloadTextAsync(string filename, string text) =>
        InvokeVoidSafeAsync("asciiRenderer.downloadText", filename, text);

    /// <inheritdoc />
    public Task<bool> ToggleFullscreenAsync(ElementReference viewportContainer) =>
        InvokeSafeAsync("asciiRenderer.toggleFullscreen", false, viewportContainer);

    /// <inheritdoc />
    public Task UnlockAudioAsync() =>
        InvokeVoidSafeAsync("asciiAudio.unlock");

    /// <inheritdoc />
    public Task<AudioPlayResult?> PlayAudioAsync(string url, double normalizedVolume, bool muted) =>
        InvokeSafeAsync<AudioPlayResult?>("asciiAudio.play", null, url, normalizedVolume, muted);

    /// <inheritdoc />
    public Task PauseAudioAsync() =>
        InvokeVoidSafeAsync("asciiAudio.pause");

    /// <inheritdoc />
    public Task StopAudioAsync() =>
        InvokeVoidSafeAsync("asciiAudio.stop");

    /// <inheritdoc />
    public Task<AudioPlayResult?> SetAudioVolumeAsync(double normalizedVolume) =>
        InvokeSafeAsync<AudioPlayResult?>("asciiAudio.setVolume", null, normalizedVolume);

    /// <inheritdoc />
    public Task<AudioPlayResult?> SetAudioMutedAsync(bool muted) =>
        InvokeSafeAsync<AudioPlayResult?>("asciiAudio.setMuted", null, muted);

    /// <inheritdoc />
    public Task EnqueueColorFrameAsync(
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
        InvokeVoidSafeAsync(
            "asciiRenderer.enqueueColor",
            surfaces.CanvasElement,
            surfaces.ViewportScreen,
            text,
            rgbBytes,
            columns,
            rows,
            backgroundMode.ToString(),
            backlightStrength,
            timestampMs,
            targetFps,
            generation);

    /// <inheritdoc />
    public Task EnqueueMonoFrameAsync(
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
        InvokeVoidSafeAsync(
            "asciiRenderer.enqueueMono",
            surfaces.PreElement,
            surfaces.UnderlayCanvasElement,
            surfaces.ViewportScreen,
            text,
            columns,
            rows,
            theme.ToString(),
            rampChars,
            backgroundMode.ToString(),
            backlightStrength,
            timestampMs,
            targetFps,
            generation);

    /// <inheritdoc />
    public Task FlushFrameBufferAsync() =>
        InvokeVoidSafeAsync("asciiRenderer.flushBuffer");

    /// <inheritdoc />
    public Task<AudioClockSnapshot?> GetAudioClockAsync() =>
        InvokeSafeAsync<AudioClockSnapshot?>("asciiAudio.getClock", null);

    private async Task InvokeVoidSafeAsync(string identifier, params object?[] args)
    {
        try
        {
            await _js.InvokeVoidAsync(identifier, args);
        }
        catch (Exception ex) when (IsTeardownException(ex))
        {
            // Ignore expected teardown/disconnection exceptions when the Blazor circuit closes.
        }
    }

    private async Task<TResult> InvokeSafeAsync<TResult>(string identifier, TResult fallback, params object?[] args)
    {
        try
        {
            return await _js.InvokeAsync<TResult>(identifier, args);
        }
        catch (Exception ex) when (IsTeardownException(ex))
        {
            return fallback;
        }
    }

    private static bool IsTeardownException(Exception ex) =>
        ex is JSDisconnectedException or TaskCanceledException or ObjectDisposedException or InvalidOperationException;
}
