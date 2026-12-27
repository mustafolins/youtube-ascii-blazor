using System.Globalization;
using YoutubeAsciiBlazor.Models;

namespace YoutubeAsciiBlazor.ViewModels;

/// <summary>
/// View model for the centerpiece ASCII monitor viewport exposing theme classes, status badge presentation,
/// overlay visibility flags, and retry command dispatch.
/// </summary>
/// <remarks>
/// Initializes a new instance of <see cref="ViewportViewModel"/>.
/// </remarks>
/// <param name="retryAsync">Optional command delegate invoked when the user clicks Retry on an error banner.</param>
public sealed class ViewportViewModel(Func<Task>? retryAsync = null) : ViewModelBase
{
    /// <summary>
    /// ASCII banner art displayed when the viewport is in standby mode.
    /// </summary>
    public const string DefaultSplashArt = """
     ___   _____  _____ _____ _____    _____ _____ _   _______ _____ _____
    / _ \ /  ___|/  __ \_   _|_   _|  /  ___|_   _| | | |  _  \_   _|  _  |
   / /_\ \\ `--. | /  \/ | |   | |    \ `--.  | | | | | | | | | | | | | | |
   |  _  | `--. \| |     | |   | |     `--. \ | | | | | | | | | | | | | | |
   | | | |/\__/ /| \__/\_| |_ _| |_   /\__/ / | | | |_| | |/ / _| |_\ \_/ /
   \_| |_/\____/  \____/\___/ \___/   \____/  \_/  \___/|___/  \___/ \___/
""";

    private readonly Func<Task>? _retryAsync = retryAsync;

    private StreamTelemetry _telemetry = StreamTelemetry.Initial();
    private AsciiRenderOptions _options = new();
    private SearchState _searchState = SearchState.Idle;
    private bool _hasFrame;

    /// <summary>Gets the ASCII art banner shown in the standby overlay.</summary>
    public string SplashArt => DefaultSplashArt;

    /// <summary>Gets the latest playback telemetry snapshot.</summary>
    public StreamTelemetry Telemetry => _telemetry;

    /// <summary>Gets the active ASCII rendering options.</summary>
    public AsciiRenderOptions Options => _options;

    /// <summary>Gets the latest YouTube search state snapshot.</summary>
    public SearchState SearchState => _searchState;

    /// <summary>Gets a value indicating whether a YouTube search request is currently running.</summary>
    public bool IsSearching => _searchState.IsSearching;

    /// <summary>Gets a value indicating whether at least one ASCII frame has been rendered for the current stream.</summary>
    public bool HasFrame => _hasFrame;

    /// <summary>Gets a value indicating whether a retry handler is configured.</summary>
    public bool CanRetry => _retryAsync is not null;

    /// <summary>Gets a value indicating whether True Color RGB canvas rendering is active.</summary>
    public bool IsTrueColor => _options.TrueColor;

    /// <summary>Gets a value indicating whether the CRT scanline overlay should be rendered.</summary>
    public bool ShowScanlines => _options.EnableScanlines;

    /// <summary>Gets a value indicating whether the standby splash overlay should be shown.</summary>
    public bool ShowSplashOverlay =>
        _telemetry.Status == PlaybackStatus.Idle &&
        !_hasFrame &&
        !_searchState.IsSearching &&
        !_searchState.HasError;

    /// <summary>Gets a value indicating whether the searching/resolving/buffering spinner overlay should be shown.</summary>
    public bool ShowResolvingOverlay =>
        (_telemetry.Status is PlaybackStatus.Resolving or PlaybackStatus.Buffering || _searchState.IsSearching) &&
        !_hasFrame;

    /// <summary>Gets a value indicating whether the viewport is specifically showing the YouTube search spinner overlay.</summary>
    public bool ShowSearchingOverlay => _searchState.IsSearching && !_hasFrame;

    /// <summary>Gets a value indicating whether the viewport is currently in the stream pre-roll buffering state.</summary>
    public bool IsBuffering => !_searchState.IsSearching && _telemetry.Status == PlaybackStatus.Buffering;

    /// <summary>Gets a value indicating whether the error banner overlay should be shown.</summary>
    public bool ShowErrorOverlay => _telemetry.Status == PlaybackStatus.Error || _searchState.HasError;

    /// <summary>Gets the heading displayed in the searching/resolving/buffering overlay.</summary>
    public string ResolvingOverlayTitle => _searchState.IsSearching
        ? "SEARCHING YOUTUBE"
        : _telemetry.Status == PlaybackStatus.Buffering
            ? "BUFFERING STREAM"
            : "RESOLVING VIDEO STREAM";

    /// <summary>Gets the subtitle displayed in the searching/resolving/buffering overlay.</summary>
    public string ResolvingOverlaySubtitle => _searchState.IsSearching
        ? (!string.IsNullOrWhiteSpace(_searchState.ActiveQuery)
            ? $"Finding playable videos for \"{_searchState.ActiveQuery}\"..."
            : "Finding playable YouTube videos...")
        : _telemetry.Status == PlaybackStatus.Buffering
            ? FormatBufferingSubtitle(_telemetry)
            : "Negotiating media source and warming up FFmpeg raw RGB24 pipeline...";

    /// <summary>Gets the CSS class corresponding to the active viewport color theme.</summary>
    public string ThemeCssClass => _options.Theme switch
    {
        ColorTheme.PhosphorGreen => "theme-phosphor",
        ColorTheme.AmberCrt => "theme-amber",
        ColorTheme.ClassicWhite => "theme-white",
        ColorTheme.LightPaper => "theme-paper",
        ColorTheme.TrueColorRgb => "theme-rgb",
        _ => "theme-phosphor"
    };

    /// <summary>Gets the CSS modifier class for the live status badge.</summary>
    public string BadgeCssClass =>
        _searchState.IsSearching
            ? "resolving"
            : _searchState.HasError
                ? "error"
                : _telemetry.Status switch
                {
                    PlaybackStatus.Streaming => "live",
                    PlaybackStatus.Buffering => "buffering",
                    PlaybackStatus.Paused => "paused",
                    PlaybackStatus.Resolving => "resolving",
                    PlaybackStatus.Error => "error",
                    PlaybackStatus.Ended => "ended",
                    _ => "idle"
                };

    /// <summary>Gets the formatted status label displayed inside the viewport badge.</summary>
    public string BadgeText =>
        _searchState.IsSearching
            ? "SEARCHING"
            : _searchState.HasError
                ? "ERROR"
                : _telemetry.Status switch
                {
                    PlaybackStatus.Streaming => $"LIVE {_telemetry.ActualFps.ToString("0.0", CultureInfo.InvariantCulture)} FPS",
                    PlaybackStatus.Buffering => "BUFFERING",
                    PlaybackStatus.Paused => "PAUSED",
                    PlaybackStatus.Resolving => "RESOLVING",
                    PlaybackStatus.Error => "ERROR",
                    PlaybackStatus.Ended => "ENDED",
                    _ => "STANDBY"
                };

    /// <summary>Gets the user-facing error message displayed in the error overlay.</summary>
    public string ErrorMessage =>
        _searchState.HasError && !string.IsNullOrWhiteSpace(_searchState.ErrorMessage)
            ? _searchState.ErrorMessage
            : string.IsNullOrWhiteSpace(_telemetry.ErrorMessage)
                ? "Unable to stream the requested video source."
                : _telemetry.ErrorMessage;

    /// <summary>
    /// Retries the failed video stream if a retry command is configured.
    /// </summary>
    public Task RetryAsync() => _retryAsync?.Invoke() ?? Task.CompletedTask;

    /// <summary>
    /// Updates the viewport state and notifies observers of property changes.
    /// </summary>
    /// <param name="telemetry">Latest playback telemetry snapshot.</param>
    /// <param name="options">Active rendering options.</param>
    /// <param name="hasFrame">Whether at least one frame has been rendered.</param>
    /// <param name="searchState">Optional YouTube search state snapshot.</param>
    public void UpdateState(
        StreamTelemetry telemetry,
        AsciiRenderOptions options,
        bool hasFrame,
        SearchState? searchState = null)
    {
        ArgumentNullException.ThrowIfNull(telemetry);
        ArgumentNullException.ThrowIfNull(options);

        _telemetry = telemetry;
        _options = options;
        _hasFrame = hasFrame;
        _searchState = searchState ?? SearchState.Idle;
        OnPropertyChanged(string.Empty);
    }

    internal void SetHasFrameSilent(bool hasFrame)
    {
        _hasFrame = hasFrame;
    }

    private static string FormatBufferingSubtitle(StreamTelemetry telemetry)
    {
        if (telemetry.TargetBufferSeconds > 0)
        {
            string buffered = Math.Max(0, telemetry.BufferedSeconds).ToString("0.0", CultureInfo.InvariantCulture);
            string target = telemetry.TargetBufferSeconds.ToString("0.#", CultureInfo.InvariantCulture);
            return $"Pre-rolling frames into Redis buffer ({buffered}s / {target}s)...";
        }

        if (telemetry.BufferedFrames > 0)
        {
            return $"Pre-rolling frames into Redis buffer ({telemetry.BufferedFrames} frames)...";
        }

        return "Pre-rolling frames into Redis buffer...";
    }
}
