using System.Buffers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using YoutubeAsciiBlazor.Models;

namespace YoutubeAsciiBlazor.Services;

/// <summary>
/// Shared constants for communicating with the Aspire-orchestrated <c>mediaworker</c> container service.
/// </summary>
public static class MediaWorkerDefaults
{
    /// <summary>Named <see cref="HttpClient"/> key configured for streaming calls to the <c>mediaworker</c> service.</summary>
    public const string HttpClientName = "mediaworker";
}

/// <summary>
/// Streams raw RGB24 video frames from the containerized Aspire <c>mediaworker</c> sidecar over HTTP
/// so the host machine does not require a local <c>ffmpeg</c> installation.
/// </summary>
public sealed class RemoteMediaFrameStream : IFfmpegFrameStream
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<RemoteMediaFrameStream>? _logger;

    /// <summary>
    /// Initializes a new <see cref="RemoteMediaFrameStream"/> backed by the named <c>mediaworker</c> HTTP client.
    /// </summary>
    /// <param name="httpClientFactory">HTTP client factory configured with Aspire service discovery.</param>
    /// <param name="logger">Optional logger for remote frame streaming diagnostics.</param>
    public RemoteMediaFrameStream(
        IHttpClientFactory httpClientFactory,
        ILogger<RemoteMediaFrameStream>? logger = null)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<bool> IsFfmpegAvailableAsync(CancellationToken cancellationToken = default)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));

        try
        {
            HttpClient client = _httpClientFactory.CreateClient(MediaWorkerDefaults.HttpClientName);
            using HttpResponseMessage response = await client.GetAsync("/health", timeoutCts.Token).ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Containerized mediaworker health probe failed.");
            return false;
        }
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<RawVideoFrame> StreamFramesAsync(
        VideoInfo video,
        int columns,
        int rows,
        int targetFps,
        TimeSpan startOffset,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(video);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(columns);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rows);

        int safeFps = Math.Clamp(targetFps, 1, 60);
        int frameByteCount = columns * rows * 3;
        TimeSpan safeOffset = startOffset > TimeSpan.Zero ? startOffset : TimeSpan.Zero;

        var payload = new
        {
            StreamUrl = video.StreamUrl,
            IsSyntheticDemo = video.IsSyntheticDemo,
            Columns = columns,
            Rows = rows,
            TargetFps = safeFps,
            StartOffsetSeconds = safeOffset.TotalSeconds,
            HttpHeaders = video.HttpHeaders is { Count: > 0 }
                ? new Dictionary<string, string>(video.HttpHeaders, StringComparer.OrdinalIgnoreCase)
                : null,
            RealTimePacing = video.IsSyntheticDemo || video.Duration is null
        };

        HttpClient client = _httpClientFactory.CreateClient(MediaWorkerDefaults.HttpClientName);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/frames")
        {
            Content = JsonContent.Create(payload)
        };

        using HttpResponseMessage response = await client.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            string errorBody = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            throw new InvalidOperationException(
                $"Media worker rejected frame stream ({(int)response.StatusCode}): {errorBody}");
        }

        await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);

        long frameIndex = 0;
        double frameDurationSeconds = 1.0 / safeFps;

        while (!cancellationToken.IsCancellationRequested)
        {
            byte[] buffer = ArrayPool<byte>.Shared.Rent(frameByteCount);
            bool ownershipTransferred = false;

            try
            {
                await stream.ReadExactlyAsync(buffer.AsMemory(0, frameByteCount), cancellationToken).ConfigureAwait(false);
            }
            catch (EndOfStreamException)
            {
                ArrayPool<byte>.Shared.Return(buffer);
                break;
            }
            catch
            {
                ArrayPool<byte>.Shared.Return(buffer);
                throw;
            }

            try
            {
                TimeSpan timestamp = safeOffset + TimeSpan.FromSeconds(frameIndex * frameDurationSeconds);
                frameIndex++;

                var frame = new RawVideoFrame(
                    buffer,
                    frameByteCount,
                    columns,
                    rows,
                    timestamp,
                    static rented => ArrayPool<byte>.Shared.Return(rented));

                ownershipTransferred = true;
                yield return frame;
            }
            finally
            {
                if (!ownershipTransferred)
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
            }
        }
    }
}

/// <summary>
/// Streams transcoded MP3 audio bytes from the containerized Aspire <c>mediaworker</c> sidecar over HTTP.
/// </summary>
public sealed class RemoteAudioTranscoder : IAudioTranscoder
{
    private readonly IHttpClientFactory _httpClientFactory;

    /// <summary>
    /// Initializes a new <see cref="RemoteAudioTranscoder"/> backed by the named <c>mediaworker</c> HTTP client.
    /// </summary>
    /// <param name="httpClientFactory">HTTP client factory configured with Aspire service discovery.</param>
    public RemoteAudioTranscoder(IHttpClientFactory httpClientFactory)
    {
        _httpClientFactory = httpClientFactory;
    }

    /// <inheritdoc />
    public async Task StreamMp3Async(
        VideoInfo video,
        TimeSpan startOffset,
        Stream output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(video);
        ArgumentNullException.ThrowIfNull(output);

        if (!video.HasAudio || string.IsNullOrWhiteSpace(video.AudioStreamUrl))
        {
            throw new InvalidOperationException("Video does not have a playable audio stream.");
        }

        var payload = new
        {
            AudioStreamUrl = video.AudioStreamUrl,
            StartOffsetSeconds = startOffset > TimeSpan.FromMilliseconds(50) ? startOffset.TotalSeconds : 0,
            HttpHeaders = video.HttpHeaders is { Count: > 0 }
                ? new Dictionary<string, string>(video.HttpHeaders, StringComparer.OrdinalIgnoreCase)
                : null
        };

        HttpClient client = _httpClientFactory.CreateClient(MediaWorkerDefaults.HttpClientName);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/audio")
        {
            Content = JsonContent.Create(payload)
        };

        using HttpResponseMessage response = await client.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken).ConfigureAwait(false);

        response.EnsureSuccessStatusCode();

        await using Stream source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await source.CopyToAsync(output, 16384, cancellationToken).ConfigureAwait(false);
        await output.FlushAsync(cancellationToken).ConfigureAwait(false);
    }
}
