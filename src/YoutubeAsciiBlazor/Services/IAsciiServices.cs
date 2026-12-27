using YoutubeAsciiBlazor.Models;

namespace YoutubeAsciiBlazor.Services;

/// <summary>
/// Wraps a pooled RGB24 raw video frame decoded by FFmpeg and returns the underlying buffer upon disposal.
/// </summary>
public sealed class RawVideoFrame : IDisposable
{
    private Action<byte[]>? _returnAction;
    private byte[]? _buffer;

    /// <summary>
    /// Initializes a new <see cref="RawVideoFrame"/> wrapping a raw RGB24 buffer.
    /// </summary>
    /// <param name="buffer">Backing byte buffer containing packed RGB24 pixels.</param>
    /// <param name="length">Number of valid bytes in <paramref name="buffer"/>.</param>
    /// <param name="columns">Frame width in pixels (matching target ASCII columns).</param>
    /// <param name="rows">Frame height in pixels (matching target ASCII rows).</param>
    /// <param name="timestamp">Playback timestamp associated with this frame.</param>
    /// <param name="returnAction">Optional callback invoked on <see cref="Dispose"/> to return <paramref name="buffer"/> to a pool.</param>
    public RawVideoFrame(byte[] buffer, int length, int columns, int rows, TimeSpan timestamp, Action<byte[]>? returnAction = null)
    {
        _buffer = buffer;
        Length = length;
        Columns = columns;
        Rows = rows;
        Timestamp = timestamp;
        _returnAction = returnAction;
    }

    /// <summary>Gets the number of valid RGB24 bytes in this frame.</summary>
    public int Length { get; }

    /// <summary>Gets the frame width in character columns.</summary>
    public int Columns { get; }

    /// <summary>Gets the frame height in character rows.</summary>
    public int Rows { get; }

    /// <summary>Gets the media timestamp of this frame.</summary>
    public TimeSpan Timestamp { get; }

    /// <summary>Gets a read-only span over the raw RGB24 pixel bytes, or empty if disposed.</summary>
    public ReadOnlySpan<byte> Span => _buffer is not null
        ? _buffer.AsSpan(0, Length)
        : ReadOnlySpan<byte>.Empty;

    /// <summary>
    /// Releases the underlying buffer back to its pool if a return callback was provided.
    /// </summary>
    public void Dispose()
    {
        var buffer = Interlocked.Exchange(ref _buffer, null);
        var returnAction = Interlocked.Exchange(ref _returnAction, null);
        if (buffer is not null)
        {
            returnAction?.Invoke(buffer);
        }
    }
}

/// <summary>
/// Converts raw RGB24 video frames into ASCII character grids and optional color payloads.
/// </summary>
public interface IAsciiConverter
{
    /// <summary>
    /// Gets the dark-to-bright character ramp string for the specified preset.
    /// </summary>
    /// <param name="preset">Character set preset.</param>
    /// <returns>The ordered character ramp string.</returns>
    string GetCharacterRamp(CharacterSetPreset preset);

    /// <summary>
    /// Calculates the aspect-ratio-corrected ASCII grid dimensions for a source video.
    /// </summary>
    /// <param name="targetColumns">Desired width in character columns.</param>
    /// <param name="sourceWidth">Source video width in pixels.</param>
    /// <param name="sourceHeight">Source video height in pixels.</param>
    /// <param name="charAspectRatio">Monospace character cell aspect ratio compensation factor.</param>
    /// <returns>Clamped <c>(Columns, Rows)</c> grid dimensions.</returns>
    (int Columns, int Rows) CalculateGridSize(
        int targetColumns,
        int sourceWidth,
        int sourceHeight,
        double charAspectRatio = 0.48);

    /// <summary>
    /// Converts a packed RGB24 pixel buffer into an <see cref="AsciiFrame"/>.
    /// </summary>
    /// <param name="rgb24">Raw RGB24 bytes with at least <c>columns * rows * 3</c> bytes.</param>
    /// <param name="columns">Grid width in columns.</param>
    /// <param name="rows">Grid height in rows.</param>
    /// <param name="options">Active rendering options controlling ramp, contrast, inversion, and color mode.</param>
    /// <param name="frameNumber">Sequence number for the converted frame.</param>
    /// <param name="timestamp">Media timestamp for the converted frame.</param>
    /// <returns>The converted <see cref="AsciiFrame"/>.</returns>
    AsciiFrame ConvertRgb24(
        ReadOnlySpan<byte> rgb24,
        int columns,
        int rows,
        AsciiRenderOptions options,
        long frameNumber,
        TimeSpan timestamp);
}

/// <summary>
/// Resolves user-supplied YouTube URLs, video IDs, direct HTTP streams, and built-in demo URIs into playable <see cref="VideoInfo"/> metadata.
/// </summary>
public interface IVideoSourceResolver
{
    /// <summary>Gets the catalog of built-in offline procedural FFmpeg demo presets.</summary>
    IReadOnlyList<DemoPreset> DemoPresets { get; }

    /// <summary>
    /// Attempts to extract a canonical 11-character YouTube video ID from a URL or raw ID string.
    /// </summary>
    /// <param name="input">User-supplied YouTube URL or video ID.</param>
    /// <returns>The 11-character video ID if valid; otherwise <see langword="null"/>.</returns>
    string? TryExtractYouTubeVideoId(string input);

    /// <summary>
    /// Resolves a video source input into playable stream URLs and metadata.
    /// </summary>
    /// <param name="input">YouTube URL/ID, direct HTTP(S) video URL, or <c>demo://</c> preset URI.</param>
    /// <param name="cancellationToken">Token used to cancel resolution.</param>
    /// <returns>Resolved <see cref="VideoInfo"/> containing video and optional audio stream endpoints.</returns>
    Task<VideoInfo> ResolveAsync(string input, CancellationToken cancellationToken = default);
}

/// <summary>
/// Decodes video sources into real-time paced raw RGB24 frames using FFmpeg.
/// </summary>
public interface IFfmpegFrameStream
{
    /// <summary>
    /// Checks whether the <c>ffmpeg</c> executable is available and responds cleanly.
    /// </summary>
    /// <param name="cancellationToken">Token used to cancel the availability probe.</param>
    /// <returns><see langword="true"/> if FFmpeg is runnable; otherwise <see langword="false"/>.</returns>
    Task<bool> IsFfmpegAvailableAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Streams raw RGB24 frames scaled to the target ASCII grid dimensions at the requested frame rate.
    /// </summary>
    /// <param name="video">Resolved video source to decode.</param>
    /// <param name="columns">Target frame width in pixels (ASCII columns).</param>
    /// <param name="rows">Target frame height in pixels (ASCII rows).</param>
    /// <param name="targetFps">Target output frame rate.</param>
    /// <param name="startOffset">Seek offset into the video stream (ignored for synthetic demos).</param>
    /// <param name="cancellationToken">Token that stops decoding and terminates FFmpeg cleanly.</param>
    /// <returns>An asynchronous sequence of pooled <see cref="RawVideoFrame"/> instances.</returns>
    IAsyncEnumerable<RawVideoFrame> StreamFramesAsync(
        VideoInfo video,
        int columns,
        int rows,
        int targetFps,
        TimeSpan startOffset,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Transcodes a resolved video's audio stream into live MP3 bytes written directly to an output stream.
/// </summary>
public interface IAudioTranscoder
{
    /// <summary>
    /// Streams transcoded MP3 audio bytes for <paramref name="video"/> starting at <paramref name="startOffset"/> into <paramref name="output"/>.
    /// </summary>
    /// <param name="video">Resolved video metadata containing a valid <see cref="VideoInfo.AudioStreamUrl"/>.</param>
    /// <param name="startOffset">Seek offset into the audio stream.</param>
    /// <param name="output">Destination stream (typically <c>HttpResponse.Body</c>).</param>
    /// <param name="cancellationToken">Token used to cancel streaming and terminate transcoding immediately.</param>
    Task StreamMp3Async(
        VideoInfo video,
        TimeSpan startOffset,
        Stream output,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Thread-safe registry mapping per-session audio tokens to active <see cref="VideoInfo"/> records for the server audio proxy endpoint.
/// </summary>
public interface IAudioStreamRegistry
{
    /// <summary>
    /// Associates an active session audio token with its resolved video metadata.
    /// </summary>
    /// <param name="token">Unique per-session audio token.</param>
    /// <param name="video">Resolved video metadata containing the audio stream URL.</param>
    void Register(string token, VideoInfo video);

    /// <summary>
    /// Removes a session audio token from the registry so it can no longer be streamed.
    /// </summary>
    /// <param name="token">Session audio token to revoke.</param>
    void Unregister(string token);

    /// <summary>
    /// Looks up the active <see cref="VideoInfo"/> associated with a session audio token.
    /// </summary>
    /// <param name="token">Session audio token from the audio endpoint request.</param>
    /// <param name="video">When this method returns <see langword="true"/>, contains the registered <see cref="VideoInfo"/>.</param>
    /// <returns><see langword="true"/> if the token is currently registered; otherwise <see langword="false"/>.</returns>
    bool TryGet(string token, out VideoInfo? video);
}

/// <summary>
/// Per-circuit playback controller that coordinates source resolution, FFmpeg frame decoding, ASCII conversion, telemetry, and audio token lifecycle.
/// </summary>
public interface IAsciiPlaybackSession : IAsyncDisposable
{
    /// <summary>Gets the unique token identifying this session on the <c>/api/audio/{token}</c> endpoint.</summary>
    string AudioToken { get; }

    /// <summary>Gets the currently active rendering options.</summary>
    AsciiRenderOptions Options { get; }

    /// <summary>Gets the most recent telemetry snapshot.</summary>
    StreamTelemetry Telemetry { get; }

    /// <summary>Gets the most recently converted ASCII frame, if any.</summary>
    AsciiFrame? LatestFrame { get; }

    /// <summary>Raised when a newly converted ASCII frame is ready to render in the browser.</summary>
    event Func<AsciiFrame, Task>? OnFrameAsync;

    /// <summary>Raised periodically and on status transitions with updated playback telemetry.</summary>
    event Func<StreamTelemetry, Task>? OnTelemetryChangedAsync;

    /// <summary>
    /// Resolves and starts streaming the specified video source.
    /// </summary>
    /// <param name="sourceInput">YouTube URL/ID, direct video URL, or <c>demo://</c> preset.</param>
    /// <param name="options">Optional rendering options to apply before starting.</param>
    /// <param name="startOffset">Optional starting timestamp offset.</param>
    /// <param name="cancellationToken">Token used to cancel startup.</param>
    Task StartAsync(
        string sourceInput,
        AsciiRenderOptions? options = null,
        TimeSpan? startOffset = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Pauses playback and stops FFmpeg while preserving the current timestamp and latest frame.
    /// </summary>
    Task PauseAsync();

    /// <summary>
    /// Resumes a paused stream from its saved playback timestamp.
    /// </summary>
    Task ResumeAsync();

    /// <summary>
    /// Stops playback, revokes the session audio token, and resets telemetry to <see cref="PlaybackStatus.Idle"/>.
    /// </summary>
    Task StopAsync();

    /// <summary>
    /// Seeks the active or paused stream to the requested position.
    /// </summary>
    /// <param name="position">Target playback timestamp.</param>
    Task SeekAsync(TimeSpan position);

    /// <summary>
    /// Applies updated rendering options, hot-swapping visual settings immediately or restarting FFmpeg when dimensions or FPS change.
    /// </summary>
    /// <param name="newOptions">Updated rendering options.</param>
    Task UpdateOptionsAsync(AsciiRenderOptions newOptions);

    /// <summary>
    /// Reports the browser audio element's live playback position so the frame pacer can stay synchronized with audio.
    /// </summary>
    /// <param name="playbackPositionSeconds">Current audio media position in seconds (including start offset).</param>
    /// <param name="isPlaying"><see langword="true"/> when browser audio is actively playing and not stalled.</param>
    void ReportAudioClock(double playbackPositionSeconds, bool isPlaying) { }
}
