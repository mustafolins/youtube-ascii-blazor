using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using YoutubeAsciiBlazor.Models;
using YoutubeExplode;
using YoutubeExplode.Videos.Streams;

namespace YoutubeAsciiBlazor.Services;

/// <summary>
/// Resolves YouTube URLs/IDs via <c>YoutubeExplode</c> (with optional <c>yt-dlp</c> CLI fallback),
/// direct HTTP(S) video URLs, and built-in procedural FFmpeg <c>lavfi</c> demo presets.
/// </summary>
public sealed partial class YouTubeVideoSourceResolver : IVideoSourceResolver
{
    private readonly ILogger<YouTubeVideoSourceResolver>? _logger;
    private readonly IHttpClientFactory? _httpClientFactory;
    private readonly YoutubeClient _youtubeClient;

    private static readonly IReadOnlyList<DemoPreset> BuiltInDemoPresets =
    [
        new DemoPreset(
            Id: "testsrc",
            Name: "SMPTE Motion Test",
            Description: "Animated SMPTE color bars with moving pattern and timecode",
            Uri: "demo://testsrc"),
        new DemoPreset(
            Id: "mandelbrot",
            Name: "Mandelbrot Zoom",
            Description: "Real-time procedural fractal zoom rendered via FFmpeg lavfi",
            Uri: "demo://mandelbrot"),
        new DemoPreset(
            Id: "life",
            Name: "Game of Life",
            Description: "Conway's cellular automaton evolving continuously",
            Uri: "demo://life"),
        new DemoPreset(
            Id: "waves",
            Name: "RGB Color Waves",
            Description: "Animated spiral RGB color gradients for True Color mode",
            Uri: "demo://waves")
    ];

    private static readonly Dictionary<string, (DemoPreset Preset, string LavfiFilter, int Width, int Height)> DemoCatalog =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["demo://testsrc"] = (
                BuiltInDemoPresets[0],
                "testsrc2=size=640x360:rate=30",
                640,
                360),
            ["demo://mandelbrot"] = (
                BuiltInDemoPresets[1],
                "mandelbrot=size=320x180:rate=30",
                320,
                180),
            ["demo://life"] = (
                BuiltInDemoPresets[2],
                "life=size=160x90:rate=30:mold=10:ratio=0.14:death_color=#081808:life_color=#33ff88",
                640,
                360),
            ["demo://waves"] = (
                BuiltInDemoPresets[3],
                "gradients=size=320x180:rate=30:speed=0.18:type=spiral:nb_colors=4",
                320,
                180)
        };

    /// <summary>
    /// Initializes a new <see cref="YouTubeVideoSourceResolver"/> instance.
    /// </summary>
    /// <param name="logger">Optional logger for resolution diagnostics and fallback warnings.</param>
    /// <param name="httpClientFactory">Optional HTTP client factory for delegating <c>yt-dlp</c> fallback to the Aspire <c>mediaworker</c> container.</param>
    public YouTubeVideoSourceResolver(
        ILogger<YouTubeVideoSourceResolver>? logger = null,
        IHttpClientFactory? httpClientFactory = null)
    {
        _logger = logger;
        _httpClientFactory = httpClientFactory;
        _youtubeClient = new YoutubeClient();
    }

    /// <inheritdoc />
    public IReadOnlyList<DemoPreset> DemoPresets => BuiltInDemoPresets;

    [GeneratedRegex("^[A-Za-z0-9_-]{11}$", RegexOptions.CultureInvariant)]
    private static partial Regex VideoIdRegex();

    /// <inheritdoc />
    public string? TryExtractYouTubeVideoId(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return null;
        }

        string trimmed = input.Trim();

        if (VideoIdRegex().IsMatch(trimmed))
        {
            return trimmed;
        }

        string candidate = trimmed;
        if (!candidate.Contains("://", StringComparison.Ordinal))
        {
            if (candidate.StartsWith("youtube.com/", StringComparison.OrdinalIgnoreCase) ||
                candidate.StartsWith("www.youtube.com/", StringComparison.OrdinalIgnoreCase) ||
                candidate.StartsWith("m.youtube.com/", StringComparison.OrdinalIgnoreCase) ||
                candidate.StartsWith("music.youtube.com/", StringComparison.OrdinalIgnoreCase) ||
                candidate.StartsWith("youtu.be/", StringComparison.OrdinalIgnoreCase))
            {
                candidate = "https://" + candidate;
            }
            else
            {
                return null;
            }
        }

        if (!Uri.TryCreate(candidate, UriKind.Absolute, out Uri? uri))
        {
            return null;
        }

        if (uri.Scheme is not ("http" or "https"))
        {
            return null;
        }

        string host = uri.Host.ToLowerInvariant();
        string[] segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);

        if (host is "youtu.be" or "www.youtu.be")
        {
            if (segments.Length >= 1 && VideoIdRegex().IsMatch(segments[0]))
            {
                return segments[0];
            }

            return null;
        }

        bool isYouTubeHost = host is
            "youtube.com" or
            "www.youtube.com" or
            "m.youtube.com" or
            "music.youtube.com" or
            "youtube-nocookie.com" or
            "www.youtube-nocookie.com";

        if (!isYouTubeHost)
        {
            return null;
        }

        if (segments.Length == 0 || segments[0].Equals("watch", StringComparison.OrdinalIgnoreCase))
        {
            string? vParam = TryGetQueryParam(uri.Query, "v");
            if (vParam is not null && VideoIdRegex().IsMatch(vParam))
            {
                return vParam;
            }
        }

        if (segments.Length >= 2 &&
            (segments[0].Equals("shorts", StringComparison.OrdinalIgnoreCase) ||
             segments[0].Equals("embed", StringComparison.OrdinalIgnoreCase) ||
             segments[0].Equals("live", StringComparison.OrdinalIgnoreCase) ||
             segments[0].Equals("v", StringComparison.OrdinalIgnoreCase) ||
             segments[0].Equals("e", StringComparison.OrdinalIgnoreCase)))
        {
            if (VideoIdRegex().IsMatch(segments[1]))
            {
                return segments[1];
            }
        }

        return null;
    }

    /// <inheritdoc />
    public async Task<VideoInfo> ResolveAsync(string input, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            throw new ArgumentException("Please enter a YouTube URL, video ID, direct video URL, or select a demo preset.", nameof(input));
        }

        string trimmed = input.Trim();

        if (trimmed.StartsWith("demo://", StringComparison.OrdinalIgnoreCase))
        {
            return ResolveDemoPreset(trimmed);
        }

        string? videoId = TryExtractYouTubeVideoId(trimmed);
        if (videoId is not null)
        {
            return await ResolveYouTubeAsync(trimmed, videoId, cancellationToken).ConfigureAwait(false);
        }

        if (Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? directUri) &&
            directUri.Scheme is "http" or "https")
        {
            string lastSegment = directUri.AbsolutePath
                .Split('/', StringSplitOptions.RemoveEmptyEntries)
                .LastOrDefault() ?? directUri.Host;
            string title = Uri.UnescapeDataString(lastSegment);
            if (string.IsNullOrWhiteSpace(title))
            {
                title = directUri.Host;
            }

            return new VideoInfo(
                SourceInput: trimmed,
                Title: title,
                Author: directUri.Host,
                Duration: null,
                SourceWidth: 1280,
                SourceHeight: 720,
                StreamUrl: trimmed,
                IsSyntheticDemo: false,
                ResolverUsed: "DirectUrl",
                AudioStreamUrl: trimmed);
        }

        throw new ArgumentException(
            $"Unsupported video source '{trimmed}'. Enter a YouTube URL/ID, a direct http(s) video URL, or a built-in demo:// preset.",
            nameof(input));
    }

    private static VideoInfo ResolveDemoPreset(string uri)
    {
        string normalized = uri.TrimEnd('/');
        if (!DemoCatalog.TryGetValue(normalized, out var entry))
        {
            string available = string.Join(", ", BuiltInDemoPresets.Select(p => p.Uri));
            throw new ArgumentException($"Unknown demo preset '{uri}'. Available presets: {available}.", nameof(uri));
        }

        return new VideoInfo(
            SourceInput: entry.Preset.Uri,
            Title: entry.Preset.Name,
            Author: "FFmpeg Synthetic Demo",
            Duration: null,
            SourceWidth: entry.Width,
            SourceHeight: entry.Height,
            StreamUrl: entry.LavfiFilter,
            IsSyntheticDemo: true,
            ResolverUsed: "DemoLavfi");
    }

    private async Task<VideoInfo> ResolveYouTubeAsync(
        string originalInput,
        string videoId,
        CancellationToken cancellationToken)
    {
        Exception? primaryError;
        try
        {
            var video = await _youtubeClient.Videos.GetAsync(videoId, cancellationToken).ConfigureAwait(false);
            var manifest = await _youtubeClient.Videos.Streams.GetManifestAsync(videoId, cancellationToken).ConfigureAwait(false);

            List<IVideoStreamInfo> allVideoStreams = manifest.GetVideoStreams().ToList();
            if (allVideoStreams.Count == 0)
            {
                throw new InvalidOperationException("No playable video streams were returned by YouTube.");
            }

            IVideoStreamInfo selected = allVideoStreams
                .Where(s => s.VideoResolution.Height is >= 144 and <= 480)
                .OrderBy(s => s.Bitrate.BitsPerSecond)
                .FirstOrDefault()
                ?? allVideoStreams
                    .OrderBy(s => s.Bitrate.BitsPerSecond)
                    .First();

            int width = selected.VideoResolution.Width > 0 ? selected.VideoResolution.Width : 640;
            int height = selected.VideoResolution.Height > 0 ? selected.VideoResolution.Height : 360;

            List<AudioOnlyStreamInfo> audioOnlyStreams = manifest.GetAudioOnlyStreams().ToList();
            IStreamInfo? selectedAudio = audioOnlyStreams
                .Where(s => s.Container == Container.Mp4)
                .OrderByDescending(s => s.Bitrate.BitsPerSecond)
                .FirstOrDefault()
                ?? audioOnlyStreams
                    .OrderByDescending(s => s.Bitrate.BitsPerSecond)
                    .FirstOrDefault()
                ?? (IStreamInfo?)manifest.GetMuxedStreams()
                    .OrderByDescending(s => s.Bitrate.BitsPerSecond)
                    .FirstOrDefault()
                ?? (selected is MuxedStreamInfo muxed ? muxed : null);

            string? audioStreamUrl = selectedAudio?.Url;
            string? audioContentType = selectedAudio is not null
                ? GetAudioContentType(selectedAudio.Container.Name)
                : null;

            return new VideoInfo(
                SourceInput: originalInput,
                Title: video.Title,
                Author: video.Author.ChannelTitle,
                Duration: video.Duration,
                SourceWidth: width,
                SourceHeight: height,
                StreamUrl: selected.Url,
                IsSyntheticDemo: false,
                ResolverUsed: "YoutubeExplode",
                AudioStreamUrl: audioStreamUrl,
                AudioContentType: audioContentType);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            primaryError = ex;
            _logger?.LogWarning(ex, "YoutubeExplode failed for video {VideoId}; attempting yt-dlp fallback.", videoId);
        }

        VideoInfo? fallback = await TryResolveWithYtDlpAsync(originalInput, videoId, cancellationToken).ConfigureAwait(false);
        if (fallback is not null)
        {
            return fallback;
        }

        throw new InvalidOperationException(
            $"Unable to resolve YouTube video '{videoId}': {primaryError.Message} (and yt-dlp fallback was unavailable or failed). Try another public YouTube video or launch a built-in Demo preset.",
            primaryError);
    }

    private async Task<VideoInfo?> TryResolveWithYtDlpAsync(
        string originalInput,
        string videoId,
        CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(20));

        string? stdout = null;
        if (_httpClientFactory is not null)
        {
            stdout = await TryFetchRemoteYtDlpJsonAsync(videoId, timeoutCts.Token).ConfigureAwait(false);
        }

        if (string.IsNullOrWhiteSpace(stdout))
        {
            stdout = await TryFetchLocalYtDlpJsonAsync(videoId, timeoutCts.Token).ConfigureAwait(false);
        }

        if (string.IsNullOrWhiteSpace(stdout))
        {
            return null;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(stdout);
            JsonElement root = doc.RootElement;

            string? streamUrl = root.TryGetProperty("url", out JsonElement urlProp) ? urlProp.GetString() : null;
            string? audioStreamUrl = null;
            string? audioContentType = null;
            JsonElement? videoFormatElement = null;
            JsonElement? audioFormatElement = null;

            if (root.TryGetProperty("requested_formats", out JsonElement reqFormats) &&
                reqFormats.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement fmt in reqFormats.EnumerateArray())
                {
                    string? fUrl = fmt.TryGetProperty("url", out JsonElement fUrlProp) ? fUrlProp.GetString() : null;
                    if (string.IsNullOrWhiteSpace(fUrl))
                    {
                        continue;
                    }

                    bool isVideoNone = IsCodecNone(fmt, "vcodec");
                    bool hasAudioCodec = HasAudioCodec(fmt);

                    if (!isVideoNone && videoFormatElement is null)
                    {
                        videoFormatElement = fmt;
                        if (string.IsNullOrWhiteSpace(streamUrl))
                        {
                            streamUrl = fUrl;
                        }
                    }

                    if (isVideoNone && hasAudioCodec && audioStreamUrl is null)
                    {
                        audioFormatElement = fmt;
                        audioStreamUrl = fUrl;
                    }
                    else if (hasAudioCodec && audioFormatElement is null)
                    {
                        audioFormatElement = fmt;
                    }
                }

                if (string.IsNullOrWhiteSpace(streamUrl))
                {
                    foreach (JsonElement fmt in reqFormats.EnumerateArray())
                    {
                        string? fUrl = fmt.TryGetProperty("url", out JsonElement fUrlProp) ? fUrlProp.GetString() : null;
                        if (!string.IsNullOrWhiteSpace(fUrl))
                        {
                            streamUrl = fUrl;
                            videoFormatElement ??= fmt;
                            break;
                        }
                    }
                }

                if (string.IsNullOrWhiteSpace(audioStreamUrl) && audioFormatElement is { } fallbackAudioFmt)
                {
                    audioStreamUrl = fallbackAudioFmt.TryGetProperty("url", out JsonElement afUrlProp)
                        ? afUrlProp.GetString()
                        : null;
                }

                if (audioFormatElement is { } selectedAudioFmt &&
                    selectedAudioFmt.TryGetProperty("ext", out JsonElement audioExtProp))
                {
                    audioContentType = GetAudioContentType(audioExtProp.GetString());
                }
            }
            else if (!string.IsNullOrWhiteSpace(streamUrl) && HasAudioCodec(root))
            {
                audioStreamUrl = streamUrl;
                if (root.TryGetProperty("ext", out JsonElement rootExtProp))
                {
                    audioContentType = GetAudioContentType(rootExtProp.GetString());
                }
            }

            if (string.IsNullOrWhiteSpace(streamUrl))
            {
                return null;
            }

            string title = root.TryGetProperty("title", out JsonElement titleProp) && !string.IsNullOrWhiteSpace(titleProp.GetString())
                ? titleProp.GetString()!
                : $"YouTube ({videoId})";

            string author = root.TryGetProperty("uploader", out JsonElement uploaderProp) && !string.IsNullOrWhiteSpace(uploaderProp.GetString())
                ? uploaderProp.GetString()!
                : root.TryGetProperty("channel", out JsonElement channelProp) && !string.IsNullOrWhiteSpace(channelProp.GetString())
                    ? channelProp.GetString()!
                    : "YouTube";

            TimeSpan? duration = null;
            if (root.TryGetProperty("duration", out JsonElement durProp) && durProp.ValueKind == JsonValueKind.Number && durProp.TryGetDouble(out double secs) && secs > 0)
            {
                duration = TimeSpan.FromSeconds(secs);
            }

            int width = TryReadPositiveInt(root, "width")
                ?? (videoFormatElement is { } vfW ? TryReadPositiveInt(vfW, "width") : null)
                ?? 640;
            int height = TryReadPositiveInt(root, "height")
                ?? (videoFormatElement is { } vfH ? TryReadPositiveInt(vfH, "height") : null)
                ?? 360;

            Dictionary<string, string>? headers = TryReadHttpHeaders(root)
                ?? (videoFormatElement is { } vfHdr ? TryReadHttpHeaders(vfHdr) : null)
                ?? (audioFormatElement is { } afHdr ? TryReadHttpHeaders(afHdr) : null);

            return new VideoInfo(
                SourceInput: originalInput,
                Title: title,
                Author: author,
                Duration: duration,
                SourceWidth: width,
                SourceHeight: height,
                StreamUrl: streamUrl,
                IsSyntheticDemo: false,
                ResolverUsed: "yt-dlp",
                HttpHeaders: headers,
                AudioStreamUrl: audioStreamUrl,
                AudioContentType: audioContentType);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "yt-dlp fallback unavailable or failed for video {VideoId}.", videoId);
            return null;
        }
    }

    private async Task<string?> TryFetchRemoteYtDlpJsonAsync(string videoId, CancellationToken cancellationToken)
    {
        try
        {
            HttpClient client = _httpClientFactory!.CreateClient(MediaWorkerDefaults.HttpClientName);
            using HttpResponseMessage response = await client
                .PostAsJsonAsync("/resolve/ytdlp", new { VideoId = videoId }, cancellationToken)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Remote mediaworker yt-dlp fallback failed for video {VideoId}.", videoId);
            return null;
        }
    }

    private async Task<string?> TryFetchLocalYtDlpJsonAsync(string videoId, CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo("yt-dlp")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        psi.ArgumentList.Add("--no-playlist");
        psi.ArgumentList.Add("--no-warnings");
        psi.ArgumentList.Add("-f");
        psi.ArgumentList.Add("bestvideo[height<=480][height>=144]+bestaudio[ext=m4a]/bestvideo[height<=480][height>=144]+bestaudio/best[height<=480]/worst");
        psi.ArgumentList.Add("-J");
        psi.ArgumentList.Add($"https://www.youtube.com/watch?v={videoId}");

        Process? process = null;
        try
        {
            process = Process.Start(psi);
            if (process is null)
            {
                return null;
            }

            Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            Task<string> stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);

            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

            string stdout = await stdoutTask.ConfigureAwait(false);
            string stderr = await stderrTask.ConfigureAwait(false);

            if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(stdout))
            {
                _logger?.LogWarning("Local yt-dlp fallback exited with code {ExitCode}: {Stderr}", process.ExitCode, stderr.Trim());
                return null;
            }

            return stdout;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Local yt-dlp fallback unavailable or failed for video {VideoId}.", videoId);
            return null;
        }
        finally
        {
            if (process is not null)
            {
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                    }
                }
                catch
                {
                    // Ignore process kill race
                }

                process.Dispose();
            }
        }
    }

    private static string? TryGetQueryParam(string query, string key)
    {
        if (string.IsNullOrEmpty(query))
        {
            return null;
        }

        ReadOnlySpan<char> span = query.AsSpan();
        if (span[0] == '?')
        {
            span = span[1..];
        }

        while (!span.IsEmpty)
        {
            int ampIdx = span.IndexOf('&');
            ReadOnlySpan<char> pair = ampIdx >= 0 ? span[..ampIdx] : span;
            span = ampIdx >= 0 ? span[(ampIdx + 1)..] : ReadOnlySpan<char>.Empty;

            int eqIdx = pair.IndexOf('=');
            if (eqIdx <= 0)
            {
                continue;
            }

            ReadOnlySpan<char> name = pair[..eqIdx];
            if (name.Equals(key.AsSpan(), StringComparison.OrdinalIgnoreCase))
            {
                return Uri.UnescapeDataString(pair[(eqIdx + 1)..].ToString());
            }
        }

        return null;
    }

    private static bool IsCodecNone(JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out JsonElement prop) &&
               prop.ValueKind == JsonValueKind.String &&
               string.Equals(prop.GetString(), "none", StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasAudioCodec(JsonElement element)
    {
        if (!element.TryGetProperty("acodec", out JsonElement acodecProp) ||
            acodecProp.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        string? acodec = acodecProp.GetString();
        return !string.IsNullOrWhiteSpace(acodec) &&
               !acodec.Equals("none", StringComparison.OrdinalIgnoreCase);
    }

    private static int? TryReadPositiveInt(JsonElement element, string propertyName)
    {
        if (element.TryGetProperty(propertyName, out JsonElement prop) &&
            prop.ValueKind == JsonValueKind.Number &&
            prop.TryGetInt32(out int value) &&
            value > 0)
        {
            return value;
        }

        return null;
    }

    private static Dictionary<string, string>? TryReadHttpHeaders(JsonElement element)
    {
        if (!element.TryGetProperty("http_headers", out JsonElement headersProp) ||
            headersProp.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (JsonProperty hp in headersProp.EnumerateObject())
        {
            if (hp.Value.ValueKind == JsonValueKind.String && hp.Value.GetString() is { } val)
            {
                headers[hp.Name] = val;
            }
        }

        return headers.Count > 0 ? headers : null;
    }

    private static string? GetAudioContentType(string? containerOrExt)
    {
        if (string.IsNullOrWhiteSpace(containerOrExt))
        {
            return null;
        }

        return containerOrExt.Trim().ToLowerInvariant() switch
        {
            "mp4" or "m4a" => "audio/mp4",
            "webm" or "opus" => "audio/webm",
            "mp3" => "audio/mpeg",
            "ogg" or "oga" => "audio/ogg",
            "3gpp" or "3gp" => "audio/3gpp",
            "aac" => "audio/aac",
            "wav" => "audio/wav",
            var other => $"audio/{other}"
        };
    }
}
