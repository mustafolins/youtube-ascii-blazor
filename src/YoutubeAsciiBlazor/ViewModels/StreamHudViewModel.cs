using System.Globalization;
using YoutubeAsciiBlazor.Models;

namespace YoutubeAsciiBlazor.ViewModels;

/// <summary>
/// View model for the stream telemetry HUD strip encapsulating formatted metrics,
/// video metadata presentation, and interactive VOD timeline drag-seek state.
/// </summary>
/// <remarks>
/// Initializes a new instance of <see cref="StreamHudViewModel"/>.
/// </remarks>
/// <param name="seekAsync">Command delegate invoked when the user commits a seek position.</param>
public sealed class StreamHudViewModel(Func<TimeSpan, Task> seekAsync) : ViewModelBase
{
    private readonly Func<TimeSpan, Task> _seekAsync = seekAsync ?? throw new ArgumentNullException(nameof(seekAsync));

    private StreamTelemetry _telemetry = StreamTelemetry.Initial();
    private bool _isDragging;
    private double _dragSeconds;

    /// <summary>Gets the latest playback telemetry snapshot.</summary>
    public StreamTelemetry Telemetry => _telemetry;

    /// <summary>Gets a value indicating whether the user is currently dragging the timeline slider.</summary>
    public bool IsDragging => _isDragging;

    /// <summary>Gets the provisional timeline position in seconds while dragging.</summary>
    public double DragSeconds => _dragSeconds;

    /// <summary>Gets the active video metadata, if any.</summary>
    public VideoInfo? CurrentVideo => _telemetry.CurrentVideo;

    /// <summary>Gets a value indicating whether an active video metadata record is present.</summary>
    public bool HasVideo => _telemetry.CurrentVideo is not null;

    /// <summary>Gets the display title for the active video or a fallback standby label.</summary>
    public string VideoTitle => _telemetry.CurrentVideo?.Title ?? "No active stream";

    /// <summary>Gets the video author or channel name, if present.</summary>
    public string? VideoAuthor => _telemetry.CurrentVideo?.Author;

    /// <summary>Gets a value indicating whether the active video has a non-empty author name.</summary>
    public bool HasAuthor => !string.IsNullOrWhiteSpace(_telemetry.CurrentVideo?.Author);

    /// <summary>Gets the resolver identifier badge text for the active video.</summary>
    public string? ResolverUsed => _telemetry.CurrentVideo?.ResolverUsed;

    /// <summary>Gets the formatted actual FPS value.</summary>
    public string ActualFpsText => _telemetry.ActualFps.ToString("0.0", CultureInfo.InvariantCulture);

    /// <summary>Gets the configured target FPS value.</summary>
    public int TargetFps => _telemetry.TargetFps;

    /// <summary>Gets the CSS status class (<c>good</c>, <c>warn</c>, or empty) for the FPS indicator.</summary>
    public string FpsColorClass
    {
        get
        {
            if (_telemetry.Status != PlaybackStatus.Streaming || _telemetry.TargetFps <= 0)
            {
                return string.Empty;
            }

            double ratio = _telemetry.ActualFps / _telemetry.TargetFps;
            return ratio >= 0.8 ? "good" : "warn";
        }
    }

    /// <summary>Gets the formatted ASCII grid dimension text (e.g. <c>120×32</c> or <c>—</c>).</summary>
    public string GridDimensionsText => _telemetry.Columns > 0 && _telemetry.Rows > 0
        ? $"{_telemetry.Columns}×{_telemetry.Rows}"
        : "—";

    /// <summary>Gets the formatted rolling average RGB-to-ASCII conversion latency text.</summary>
    public string AverageConversionMsText =>
        $"{_telemetry.AverageConversionMs.ToString("0.0", CultureInfo.InvariantCulture)} ms";

    /// <summary>Gets the formatted count of rendered frames.</summary>
    public string FramesRenderedText => _telemetry.FramesRendered.ToString("N0");

    /// <summary>Gets the formatted count of dropped frames.</summary>
    public string FramesDroppedText => _telemetry.FramesDropped.ToString("N0");

    /// <summary>Gets a value indicating whether the read-ahead buffer metric should be shown in the HUD.</summary>
    public bool ShowBufferMetric =>
        _telemetry.TargetBufferSeconds > 0 ||
        _telemetry.BufferedSeconds > 0 ||
        _telemetry.BufferedFrames > 0 ||
        _telemetry.Status == PlaybackStatus.Buffering;

    /// <summary>Gets the formatted buffered duration ahead of playback (e.g. <c>12.5s</c> or <c>—</c>).</summary>
    public string BufferedSecondsText => ShowBufferMetric
        ? $"{Math.Max(0, _telemetry.BufferedSeconds).ToString("0.0", CultureInfo.InvariantCulture)}s"
        : "—";

    /// <summary>Gets the formatted target buffer depth suffix (e.g. <c>/ 15s</c>), or empty when unconfigured.</summary>
    public string BufferTargetText => _telemetry.TargetBufferSeconds > 0
        ? $"/ {_telemetry.TargetBufferSeconds.ToString("0.#", CultureInfo.InvariantCulture)}s"
        : string.Empty;

    /// <summary>Gets the CSS status class (<c>good</c>, <c>warn</c>, or empty) for the buffer depth indicator.</summary>
    public string BufferColorClass
    {
        get
        {
            if (!ShowBufferMetric)
            {
                return string.Empty;
            }

            if (_telemetry.Status == PlaybackStatus.Buffering)
            {
                return "warn";
            }

            if (_telemetry.TargetBufferSeconds > 0)
            {
                double ratio = _telemetry.BufferedSeconds / _telemetry.TargetBufferSeconds;
                return ratio >= 0.4 ? "good" : "warn";
            }

            return _telemetry.BufferedSeconds >= 2.0 ? "good" : string.Empty;
        }
    }

    /// <summary>Gets the percentage (0–100) of VOD duration buffered through and ahead of the playhead.</summary>
    public double BufferedTimelinePercent
    {
        get
        {
            if (!IsSeekable || _telemetry.BufferedSeconds <= 0)
            {
                return 0;
            }

            double bufferedEndSeconds = Math.Max(0, _telemetry.Elapsed.TotalSeconds) + _telemetry.BufferedSeconds;
            return Math.Clamp((bufferedEndSeconds / DurationSeconds) * 100.0, 0, 100);
        }
    }

    /// <summary>Gets the invariant-formatted percentage string for the timeline buffer overlay width.</summary>
    public string BufferedTimelinePercentAttribute =>
        BufferedTimelinePercent.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>Gets the formatted video-minus-audio sync drift text (e.g. <c>+12 ms</c>, <c>-8 ms</c>, or <c>—</c>).</summary>
    public string AudioDriftText
    {
        get
        {
            if (_telemetry.CurrentVideo?.HasAudio != true && Math.Abs(_telemetry.AudioSyncDriftMs) < 0.05)
            {
                return "—";
            }

            int roundedMs = (int)Math.Round(_telemetry.AudioSyncDriftMs);
            return roundedMs > 0
                ? $"+{roundedMs.ToString(CultureInfo.InvariantCulture)} ms"
                : $"{roundedMs.ToString(CultureInfo.InvariantCulture)} ms";
        }
    }

    /// <summary>Gets a value indicating whether the active source has a known finite duration and supports seeking.</summary>
    public bool IsSeekable => _telemetry.CurrentVideo?.Duration is { TotalSeconds: > 0 };

    /// <summary>Gets the total duration of the active VOD source in seconds, or <c>0</c> for live/demo streams.</summary>
    public double DurationSeconds => _telemetry.CurrentVideo?.Duration?.TotalSeconds ?? 0;

    /// <summary>Gets the invariant-formatted <c>max</c> attribute string for the timeline range input.</summary>
    public string DurationSecondsAttribute => DurationSeconds.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>Gets the current timeline slider position in seconds, respecting active drag state.</summary>
    public double CurrentSeekSeconds
    {
        get
        {
            if (_isDragging)
            {
                return _dragSeconds;
            }

            return _telemetry.CurrentVideo?.Duration is { TotalSeconds: > 0 } duration
                ? Math.Clamp(_telemetry.Elapsed.TotalSeconds, 0, duration.TotalSeconds)
                : Math.Max(0, _telemetry.Elapsed.TotalSeconds);
        }
    }

    /// <summary>Gets the invariant-formatted <c>value</c> attribute string for the timeline range input.</summary>
    public string CurrentSeekSecondsAttribute => CurrentSeekSeconds.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>Gets the formatted elapsed (or dragged preview) timestamp string.</summary>
    public string ElapsedText => FormatTime(_isDragging ? TimeSpan.FromSeconds(_dragSeconds) : _telemetry.Elapsed);

    /// <summary>Gets the formatted total duration timestamp string for seekable VOD streams.</summary>
    public string DurationText => _telemetry.CurrentVideo?.Duration is { TotalSeconds: > 0 } duration
        ? FormatTime(duration)
        : string.Empty;

    /// <summary>Gets a value indicating whether the animated live bar fill should be displayed.</summary>
    public bool ShowLiveBarFill => _telemetry.Status == PlaybackStatus.Streaming;

    /// <summary>Gets the live/demo indicator badge text shown when no finite duration is available.</summary>
    public string LiveTagText => _telemetry.CurrentVideo?.IsSyntheticDemo == true ? "DEMO LOOP" : "LIVE";

    /// <summary>
    /// Marks the start of a timeline slider drag interaction, capturing the current elapsed time.
    /// </summary>
    public void BeginDrag()
    {
        _isDragging = true;
        _dragSeconds = Math.Max(0, _telemetry.Elapsed.TotalSeconds);
        OnPropertyChanged(string.Empty);
    }

    /// <summary>
    /// Updates the provisional seek preview position during a slider drag.
    /// </summary>
    /// <param name="seconds">Preview position in seconds.</param>
    public void UpdateDrag(double seconds)
    {
        _isDragging = true;
        _dragSeconds = Math.Max(0, seconds);
        OnPropertyChanged(string.Empty);
    }

    /// <summary>
    /// Parses a raw slider input value and updates the provisional seek preview position.
    /// </summary>
    /// <param name="rawValue">Invariant numeric string from the range input event.</param>
    public void UpdateDragFromInput(string? rawValue)
    {
        _isDragging = true;
        if (double.TryParse(rawValue, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds))
        {
            _dragSeconds = Math.Max(0, seconds);
        }

        OnPropertyChanged(string.Empty);
    }

    /// <summary>
    /// Ends the drag interaction and commits a seek to the specified position in seconds.
    /// </summary>
    /// <param name="seconds">Target seek position in seconds.</param>
    public Task CommitSeekAsync(double seconds)
    {
        _isDragging = false;
        OnPropertyChanged(string.Empty);
        double clamped = Math.Max(0, seconds);
        return _seekAsync(TimeSpan.FromSeconds(clamped));
    }

    /// <summary>
    /// Ends the drag interaction and commits a seek parsed from a raw range input change event value.
    /// </summary>
    /// <param name="rawValue">Invariant numeric string from the range change event.</param>
    public Task CommitSeekFromInputAsync(string? rawValue)
    {
        _isDragging = false;
        OnPropertyChanged(string.Empty);

        if (double.TryParse(rawValue, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds))
        {
            double clamped = Math.Max(0, seconds);
            return _seekAsync(TimeSpan.FromSeconds(clamped));
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Synchronizes the HUD view model with a new telemetry snapshot.
    /// </summary>
    /// <param name="telemetry">Latest playback telemetry snapshot.</param>
    public void UpdateTelemetry(StreamTelemetry telemetry)
    {
        ArgumentNullException.ThrowIfNull(telemetry);
        _telemetry = telemetry;
        OnPropertyChanged(string.Empty);
    }

    /// <summary>
    /// Formats a <see cref="TimeSpan"/> as <c>mm:ss</c> or <c>h:mm:ss</c> for timeline display.
    /// </summary>
    /// <param name="time">Duration or elapsed timestamp to format.</param>
    /// <returns>Formatted timestamp string.</returns>
    public static string FormatTime(TimeSpan time)
    {
        if (time < TimeSpan.Zero)
        {
            time = TimeSpan.Zero;
        }

        return time.TotalHours >= 1
            ? time.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture)
            : time.ToString(@"mm\:ss", CultureInfo.InvariantCulture);
    }
}
