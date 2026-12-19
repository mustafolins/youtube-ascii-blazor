using Microsoft.AspNetCore.Components;
using YoutubeAsciiBlazor.Models;

namespace YoutubeAsciiBlazor.Components.Studio;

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

    public ElementReference ViewportContainer => _viewportContainer;
    public ElementReference ViewportScreen => _viewportScreen;
    public ElementReference PreElement => _preElement;
    public ElementReference UnderlayCanvasElement => _underlayCanvasElement;
    public ElementReference CanvasElement => _canvasElement;

    [Parameter] public StreamTelemetry Telemetry { get; set; } = StreamTelemetry.Initial();
    [Parameter] public AsciiRenderOptions Options { get; set; } = new();
    [Parameter] public bool HasFrame { get; set; }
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
