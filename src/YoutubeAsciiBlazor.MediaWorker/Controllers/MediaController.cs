using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using YoutubeAsciiBlazor.MediaWorker.Models;
using YoutubeAsciiBlazor.MediaWorker.Services;

namespace YoutubeAsciiBlazor.MediaWorker.Controllers;

/// <summary>
/// Response payload returned by <c>GET /status</c> reporting container media tool availability.
/// </summary>
/// <param name="FfmpegAvailable"><see langword="true"/> when <c>ffmpeg</c> is installed and responsive.</param>
/// <param name="YtDlpAvailable"><see langword="true"/> when <c>yt-dlp</c> is installed and responsive.</param>
public sealed record MediaWorkerStatusResponse(bool FfmpegAvailable, bool YtDlpAvailable);

/// <summary>
/// HTTP API controller exposing containerized FFmpeg frame streaming, live MP3 audio transcoding,
/// <c>yt-dlp</c> fallback metadata resolution, and tool status diagnostics.
/// </summary>
[ApiController]
public sealed class MediaController : ControllerBase
{
    private readonly IExecutableProbe _executableProbe;
    private readonly IFfmpegMediaService _ffmpegMediaService;
    private readonly IYtDlpResolverService _ytDlpResolverService;
    private readonly ILogger<MediaController>? _logger;

    /// <summary>
    /// Initializes a new <see cref="MediaController"/> with its required media worker services.
    /// </summary>
    /// <param name="executableProbe">Service used to probe <c>ffmpeg</c> and <c>yt-dlp</c> availability.</param>
    /// <param name="ffmpegMediaService">Service used to stream FFmpeg video frames and transcoded MP3 audio.</param>
    /// <param name="ytDlpResolverService">Service used to resolve YouTube metadata JSON via <c>yt-dlp</c>.</param>
    /// <param name="logger">Optional logger for streaming and resolution diagnostics.</param>
    public MediaController(
        IExecutableProbe executableProbe,
        IFfmpegMediaService ffmpegMediaService,
        IYtDlpResolverService ytDlpResolverService,
        ILogger<MediaController>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(executableProbe);
        ArgumentNullException.ThrowIfNull(ffmpegMediaService);
        ArgumentNullException.ThrowIfNull(ytDlpResolverService);

        _executableProbe = executableProbe;
        _ffmpegMediaService = ffmpegMediaService;
        _ytDlpResolverService = ytDlpResolverService;
        _logger = logger;
    }

    /// <summary>
    /// Reports whether <c>ffmpeg</c> and <c>yt-dlp</c> are available inside the media worker container.
    /// </summary>
    /// <param name="cancellationToken">Token used to cancel the status probe.</param>
    /// <returns><c>200 OK</c> containing <see cref="MediaWorkerStatusResponse"/>.</returns>
    [HttpGet("/status")]
    [ProducesResponseType(typeof(MediaWorkerStatusResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        bool ffmpegOk = await _executableProbe.IsAvailableAsync("ffmpeg", "-version", cancellationToken);
        bool ytDlpOk = await _executableProbe.IsAvailableAsync("yt-dlp", "--version", cancellationToken);
        return Ok(new MediaWorkerStatusResponse(ffmpegOk, ytDlpOk));
    }

    /// <summary>
    /// Streams scaled raw RGB24 video frames from FFmpeg as an unbuffered <c>application/octet-stream</c> response.
    /// </summary>
    /// <param name="request">Frame streaming request payload specifying source URL, grid size, FPS, and optional headers.</param>
    /// <param name="cancellationToken">Token triggered when the caller disconnects or cancels the request.</param>
    /// <returns>
    /// <c>400 Bad Request</c> when <see cref="FrameStreamRequest.StreamUrl"/> is blank,
    /// <c>500 Internal Server Error</c> when FFmpeg fails before streaming begins, or an empty result once streaming completes.
    /// </returns>
    [HttpPost("/frames")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> StreamFramesAsync(
        [FromBody] FrameStreamRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.StreamUrl))
        {
            return BadRequest("StreamUrl is required.");
        }

        HttpContext.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        Response.StatusCode = StatusCodes.Status200OK;
        Response.ContentType = "application/octet-stream";
        Response.Headers.CacheControl = "no-store";
        Response.Headers.XContentTypeOptions = "nosniff";

        try
        {
            await _ffmpegMediaService.StreamFramesAsync(request, Response.Body, cancellationToken);
            return new EmptyResult();
        }
        catch (OperationCanceledException)
        {
            // Normal when caller pauses, seeks, stops, or disconnects
            return new EmptyResult();
        }
        catch (IOException)
        {
            // Normal when caller closes the streaming HTTP connection
            return new EmptyResult();
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "FFmpeg video frames stream failed.");
            if (!Response.HasStarted)
            {
                return StatusCode(StatusCodes.Status500InternalServerError);
            }

            return new EmptyResult();
        }
    }

    /// <summary>
    /// Transcodes and streams live MP3 audio from FFmpeg as an unbuffered <c>audio/mpeg</c> response.
    /// </summary>
    /// <param name="request">Audio streaming request payload specifying the audio URL, seek offset, and optional headers.</param>
    /// <param name="cancellationToken">Token triggered when the caller disconnects or cancels the request.</param>
    /// <returns>
    /// <c>400 Bad Request</c> when <see cref="AudioStreamRequest.AudioStreamUrl"/> is blank,
    /// <c>500 Internal Server Error</c> when FFmpeg fails before streaming begins, or an empty result once streaming completes.
    /// </returns>
    [HttpPost("/audio")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> StreamAudioAsync(
        [FromBody] AudioStreamRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.AudioStreamUrl))
        {
            return BadRequest("AudioStreamUrl is required.");
        }

        HttpContext.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        Response.StatusCode = StatusCodes.Status200OK;
        Response.ContentType = "audio/mpeg";
        Response.Headers.CacheControl = "no-store";
        Response.Headers.XContentTypeOptions = "nosniff";

        try
        {
            await _ffmpegMediaService.StreamAudioAsync(request, Response.Body, cancellationToken);
            return new EmptyResult();
        }
        catch (OperationCanceledException)
        {
            // Normal when caller pauses, seeks, stops, or disconnects
            return new EmptyResult();
        }
        catch (IOException)
        {
            // Normal when caller closes the streaming HTTP connection
            return new EmptyResult();
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "FFmpeg audio mp3 stream failed.");
            if (!Response.HasStarted)
            {
                return StatusCode(StatusCodes.Status500InternalServerError);
            }

            return new EmptyResult();
        }
    }

    /// <summary>
    /// Resolves YouTube metadata JSON via the containerized <c>yt-dlp</c> fallback for a canonical 11-character video ID.
    /// </summary>
    /// <param name="request">Resolution request containing the 11-character YouTube video ID.</param>
    /// <param name="cancellationToken">Token used to cancel resolution.</param>
    /// <returns>
    /// <c>200 OK</c> with <c>application/json</c> metadata, <c>400 Bad Request</c> when the video ID is invalid,
    /// or <c>502 Bad Gateway</c> when <c>yt-dlp</c> resolution fails.
    /// </returns>
    [HttpPost("/resolve/ytdlp")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> ResolveYtDlpAsync(
        [FromBody] YtDlpResolveRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request is null || !YtDlpResolverService.IsValidVideoId(request.VideoId))
        {
            return BadRequest("A valid 11-character YouTube video ID is required.");
        }

        string videoId = request.VideoId.Trim();

        try
        {
            string? json = await _ytDlpResolverService.ResolveMetadataJsonAsync(videoId, cancellationToken);
            if (string.IsNullOrWhiteSpace(json))
            {
                return StatusCode(StatusCodes.Status502BadGateway);
            }

            return new ContentResult
            {
                Content = json,
                ContentType = "application/json",
                StatusCode = StatusCodes.Status200OK
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new EmptyResult();
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Containerized yt-dlp resolution failed for {VideoId}.", videoId);
            return StatusCode(StatusCodes.Status502BadGateway);
        }
    }
}
