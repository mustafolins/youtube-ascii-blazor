using Microsoft.AspNetCore.Components;
using YoutubeAsciiBlazor.Models;

namespace YoutubeAsciiBlazor.Components.Studio;

/// <summary>
/// Centerpiece monitor component hosting the monochrome <c>&lt;pre&gt;</c> + underlay stage,
/// the True Color RGB <c>&lt;canvas&gt;</c>, live status badge, scanline overlay, and standby/error states.
/// </summary>
public partial class AsciiViewport
{
    private const string SplashArt = """
     ___   _____  _____ _____ _____    _____ _____ _   _______ _____ _____
    / _ \ /  ___|/  __ \_   _|_   _|  /  ___|_   _| | | |  _  \_   _|  _  |
   / /_\ \\ `--. | /  \/ | |   | |    \ `--.  | | | | | | | | | | | | | | |
   |  _  | `--. \| |     | |   | |     `--. \ | | | | | | | | | | | | | | |
   | | | |/\__/ /| \__/\_| |_ _| |_   /\__/ / | | | |_| | |/ / _| |_\ \_/ /
   \_| |_/\____/  \____/\___/ \___/   \____/  \_/  \___/|___/  \___/ \___/
""";

    private ElementReference _viewportContainer;
    private ElementReference _viewportScreen;
    private ElementReference _preElement;
    private ElementReference _underlayCanvasElement;
    private ElementReference _canvasElement;

    /// <summary>Gets the outer monitor container element used for fullscreen toggling.</summary>
    public ElementReference ViewportContainer => _viewportContainer;

    /// <summary>Gets the inner screen container element used for layout measurement and ambient tinting.</summary>
    public ElementReference ViewportScreen => _viewportScreen;

    /// <summary>Gets the monochrome <c>&lt;pre&gt;</c> output element.</summary>
    public ElementReference PreElement => _preElement;

    /// <summary>Gets the underlay <c>&lt;canvas&gt;</c> rendered behind monochrome ASCII text for Backlight and Cell Tint modes.</summary>
    public ElementReference UnderlayCanvasElement => _underlayCanvasElement;

    /// <summary>Gets the HiDPI <c>&lt;canvas&gt;</c> used for True Color RGB rendering.</summary>
    public ElementReference CanvasElement => _canvasElement;

    /// <summary>Gets or sets the live playback telemetry snapshot.</summary>
    [Parameter] public StreamTelemetry Telemetry { get; set; } = StreamTelemetry.Initial();

    /// <summary>Gets or sets the active rendering options controlling theme and overlays.</summary>
    [Parameter] public AsciiRenderOptions Options { get; set; } = new();

    /// <summary>Gets or sets a value indicating whether at least one frame has been rendered for the current stream.</summary>
    [Parameter] public bool HasFrame { get; set; }

    /// <summary>Callback invoked when the user clicks the Retry button on an error banner.</summary>
    [Parameter] public EventCallback OnRetry { get; set; }

    private string GetThemeClass() => Options.Theme switch
    {
        ColorTheme.PhosphorGreen => "theme-phosphor",
        ColorTheme.AmberCrt => "theme-amber",
        ColorTheme.ClassicWhite => "theme-white",
        ColorTheme.LightPaper => "theme-paper",
        ColorTheme.TrueColorRgb => "theme-rgb",
        _ => "theme-phosphor"
    };

    private string GetBadgeClass() => Telemetry.Status switch
    {
        PlaybackStatus.Streaming => "live",
        PlaybackStatus.Paused => "paused",
        PlaybackStatus.Resolving => "resolving",
        PlaybackStatus.Error => "error",
        PlaybackStatus.Ended => "ended",
        _ => "idle"
    };

    private string GetBadgeText() => Telemetry.Status switch
    {
        PlaybackStatus.Streaming => $"LIVE {Telemetry.ActualFps:0.0} FPS",
        PlaybackStatus.Paused => "PAUSED",
        PlaybackStatus.Resolving => "RESOLVING",
        PlaybackStatus.Error => "ERROR",
        PlaybackStatus.Ended => "ENDED",
        _ => "STANDBY"
    };
}
