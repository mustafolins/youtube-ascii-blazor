namespace YoutubeAsciiBlazor.Models;

/// <summary>
/// Predefined character ramps ordered from darkest to brightest luminance.
/// </summary>
public enum CharacterSetPreset
{
    /// <summary>Balanced 10-character classic ASCII ramp (<c> .:-=+*#%@</c>).</summary>
    Standard,

    /// <summary>High-precision 70-character ramp for finer tonal gradients.</summary>
    Detailed,

    /// <summary>Unicode shade blocks (<c> ░▒▓█</c>) for dense retro visuals.</summary>
    Blocks,

    /// <summary>Minimalist binary-inspired ramp (<c> .:01</c>).</summary>
    Matrix,

    /// <summary>Compact 5-character high-contrast ramp (<c> .+*#</c>).</summary>
    Minimal
}

/// <summary>
/// Visual color themes available for the ASCII viewport.
/// </summary>
public enum ColorTheme
{
    /// <summary>Classic green monochrome CRT phosphor style.</summary>
    PhosphorGreen,

    /// <summary>Warm amber monochrome CRT phosphor style.</summary>
    AmberCrt,

    /// <summary>Crisp white monochrome text on a dark viewport.</summary>
    ClassicWhite,

    /// <summary>Dark charcoal ink on a warm cream paper backdrop with auto-inverted luminance.</summary>
    LightPaper,

    /// <summary>Full 24-bit per-glyph RGB color rendered on an HTML5 canvas.</summary>
    TrueColorRgb
}

/// <summary>
/// Controls how the viewport background behind ASCII glyphs is rendered.
/// </summary>
public enum BackgroundMode
{
    /// <summary>Bilinear-smoothed low-resolution video or phosphor glow behind the ASCII glyphs.</summary>
    Backlight,

    /// <summary>Crisp pixel-exact per-cell colored background blocks (ANSI/BBS style).</summary>
    CellTint,

    /// <summary>Temporally smoothed scene-average color backdrop behind uncluttered text.</summary>
    Ambient,

    /// <summary>Classic dark terminal backdrop with no dynamic background fill.</summary>
    Terminal
}

/// <summary>
/// Represents the lifecycle state of an active ASCII playback session.
/// </summary>
public enum PlaybackStatus
{
    /// <summary>No video is currently loaded or playing.</summary>
    Idle,

    /// <summary>Resolving media metadata and stream URLs from the requested source.</summary>
    Resolving,

    /// <summary>Pre-rolling or replenishing buffered frames ahead of live playback.</summary>
    Buffering,

    /// <summary>Actively decoding frames and streaming ASCII output.</summary>
    Streaming,

    /// <summary>Playback is paused with FFmpeg stopped and the last frame retained.</summary>
    Paused,

    /// <summary>The video stream reached its end cleanly.</summary>
    Ended,

    /// <summary>Source resolution or frame decoding failed with an error.</summary>
    Error
}

/// <summary>
/// Immutable rendering and playback configuration for ASCII conversion and browser display.
/// </summary>
public sealed record AsciiRenderOptions
{
    /// <summary>Target character grid width in columns (clamped to 40–200).</summary>
    public int Columns { get; init; } = 120;

    /// <summary>Target video decoding frame rate in frames per second (clamped to 5–30).</summary>
    public int TargetFps { get; init; } = 20;

    /// <summary>Character ramp preset used to map pixel luminance to glyphs.</summary>
    public CharacterSetPreset CharacterSet { get; init; } = CharacterSetPreset.Standard;

    /// <summary>Active visual color theme.</summary>
    public ColorTheme Theme { get; init; } = ColorTheme.PhosphorGreen;

    /// <summary>Viewport background rendering mode behind the ASCII glyphs.</summary>
    public BackgroundMode BackgroundMode { get; init; } = BackgroundMode.Backlight;

    /// <summary>Intensity percentage (0–100) for <see cref="BackgroundMode.Backlight"/>, <see cref="BackgroundMode.CellTint"/>, or <see cref="BackgroundMode.Ambient"/>.</summary>
    public int BacklightStrength { get; init; } = 45;

    /// <summary>Whether to invert pixel luminance before mapping to the character ramp.</summary>
    public bool Invert { get; init; }

    /// <summary>Linear contrast multiplier centered around 50% luminance (clamped to 0.5–2.5).</summary>
    public double Contrast { get; init; } = 1.0;

    /// <summary>Height-to-width compensation factor for monospace character cells (clamped to 0.30–0.75).</summary>
    public double CharAspectRatio { get; init; } = 0.48;

    /// <summary>Whether to display the optional CRT scanline overlay.</summary>
    public bool EnableScanlines { get; init; }

    /// <summary>Gets a value indicating whether full 24-bit per-glyph RGB rendering is enabled.</summary>
    public bool TrueColor => Theme == ColorTheme.TrueColorRgb;

    /// <summary>
    /// Returns a copy of these options with all numeric parameters clamped to their supported bounds.
    /// </summary>
    /// <returns>A normalized <see cref="AsciiRenderOptions"/> instance.</returns>
    public AsciiRenderOptions Normalized() => this with
    {
        Columns = Math.Clamp(Columns, 40, 200),
        TargetFps = Math.Clamp(TargetFps, 5, 30),
        BacklightStrength = Math.Clamp(BacklightStrength, 0, 100),
        Contrast = Math.Clamp(Contrast, 0.5, 2.5),
        CharAspectRatio = Math.Clamp(CharAspectRatio, 0.30, 0.75)
    };
}

/// <summary>
/// Resolved metadata and media stream endpoints for a playable video source.
/// </summary>
/// <param name="SourceInput">Original user input (YouTube URL, video ID, direct URL, or <c>demo://</c> URI).</param>
/// <param name="Title">Human-readable video title.</param>
/// <param name="Author">Channel, uploader, or source author name.</param>
/// <param name="Duration">Total media duration, or <see langword="null"/> for live/infinite sources.</param>
/// <param name="SourceWidth">Native video width in pixels.</param>
/// <param name="SourceHeight">Native video height in pixels.</param>
/// <param name="StreamUrl">Playable video stream URL, or FFmpeg <c>lavfi</c> filter graph when <paramref name="IsSyntheticDemo"/> is <see langword="true"/>.</param>
/// <param name="IsSyntheticDemo"><see langword="true"/> when generated procedurally via FFmpeg <c>lavfi</c> rather than a network video stream.</param>
/// <param name="ResolverUsed">Identifier of the resolver that produced this entry (e.g. <c>YoutubeExplode</c>, <c>yt-dlp</c>, <c>DirectUrl</c>, or <c>DemoLavfi</c>).</param>
/// <param name="HttpHeaders">Optional HTTP request headers required by FFmpeg when fetching the stream.</param>
/// <param name="AudioStreamUrl">Optional audio stream URL for synchronized browser playback.</param>
/// <param name="AudioContentType">Optional MIME content type of the resolved audio stream.</param>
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
    /// <summary>Gets a value indicating whether this video includes a playable audio stream.</summary>
    public bool HasAudio => !string.IsNullOrWhiteSpace(AudioStreamUrl);
}

/// <summary>
/// A single converted ASCII video frame ready for browser rendering.
/// </summary>
/// <param name="FrameNumber">Monotonically increasing frame sequence number within the session.</param>
/// <param name="Columns">Character grid width in columns.</param>
/// <param name="Rows">Character grid height in rows.</param>
/// <param name="Text">Newline-delimited ASCII lines with no trailing newline.</param>
/// <param name="RgbBytes">Packed RGB24 bytes (<c>Columns * Rows * 3</c>) when <see cref="AsciiRenderOptions.TrueColor"/> is enabled; otherwise <see langword="null"/>.</param>
/// <param name="Timestamp">Media playback timestamp of this frame.</param>
/// <param name="ConversionMs">Elapsed server-side RGB24-to-ASCII conversion time in milliseconds.</param>
public sealed record AsciiFrame(
    long FrameNumber,
    int Columns,
    int Rows,
    string Text,
    byte[]? RgbBytes,
    TimeSpan Timestamp,
    double ConversionMs
);

/// <summary>
/// Live playback metrics and status snapshot surfaced to the HUD.
/// </summary>
/// <param name="Status">Current playback lifecycle state.</param>
/// <param name="ActualFps">Measured output frame rate over a 1-second sliding window.</param>
/// <param name="TargetFps">Configured target frame rate.</param>
/// <param name="FramesRendered">Total frames dispatched to the client in the current stream.</param>
/// <param name="FramesDropped">Total frames dropped due to client render backpressure.</param>
/// <param name="Columns">Active character grid width in columns.</param>
/// <param name="Rows">Active character grid height in rows.</param>
/// <param name="AverageConversionMs">Rolling average frame conversion duration in milliseconds.</param>
/// <param name="Elapsed">Current playback position.</param>
/// <param name="CurrentVideo">Currently resolved video metadata, if any.</param>
/// <param name="ErrorMessage">Diagnostic error message when <paramref name="Status"/> is <see cref="PlaybackStatus.Error"/>.</param>
/// <param name="BufferedSeconds">Estimated seconds of video currently buffered ahead of playback.</param>
/// <param name="TargetBufferSeconds">Configured read-ahead buffer depth in seconds.</param>
/// <param name="BufferedFrames">Count of frames currently queued ahead of playback.</param>
/// <param name="AudioSyncDriftMs">Measured video-minus-audio synchronization drift in milliseconds.</param>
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
    string? ErrorMessage,
    double BufferedSeconds = 0,
    double TargetBufferSeconds = 0,
    int BufferedFrames = 0,
    double AudioSyncDriftMs = 0
)
{
    /// <summary>
    /// Creates an initial idle <see cref="StreamTelemetry"/> snapshot.
    /// </summary>
    /// <param name="targetFps">Initial target FPS to display.</param>
    /// <returns>An idle telemetry snapshot.</returns>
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

/// <summary>
/// Describes a built-in procedural FFmpeg <c>lavfi</c> demo source.
/// </summary>
/// <param name="Id">Short unique preset identifier.</param>
/// <param name="Name">Display label shown on the preset button.</param>
/// <param name="Description">Tooltip description explaining the visual pattern.</param>
/// <param name="Uri">Internal <c>demo://</c> URI passed to the video source resolver.</param>
public sealed record DemoPreset(
    string Id,
    string Name,
    string Description,
    string Uri
);
