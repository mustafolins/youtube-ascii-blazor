namespace YoutubeAsciiBlazor.Models;

public enum CharacterSetPreset
{
    Standard,
    Detailed,
    Blocks,
    Matrix,
    Minimal
}

public enum ColorTheme
{
    PhosphorGreen,
    AmberCrt,
    ClassicWhite,
    LightPaper,
    TrueColorRgb
}

public enum BackgroundMode
{
    Backlight,
    CellTint,
    Ambient,
    Terminal
}

public enum PlaybackStatus
{
    Idle,
    Resolving,
    Streaming,
    Paused,
    Ended,
    Error
}

public sealed record AsciiRenderOptions
{
    public int Columns { get; init; } = 120;
    public int TargetFps { get; init; } = 20;
    public CharacterSetPreset CharacterSet { get; init; } = CharacterSetPreset.Standard;
    public ColorTheme Theme { get; init; } = ColorTheme.PhosphorGreen;
    public BackgroundMode BackgroundMode { get; init; } = BackgroundMode.Backlight;
    public int BacklightStrength { get; init; } = 45;
    public bool Invert { get; init; }
    public double Contrast { get; init; } = 1.0;
    public double CharAspectRatio { get; init; } = 0.48;
    public bool EnableScanlines { get; init; }

    public bool TrueColor => Theme == ColorTheme.TrueColorRgb;

    public AsciiRenderOptions Normalized() => this with
    {
        Columns = Math.Clamp(Columns, 40, 200),
        TargetFps = Math.Clamp(TargetFps, 5, 30),
        BacklightStrength = Math.Clamp(BacklightStrength, 0, 100),
        Contrast = Math.Clamp(Contrast, 0.5, 2.5),
        CharAspectRatio = Math.Clamp(CharAspectRatio, 0.30, 0.75)
    };
}

public sealed record VideoInfo(
    string SourceInput,
    string Title,
    string Author,
    TimeSpan? Duration,
    int SourceWidth,
    int SourceHeight,
    string StreamUrl,
    bool IsSyntheticDemo,
    string ResolverUsed,
    IReadOnlyDictionary<string, string>? HttpHeaders = null,
    string? AudioStreamUrl = null,
    string? AudioContentType = null
)
{
    public bool HasAudio => !string.IsNullOrWhiteSpace(AudioStreamUrl);
}

public sealed record AsciiFrame(
    long FrameNumber,
    int Columns,
    int Rows,
    string Text,
    byte[]? RgbBytes,
    TimeSpan Timestamp,
    double ConversionMs
);

public sealed record StreamTelemetry(
    PlaybackStatus Status,
    double ActualFps,
    int TargetFps,
    long FramesRendered,
    long FramesDropped,
    int Columns,
    int Rows,
    double AverageConversionMs,
    TimeSpan Elapsed,
    VideoInfo? CurrentVideo,
    string? ErrorMessage
)
{
    public static StreamTelemetry Initial(int targetFps = 20) => new(
        Status: PlaybackStatus.Idle,
        ActualFps: 0,
        TargetFps: targetFps,
        FramesRendered: 0,
        FramesDropped: 0,
        Columns: 0,
        Rows: 0,
        AverageConversionMs: 0,
        Elapsed: TimeSpan.Zero,
        CurrentVideo: null,
        ErrorMessage: null
    );
}

public sealed record DemoPreset(
    string Id,
    string Name,
    string Description,
    string Uri
);
