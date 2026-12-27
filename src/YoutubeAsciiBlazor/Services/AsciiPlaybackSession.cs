using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using YoutubeAsciiBlazor.Models;

namespace YoutubeAsciiBlazor.Services;

/// <summary>
/// Scoped per-circuit playback session coordinating live video decoding, ASCII conversion,
/// non-blocking frame dispatch, OpenTelemetry metrics, and session audio token registration.
/// </summary>
public sealed class AsciiPlaybackSession : IAsciiPlaybackSession
{
    private static readonly Meter TelemetryMeter = new("YoutubeAsciiBlazor");
    private static readonly Counter<long> FramesRenderedCounter = TelemetryMeter.CreateCounter<long>(
        "ascii.frames.rendered",
        unit: "{frame}",
        description: "Total ASCII frames rendered and dispatched to clients.");
    private static readonly Counter<long> FramesDroppedCounter = TelemetryMeter.CreateCounter<long>(
        "ascii.frames.dropped",
        unit: "{frame}",
        description: "Total ASCII frames dropped due to client backpressure.");
    private static readonly Histogram<double> FrameConversionHistogram = TelemetryMeter.CreateHistogram<double>(
        "ascii.frame.conversion_ms",
        unit: "ms",
        description: "Time spent converting an RGB24 frame into ASCII.");
    private const double AudioClockFreshnessSeconds = 2.0;
    private const double AudioLeadThresholdMs = 80.0;
    private const double AudioLagThresholdMs = -120.0;
    private const int MaxFastForwardSkipPerTick = 5;

    private readonly IVideoSourceResolver _resolver;
    private readonly IFfmpegFrameStream _ffmpegStream;
    private readonly IAsciiConverter _converter;
    private readonly ILogger<AsciiPlaybackSession>? _logger;
    private readonly IAudioStreamRegistry? _audioRegistry;
    private readonly IFrameBufferStore _frameBufferStore;
    private readonly FrameBufferOptions _bufferOptions;

    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly object _ctsLock = new();
    private readonly object _rawFrameLock = new();
    private readonly object _audioClockLock = new();

    private CancellationTokenSource? _activeCts;
    private Task? _streamTask;

    private volatile AsciiRenderOptions _options = new AsciiRenderOptions().Normalized();
    private volatile StreamTelemetry _telemetry = StreamTelemetry.Initial();
    private volatile AsciiFrame? _latestFrame;

    private VideoInfo? _currentVideo;
    private TimeSpan _savedElapsed;
    private long _framesRendered;
    private long _framesDropped;
    private long _frameSequence;
    private int _frameDispatchBusy;
    private bool _disposed;

    private byte[]? _lastRawRgb24;
    private int _lastRawColumns;
    private int _lastRawRows;
    private TimeSpan _lastRawTimestamp;
    private AudioClockSample? _audioClock;

    /// <summary>
    /// Initializes a new <see cref="AsciiPlaybackSession"/> instance.
    /// </summary>
    /// <param name="resolver">Video source resolver for YouTube, direct URLs, and demos.</param>
    /// <param name="ffmpegStream">FFmpeg raw RGB24 frame streaming service.</param>
    /// <param name="converter">RGB24-to-ASCII frame converter.</param>
    /// <param name="logger">Optional session logger.</param>
    /// <param name="audioRegistry">Optional registry for exposing active video audio streams to the audio proxy endpoint.</param>
    /// <param name="frameBufferStore">Optional read-ahead frame buffer store; defaults to an in-memory queue when omitted.</param>
    /// <param name="bufferOptions">Optional configuration for read-ahead buffering depth and pre-roll thresholds.</param>
    public AsciiPlaybackSession(
        IVideoSourceResolver resolver,
        IFfmpegFrameStream ffmpegStream,
        IAsciiConverter converter,
        ILogger<AsciiPlaybackSession>? logger = null,
        IAudioStreamRegistry? audioRegistry = null,
        IFrameBufferStore? frameBufferStore = null,
        IOptions<FrameBufferOptions>? bufferOptions = null)
    {
        _resolver = resolver;
        _ffmpegStream = ffmpegStream;
        _converter = converter;
        _logger = logger;
        _audioRegistry = audioRegistry;
        _frameBufferStore = frameBufferStore ?? new InMemoryFrameBufferStore();
        _bufferOptions = (bufferOptions?.Value ?? new FrameBufferOptions()).Normalized();
    }

    /// <inheritdoc />
    public string AudioToken { get; } = Guid.NewGuid().ToString("N");

    /// <inheritdoc />
    public AsciiRenderOptions Options => _options;

    /// <inheritdoc />
    public StreamTelemetry Telemetry => _telemetry;

    /// <inheritdoc />
    public AsciiFrame? LatestFrame => _latestFrame;

    /// <inheritdoc />
    public event Func<AsciiFrame, Task>? OnFrameAsync;

    /// <inheritdoc />
    public event Func<StreamTelemetry, Task>? OnTelemetryChangedAsync;

    /// <inheritdoc />
    public async Task StartAsync(
        string sourceInput,
        AsciiRenderOptions? options = null,
        TimeSpan? startOffset = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        CancelActiveOperation();

        await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await StopStreamLoopLockedAsync().ConfigureAwait(false);

            if (options is not null)
            {
                _options = options.Normalized();
            }

            TimeSpan initialOffset = startOffset is { } off && off > TimeSpan.Zero ? off : TimeSpan.Zero;
            _savedElapsed = initialOffset;
            _currentVideo = null;
            _latestFrame = null;
            _audioRegistry?.Unregister(AudioToken);
            ClearLastRawFrame();
            ResetAudioClock();
            Interlocked.Exchange(ref _framesRendered, 0);
            Interlocked.Exchange(ref _framesDropped, 0);
            Interlocked.Exchange(ref _frameSequence, 0);
            Volatile.Write(ref _frameDispatchBusy, 0);

            var resolveCts = CreateActiveCts(cancellationToken);

            await SetTelemetryAndNotifyAsync(new StreamTelemetry(
                Status: PlaybackStatus.Resolving,
                ActualFps: 0,
                TargetFps: _options.TargetFps,
                FramesRendered: 0,
                FramesDropped: 0,
                Columns: 0,
                Rows: 0,
                AverageConversionMs: 0,
                Elapsed: initialOffset,
                CurrentVideo: null,
                ErrorMessage: null)).ConfigureAwait(false);

            VideoInfo video;
            try
            {
                video = await _resolver.ResolveAsync(sourceInput, resolveCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                if (_telemetry.Status == PlaybackStatus.Resolving)
                {
                    await SetTelemetryAndNotifyAsync(StreamTelemetry.Initial(_options.TargetFps)).ConfigureAwait(false);
                }

                return;
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Failed to resolve video source '{SourceInput}'.", sourceInput);
                await SetTelemetryAndNotifyAsync(new StreamTelemetry(
                    Status: PlaybackStatus.Error,
                    ActualFps: 0,
                    TargetFps: _options.TargetFps,
                    FramesRendered: 0,
                    FramesDropped: 0,
                    Columns: 0,
                    Rows: 0,
                    AverageConversionMs: 0,
                    Elapsed: TimeSpan.Zero,
                    CurrentVideo: null,
                    ErrorMessage: ex.Message)).ConfigureAwait(false);
                return;
            }

            _currentVideo = video;
            if (video.HasAudio)
            {
                _audioRegistry?.Register(AudioToken, video);
            }
            else
            {
                _audioRegistry?.Unregister(AudioToken);
            }

            await StartStreamLoopLockedAsync(video, initialOffset).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task PauseAsync()
    {
        if (_disposed)
        {
            return;
        }

        if (_telemetry.Status is not (PlaybackStatus.Streaming or PlaybackStatus.Buffering))
        {
            return;
        }

        CancelActiveOperation();

        await _lifecycleLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_telemetry.Status is not (PlaybackStatus.Streaming or PlaybackStatus.Buffering))
            {
                return;
            }

            await StopStreamLoopLockedAsync().ConfigureAwait(false);
            ResetAudioClock();

            await SetTelemetryAndNotifyAsync(_telemetry with
            {
                Status = PlaybackStatus.Paused,
                ActualFps = 0,
                Elapsed = _savedElapsed,
                FramesRendered = Interlocked.Read(ref _framesRendered),
                FramesDropped = Interlocked.Read(ref _framesDropped),
                BufferedSeconds = 0,
                BufferedFrames = 0,
                AudioSyncDriftMs = 0
            }).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task ResumeAsync()
    {
        if (_disposed)
        {
            return;
        }

        await _lifecycleLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_currentVideo is null || _telemetry.Status is not (PlaybackStatus.Paused or PlaybackStatus.Ended))
            {
                return;
            }

            TimeSpan resumeOffset = _telemetry.Status == PlaybackStatus.Ended ? TimeSpan.Zero : _savedElapsed;
            if (_telemetry.Status == PlaybackStatus.Ended)
            {
                _savedElapsed = TimeSpan.Zero;
            }

            await StartStreamLoopLockedAsync(_currentVideo, resumeOffset).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task StopAsync()
    {
        if (_disposed)
        {
            return;
        }

        CancelActiveOperation();

        await _lifecycleLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopStreamLoopLockedAsync().ConfigureAwait(false);

            _audioRegistry?.Unregister(AudioToken);
            _currentVideo = null;
            _savedElapsed = TimeSpan.Zero;
            _latestFrame = null;
            ClearLastRawFrame();
            ResetAudioClock();
            Interlocked.Exchange(ref _framesRendered, 0);
            Interlocked.Exchange(ref _framesDropped, 0);
            Interlocked.Exchange(ref _frameSequence, 0);
            Volatile.Write(ref _frameDispatchBusy, 0);

            await SetTelemetryAndNotifyAsync(StreamTelemetry.Initial(_options.TargetFps)).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task SeekAsync(TimeSpan position)
    {
        if (_disposed)
        {
            return;
        }

        CancelActiveOperation();

        await _lifecycleLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_currentVideo is null || _currentVideo.IsSyntheticDemo)
            {
                return;
            }

            TimeSpan clamped = position < TimeSpan.Zero ? TimeSpan.Zero : position;
            if (_currentVideo.Duration is { } duration && clamped > duration)
            {
                clamped = duration;
            }

            PlaybackStatus previousStatus = _telemetry.Status;
            await StopStreamLoopLockedAsync().ConfigureAwait(false);
            ResetAudioClock();

            _savedElapsed = clamped;

            if (previousStatus is PlaybackStatus.Streaming or PlaybackStatus.Buffering or PlaybackStatus.Ended)
            {
                await StartStreamLoopLockedAsync(_currentVideo, clamped).ConfigureAwait(false);
            }
            else
            {
                await SetTelemetryAndNotifyAsync(_telemetry with
                {
                    Elapsed = clamped,
                    ActualFps = 0,
                    BufferedSeconds = 0,
                    BufferedFrames = 0,
                    AudioSyncDriftMs = 0
                }).ConfigureAwait(false);
            }
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task UpdateOptionsAsync(AsciiRenderOptions newOptions)
    {
        ArgumentNullException.ThrowIfNull(newOptions);
        if (_disposed)
        {
            return;
        }

        AsciiRenderOptions normalized = newOptions.Normalized();
        AsciiRenderOptions previous = _options;

        bool requiresPipelineRestart =
            normalized.Columns != previous.Columns ||
            normalized.TargetFps != previous.TargetFps ||
            Math.Abs(normalized.CharAspectRatio - previous.CharAspectRatio) > 1e-6;

        bool visualChanged =
            normalized.CharacterSet != previous.CharacterSet ||
            normalized.Theme != previous.Theme ||
            normalized.BackgroundMode != previous.BackgroundMode ||
            normalized.BacklightStrength != previous.BacklightStrength ||
            normalized.Invert != previous.Invert ||
            Math.Abs(normalized.Contrast - previous.Contrast) > 1e-6 ||
            normalized.EnableScanlines != previous.EnableScanlines;

        _options = normalized;

        if (requiresPipelineRestart && _telemetry.Status is PlaybackStatus.Streaming or PlaybackStatus.Buffering)
        {
            CancelActiveOperation();

            await _lifecycleLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_currentVideo is not null && _telemetry.Status is PlaybackStatus.Streaming or PlaybackStatus.Buffering)
                {
                    await StopStreamLoopLockedAsync().ConfigureAwait(false);
                    await StartStreamLoopLockedAsync(_currentVideo, _savedElapsed).ConfigureAwait(false);
                }
            }
            finally
            {
                _lifecycleLock.Release();
            }

            return;
        }

        if (visualChanged && _telemetry.Status == PlaybackStatus.Paused)
        {
            AsciiFrame? rerendered = TryRerenderPausedFrame(normalized);
            if (rerendered is not null)
            {
                _latestFrame = rerendered;
                Func<AsciiFrame, Task>? frameHandler = OnFrameAsync;
                if (frameHandler is not null)
                {
                    try
                    {
                        await frameHandler.Invoke(rerendered).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        _logger?.LogDebug(ex, "Paused frame re-render callback failed.");
                    }
                }
            }
        }

        if (normalized.TargetFps != _telemetry.TargetFps)
        {
            await SetTelemetryAndNotifyAsync(_telemetry with { TargetFps = normalized.TargetFps }).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public void ReportAudioClock(double playbackPositionSeconds, bool isPlaying)
    {
        if (_disposed || double.IsNaN(playbackPositionSeconds) || double.IsInfinity(playbackPositionSeconds))
        {
            return;
        }

        double clamped = playbackPositionSeconds < 0 ? 0 : playbackPositionSeconds;
        long sampledTimestamp = Stopwatch.GetTimestamp();

        lock (_audioClockLock)
        {
            _audioClock = new AudioClockSample(clamped, sampledTimestamp, isPlaying);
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
        _audioRegistry?.Unregister(AudioToken);
        CancelActiveOperation();

        await _lifecycleLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopStreamLoopLockedAsync().ConfigureAwait(false);
            ClearLastRawFrame();
            ResetAudioClock();
            OnFrameAsync = null;
            OnTelemetryChangedAsync = null;
        }
        finally
        {
            _lifecycleLock.Release();
            _lifecycleLock.Dispose();
        }
    }

    private async Task StartStreamLoopLockedAsync(VideoInfo video, TimeSpan startOffset)
    {
        AsciiRenderOptions opts = _options;
        (int cols, int rows) = _converter.CalculateGridSize(
            opts.Columns,
            video.SourceWidth,
            video.SourceHeight,
            opts.CharAspectRatio);

        Volatile.Write(ref _frameDispatchBusy, 0);
        ResetAudioClock();

        bool isVod = IsVodStream(video);
        int maxBufferedFrames = CalculateMaxBufferedFrames(opts.TargetFps);
        int preRollFrames = isVod ? CalculateThresholdFrames(_bufferOptions.PreRollSeconds, opts.TargetFps, maxBufferedFrames) : 0;
        double targetBufferSeconds = isVod ? _bufferOptions.TargetBufferSeconds : 0;
        PlaybackStatus initialStatus = isVod && preRollFrames > 0
            ? PlaybackStatus.Buffering
            : PlaybackStatus.Streaming;

        CancellationTokenSource loopCts = CreateActiveCts(CancellationToken.None);

        await SetTelemetryAndNotifyAsync(new StreamTelemetry(
            Status: initialStatus,
            ActualFps: 0,
            TargetFps: opts.TargetFps,
            FramesRendered: Interlocked.Read(ref _framesRendered),
            FramesDropped: Interlocked.Read(ref _framesDropped),
            Columns: cols,
            Rows: rows,
            AverageConversionMs: _telemetry.AverageConversionMs,
            Elapsed: startOffset,
            CurrentVideo: video,
            ErrorMessage: null,
            BufferedSeconds: 0,
            TargetBufferSeconds: targetBufferSeconds,
            BufferedFrames: 0,
            AudioSyncDriftMs: 0)).ConfigureAwait(false);

        _streamTask = Task.Run(
            () => RunStreamLoopAsync(video, cols, rows, opts.TargetFps, startOffset, loopCts.Token),
            CancellationToken.None);
    }

    private Task RunStreamLoopAsync(
        VideoInfo video,
        int columns,
        int rows,
        int targetFps,
        TimeSpan startOffset,
        CancellationToken cancellationToken) =>
        IsVodStream(video)
            ? RunBufferedVodLoopAsync(video, columns, rows, targetFps, startOffset, cancellationToken)
            : RunDirectStreamLoopAsync(video, columns, rows, targetFps, startOffset, cancellationToken);

    private async Task RunBufferedVodLoopAsync(
        VideoInfo video,
        int columns,
        int rows,
        int targetFps,
        TimeSpan startOffset,
        CancellationToken cancellationToken)
    {
        string bufferId = $"{AudioToken}:{Guid.NewGuid():N}";
        int maxBufferedFrames = CalculateMaxBufferedFrames(targetFps);
        int preRollFrames = CalculateThresholdFrames(_bufferOptions.PreRollSeconds, targetFps, maxBufferedFrames);
        int resumeFrames = CalculateThresholdFrames(_bufferOptions.ResumeBufferSeconds, targetFps, maxBufferedFrames);
        double targetBufferSeconds = _bufferOptions.TargetBufferSeconds;
        double frameIntervalMs = 1000.0 / targetFps;
        long frameIntervalTicks = Math.Max(1L, (long)Math.Round(frameIntervalMs * Stopwatch.Frequency / 1000.0));

        var frameWindow = new Queue<long>(64);
        var conversionWindow = new Queue<double>(32);
        double conversionSum = 0;
        long lastTelemetryTs = Stopwatch.GetTimestamp();
        bool emittedFirstFrame = false;
        double latestDriftMs = 0;

        long bufferedCount = 0;
        bool producerCompleted = false;
        Exception? producerException = null;

        using var producerCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var dataAvailable = new SemaphoreSlim(0, 1);
        using var spaceAvailable = new SemaphoreSlim(0, 1);

        Task producerTask = Task.Run(async () =>
        {
            long producedIndex = 0;
            CancellationToken producerToken = producerCts.Token;

            try
            {
                await foreach (RawVideoFrame rawFrame in _ffmpegStream
                    .StreamFramesAsync(video, columns, rows, targetFps, startOffset, producerToken)
                    .ConfigureAwait(false))
                {
                    byte[] rgbCopy;
                    int frameCols;
                    int frameRows;
                    TimeSpan frameTs;

                    using (rawFrame)
                    {
                        frameCols = rawFrame.Columns;
                        frameRows = rawFrame.Rows;
                        frameTs = rawFrame.Timestamp;
                        rgbCopy = rawFrame.Span.ToArray();
                    }

                    // Apply backpressure before enqueuing if buffer is already at capacity.
                    while (Volatile.Read(ref bufferedCount) >= maxBufferedFrames)
                    {
                        await spaceAvailable.WaitAsync(producerToken).ConfigureAwait(false);
                    }

                    var buffered = new BufferedRawFrame(
                        FrameIndex: producedIndex++,
                        Columns: frameCols,
                        Rows: frameRows,
                        Timestamp: frameTs,
                        Rgb24Bytes: rgbCopy);

                    await _frameBufferStore.EnqueueAsync(bufferId, buffered, producerToken).ConfigureAwait(false);
                    Interlocked.Increment(ref bufferedCount);
                    Signal(dataAvailable);

                    // Pause pulling from FFmpeg immediately once full so TCP/pipe backpressure engages.
                    while (Volatile.Read(ref bufferedCount) >= maxBufferedFrames)
                    {
                        await spaceAvailable.WaitAsync(producerToken).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException) when (producerToken.IsCancellationRequested)
            {
                // Cleanly cancelled by pause/stop/seek/options restart/dispose
            }
            catch (Exception ex)
            {
                Volatile.Write(ref producerException, ex);
            }
            finally
            {
                Volatile.Write(ref producerCompleted, true);
                Signal(dataAvailable);
            }
        }, CancellationToken.None);

        try
        {
            // Phase 1: Pre-roll buffering before emitting the first frame
            if (preRollFrames > 0)
            {
                while (!Volatile.Read(ref producerCompleted) && Volatile.Read(ref bufferedCount) < preRollFrames)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    long nowWaitTs = Stopwatch.GetTimestamp();
                    if (Stopwatch.GetElapsedTime(lastTelemetryTs, nowWaitTs).TotalMilliseconds >= 150)
                    {
                        lastTelemetryTs = nowWaitTs;
                        int currentBuffered = (int)Math.Max(0, Volatile.Read(ref bufferedCount));
                        await SetTelemetryAndNotifyAsync(new StreamTelemetry(
                            Status: PlaybackStatus.Buffering,
                            ActualFps: 0,
                            TargetFps: _options.TargetFps,
                            FramesRendered: Interlocked.Read(ref _framesRendered),
                            FramesDropped: Interlocked.Read(ref _framesDropped),
                            Columns: columns,
                            Rows: rows,
                            AverageConversionMs: conversionWindow.Count > 0 ? conversionSum / conversionWindow.Count : 0,
                            Elapsed: _savedElapsed,
                            CurrentVideo: video,
                            ErrorMessage: null,
                            BufferedSeconds: CalculateBufferedSeconds(currentBuffered, targetFps),
                            TargetBufferSeconds: targetBufferSeconds,
                            BufferedFrames: currentBuffered,
                            AudioSyncDriftMs: 0)).ConfigureAwait(false);
                    }

                    await dataAvailable.WaitAsync(TimeSpan.FromMilliseconds(150), cancellationToken).ConfigureAwait(false);
                }

                cancellationToken.ThrowIfCancellationRequested();

                if (Volatile.Read(ref bufferedCount) == 0 && Volatile.Read(ref producerCompleted))
                {
                    Exception? error = Volatile.Read(ref producerException);
                    if (error is not null)
                    {
                        throw error;
                    }

                    await PublishEndedTelemetryAsync(
                        video,
                        columns,
                        rows,
                        targetBufferSeconds,
                        conversionWindow,
                        conversionSum).ConfigureAwait(false);
                    return;
                }

                int readyBuffered = (int)Math.Max(0, Volatile.Read(ref bufferedCount));
                lastTelemetryTs = Stopwatch.GetTimestamp();
                await SetTelemetryAndNotifyAsync(new StreamTelemetry(
                    Status: PlaybackStatus.Streaming,
                    ActualFps: 0,
                    TargetFps: _options.TargetFps,
                    FramesRendered: Interlocked.Read(ref _framesRendered),
                    FramesDropped: Interlocked.Read(ref _framesDropped),
                    Columns: columns,
                    Rows: rows,
                    AverageConversionMs: conversionWindow.Count > 0 ? conversionSum / conversionWindow.Count : 0,
                    Elapsed: _savedElapsed,
                    CurrentVideo: video,
                    ErrorMessage: null,
                    BufferedSeconds: CalculateBufferedSeconds(readyBuffered, targetFps),
                    TargetBufferSeconds: targetBufferSeconds,
                    BufferedFrames: readyBuffered,
                    AudioSyncDriftMs: 0)).ConfigureAwait(false);
            }

            // Phase 2: Paced consumer with audio-clock sync and underrun re-buffering
            long nextFrameDeadlineTs = 0;

            while (!cancellationToken.IsCancellationRequested)
            {
                BufferedRawFrame? frame = await _frameBufferStore.TryDequeueAsync(bufferId, cancellationToken).ConfigureAwait(false);

                if (frame is null)
                {
                    if (Volatile.Read(ref producerCompleted))
                    {
                        frame = await _frameBufferStore.TryDequeueAsync(bufferId, cancellationToken).ConfigureAwait(false);
                        if (frame is null)
                        {
                            Exception? error = Volatile.Read(ref producerException);
                            if (error is not null)
                            {
                                throw error;
                            }

                            break;
                        }
                    }
                    else
                    {
                        if (emittedFirstFrame && resumeFrames > 0)
                        {
                            frameWindow.Clear();
                            lastTelemetryTs = Stopwatch.GetTimestamp();
                            await SetTelemetryAndNotifyAsync(new StreamTelemetry(
                                Status: PlaybackStatus.Buffering,
                                ActualFps: 0,
                                TargetFps: _options.TargetFps,
                                FramesRendered: Interlocked.Read(ref _framesRendered),
                                FramesDropped: Interlocked.Read(ref _framesDropped),
                                Columns: columns,
                                Rows: rows,
                                AverageConversionMs: conversionWindow.Count > 0 ? conversionSum / conversionWindow.Count : 0,
                                Elapsed: _savedElapsed,
                                CurrentVideo: video,
                                ErrorMessage: null,
                                BufferedSeconds: 0,
                                TargetBufferSeconds: targetBufferSeconds,
                                BufferedFrames: 0,
                                AudioSyncDriftMs: latestDriftMs)).ConfigureAwait(false);

                            while (!Volatile.Read(ref producerCompleted) && Volatile.Read(ref bufferedCount) < resumeFrames)
                            {
                                cancellationToken.ThrowIfCancellationRequested();
                                await dataAvailable.WaitAsync(TimeSpan.FromMilliseconds(150), cancellationToken).ConfigureAwait(false);

                                long nowWaitTs = Stopwatch.GetTimestamp();
                                if (Stopwatch.GetElapsedTime(lastTelemetryTs, nowWaitTs).TotalMilliseconds >= 150)
                                {
                                    lastTelemetryTs = nowWaitTs;
                                    int refillBuffered = (int)Math.Max(0, Volatile.Read(ref bufferedCount));
                                    await SetTelemetryAndNotifyAsync(new StreamTelemetry(
                                        Status: PlaybackStatus.Buffering,
                                        ActualFps: 0,
                                        TargetFps: _options.TargetFps,
                                        FramesRendered: Interlocked.Read(ref _framesRendered),
                                        FramesDropped: Interlocked.Read(ref _framesDropped),
                                        Columns: columns,
                                        Rows: rows,
                                        AverageConversionMs: conversionWindow.Count > 0 ? conversionSum / conversionWindow.Count : 0,
                                        Elapsed: _savedElapsed,
                                        CurrentVideo: video,
                                        ErrorMessage: null,
                                        BufferedSeconds: CalculateBufferedSeconds(refillBuffered, targetFps),
                                        TargetBufferSeconds: targetBufferSeconds,
                                        BufferedFrames: refillBuffered,
                                        AudioSyncDriftMs: latestDriftMs)).ConfigureAwait(false);
                                }
                            }

                            cancellationToken.ThrowIfCancellationRequested();

                            int resumedBuffered = (int)Math.Max(0, Volatile.Read(ref bufferedCount));
                            if (resumedBuffered > 0 || !Volatile.Read(ref producerCompleted))
                            {
                                lastTelemetryTs = Stopwatch.GetTimestamp();
                                await SetTelemetryAndNotifyAsync(new StreamTelemetry(
                                    Status: PlaybackStatus.Streaming,
                                    ActualFps: 0,
                                    TargetFps: _options.TargetFps,
                                    FramesRendered: Interlocked.Read(ref _framesRendered),
                                    FramesDropped: Interlocked.Read(ref _framesDropped),
                                    Columns: columns,
                                    Rows: rows,
                                    AverageConversionMs: conversionWindow.Count > 0 ? conversionSum / conversionWindow.Count : 0,
                                    Elapsed: _savedElapsed,
                                    CurrentVideo: video,
                                    ErrorMessage: null,
                                    BufferedSeconds: CalculateBufferedSeconds(resumedBuffered, targetFps),
                                    TargetBufferSeconds: targetBufferSeconds,
                                    BufferedFrames: resumedBuffered,
                                    AudioSyncDriftMs: latestDriftMs)).ConfigureAwait(false);
                            }

                            nextFrameDeadlineTs = 0;
                        }
                        else
                        {
                            await dataAvailable.WaitAsync(TimeSpan.FromMilliseconds(100), cancellationToken).ConfigureAwait(false);
                            nextFrameDeadlineTs = 0;
                        }

                        continue;
                    }
                }

                DecrementBufferedCount(ref bufferedCount);
                Signal(spaceAvailable);

                // Audio-clock synchronization
                double driftMs = ComputeAudioDriftMs(frame.Timestamp, out bool hasFreshAudioClock);
                int skipped = 0;

                // Video behind audio: fast-forward through stale buffered frames (up to 5 per tick)
                while (hasFreshAudioClock &&
                       driftMs < AudioLagThresholdMs &&
                       skipped < MaxFastForwardSkipPerTick &&
                       Volatile.Read(ref bufferedCount) > 0)
                {
                    BufferedRawFrame? newer = await _frameBufferStore.TryDequeueAsync(bufferId, cancellationToken).ConfigureAwait(false);
                    if (newer is null)
                    {
                        Interlocked.Exchange(ref bufferedCount, 0);
                        Signal(spaceAvailable);
                        break;
                    }

                    DecrementBufferedCount(ref bufferedCount);
                    Signal(spaceAvailable);
                    Interlocked.Increment(ref _framesDropped);
                    FramesDroppedCounter.Add(1);
                    skipped++;

                    frame = newer;
                    driftMs = ComputeAudioDriftMs(frame.Timestamp, out hasFreshAudioClock);
                }

                latestDriftMs = hasFreshAudioClock ? Math.Round(driftMs, 1) : 0;

                // Video ahead of audio: add smooth corrective delay
                double correctiveWaitMs = 0;
                if (hasFreshAudioClock && driftMs > AudioLeadThresholdMs)
                {
                    correctiveWaitMs = Math.Min(driftMs * 0.5, frameIntervalMs * 1.5);
                }

                // Monotonic pacer (skip waiting when we just fast-forwarded to catch up)
                if (skipped == 0)
                {
                    long nowBeforeWaitTs = Stopwatch.GetTimestamp();
                    long correctiveTicks = correctiveWaitMs > 0
                        ? (long)Math.Round(correctiveWaitMs * Stopwatch.Frequency / 1000.0)
                        : 0;

                    long targetDeadlineTs = nextFrameDeadlineTs != 0
                        ? nextFrameDeadlineTs + correctiveTicks
                        : nowBeforeWaitTs + correctiveTicks;

                    if (targetDeadlineTs > nowBeforeWaitTs)
                    {
                        TimeSpan waitTime = Stopwatch.GetElapsedTime(nowBeforeWaitTs, targetDeadlineTs);
                        if (waitTime > TimeSpan.Zero)
                        {
                            await Task.Delay(waitTime, cancellationToken).ConfigureAwait(false);
                        }
                    }
                }

                int remainingBuffered = (int)Math.Max(0, Volatile.Read(ref bufferedCount));
                bool forceTelemetry = skipped > 0 ||
                                      (hasFreshAudioClock &&
                                       Math.Abs(driftMs) > AudioLeadThresholdMs &&
                                       Stopwatch.GetElapsedTime(lastTelemetryTs).TotalMilliseconds >= 50);

                StreamTelemetry? snapshot = ProcessAndDispatchFrame(
                    frame.Rgb24Bytes,
                    frame.Columns,
                    frame.Rows,
                    frame.Timestamp,
                    video,
                    columns,
                    rows,
                    targetFps,
                    targetBufferSeconds,
                    remainingBuffered,
                    latestDriftMs,
                    forceTelemetry,
                    frameWindow,
                    conversionWindow,
                    ref conversionSum,
                    ref lastTelemetryTs,
                    ref emittedFirstFrame);

                if (snapshot is not null && !cancellationToken.IsCancellationRequested)
                {
                    await SetTelemetryAndNotifyAsync(snapshot).ConfigureAwait(false);
                }

                long afterEmitTs = Stopwatch.GetTimestamp();
                if (nextFrameDeadlineTs == 0 || skipped > 0 || correctiveWaitMs > 0)
                {
                    nextFrameDeadlineTs = afterEmitTs + frameIntervalTicks;
                }
                else
                {
                    nextFrameDeadlineTs += frameIntervalTicks;
                    if (nextFrameDeadlineTs < afterEmitTs)
                    {
                        nextFrameDeadlineTs = afterEmitTs;
                    }
                }
            }

            if (!cancellationToken.IsCancellationRequested)
            {
                await PublishEndedTelemetryAsync(
                    video,
                    columns,
                    rows,
                    targetBufferSeconds,
                    conversionWindow,
                    conversionSum).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Cleanly cancelled by pause/stop/seek/options restart/dispose
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Streaming loop failed for '{Title}'.", video.Title);
            if (!cancellationToken.IsCancellationRequested)
            {
                await SetTelemetryAndNotifyAsync(new StreamTelemetry(
                    Status: PlaybackStatus.Error,
                    ActualFps: 0,
                    TargetFps: _options.TargetFps,
                    FramesRendered: Interlocked.Read(ref _framesRendered),
                    FramesDropped: Interlocked.Read(ref _framesDropped),
                    Columns: columns,
                    Rows: rows,
                    AverageConversionMs: conversionWindow.Count > 0 ? conversionSum / conversionWindow.Count : 0,
                    Elapsed: _savedElapsed,
                    CurrentVideo: video,
                    ErrorMessage: ex.Message,
                    BufferedSeconds: 0,
                    TargetBufferSeconds: targetBufferSeconds,
                    BufferedFrames: 0,
                    AudioSyncDriftMs: 0)).ConfigureAwait(false);
            }
        }
        finally
        {
            try
            {
                await producerCts.CancelAsync().ConfigureAwait(false);
            }
            catch
            {
                // Ignore
            }

            Signal(spaceAvailable);

            try
            {
                await producerTask.ConfigureAwait(false);
            }
            catch
            {
                // Producer stores its own error; suppress during teardown
            }

            try
            {
                await _frameBufferStore.ClearAsync(bufferId, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger?.LogDebug(ex, "Failed to clear frame buffer '{BufferId}'.", bufferId);
            }
        }
    }

    private async Task RunDirectStreamLoopAsync(
        VideoInfo video,
        int columns,
        int rows,
        int targetFps,
        TimeSpan startOffset,
        CancellationToken cancellationToken)
    {
        var frameWindow = new Queue<long>(64);
        var conversionWindow = new Queue<double>(32);
        double conversionSum = 0;
        long lastTelemetryTs = Stopwatch.GetTimestamp();
        bool emittedFirstFrame = false;

        try
        {
            await foreach (RawVideoFrame rawFrame in _ffmpegStream
                .StreamFramesAsync(video, columns, rows, targetFps, startOffset, cancellationToken)
                .ConfigureAwait(false))
            {
                StreamTelemetry? snapshot;
                using (rawFrame)
                {
                    double driftMs = ComputeAudioDriftMs(rawFrame.Timestamp, out bool hasFreshAudioClock);
                    double reportedDriftMs = hasFreshAudioClock ? Math.Round(driftMs, 1) : 0;

                    snapshot = ProcessAndDispatchFrame(
                        rawFrame.Span,
                        rawFrame.Columns,
                        rawFrame.Rows,
                        rawFrame.Timestamp,
                        video,
                        columns,
                        rows,
                        targetFps,
                        targetBufferSeconds: 0,
                        bufferedFrames: 0,
                        audioSyncDriftMs: reportedDriftMs,
                        forceTelemetry: false,
                        frameWindow,
                        conversionWindow,
                        ref conversionSum,
                        ref lastTelemetryTs,
                        ref emittedFirstFrame);
                }

                if (snapshot is not null && !cancellationToken.IsCancellationRequested)
                {
                    await SetTelemetryAndNotifyAsync(snapshot).ConfigureAwait(false);
                }
            }

            if (!cancellationToken.IsCancellationRequested)
            {
                await PublishEndedTelemetryAsync(
                    video,
                    columns,
                    rows,
                    targetBufferSeconds: 0,
                    conversionWindow,
                    conversionSum).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Cleanly cancelled by pause/stop/seek/options restart/dispose
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Streaming loop failed for '{Title}'.", video.Title);
            if (!cancellationToken.IsCancellationRequested)
            {
                await SetTelemetryAndNotifyAsync(new StreamTelemetry(
                    Status: PlaybackStatus.Error,
                    ActualFps: 0,
                    TargetFps: _options.TargetFps,
                    FramesRendered: Interlocked.Read(ref _framesRendered),
                    FramesDropped: Interlocked.Read(ref _framesDropped),
                    Columns: columns,
                    Rows: rows,
                    AverageConversionMs: conversionWindow.Count > 0 ? conversionSum / conversionWindow.Count : 0,
                    Elapsed: _savedElapsed,
                    CurrentVideo: video,
                    ErrorMessage: ex.Message,
                    BufferedSeconds: 0,
                    TargetBufferSeconds: 0,
                    BufferedFrames: 0,
                    AudioSyncDriftMs: 0)).ConfigureAwait(false);
            }
        }
    }

    private StreamTelemetry? ProcessAndDispatchFrame(
        ReadOnlySpan<byte> rgb24,
        int frameCols,
        int frameRows,
        TimeSpan timestamp,
        VideoInfo video,
        int columns,
        int rows,
        int targetFps,
        double targetBufferSeconds,
        int bufferedFrames,
        double audioSyncDriftMs,
        bool forceTelemetry,
        Queue<long> frameWindow,
        Queue<double> conversionWindow,
        ref double conversionSum,
        ref long lastTelemetryTs,
        ref bool emittedFirstFrame)
    {
        AsciiRenderOptions currentOpts = _options;
        long frameNumber = Interlocked.Increment(ref _frameSequence);

        AsciiFrame asciiFrame = _converter.ConvertRgb24(
            rgb24,
            frameCols,
            frameRows,
            currentOpts,
            frameNumber,
            timestamp);

        _latestFrame = asciiFrame;
        _savedElapsed = timestamp;
        CacheLastRawFrame(rgb24, frameCols, frameRows, timestamp);

        conversionWindow.Enqueue(asciiFrame.ConversionMs);
        conversionSum += asciiFrame.ConversionMs;
        FrameConversionHistogram.Record(asciiFrame.ConversionMs);
        if (conversionWindow.Count > 30)
        {
            conversionSum -= conversionWindow.Dequeue();
        }

        long nowTs = Stopwatch.GetTimestamp();
        bool dispatched;

        Func<AsciiFrame, Task>? frameHandler = OnFrameAsync;
        if (frameHandler is not null)
        {
            if (Interlocked.CompareExchange(ref _frameDispatchBusy, 1, 0) == 0)
            {
                Interlocked.Increment(ref _framesRendered);
                FramesRenderedCounter.Add(1);
                dispatched = true;
                _ = DispatchFrameAsync(frameHandler, asciiFrame);
            }
            else
            {
                Interlocked.Increment(ref _framesDropped);
                FramesDroppedCounter.Add(1);
                dispatched = false;
            }
        }
        else
        {
            Interlocked.Increment(ref _framesRendered);
            FramesRenderedCounter.Add(1);
            dispatched = true;
        }

        if (dispatched)
        {
            frameWindow.Enqueue(nowTs);
        }

        PruneFrameWindow(frameWindow, nowTs);

        long renderedCount = Interlocked.Read(ref _framesRendered);
        if ((!emittedFirstFrame && renderedCount > 0) ||
            forceTelemetry ||
            Stopwatch.GetElapsedTime(lastTelemetryTs, nowTs).TotalMilliseconds >= 250)
        {
            emittedFirstFrame = true;
            lastTelemetryTs = nowTs;
            double actualFps = CalculateWindowFps(frameWindow, nowTs);
            double avgConvMs = conversionWindow.Count > 0 ? conversionSum / conversionWindow.Count : 0;

            return new StreamTelemetry(
                Status: PlaybackStatus.Streaming,
                ActualFps: actualFps,
                TargetFps: _options.TargetFps,
                FramesRendered: renderedCount,
                FramesDropped: Interlocked.Read(ref _framesDropped),
                Columns: columns,
                Rows: rows,
                AverageConversionMs: avgConvMs,
                Elapsed: _savedElapsed,
                CurrentVideo: video,
                ErrorMessage: null,
                BufferedSeconds: CalculateBufferedSeconds(bufferedFrames, targetFps),
                TargetBufferSeconds: targetBufferSeconds,
                BufferedFrames: bufferedFrames,
                AudioSyncDriftMs: audioSyncDriftMs);
        }

        return null;
    }

    private Task PublishEndedTelemetryAsync(
        VideoInfo video,
        int columns,
        int rows,
        double targetBufferSeconds,
        Queue<double> conversionWindow,
        double conversionSum)
    {
        double avgConvMs = conversionWindow.Count > 0 ? conversionSum / conversionWindow.Count : 0;
        return SetTelemetryAndNotifyAsync(new StreamTelemetry(
            Status: PlaybackStatus.Ended,
            ActualFps: 0,
            TargetFps: _options.TargetFps,
            FramesRendered: Interlocked.Read(ref _framesRendered),
            FramesDropped: Interlocked.Read(ref _framesDropped),
            Columns: columns,
            Rows: rows,
            AverageConversionMs: avgConvMs,
            Elapsed: _savedElapsed,
            CurrentVideo: video,
            ErrorMessage: null,
            BufferedSeconds: 0,
            TargetBufferSeconds: targetBufferSeconds,
            BufferedFrames: 0,
            AudioSyncDriftMs: 0));
    }

    private async Task DispatchFrameAsync(Func<AsciiFrame, Task> handler, AsciiFrame frame)
    {
        try
        {
            await handler.Invoke(frame).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Normal on stop or circuit disconnect
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "OnFrameAsync subscriber threw an exception.");
        }
        finally
        {
            Volatile.Write(ref _frameDispatchBusy, 0);
        }
    }

    private async Task SetTelemetryAndNotifyAsync(StreamTelemetry snapshot)
    {
        _telemetry = snapshot;
        Func<StreamTelemetry, Task>? handler = OnTelemetryChangedAsync;
        if (handler is null)
        {
            return;
        }

        try
        {
            await handler.Invoke(snapshot).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Normal on circuit disconnect
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "OnTelemetryChangedAsync subscriber threw an exception.");
        }
    }

    private CancellationTokenSource CreateActiveCts(CancellationToken externalToken)
    {
        CancellationTokenSource next = externalToken.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(externalToken)
            : new CancellationTokenSource();

        CancellationTokenSource? previous;
        lock (_ctsLock)
        {
            previous = _activeCts;
            _activeCts = next;
        }

        if (previous is not null)
        {
            try
            {
                previous.Cancel();
            }
            catch
            {
                // Ignore
            }

            previous.Dispose();
        }

        return next;
    }

    private void CancelActiveOperation()
    {
        lock (_ctsLock)
        {
            if (_activeCts is not null)
            {
                try
                {
                    _activeCts.Cancel();
                }
                catch
                {
                    // Ignore
                }
            }
        }
    }

    private async Task StopStreamLoopLockedAsync()
    {
        CancellationTokenSource? ctsToDispose;
        lock (_ctsLock)
        {
            ctsToDispose = _activeCts;
            _activeCts = null;
        }

        if (ctsToDispose is not null)
        {
            try
            {
                await ctsToDispose.CancelAsync().ConfigureAwait(false);
            }
            catch
            {
                // Ignore
            }
        }

        Task? runningTask = _streamTask;
        _streamTask = null;

        if (runningTask is not null)
        {
            try
            {
                await runningTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Expected
            }
            catch (Exception ex)
            {
                _logger?.LogDebug(ex, "Stream loop ended with exception during stop.");
            }
        }

        ctsToDispose?.Dispose();
    }

    private void CacheLastRawFrame(ReadOnlySpan<byte> rgb24, int columns, int rows, TimeSpan timestamp)
    {
        lock (_rawFrameLock)
        {
            if (_lastRawRgb24 is null || _lastRawRgb24.Length != rgb24.Length)
            {
                _lastRawRgb24 = new byte[rgb24.Length];
            }

            rgb24.CopyTo(_lastRawRgb24);
            _lastRawColumns = columns;
            _lastRawRows = rows;
            _lastRawTimestamp = timestamp;
        }
    }

    private void ClearLastRawFrame()
    {
        lock (_rawFrameLock)
        {
            _lastRawRgb24 = null;
            _lastRawColumns = 0;
            _lastRawRows = 0;
            _lastRawTimestamp = TimeSpan.Zero;
        }
    }

    private AsciiFrame? TryRerenderPausedFrame(AsciiRenderOptions options)
    {
        byte[]? copy;
        int cols;
        int rows;
        TimeSpan timestamp;

        lock (_rawFrameLock)
        {
            if (_lastRawRgb24 is null || _lastRawColumns <= 0 || _lastRawRows <= 0)
            {
                return null;
            }

            copy = _lastRawRgb24.ToArray();
            cols = _lastRawColumns;
            rows = _lastRawRows;
            timestamp = _lastRawTimestamp;
        }

        long frameNumber = Interlocked.Read(ref _frameSequence);
        return _converter.ConvertRgb24(copy, cols, rows, options, frameNumber, timestamp);
    }

    private static void PruneFrameWindow(Queue<long> timestamps, long nowTs)
    {
        while (timestamps.Count > 0 && Stopwatch.GetElapsedTime(timestamps.Peek(), nowTs).TotalSeconds > 1.0)
        {
            timestamps.Dequeue();
        }
    }

    private static double CalculateWindowFps(Queue<long> timestamps, long nowTs)
    {
        if (timestamps.Count == 0)
        {
            return 0;
        }

        if (timestamps.Count == 1)
        {
            return 1.0;
        }

        double spanSeconds = Stopwatch.GetElapsedTime(timestamps.Peek(), nowTs).TotalSeconds;
        if (spanSeconds < 0.1)
        {
            return timestamps.Count;
        }

        return Math.Round((timestamps.Count - 1) / spanSeconds, 1);
    }

    private void ResetAudioClock()
    {
        lock (_audioClockLock)
        {
            _audioClock = null;
        }
    }

    private double ComputeAudioDriftMs(TimeSpan frameTimestamp, out bool hasFreshAudioClock)
    {
        AudioClockSample? sample;
        lock (_audioClockLock)
        {
            sample = _audioClock;
        }

        if (sample is not { IsPlaying: true } clock)
        {
            hasFreshAudioClock = false;
            return 0;
        }

        double elapsedSinceReport = Stopwatch.GetElapsedTime(clock.SampledTimestamp).TotalSeconds;
        if (elapsedSinceReport > AudioClockFreshnessSeconds)
        {
            hasFreshAudioClock = false;
            return 0;
        }

        double estimatedAudioPos = clock.PositionSeconds + elapsedSinceReport;
        hasFreshAudioClock = true;
        return (frameTimestamp.TotalSeconds - estimatedAudioPos) * 1000.0;
    }

    private static bool IsVodStream(VideoInfo video) =>
        !video.IsSyntheticDemo && video.Duration is not null;

    private int CalculateMaxBufferedFrames(int targetFps) =>
        Math.Clamp((int)Math.Ceiling(_bufferOptions.TargetBufferSeconds * targetFps), 10, 900);

    private static int CalculateThresholdFrames(double seconds, int targetFps, int maxBufferedFrames) =>
        Math.Clamp((int)Math.Ceiling(seconds * targetFps), 0, maxBufferedFrames);

    private static double CalculateBufferedSeconds(int bufferedFrames, int targetFps) =>
        bufferedFrames > 0 && targetFps > 0
            ? Math.Round(bufferedFrames / (double)targetFps, 2)
            : 0;

    private static void Signal(SemaphoreSlim semaphore)
    {
        if (semaphore.CurrentCount == 0)
        {
            try
            {
                semaphore.Release();
            }
            catch (SemaphoreFullException)
            {
                // Already signaled concurrently.
            }
            catch (ObjectDisposedException)
            {
                // Teardown in progress.
            }
        }
    }

    private static void DecrementBufferedCount(ref long bufferedCount)
    {
        long current = Volatile.Read(ref bufferedCount);
        while (current > 0)
        {
            long previous = Interlocked.CompareExchange(ref bufferedCount, current - 1, current);
            if (previous == current)
            {
                return;
            }

            current = previous;
        }
    }

    private readonly record struct AudioClockSample(
        double PositionSeconds,
        long SampledTimestamp,
        bool IsPlaying);

    private sealed class InMemoryFrameBufferStore : IFrameBufferStore
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, Queue<BufferedRawFrame>> _buffers = new(StringComparer.Ordinal);

        public bool IsDistributed => false;

        public Task EnqueueAsync(string bufferId, BufferedRawFrame frame, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (!_buffers.TryGetValue(bufferId, out Queue<BufferedRawFrame>? queue))
                {
                    queue = new Queue<BufferedRawFrame>();
                    _buffers[bufferId] = queue;
                }

                queue.Enqueue(frame);
            }

            return Task.CompletedTask;
        }

        public Task<BufferedRawFrame?> TryDequeueAsync(string bufferId, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (_buffers.TryGetValue(bufferId, out Queue<BufferedRawFrame>? queue) && queue.Count > 0)
                {
                    return Task.FromResult<BufferedRawFrame?>(queue.Dequeue());
                }
            }

            return Task.FromResult<BufferedRawFrame?>(null);
        }

        public Task<long> GetBufferedCountAsync(string bufferId, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_gate)
            {
                return Task.FromResult(_buffers.TryGetValue(bufferId, out Queue<BufferedRawFrame>? queue)
                    ? (long)queue.Count
                    : 0L);
            }
        }

        public Task ClearAsync(string bufferId, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                _buffers.Remove(bufferId);
            }

            return Task.CompletedTask;
        }
    }
}
