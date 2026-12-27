using System.Globalization;
using Microsoft.JSInterop;
using YoutubeAsciiBlazor.Models;
using YoutubeAsciiBlazor.Services;

namespace YoutubeAsciiBlazor.ViewModels;

/// <summary>
/// Root scoped view model coordinating the ASCII studio session, child view models,
/// direct zero-<c>StateHasChanged</c> frame pushing, audio-generation synchronization,
/// debounced pipeline option updates, clipboard/download actions, and keyboard shortcuts.
/// </summary>
public sealed class StudioViewModel : ViewModelBase, IAsyncDisposable
{
    private const int MaxSearchCandidateAttempts = 3;

    private readonly IAsciiPlaybackSession _session;
    private readonly IVideoSourceResolver _sourceResolver;
    private readonly IFfmpegFrameStream _ffmpegStream;
    private readonly IAsciiConverter _asciiConverter;
    private readonly IStudioBrowserInterop _browserInterop;
    private readonly IYouTubeSearchService? _searchService;
    private readonly object _audioStateLock = new();
    private readonly object _searchCtsLock = new();

    private ViewportSurfaces? _surfaces;
    private CancellationTokenSource? _copiedCts;
    private CancellationTokenSource? _optionsDebounceCts;
    private CancellationTokenSource? _searchCts;

    private AsciiRenderOptions _options = new();
    private StreamTelemetry _telemetry = StreamTelemetry.Initial();
    private SearchState _searchState = SearchState.Idle;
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
    private int _frameGeneration;

    private bool _initialized;
    private volatile bool _disposed;

    /// <summary>
    /// Initializes a new instance of <see cref="StudioViewModel"/>.
    /// </summary>
    /// <param name="session">Scoped playback session service.</param>
    /// <param name="sourceResolver">Video source resolver providing demo presets.</param>
    /// <param name="ffmpegStream">FFmpeg frame stream service used for readiness checks.</param>
    /// <param name="asciiConverter">ASCII converter providing character ramps for monochrome rendering.</param>
    /// <param name="browserInterop">Browser JavaScript interop abstraction.</param>
    /// <param name="searchService">Optional YouTube search service for handling keyword queries.</param>
    public StudioViewModel(
        IAsciiPlaybackSession session,
        IVideoSourceResolver sourceResolver,
        IFfmpegFrameStream ffmpegStream,
        IAsciiConverter asciiConverter,
        IStudioBrowserInterop browserInterop,
        IYouTubeSearchService? searchService = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _sourceResolver = sourceResolver ?? throw new ArgumentNullException(nameof(sourceResolver));
        _ffmpegStream = ffmpegStream ?? throw new ArgumentNullException(nameof(ffmpegStream));
        _asciiConverter = asciiConverter ?? throw new ArgumentNullException(nameof(asciiConverter));
        _browserInterop = browserInterop ?? throw new ArgumentNullException(nameof(browserInterop));
        _searchService = searchService;

        SourceBar = new SourceBarViewModel(
            sourceResolver.DemoPresets,
            StartStreamAsync,
            HandleSourceUrlChanged);

        Viewport = new ViewportViewModel(RetryStreamAsync);

        Hud = new StreamHudViewModel(SeekAsync);

        Controls = new ControlDeckViewModel(
            TogglePlayPauseAsync,
            StopAsync,
            CopyFrameAsync,
            DownloadFrameAsync,
            ToggleFullscreenAsync,
            UpdateOptionsAsync,
            ToggleMuteAsync,
            SetVolumeAsync,
            HandleUnmutePromptAsync);
    }

    /// <summary>Gets the child view model for the top URL/preset source bar.</summary>
    public SourceBarViewModel SourceBar { get; }

    /// <summary>Gets the child view model for the centerpiece ASCII viewport.</summary>
    public ViewportViewModel Viewport { get; }

    /// <summary>Gets the child view model for the live telemetry HUD and timeline.</summary>
    public StreamHudViewModel Hud { get; }

    /// <summary>Gets the child view model for the bottom playback and rendering control deck.</summary>
    public ControlDeckViewModel Controls { get; }

    /// <summary>Gets the active rendering options.</summary>
    public AsciiRenderOptions Options => _options;

    /// <summary>Gets the latest playback telemetry snapshot.</summary>
    public StreamTelemetry Telemetry => _telemetry;

    /// <summary>Gets the latest YouTube search state snapshot, including retained results for future results-list UI binding.</summary>
    public SearchState SearchState => _searchState;

    /// <summary>Gets or sets the source URL entered in <see cref="SourceBar"/>.</summary>
    public string SourceUrl
    {
        get => SourceBar.SourceUrl;
        set => SourceBar.SourceUrl = value;
    }

    /// <summary>Gets a value indicating whether at least one ASCII frame has been rendered for the current stream.</summary>
    public bool HasFrame => _hasFrame;

    /// <summary>Gets a value indicating whether FFmpeg is available for frame decoding.</summary>
    public bool IsFfmpegAvailable => _isFfmpegAvailable;

    /// <summary>Gets a value indicating whether the FFmpeg availability check is still running.</summary>
    public bool IsCheckingFfmpeg => _isCheckingFfmpeg;

    /// <summary>Gets a value indicating whether the viewport is currently in fullscreen mode.</summary>
    public bool IsFullscreen => _isFullscreen;

    /// <summary>Gets a value indicating whether a frame was recently copied to the clipboard.</summary>
    public bool CopiedRecently => _copiedRecently;

    /// <summary>Gets a value indicating whether audio playback is muted.</summary>
    public bool IsMuted => _isMuted;

    /// <summary>Gets the current audio volume percentage (0–100).</summary>
    public int Volume => _volume;

    /// <summary>Gets a value indicating whether browser autoplay policy blocked audio playback.</summary>
    public bool AudioAutoplayBlocked => _audioAutoplayBlocked;

    /// <summary>Gets a value indicating whether viewport DOM surfaces have been attached.</summary>
    public bool IsViewportAttached => _surfaces.HasValue;

    /// <summary>
    /// Gets or sets the debounce interval applied before restarting the FFmpeg pipeline on column/FPS/aspect changes.
    /// Defaults to 150 milliseconds.
    /// </summary>
    public TimeSpan OptionsDebounceDelay { get; set; } = TimeSpan.FromMilliseconds(150);

    /// <summary>
    /// Gets or sets the duration the "Copied!" confirmation remains visible after copying an ASCII frame.
    /// Defaults to 1800 milliseconds.
    /// </summary>
    public TimeSpan CopyFeedbackDuration { get; set; } = TimeSpan.FromMilliseconds(1800);

    /// <summary>
    /// Subscribes to playback session events, initializes state from the session, and checks FFmpeg availability.
    /// </summary>
    public async Task InitializeAsync()
    {
        if (_disposed)
        {
            return;
        }

        if (!_initialized)
        {
            _initialized = true;
            _options = _session.Options;
            _telemetry = _session.Telemetry;
            _hasFrame = _session.LatestFrame is not null;

            _session.OnFrameAsync += HandleFrameAsync;
            _session.OnTelemetryChangedAsync += HandleTelemetryChangedAsync;

            SyncChildrenAndNotify();
        }

        try
        {
            _isFfmpegAvailable = await _ffmpegStream.IsFfmpegAvailableAsync();
        }
        catch
        {
            _isFfmpegAvailable = false;
        }
        finally
        {
            _isCheckingFfmpeg = false;
            SourceBar.UpdateFfmpegStatus(_isFfmpegAvailable, _isCheckingFfmpeg);
            OnPropertyChanged(string.Empty);
        }
    }

    /// <summary>
    /// Attaches the viewport DOM element references required for direct browser frame rendering and fullscreen toggling.
    /// </summary>
    /// <param name="surfaces">Viewport DOM element references.</param>
    public void AttachViewport(ViewportSurfaces surfaces)
    {
        _surfaces = surfaces;
    }

    /// <summary>
    /// Registers browser keyboard shortcuts and fullscreen change listeners targeting the provided .NET callback object.
    /// </summary>
    /// <typeparam name="T">Callback object type exposing <c>HandleShortcutAsync</c> and <c>HandleFullscreenChangedAsync</c>.</typeparam>
    /// <param name="dotNetRef">Callback reference for JS interop.</param>
    public Task RegisterShortcutsAsync<T>(DotNetObjectReference<T> dotNetRef) where T : class
    {
        return _disposed
            ? Task.CompletedTask
            : _browserInterop.RegisterShortcutsAsync(dotNetRef);
    }

    /// <summary>
    /// Starts streaming the specified YouTube URL, video ID, direct stream URL, demo URI,
    /// or executes a YouTube search query and auto-plays the first playable result.
    /// </summary>
    /// <param name="input">Raw source input or search query string.</param>
    public async Task StartStreamAsync(string input)
    {
        if (_disposed)
        {
            return;
        }

        string trimmed = input.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return;
        }

        ClassifiedSourceInput classified = SourceInputClassifier.Classify(trimmed);
        if (classified.Kind == SourceInputKind.Empty)
        {
            return;
        }

        CancellationToken searchToken = ResetSearchCts();
        SourceBar.SetSourceUrlWithoutCallback(trimmed);

        if (classified.IsSearch)
        {
            await SearchAndPlayAsync(classified.NormalizedValue, searchToken);
            return;
        }

        _searchState = SearchState.Idle;
        await StartConcreteSourceAsync(classified.NormalizedValue, searchToken);

        // Ambiguous raw 11-char tokens (e.g. "lofi-hiphop") try direct YouTube video resolution first
        // and fall back to YouTube search if resolution fails and search is configured.
        if (classified.Kind == SourceInputKind.RawYouTubeVideoId &&
            !_disposed &&
            !searchToken.IsCancellationRequested &&
            _session.Telemetry.Status == PlaybackStatus.Error &&
            _searchService?.IsConfigured == true)
        {
            await SearchAndPlayAsync(classified.NormalizedValue, searchToken);
        }
    }

    /// <summary>
    /// Starts streaming a specific <see cref="YouTubeSearchItem"/> while retaining the active search results.
    /// </summary>
    /// <param name="item">Playable YouTube search result item to stream.</param>
    public async Task PlaySearchResultAsync(YouTubeSearchItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (_disposed || !item.IsPlayableVideo)
        {
            return;
        }

        CancellationToken token = ResetSearchCts();
        string targetUrl = ResolveSearchItemUrl(item);

        _searchState = _searchState.HasResults && !string.IsNullOrWhiteSpace(_searchState.ActiveQuery)
            ? SearchState.WithResults(_searchState.ActiveQuery, _searchState.Results, item, _searchState.NextPage)
            : SearchState.Idle;

        await StartConcreteSourceAsync(targetUrl, token);
    }

    /// <summary>
    /// Retries the currently entered or most recently attempted stream source or search query.
    /// </summary>
    public async Task RetryStreamAsync()
    {
        string? target = !string.IsNullOrWhiteSpace(SourceBar.SourceUrl)
            ? SourceBar.SourceUrl
            : !string.IsNullOrWhiteSpace(_searchState.ActiveQuery)
                ? _searchState.ActiveQuery
                : _telemetry.CurrentVideo?.SourceInput;

        if (!string.IsNullOrWhiteSpace(target))
        {
            await StartStreamAsync(target);
        }
    }

    /// <summary>
    /// Toggles playback between streaming and paused, or restarts playback when idle/ended/errored.
    /// </summary>
    public async Task TogglePlayPauseAsync()
    {
        if (_disposed || _searchState.IsSearching)
        {
            return;
        }

        switch (_telemetry.Status)
        {
            case PlaybackStatus.Streaming:
            case PlaybackStatus.Buffering:
                await AdvanceAndFlushFrameBufferAsync();
                DisarmAudioGeneration();
                await _browserInterop.PauseAudioAsync();
                await _session.PauseAsync();
                break;
            case PlaybackStatus.Paused:
                DisarmAudioGeneration();
                await _browserInterop.UnlockAudioAsync();
                RequestAudioArm();
                await _session.ResumeAsync();
                break;
            case PlaybackStatus.Ended:
                if (!string.IsNullOrWhiteSpace(_telemetry.CurrentVideo?.SourceInput))
                {
                    CancellationToken replayToken = ResetSearchCts();
                    await StartConcreteSourceAsync(_telemetry.CurrentVideo.SourceInput, replayToken);
                }
                else if (!string.IsNullOrWhiteSpace(SourceBar.SourceUrl))
                {
                    await StartStreamAsync(SourceBar.SourceUrl);
                }
                break;
            case PlaybackStatus.Idle:
            case PlaybackStatus.Error:
                if (!string.IsNullOrWhiteSpace(SourceBar.SourceUrl))
                {
                    await StartStreamAsync(SourceBar.SourceUrl);
                }
                break;
        }
    }

    /// <summary>
    /// Stops the active stream (or cancels an in-flight search), silences browser audio, and clears the ASCII viewport.
    /// </summary>
    public async Task StopAsync()
    {
        if (_disposed)
        {
            return;
        }

        CancelAndDisposeSearchCts();
        _searchState = SearchState.Idle;
        DisarmAudioGeneration();
        await _browserInterop.StopAudioAsync();
        await _session.StopAsync();
        _hasFrame = false;
        await ClearViewportAsync();
        SyncChildrenAndNotify();
    }

    /// <summary>
    /// Seeks the active or paused stream to the requested timestamp and re-arms synchronized audio.
    /// </summary>
    /// <param name="position">Target playback timestamp.</param>
    public async Task SeekAsync(TimeSpan position)
    {
        if (_disposed)
        {
            return;
        }

        await AdvanceAndFlushFrameBufferAsync();
        DisarmAudioGeneration();
        await _browserInterop.PauseAudioAsync();
        await _browserInterop.UnlockAudioAsync();
        RequestAudioArm();
        await _session.SeekAsync(position);
    }

    /// <summary>
    /// Toggles audio mute, or resolves an autoplay-blocked state by unmuting and starting audio.
    /// </summary>
    public async Task ToggleMuteAsync()
    {
        if (_disposed)
        {
            return;
        }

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
                await SetAudioVolumeInteropAsync(_volume / 100.0);
            }
        }
        else
        {
            _isMuted = true;
        }

        await SetAudioMutedInteropAsync(_isMuted);
        SyncChildrenAndNotify();
    }

    /// <summary>
    /// Updates the audio playback volume percentage (clamped to 0–100) and automatically unmutes when raised above 0.
    /// </summary>
    /// <param name="volume">Requested volume percentage.</param>
    public async Task SetVolumeAsync(int volume)
    {
        if (_disposed)
        {
            return;
        }

        _volume = Math.Clamp(volume, 0, 100);

        if (_volume > 0 && _isMuted)
        {
            _isMuted = false;
            await SetAudioMutedInteropAsync(false);
        }

        await SetAudioVolumeInteropAsync(_volume / 100.0);
        SyncChildrenAndNotify();
    }

    /// <summary>
    /// Handles user confirmation on the autoplay-blocked prompt by unmuting and starting synchronized audio if needed.
    /// </summary>
    public async Task HandleUnmutePromptAsync()
    {
        if (_disposed)
        {
            return;
        }

        _isMuted = false;
        if (_volume <= 0)
        {
            _volume = 80;
            await SetAudioVolumeInteropAsync(_volume / 100.0);
        }

        AudioPlayResult? result = await SetAudioMutedInteropAsync(false);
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

        SyncChildrenAndNotify();
    }

    /// <summary>
    /// Applies updated rendering options, debouncing FFmpeg pipeline restarts (150ms default)
    /// while applying visual/theme/background changes immediately onto the latest frame.
    /// </summary>
    /// <param name="newOptions">Updated rendering options.</param>
    public async Task UpdateOptionsAsync(AsciiRenderOptions newOptions)
    {
        if (_disposed)
        {
            return;
        }

        ArgumentNullException.ThrowIfNull(newOptions);

        AsciiRenderOptions normalized = newOptions.Normalized();
        AsciiRenderOptions previous = _options;
        _options = normalized;

        bool needsPipelineRestart =
            previous.Columns != normalized.Columns ||
            previous.TargetFps != normalized.TargetFps ||
            Math.Abs(previous.CharAspectRatio - normalized.CharAspectRatio) > 0.0001;

        bool needsVisualRepaint =
            previous.TrueColor != normalized.TrueColor ||
            previous.Theme != normalized.Theme ||
            previous.BackgroundMode != normalized.BackgroundMode ||
            previous.BacklightStrength != normalized.BacklightStrength;

        SyncChildrenAndNotify();

        if (needsPipelineRestart)
        {
            _optionsDebounceCts?.Cancel();
            _optionsDebounceCts?.Dispose();
            var cts = new CancellationTokenSource();
            _optionsDebounceCts = cts;
            TimeSpan delay = OptionsDebounceDelay;

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(delay, cts.Token);
                    if (!_disposed)
                    {
                        await _session.UpdateOptionsAsync(normalized);
                    }
                }
                catch (OperationCanceledException) { }
            });
        }
        else
        {
            await _session.UpdateOptionsAsync(normalized);

            // Immediately apply surface/theme/background changes on the latest frame even when paused or between frames.
            if (needsVisualRepaint && _surfaces is { } surfaces && _session.LatestFrame is { } latest)
            {
                await RenderFrameToInteropAsync(surfaces, latest, normalized);
            }
        }
    }

    /// <summary>
    /// Copies the latest ASCII frame text to the browser clipboard and briefly activates copy confirmation feedback.
    /// </summary>
    public async Task CopyFrameAsync()
    {
        if (_disposed)
        {
            return;
        }

        string? text = _session.LatestFrame?.Text;
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        bool ok = await _browserInterop.CopyTextAsync(text);
        if (!ok)
        {
            return;
        }

        _copiedRecently = true;
        SyncChildrenAndNotify();

        _copiedCts?.Cancel();
        _copiedCts?.Dispose();
        var cts = new CancellationTokenSource();
        _copiedCts = cts;
        TimeSpan duration = CopyFeedbackDuration;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(duration, cts.Token);
                if (!_disposed)
                {
                    _copiedRecently = false;
                    SyncChildrenAndNotify();
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
        });
    }

    /// <summary>
    /// Downloads the latest ASCII frame text as a sanitized <c>.txt</c> file.
    /// </summary>
    public async Task DownloadFrameAsync()
    {
        if (_disposed)
        {
            return;
        }

        AsciiFrame? frame = _session.LatestFrame;
        if (frame is null || string.IsNullOrEmpty(frame.Text))
        {
            return;
        }

        string filename = BuildFrameFilename(_telemetry.CurrentVideo?.Title, frame.FrameNumber);
        await _browserInterop.DownloadTextAsync(filename, frame.Text);
    }

    /// <summary>
    /// Toggles fullscreen mode on the attached viewport container.
    /// </summary>
    public async Task ToggleFullscreenAsync()
    {
        if (_disposed || _surfaces is not { } surfaces)
        {
            return;
        }

        _isFullscreen = await _browserInterop.ToggleFullscreenAsync(surfaces.ViewportContainer);
        SyncChildrenAndNotify();
    }

    /// <summary>
    /// Synchronizes fullscreen state from browser <c>fullscreenchange</c> notifications
    /// (such as exiting fullscreen via Escape or browser UI controls).
    /// </summary>
    /// <param name="isFullscreen"><see langword="true"/> if fullscreen mode is active; otherwise <see langword="false"/>.</param>
    public void HandleFullscreenChanged(bool isFullscreen)
    {
        if (_disposed || _isFullscreen == isFullscreen)
        {
            return;
        }

        _isFullscreen = isFullscreen;
        SyncChildrenAndNotify();
    }

    /// <summary>
    /// Dispatches a keyboard shortcut action received from browser JS interop.
    /// </summary>
    /// <param name="action">Shortcut action identifier (<c>togglePlay</c>, <c>fullscreen</c>, <c>copy</c>, or <c>toggleMute</c>).</param>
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

        OnPropertyChanged(string.Empty);
    }

    /// <summary>
    /// Builds a sanitized download filename for an exported ASCII frame.
    /// </summary>
    /// <param name="videoTitle">Video title to slugify, or <see langword="null"/> for the default prefix.</param>
    /// <param name="frameNumber">Frame sequence number.</param>
    /// <returns>Sanitized <c>.txt</c> filename.</returns>
    public static string BuildFrameFilename(string? videoTitle, long frameNumber)
    {
        string rawTitle = videoTitle ?? "ascii-frame";
        string safeSlug = new string(rawTitle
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

        return $"{safeSlug}-f{frameNumber}.txt";
    }

    private async Task HandleFrameAsync(AsciiFrame frame)
    {
        if (_disposed || _surfaces is not { } surfaces)
        {
            return;
        }

        // Track first frame availability without raising PropertyChanged so Blazor
        // never triggers per-frame StateHasChanged() re-renders at 20 FPS.
        _hasFrame = true;
        Viewport.SetHasFrameSilent(true);
        Controls.SetHasFrameSilent(true);

        StreamTelemetry telemetry = _session.Telemetry;
        if (telemetry.Status == PlaybackStatus.Streaming && telemetry.CurrentVideo?.HasAudio == true)
        {
            bool shouldStartAudio = false;
            int generation = 0;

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
                double startSeconds = Math.Max(0, frame.Timestamp.TotalSeconds);
                _ = StartAudioAsync(generation, startSeconds);
            }
        }

        await EnqueueFrameToInteropAsync(surfaces, frame, _options, Volatile.Read(ref _frameGeneration));
    }

    private async Task StartAudioAsync(int generation, double startSeconds)
    {
        if (_disposed || !IsCurrentAudioGeneration(generation))
        {
            return;
        }

        string token = _session.AudioToken;
        if (string.IsNullOrWhiteSpace(token))
        {
            return;
        }

        string tParam = startSeconds.ToString("0.###", CultureInfo.InvariantCulture);
        string url = $"/api/audio/{Uri.EscapeDataString(token)}?t={tParam}&g={generation}";

        AudioPlayResult? result = await _browserInterop.PlayAudioAsync(url, _volume / 100.0, _isMuted);
        if (result is null)
        {
            return;
        }

        if (_disposed || !IsCurrentAudioGeneration(generation))
        {
            if (result.Started)
            {
                await _browserInterop.StopAudioAsync();
            }

            return;
        }

        if (_audioAutoplayBlocked != result.AutoplayBlocked)
        {
            _audioAutoplayBlocked = result.AutoplayBlocked;
            SyncChildrenAndNotify();
        }
    }

    private Task EnqueueFrameToInteropAsync(
        ViewportSurfaces surfaces,
        AsciiFrame frame,
        AsciiRenderOptions renderOptions,
        int generation)
    {
        if (_disposed)
        {
            return Task.CompletedTask;
        }

        double timestampMs = frame.Timestamp.TotalMilliseconds;
        int targetFps = renderOptions.TargetFps;

        if (renderOptions.TrueColor)
        {
            return _browserInterop.EnqueueColorFrameAsync(
                surfaces,
                frame.Text,
                frame.RgbBytes ?? Array.Empty<byte>(),
                frame.Columns,
                frame.Rows,
                renderOptions.BackgroundMode,
                renderOptions.BacklightStrength,
                timestampMs,
                targetFps,
                generation);
        }

        string rampChars = _asciiConverter.GetCharacterRamp(renderOptions.CharacterSet);
        return _browserInterop.EnqueueMonoFrameAsync(
            surfaces,
            frame.Text,
            frame.Columns,
            frame.Rows,
            renderOptions.Theme,
            rampChars,
            renderOptions.BackgroundMode,
            renderOptions.BacklightStrength,
            timestampMs,
            targetFps,
            generation);
    }

    private Task RenderFrameToInteropAsync(ViewportSurfaces surfaces, AsciiFrame frame, AsciiRenderOptions renderOptions)
    {
        if (_disposed)
        {
            return Task.CompletedTask;
        }

        if (renderOptions.TrueColor)
        {
            return _browserInterop.RenderColorFrameAsync(
                surfaces,
                frame.Text,
                frame.RgbBytes ?? Array.Empty<byte>(),
                frame.Columns,
                frame.Rows,
                renderOptions.BackgroundMode,
                renderOptions.BacklightStrength);
        }

        string rampChars = _asciiConverter.GetCharacterRamp(renderOptions.CharacterSet);
        return _browserInterop.RenderMonoFrameAsync(
            surfaces,
            frame.Text,
            frame.Columns,
            frame.Rows,
            renderOptions.Theme,
            rampChars,
            renderOptions.BackgroundMode,
            renderOptions.BacklightStrength);
    }

    private async Task HandleTelemetryChangedAsync(StreamTelemetry telemetry)
    {
        if (_disposed)
        {
            return;
        }

        PlaybackStatus previousStatus = _telemetry.Status;
        _telemetry = telemetry;

        if (telemetry.Status == PlaybackStatus.Idle)
        {
            _hasFrame = false;
        }
        else if (telemetry.FramesRendered > 0)
        {
            _hasFrame = true;
        }

        bool wasActive = previousStatus is PlaybackStatus.Streaming or PlaybackStatus.Buffering or PlaybackStatus.Paused or PlaybackStatus.Resolving;
        if (telemetry.Status == PlaybackStatus.Streaming)
        {
            if (previousStatus != PlaybackStatus.Streaming || ConsumePendingAudioArm())
            {
                ArmAudioGeneration();
            }
        }
        else if (telemetry.Status is PlaybackStatus.Ended or PlaybackStatus.Error or PlaybackStatus.Idle)
        {
            bool shouldStop = wasActive || _audioAutoplayBlocked;
            DisarmAudioGeneration();
            if (shouldStop)
            {
                _ = _browserInterop.StopAudioAsync();
            }
        }
        else if (telemetry.Status == PlaybackStatus.Paused && previousStatus is PlaybackStatus.Streaming or PlaybackStatus.Buffering)
        {
            DisarmAudioGeneration();
            _ = _browserInterop.PauseAudioAsync();
        }

        SyncChildrenAndNotify();

        if (!_disposed &&
            telemetry.Status == PlaybackStatus.Streaming &&
            telemetry.CurrentVideo?.HasAudio == true)
        {
            AudioClockSnapshot? clock = await _browserInterop.GetAudioClockAsync();
            if (!_disposed && clock is not null)
            {
                _session.ReportAudioClock(clock.CurrentTimeSeconds, clock.IsPlaying);
            }
        }
    }

    private void HandleSourceUrlChanged(string sourceUrl)
    {
        Controls.UpdateHasSourceUrl(!string.IsNullOrWhiteSpace(sourceUrl));
        OnPropertyChanged(nameof(SourceUrl));
    }

    private void SyncChildrenAndNotify()
    {
        SourceBar.UpdateFfmpegStatus(_isFfmpegAvailable, _isCheckingFfmpeg);
        SourceBar.UpdateTelemetry(_telemetry);
        SourceBar.UpdateSearchState(_searchState);
        Viewport.UpdateState(_telemetry, _options, _hasFrame, _searchState);
        Hud.UpdateTelemetry(_telemetry);
        Controls.UpdateState(
            _options,
            _telemetry,
            _hasFrame,
            SourceBar.HasSourceUrl,
            _isFullscreen,
            _copiedRecently,
            _isMuted,
            _volume,
            _audioAutoplayBlocked,
            _searchState.IsSearching);

        OnPropertyChanged(string.Empty);
    }

    private async Task StartConcreteSourceAsync(string sourceInput, CancellationToken cancellationToken)
    {
        _hasFrame = false;
        DisarmAudioGeneration();
        await _browserInterop.StopAudioAsync();
        await _browserInterop.UnlockAudioAsync();
        await ClearViewportAsync();
        RequestAudioArm();
        SyncChildrenAndNotify();

        try
        {
            await _session.StartAsync(sourceInput, _options, cancellationToken: cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || _disposed)
        {
            // Superseded by another user action or disposal.
        }
    }

    private async Task SearchAndPlayAsync(string query, CancellationToken cancellationToken)
    {
        if (_searchService is null || !_searchService.IsConfigured)
        {
            _hasFrame = false;
            DisarmAudioGeneration();
            await _browserInterop.StopAudioAsync();
            await ClearViewportAsync();
            await _session.StopAsync();

            if (!_disposed && !cancellationToken.IsCancellationRequested)
            {
                _searchState = SearchState.Failed(
                    query,
                    "YouTube search requires the Search API service. Start via Aspire AppHost, configure SearchApi:BaseUrl, or paste a YouTube URL/video ID.");
                SyncChildrenAndNotify();
            }

            return;
        }

        _hasFrame = false;
        DisarmAudioGeneration();
        await _browserInterop.StopAudioAsync();
        await _browserInterop.UnlockAudioAsync();
        await ClearViewportAsync();
        await _session.StopAsync();

        if (_disposed || cancellationToken.IsCancellationRequested)
        {
            return;
        }

        _searchState = SearchState.Searching(query);
        SyncChildrenAndNotify();

        YouTubeSearchResult searchResult;
        try
        {
            searchResult = await _searchService.SearchAsync(
                query,
                new YouTubeSearchOptions(Limit: 10, Type: "video", ExcludeLive: false),
                cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || _disposed)
        {
            return;
        }
        catch (YouTubeSearchException ex)
        {
            if (!_disposed && !cancellationToken.IsCancellationRequested)
            {
                _searchState = SearchState.Failed(query, ex.Message);
                SyncChildrenAndNotify();
            }

            return;
        }
        catch (Exception ex)
        {
            if (!_disposed && !cancellationToken.IsCancellationRequested)
            {
                _searchState = SearchState.Failed(query, $"YouTube search failed: {ex.Message}");
                SyncChildrenAndNotify();
            }

            return;
        }

        if (_disposed || cancellationToken.IsCancellationRequested)
        {
            return;
        }

        List<YouTubeSearchItem> candidates = SelectPlayableCandidates(searchResult.Items);
        if (candidates.Count == 0)
        {
            _searchState = SearchState.Failed(
                query,
                $"No playable YouTube videos found for \"{query}\". Try different keywords or paste a YouTube URL.");
            SyncChildrenAndNotify();
            return;
        }

        int maxAttempts = Math.Min(candidates.Count, MaxSearchCandidateAttempts);
        for (int i = 0; i < maxAttempts; i++)
        {
            if (_disposed || cancellationToken.IsCancellationRequested)
            {
                return;
            }

            YouTubeSearchItem candidate = candidates[i];
            string targetUrl = ResolveSearchItemUrl(candidate);

            _searchState = SearchState.WithResults(query, searchResult.Items, candidate, searchResult.NextPage);
            _hasFrame = false;
            DisarmAudioGeneration();
            await _browserInterop.StopAudioAsync();
            await ClearViewportAsync();
            RequestAudioArm();
            SyncChildrenAndNotify();

            try
            {
                await _session.StartAsync(targetUrl, _options, cancellationToken: cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || _disposed)
            {
                return;
            }

            if (_disposed || cancellationToken.IsCancellationRequested)
            {
                return;
            }

            if (_session.Telemetry.Status != PlaybackStatus.Error)
            {
                return;
            }
        }
    }

    private List<YouTubeSearchItem> SelectPlayableCandidates(IReadOnlyList<YouTubeSearchItem> items)
    {
        var vodCandidates = new List<YouTubeSearchItem>();
        var liveCandidates = new List<YouTubeSearchItem>();

        foreach (YouTubeSearchItem item in items)
        {
            if (!item.IsPlayableVideo)
            {
                continue;
            }

            if (!SourceInputClassifier.IsValidYouTubeVideoId(item.Id) &&
                _sourceResolver.TryExtractYouTubeVideoId(item.Url) is null)
            {
                continue;
            }

            if (item.IsLive)
            {
                liveCandidates.Add(item);
            }
            else
            {
                vodCandidates.Add(item);
            }
        }

        vodCandidates.AddRange(liveCandidates);
        return vodCandidates;
    }

    private static string ResolveSearchItemUrl(YouTubeSearchItem item)
    {
        return !string.IsNullOrWhiteSpace(item.Url)
            ? item.Url
            : $"https://www.youtube.com/watch?v={item.Id.Trim()}";
    }

    private CancellationToken ResetSearchCts()
    {
        var next = new CancellationTokenSource();
        CancellationTokenSource? previous;
        lock (_searchCtsLock)
        {
            previous = _searchCts;
            _searchCts = next;
        }

        if (previous is not null)
        {
            try
            {
                previous.Cancel();
            }
            catch
            {
                // Ignore cancellation race
            }

            previous.Dispose();
        }

        return next.Token;
    }

    private void CancelAndDisposeSearchCts()
    {
        CancellationTokenSource? previous;
        lock (_searchCtsLock)
        {
            previous = _searchCts;
            _searchCts = null;
        }

        if (previous is not null)
        {
            try
            {
                previous.Cancel();
            }
            catch
            {
                // Ignore cancellation race
            }

            previous.Dispose();
        }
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

    private async Task<AudioPlayResult?> SetAudioVolumeInteropAsync(double normalizedVolume)
    {
        if (_disposed)
        {
            return null;
        }

        AudioPlayResult? result = await _browserInterop.SetAudioVolumeAsync(normalizedVolume);
        if (result is not null)
        {
            _audioAutoplayBlocked = result.AutoplayBlocked;
        }

        return result;
    }

    private async Task<AudioPlayResult?> SetAudioMutedInteropAsync(bool muted)
    {
        if (_disposed)
        {
            return null;
        }

        AudioPlayResult? result = await _browserInterop.SetAudioMutedAsync(muted);
        if (result is not null)
        {
            _audioAutoplayBlocked = result.AutoplayBlocked;
        }

        return result;
    }

    private Task AdvanceAndFlushFrameBufferAsync()
    {
        Interlocked.Increment(ref _frameGeneration);
        return _disposed
            ? Task.CompletedTask
            : _browserInterop.FlushFrameBufferAsync();
    }

    private async Task ClearViewportAsync()
    {
        await AdvanceAndFlushFrameBufferAsync();
        if (_surfaces is { } surfaces)
        {
            await _browserInterop.ClearViewportAsync(surfaces);
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        DisarmAudioGeneration();

        _session.OnFrameAsync -= HandleFrameAsync;
        _session.OnTelemetryChangedAsync -= HandleTelemetryChangedAsync;

        _copiedCts?.Cancel();
        _copiedCts?.Dispose();
        _copiedCts = null;

        _optionsDebounceCts?.Cancel();
        _optionsDebounceCts?.Dispose();
        _optionsDebounceCts = null;

        CancelAndDisposeSearchCts();

        await _browserInterop.StopAudioAsync();
        await _browserInterop.UnregisterShortcutsAsync();
    }
}
