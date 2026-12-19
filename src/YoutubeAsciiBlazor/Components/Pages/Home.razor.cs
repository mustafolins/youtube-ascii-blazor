using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using YoutubeAsciiBlazor.Components.Studio;
using YoutubeAsciiBlazor.Models;
using YoutubeAsciiBlazor.Services;

namespace YoutubeAsciiBlazor.Components.Pages;

/// <summary>
/// Main interactive studio page coordinating video playback, direct JS ASCII frame rendering,
/// live HUD telemetry updates, synchronized audio playback, and keyboard shortcuts.
/// </summary>
public partial class Home : IAsyncDisposable
{
    private sealed record AudioPlayResult(bool Started, bool AutoplayBlocked);

    [Inject] private IAsciiPlaybackSession Session { get; set; } = default!;
    [Inject] private IVideoSourceResolver SourceResolver { get; set; } = default!;
    [Inject] private IFfmpegFrameStream FfmpegStream { get; set; } = default!;
    [Inject] private IAsciiConverter AsciiConverter { get; set; } = default!;
    [Inject] private IJSRuntime JS { get; set; } = default!;

    private readonly object _audioStateLock = new();

    private AsciiViewport? _viewport;
    private DotNetObjectReference<Home>? _dotNetRef;
    private CancellationTokenSource? _copiedCts;
    private CancellationTokenSource? _optionsDebounceCts;

    private AsciiRenderOptions _options = new();
    private StreamTelemetry _telemetry = StreamTelemetry.Initial();
    private string _sourceUrl = string.Empty;
    private bool _hasFrame;
    private bool _isFfmpegAvailable = true;
    private bool _isCheckingFfmpeg = true;
    private bool _isFullscreen;
    private bool _copiedRecently;

    private bool _isMuted;
    private int _volume = 80;
    private bool _audioAutoplayBlocked;
    private bool _audioStartedForGeneration = true;
    private bool _pendingAudioArm;
    private int _audioGeneration;

    private volatile bool _disposed;

    /// <inheritdoc />
    protected override async Task OnInitializedAsync()
    {
        _options = Session.Options;
        _telemetry = Session.Telemetry;
        _hasFrame = Session.LatestFrame is not null;

        Session.OnFrameAsync += HandleFrameAsync;
        Session.OnTelemetryChangedAsync += HandleTelemetryChangedAsync;

        try
        {
            _isFfmpegAvailable = await FfmpegStream.IsFfmpegAvailableAsync();
        }
        catch
        {
            _isFfmpegAvailable = false;
        }
        finally
        {
            _isCheckingFfmpeg = false;
        }
    }

    /// <inheritdoc />
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender || _disposed)
        {
            return;
        }

        try
        {
            _dotNetRef = DotNetObjectReference.Create(this);
            await JS.InvokeVoidAsync("asciiRenderer.registerShortcuts", _dotNetRef);
        }
        catch (JSDisconnectedException) { }
        catch (InvalidOperationException) { }
    }

    private async Task HandleFrameAsync(AsciiFrame frame)
    {
        if (_disposed || _viewport is null)
        {
            return;
        }

        // Track first frame availability without triggering per-frame Blazor re-renders.
        _hasFrame = true;

        var telemetry = Session.Telemetry;
        if (telemetry.Status == PlaybackStatus.Streaming && telemetry.CurrentVideo?.HasAudio == true)
        {
            var shouldStartAudio = false;
            var generation = 0;

            lock (_audioStateLock)
            {
                if (!_audioStartedForGeneration)
                {
                    _audioStartedForGeneration = true;
                    generation = _audioGeneration;
                    shouldStartAudio = true;
                }
            }

            if (shouldStartAudio)
            {
                var startSeconds = Math.Max(0, frame.Timestamp.TotalSeconds);
                _ = StartAudioAsync(generation, startSeconds);
            }
        }

        await RenderFrameToJsAsync(frame, _options);
    }

    private async Task StartAudioAsync(int generation, double startSeconds)
    {
        if (_disposed || !IsCurrentAudioGeneration(generation))
        {
            return;
        }

        var token = Session.AudioToken;
        if (string.IsNullOrWhiteSpace(token))
        {
            return;
        }

        var tParam = startSeconds.ToString("0.###", CultureInfo.InvariantCulture);
        var url = $"/api/audio/{Uri.EscapeDataString(token)}?t={tParam}&g={generation}";

        try
        {
            var result = await JS.InvokeAsync<AudioPlayResult>(
                "asciiAudio.play",
                url,
                _volume / 100.0,
                _isMuted);

            if (_disposed || !IsCurrentAudioGeneration(generation))
            {
                if (result.Started)
                {
                    await StopAudioAsync();
                }

                return;
            }

            if (_audioAutoplayBlocked != result.AutoplayBlocked)
            {
                _audioAutoplayBlocked = result.AutoplayBlocked;
                await InvokeAsync(StateHasChanged);
            }
        }
        catch (JSDisconnectedException) { }
        catch (TaskCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }

    private async Task RenderFrameToJsAsync(AsciiFrame frame, AsciiRenderOptions renderOptions)
    {
        if (_disposed || _viewport is null)
        {
            return;
        }

        var bgMode = renderOptions.BackgroundMode.ToString();
        try
        {
            if (renderOptions.TrueColor)
            {
                await JS.InvokeVoidAsync(
                    "asciiRenderer.renderColor",
                    _viewport.CanvasElement,
                    _viewport.ViewportScreen,
                    frame.Text,
                    frame.RgbBytes ?? Array.Empty<byte>(),
                    frame.Columns,
                    frame.Rows,
                    bgMode,
                    renderOptions.BacklightStrength);
            }
            else
            {
                var rampChars = AsciiConverter.GetCharacterRamp(renderOptions.CharacterSet);
                await JS.InvokeVoidAsync(
                    "asciiRenderer.renderMono",
                    _viewport.PreElement,
                    _viewport.UnderlayCanvasElement,
                    _viewport.ViewportScreen,
                    frame.Text,
                    frame.Columns,
                    frame.Rows,
                    renderOptions.Theme.ToString(),
                    rampChars,
                    bgMode,
                    renderOptions.BacklightStrength);
            }
        }
        catch (JSDisconnectedException) { }
        catch (TaskCanceledException) { }
        catch (ObjectDisposedException) { }
    }

    private async Task HandleTelemetryChangedAsync(StreamTelemetry telemetry)
    {
        if (_disposed)
        {
            return;
        }

        var previousStatus = _telemetry.Status;
        _telemetry = telemetry;

        if (telemetry.Status == PlaybackStatus.Idle)
        {
            _hasFrame = false;
        }
        else if (telemetry.FramesRendered > 0)
        {
            _hasFrame = true;
        }

        var wasActive = previousStatus is PlaybackStatus.Streaming or PlaybackStatus.Paused or PlaybackStatus.Resolving;
        if (telemetry.Status == PlaybackStatus.Streaming)
        {
            if (previousStatus != PlaybackStatus.Streaming || ConsumePendingAudioArm())
            {
                ArmAudioGeneration();
            }
        }
        else if (telemetry.Status is PlaybackStatus.Ended or PlaybackStatus.Error or PlaybackStatus.Idle)
        {
            var shouldStop = wasActive || _audioAutoplayBlocked;
            DisarmAudioGeneration();
            if (shouldStop)
            {
                _ = StopAudioAsync();
            }
        }
        else if (telemetry.Status == PlaybackStatus.Paused && previousStatus == PlaybackStatus.Streaming)
        {
            DisarmAudioGeneration();
            _ = PauseAudioAsync();
        }

        try
        {
            await InvokeAsync(StateHasChanged);
        }
        catch (ObjectDisposedException) { }
        catch (TaskCanceledException) { }
    }

    private async Task StartStreamAsync(string input)
    {
        var trimmed = input.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return;
        }

        _sourceUrl = trimmed;
        _hasFrame = false;
        DisarmAudioGeneration();
        await StopAudioAsync();
        await UnlockAudioAsync();
        await ClearViewportAsync();
        RequestAudioArm();
        await Session.StartAsync(trimmed, _options);
    }

    private async Task RetryStreamAsync()
    {
        var target = !string.IsNullOrWhiteSpace(_sourceUrl)
            ? _sourceUrl
            : _telemetry.CurrentVideo?.SourceInput;

        if (!string.IsNullOrWhiteSpace(target))
        {
            await StartStreamAsync(target);
        }
    }

    private async Task TogglePlayPauseAsync()
    {
        switch (_telemetry.Status)
        {
            case PlaybackStatus.Streaming:
                DisarmAudioGeneration();
                await PauseAudioAsync();
                await Session.PauseAsync();
                break;
            case PlaybackStatus.Paused:
                DisarmAudioGeneration();
                await UnlockAudioAsync();
                RequestAudioArm();
                await Session.ResumeAsync();
                break;
            case PlaybackStatus.Ended:
            case PlaybackStatus.Idle:
            case PlaybackStatus.Error:
                if (!string.IsNullOrWhiteSpace(_sourceUrl))
                {
                    await StartStreamAsync(_sourceUrl);
                }
                break;
        }
    }

    private async Task StopAsync()
    {
        DisarmAudioGeneration();
        await StopAudioAsync();
        await Session.StopAsync();
        _hasFrame = false;
        await ClearViewportAsync();
    }

    private async Task SeekAsync(TimeSpan position)
    {
        DisarmAudioGeneration();
        await PauseAudioAsync();
        await UnlockAudioAsync();
        RequestAudioArm();
        await Session.SeekAsync(position);
    }

    private async Task ToggleMuteAsync()
    {
        if (_audioAutoplayBlocked)
        {
            await HandleUnmutePromptAsync();
            return;
        }

        if (_isMuted || _volume <= 0)
        {
            _isMuted = false;
            if (_volume <= 0)
            {
                _volume = 80;
                await SetAudioVolumeJsAsync(_volume / 100.0);
            }
        }
        else
        {
            _isMuted = true;
        }

        await SetAudioMutedJsAsync(_isMuted);
    }

    private async Task HandleVolumeChangedAsync(int volume)
    {
        _volume = Math.Clamp(volume, 0, 100);

        if (_volume > 0 && _isMuted)
        {
            _isMuted = false;
            await SetAudioMutedJsAsync(false);
        }

        await SetAudioVolumeJsAsync(_volume / 100.0);
    }

    private async Task HandleUnmutePromptAsync()
    {
        _isMuted = false;
        if (_volume <= 0)
        {
            _volume = 80;
            await SetAudioVolumeJsAsync(_volume / 100.0);
        }

        var result = await SetAudioMutedJsAsync(false);
        if (result is { Started: false, AutoplayBlocked: false }
            && _telemetry.Status == PlaybackStatus.Streaming
            && _telemetry.CurrentVideo?.HasAudio == true)
        {
            int generation;
            lock (_audioStateLock)
            {
                _audioGeneration++;
                _audioStartedForGeneration = true;
                generation = _audioGeneration;
            }

            await StartAudioAsync(generation, Math.Max(0, _telemetry.Elapsed.TotalSeconds));
        }
    }

    private async Task HandleOptionsChangedAsync(AsciiRenderOptions newOptions)
    {
        var normalized = newOptions.Normalized();
        var previous = _options;
        _options = normalized;

        var needsPipelineRestart =
            previous.Columns != normalized.Columns ||
            previous.TargetFps != normalized.TargetFps ||
            Math.Abs(previous.CharAspectRatio - normalized.CharAspectRatio) > 0.0001;

        var needsVisualRepaint =
            previous.TrueColor != normalized.TrueColor ||
            previous.Theme != normalized.Theme ||
            previous.BackgroundMode != normalized.BackgroundMode ||
            previous.BacklightStrength != normalized.BacklightStrength;

        if (needsPipelineRestart)
        {
            _optionsDebounceCts?.Cancel();
            _optionsDebounceCts?.Dispose();
            var cts = new CancellationTokenSource();
            _optionsDebounceCts = cts;

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(150, cts.Token);
                    if (!_disposed)
                    {
                        await Session.UpdateOptionsAsync(normalized);
                    }
                }
                catch (OperationCanceledException) { }
            });
        }
        else
        {
            await Session.UpdateOptionsAsync(normalized);

            // Immediately apply surface/theme/background changes on the latest frame even when paused or between frames.
            if (needsVisualRepaint && Session.LatestFrame is { } latest)
            {
                StateHasChanged();
                await RenderFrameToJsAsync(latest, normalized);
            }
        }
    }

    private async Task CopyFrameAsync()
    {
        var text = Session.LatestFrame?.Text;
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        try
        {
            var ok = await JS.InvokeAsync<bool>("asciiRenderer.copyText", text);
            if (!ok)
            {
                return;
            }

            _copiedRecently = true;
            StateHasChanged();

            _copiedCts?.Cancel();
            _copiedCts?.Dispose();
            var cts = new CancellationTokenSource();
            _copiedCts = cts;

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(1800, cts.Token);
                    if (!_disposed)
                    {
                        _copiedRecently = false;
                        await InvokeAsync(StateHasChanged);
                    }
                }
                catch (OperationCanceledException) { }
                catch (ObjectDisposedException) { }
            });
        }
        catch (JSDisconnectedException) { }
    }

    private async Task DownloadFrameAsync()
    {
        var frame = Session.LatestFrame;
        if (frame is null || string.IsNullOrEmpty(frame.Text))
        {
            return;
        }

        var rawTitle = _telemetry.CurrentVideo?.Title ?? "ascii-frame";
        var safeSlug = new string(rawTitle
            .ToLowerInvariant()
            .Select(ch => char.IsLetterOrDigit(ch) ? ch : '-')
            .ToArray())
            .Trim('-');

        if (string.IsNullOrWhiteSpace(safeSlug))
        {
            safeSlug = "ascii-frame";
        }
        else if (safeSlug.Length > 40)
        {
            safeSlug = safeSlug[..40].TrimEnd('-');
        }

        var filename = $"{safeSlug}-f{frame.FrameNumber}.txt";
        try
        {
            await JS.InvokeVoidAsync("asciiRenderer.downloadText", filename, frame.Text);
        }
        catch (JSDisconnectedException) { }
    }

    private async Task ToggleFullscreenAsync()
    {
        if (_viewport is null)
        {
            return;
        }

        try
        {
            _isFullscreen = await JS.InvokeAsync<bool>("asciiRenderer.toggleFullscreen", _viewport.ViewportContainer);
        }
        catch (JSDisconnectedException) { }
    }

    /// <summary>
    /// Handles keyboard shortcut actions dispatched from <c>window.asciiRenderer</c>.
    /// </summary>
    /// <param name="action">Shortcut action identifier (<c>togglePlay</c>, <c>fullscreen</c>, <c>copy</c>, or <c>toggleMute</c>).</param>
    [JSInvokable]
    public async Task HandleShortcutAsync(string action)
    {
        if (_disposed)
        {
            return;
        }

        switch (action)
        {
            case "togglePlay":
                await TogglePlayPauseAsync();
                break;
            case "fullscreen":
                await ToggleFullscreenAsync();
                break;
            case "copy":
                await CopyFrameAsync();
                break;
            case "toggleMute":
                await ToggleMuteAsync();
                break;
        }

        await InvokeAsync(StateHasChanged);
    }

    private void DisarmAudioGeneration()
    {
        lock (_audioStateLock)
        {
            _audioGeneration++;
            _audioStartedForGeneration = true;
            _pendingAudioArm = false;
            _audioAutoplayBlocked = false;
        }
    }

    private void RequestAudioArm()
    {
        lock (_audioStateLock)
        {
            _pendingAudioArm = true;
        }
    }

    private bool ConsumePendingAudioArm()
    {
        lock (_audioStateLock)
        {
            if (!_pendingAudioArm)
            {
                return false;
            }

            _pendingAudioArm = false;
            return true;
        }
    }

    private void ArmAudioGeneration()
    {
        lock (_audioStateLock)
        {
            _audioGeneration++;
            _audioStartedForGeneration = false;
            _pendingAudioArm = false;
            _audioAutoplayBlocked = false;
        }
    }

    private bool IsCurrentAudioGeneration(int generation)
    {
        lock (_audioStateLock)
        {
            return _audioGeneration == generation;
        }
    }

    private async Task UnlockAudioAsync()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            await JS.InvokeVoidAsync("asciiAudio.unlock");
        }
        catch (JSDisconnectedException) { }
        catch (InvalidOperationException) { }
        catch (TaskCanceledException) { }
    }

    private async Task PauseAudioAsync()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            await JS.InvokeVoidAsync("asciiAudio.pause");
        }
        catch (JSDisconnectedException) { }
        catch (InvalidOperationException) { }
        catch (TaskCanceledException) { }
    }

    private async Task StopAudioAsync()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            await JS.InvokeVoidAsync("asciiAudio.stop");
        }
        catch (JSDisconnectedException) { }
        catch (InvalidOperationException) { }
        catch (TaskCanceledException) { }
    }

    private async Task<AudioPlayResult?> SetAudioVolumeJsAsync(double normalizedVolume)
    {
        if (_disposed)
        {
            return null;
        }

        try
        {
            var result = await JS.InvokeAsync<AudioPlayResult>("asciiAudio.setVolume", normalizedVolume);
            _audioAutoplayBlocked = result.AutoplayBlocked;
            return result;
        }
        catch (JSDisconnectedException) { }
        catch (InvalidOperationException) { }
        catch (TaskCanceledException) { }
        return null;
    }

    private async Task<AudioPlayResult?> SetAudioMutedJsAsync(bool muted)
    {
        if (_disposed)
        {
            return null;
        }

        try
        {
            var result = await JS.InvokeAsync<AudioPlayResult>("asciiAudio.setMuted", muted);
            _audioAutoplayBlocked = result.AutoplayBlocked;
            return result;
        }
        catch (JSDisconnectedException) { }
        catch (InvalidOperationException) { }
        catch (TaskCanceledException) { }
        return null;
    }

    private async Task ClearViewportAsync()
    {
        if (_viewport is null)
        {
            return;
        }

        try
        {
            await JS.InvokeVoidAsync(
                "asciiRenderer.clear",
                _viewport.PreElement,
                _viewport.UnderlayCanvasElement,
                _viewport.CanvasElement,
                _viewport.ViewportScreen);
        }
        catch (JSDisconnectedException) { }
        catch (InvalidOperationException) { }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        DisarmAudioGeneration();

        Session.OnFrameAsync -= HandleFrameAsync;
        Session.OnTelemetryChangedAsync -= HandleTelemetryChangedAsync;

        _copiedCts?.Cancel();
        _copiedCts?.Dispose();
        _optionsDebounceCts?.Cancel();
        _optionsDebounceCts?.Dispose();

        try
        {
            await JS.InvokeVoidAsync("asciiAudio.stop");
        }
        catch (JSDisconnectedException) { }
        catch (InvalidOperationException) { }
        catch (TaskCanceledException) { }

        try
        {
            await JS.InvokeVoidAsync("asciiRenderer.unregisterShortcuts");
        }
        catch (JSDisconnectedException) { }
        catch (InvalidOperationException) { }
        catch (TaskCanceledException) { }

        _dotNetRef?.Dispose();
    }
}
