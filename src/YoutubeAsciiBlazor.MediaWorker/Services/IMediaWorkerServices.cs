using YoutubeAsciiBlazor.MediaWorker.Models;

namespace YoutubeAsciiBlazor.MediaWorker.Services;

/// <summary>
/// Probes container-installed CLI executables to verify runtime availability.
/// </summary>
public interface IExecutableProbe
{
    /// <summary>
    /// Executes the specified binary with a version flag and determines whether it exits cleanly within the probe timeout.
    /// </summary>
    /// <param name="executable">Executable name or path to probe (for example, <c>ffmpeg</c> or <c>yt-dlp</c>).</param>
    /// <param name="versionArgument">Command-line flag passed to the executable (for example, <c>-version</c> or <c>--version</c>).</param>
    /// <param name="cancellationToken">Token used to cancel the probe.</param>
    /// <returns><see langword="true"/> when the process exits with code <c>0</c>; otherwise <see langword="false"/>.</returns>
    Task<bool> IsAvailableAsync(
        string executable,
        string versionArgument,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Executes containerized FFmpeg pipelines to stream scaled raw RGB24 video frames and live transcoded MP3 audio.
/// </summary>
public interface IFfmpegMediaService
{
    /// <summary>
    /// Spawns FFmpeg to decode and scale video frames into raw RGB24 bytes written directly to <paramref name="destination"/>.
    /// </summary>
    /// <param name="request">Frame streaming request parameters including source URL, grid dimensions, FPS, and headers.</param>
    /// <param name="destination">Output stream receiving raw RGB24 frame bytes (typically <c>HttpResponse.Body</c>).</param>
    /// <param name="cancellationToken">Token that terminates the FFmpeg process tree when the caller disconnects or cancels.</param>
    Task StreamFramesAsync(
        FrameStreamRequest request,
        Stream destination,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Spawns FFmpeg to transcode a source audio stream into live MP3 bytes written directly to <paramref name="destination"/>.
    /// </summary>
    /// <param name="request">Audio streaming request parameters including source URL, seek offset, and optional HTTP headers.</param>
    /// <param name="destination">Output stream receiving MP3 audio bytes (typically <c>HttpResponse.Body</c>).</param>
    /// <param name="cancellationToken">Token that terminates the FFmpeg process tree when the caller disconnects or cancels.</param>
    Task StreamAudioAsync(
        AudioStreamRequest request,
        Stream destination,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Resolves YouTube video metadata and playable stream URLs via the containerized <c>yt-dlp</c> executable.
/// </summary>
public interface IYtDlpResolverService
{
    /// <summary>
    /// Invokes <c>yt-dlp</c> to fetch the single-video JSON metadata payload for a canonical 11-character YouTube video ID.
    /// </summary>
    /// <param name="videoId">Canonical 11-character YouTube video ID.</param>
    /// <param name="cancellationToken">Token used to cancel resolution.</param>
    /// <returns>
    /// The raw JSON document printed by <c>yt-dlp</c>, or <see langword="null"/> if resolution fails or times out.
    /// </returns>
    Task<string?> ResolveMetadataJsonAsync(
        string videoId,
        CancellationToken cancellationToken = default);
}
