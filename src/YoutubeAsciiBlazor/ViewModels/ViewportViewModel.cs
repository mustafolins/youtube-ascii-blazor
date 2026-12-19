using System.Globalization;
using YoutubeAsciiBlazor.Models;

namespace YoutubeAsciiBlazor.ViewModels;

/// <summary>
/// View model for the centerpiece ASCII monitor viewport exposing theme classes, status badge presentation,
/// overlay visibility flags, and retry command dispatch.
/// </summary>
public sealed class ViewportViewModel : ViewModelBase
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

    private readonly Func<Task>? _retryAsync;

    private StreamTelemetry _telemetry = StreamTelemetry.Initial();
    private AsciiRenderOptions _options = new();
    private bool _hasFrame;

    /// <summary>
    /// Initializes a new instance of <see cref="ViewportViewModel"/>.
    /// </summary>
    /// <param name="retryAsync">Optional command delegate invoked when the user clicks Retry on an error banner.</param>
    public ViewportViewModel(Func<Task>? retryAsync = null)
    {
        _retryAsync = retryAsync;
    }

    /// <summary>Gets the ASCII art banner shown in the standby overlay.</summary>
    public string SplashArt => DefaultSplashArt;

    /// <summary>Gets the latest playback telemetry snapshot.</summary>
    public StreamTelemetry Telemetry => _telemetry;

    /// <summary>Gets the active ASCII rendering options.</summary>
    public AsciiRenderOptions Options => _options;

    /// <summary>Gets a value indicating whether at least one ASCII frame has been rendered for the current stream.</summary>
    public bool HasFrame => _hasFrame;

    /// <summary>Gets a value indicating whether a retry handler is configured.</summary>
    public bool CanRetry => _retryAsync is not null;

    /// <summary>Gets a value indicating whether True Color RGB canvas rendering is active.</summary>
    public bool IsTrueColor => _options.TrueColor;

    /// <summary>Gets a value indicating whether the CRT scanline overlay should be rendered.</summary>
    public bool ShowScanlines => _options.EnableScanlines;

    /// <summary>Gets a value indicating whether the standby splash overlay should be shown.</summary>
    public bool ShowSplashOverlay => _telemetry.Status == PlaybackStatus.Idle && !_hasFrame;

    /// <summary>Gets a value indicating whether the resolving spinner overlay should be shown.</summary>
    public bool ShowResolvingOverlay => _telemetry.Status == PlaybackStatus.Resolving && !_hasFrame;

    /// <summary>Gets a value indicating whether the error banner overlay should be shown.</summary>
    public bool ShowErrorOverlay => _telemetry.Status == PlaybackStatus.Error;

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
    public string BadgeCssClass => _telemetry.Status switch
    {
        PlaybackStatus.Streaming => "live",
        PlaybackStatus.Paused => "paused",
        PlaybackStatus.Resolving => "resolving",
        PlaybackStatus.Error => "error",
        PlaybackStatus.Ended => "ended",
        _ => "idle"
    };

    /// <summary>Gets the formatted status label displayed inside the viewport badge.</summary>
    public string BadgeText => _telemetry.Status switch
    {
        PlaybackStatus.Streaming => $"LIVE {_telemetry.ActualFps.ToString("0.0", CultureInfo.InvariantCulture)} FPS",
        PlaybackStatus.Paused => "PAUSED",
        PlaybackStatus.Resolving => "RESOLVING",
        PlaybackStatus.Error => "ERROR",
        PlaybackStatus.Ended => "ENDED",
        _ => "STANDBY"
    };

    /// <summary>Gets the user-facing error message displayed in the error overlay.</summary>
    public string ErrorMessage => string.IsNullOrWhiteSpace(_telemetry.ErrorMessage)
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
    public void UpdateState(StreamTelemetry telemetry, AsciiRenderOptions options, bool hasFrame)
    {
        ArgumentNullException.ThrowIfNull(telemetry);
        ArgumentNullException.ThrowIfNull(options);

        _telemetry = telemetry;
        _options = options;
        _hasFrame = hasFrame;
        OnPropertyChanged(string.Empty);
    }

    internal void SetHasFrameSilent(bool hasFrame)
    {
        _hasFrame = hasFrame;
    }
}
