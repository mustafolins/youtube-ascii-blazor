using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Logging;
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
    private readonly IVideoSourceResolver _resolver;
    private readonly IFfmpegFrameStream _ffmpegStream;
    private readonly IAsciiConverter _converter;
    private readonly ILogger<AsciiPlaybackSession>? _logger;
    private readonly IAudioStreamRegistry? _audioRegistry;

    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly object _ctsLock = new();
    private readonly object _rawFrameLock = new();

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

    /// <summary>
    /// Initializes a new <see cref="AsciiPlaybackSession"/> instance.
    /// </summary>
    /// <param name="resolver">Video source resolver for YouTube, direct URLs, and demos.</param>
    /// <param name="ffmpegStream">FFmpeg raw RGB24 frame streaming service.</param>
    /// <param name="converter">RGB24-to-ASCII frame converter.</param>
    /// <param name="logger">Optional session logger.</param>
    /// <param name="audioRegistry">Optional registry for exposing active video audio streams to the audio proxy endpoint.</param>
    public AsciiPlaybackSession(
        IVideoSourceResolver resolver,
        IFfmpegFrameStream ffmpegStream,
        IAsciiConverter converter,
        ILogger<AsciiPlaybackSession>? logger = null,
        IAudioStreamRegistry? audioRegistry = null)
    {
        _resolver = resolver;
        _ffmpegStream = ffmpegStream;
        _converter = converter;
        _logger = logger;
        _audioRegistry = audioRegistry;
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

        if (_telemetry.Status != PlaybackStatus.Streaming)
        {
            return;
        }

        CancelActiveOperation();

        await _lifecycleLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_telemetry.Status != PlaybackStatus.Streaming)
            {
                return;
            }

            await StopStreamLoopLockedAsync().ConfigureAwait(false);

            await SetTelemetryAndNotifyAsync(_telemetry with
            {
                Status = PlaybackStatus.Paused,
                ActualFps = 0,
                Elapsed = _savedElapsed,
                FramesRendered = Interlocked.Read(ref _framesRendered),
                FramesDropped = Interlocked.Read(ref _framesDropped)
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

            _savedElapsed = clamped;

            if (previousStatus is PlaybackStatus.Streaming or PlaybackStatus.Ended)
            {
                await StartStreamLoopLockedAsync(_currentVideo, clamped).ConfigureAwait(false);
            }
            else
            {
                await SetTelemetryAndNotifyAsync(_telemetry with
                {
                    Elapsed = clamped,
                    ActualFps = 0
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

        if (requiresPipelineRestart && _telemetry.Status == PlaybackStatus.Streaming)
        {
            CancelActiveOperation();

            await _lifecycleLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_currentVideo is not null && _telemetry.Status == PlaybackStatus.Streaming)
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

        CancellationTokenSource loopCts = CreateActiveCts(CancellationToken.None);

        await SetTelemetryAndNotifyAsync(new StreamTelemetry(
            Status: PlaybackStatus.Streaming,
            ActualFps: 0,
            TargetFps: opts.TargetFps,
            FramesRendered: Interlocked.Read(ref _framesRendered),
            FramesDropped: Interlocked.Read(ref _framesDropped),
            Columns: cols,
            Rows: rows,
            AverageConversionMs: _telemetry.AverageConversionMs,
            Elapsed: startOffset,
            CurrentVideo: video,
            ErrorMessage: null)).ConfigureAwait(false);

        _streamTask = Task.Run(
            () => RunStreamLoopAsync(video, cols, rows, opts.TargetFps, startOffset, loopCts.Token),
            CancellationToken.None);
    }

    private async Task RunStreamLoopAsync(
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
                using (rawFrame)
                {
                    AsciiRenderOptions currentOpts = _options;
                    long frameNumber = Interlocked.Increment(ref _frameSequence);

                    AsciiFrame asciiFrame = _converter.ConvertRgb24(
                        rawFrame.Span,
                        rawFrame.Columns,
                        rawFrame.Rows,
                        currentOpts,
                        frameNumber,
                        rawFrame.Timestamp);

                    _latestFrame = asciiFrame;
                    _savedElapsed = rawFrame.Timestamp;
                    CacheLastRawFrame(rawFrame);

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
                    if ((!emittedFirstFrame && renderedCount > 0) || Stopwatch.GetElapsedTime(lastTelemetryTs).TotalMilliseconds >= 250)
                    {
                        emittedFirstFrame = true;
                        lastTelemetryTs = nowTs;
                        double actualFps = CalculateWindowFps(frameWindow, nowTs);
                        double avgConvMs = conversionWindow.Count > 0 ? conversionSum / conversionWindow.Count : 0;

                        var snapshot = new StreamTelemetry(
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
                            ErrorMessage: null);

                        await SetTelemetryAndNotifyAsync(snapshot).ConfigureAwait(false);
                    }
                }
            }

            if (!cancellationToken.IsCancellationRequested)
            {
                double avgConvMs = conversionWindow.Count > 0 ? conversionSum / conversionWindow.Count : 0;
                await SetTelemetryAndNotifyAsync(new StreamTelemetry(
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
                    ErrorMessage: null)).ConfigureAwait(false);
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
                    ErrorMessage: ex.Message)).ConfigureAwait(false);
            }
        }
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

    private void CacheLastRawFrame(RawVideoFrame rawFrame)
    {
        lock (_rawFrameLock)
        {
            if (_lastRawRgb24 is null || _lastRawRgb24.Length != rawFrame.Length)
            {
                _lastRawRgb24 = new byte[rawFrame.Length];
            }

            rawFrame.Span.CopyTo(_lastRawRgb24);
            _lastRawColumns = rawFrame.Columns;
            _lastRawRows = rawFrame.Rows;
            _lastRawTimestamp = rawFrame.Timestamp;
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
}
