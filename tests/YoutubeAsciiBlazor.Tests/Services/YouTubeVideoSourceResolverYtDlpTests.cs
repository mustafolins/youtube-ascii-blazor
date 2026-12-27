using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using YoutubeAsciiBlazor.Models;
using YoutubeAsciiBlazor.Services;

namespace YoutubeAsciiBlazor.Tests.Services;

public sealed class YouTubeVideoSourceResolverYtDlpTests
{
    [Fact]
    public async Task TryResolveWithYtDlpAsync_NoHttpClientFactory_ReturnsNull()
    {
        var resolver = new YouTubeVideoSourceResolver(NullLogger<YouTubeVideoSourceResolver>.Instance, httpClientFactory: null);

        VideoInfo? result = await resolver.TryResolveWithYtDlpAsync("dQw4w9WgXcQ", "dQw4w9WgXcQ", CancellationToken.None);

        Assert.Null(result);
    }

    [Fact]
    public async Task TryResolveWithYtDlpAsync_SeparateVideoAndAudioFormats_ParsesFullMetadataAndHeaders()
    {
        const string json = """
        {
          "title": "Retro Demo",
          "uploader": "Retro Channel",
          "duration": 212.5,
          "requested_formats": [
            {
              "url": "",
              "vcodec": "avc1"
            },
            {
              "url": "https://cdn.example.com/video.mp4",
              "vcodec": "avc1",
              "acodec": "none",
              "width": 640,
              "height": 360,
              "http_headers": {
                "User-Agent": "Mozilla/5.0",
                "Referer": "https://www.youtube.com/"
              }
            },
            {
              "url": "https://cdn.example.com/audio.m4a",
              "vcodec": "none",
              "acodec": "mp4a",
              "ext": "m4a"
            }
          ]
        }
        """;

        var resolver = CreateResolver(HttpStatusCode.OK, json);
        VideoInfo? info = await resolver.TryResolveWithYtDlpAsync("https://youtu.be/dQw4w9WgXcQ", "dQw4w9WgXcQ", CancellationToken.None);

        Assert.NotNull(info);
        Assert.Equal("Retro Demo", info!.Title);
        Assert.Equal("Retro Channel", info.Author);
        Assert.Equal(TimeSpan.FromSeconds(212.5), info.Duration);
        Assert.Equal(640, info.SourceWidth);
        Assert.Equal(360, info.SourceHeight);
        Assert.Equal("https://cdn.example.com/video.mp4", info.StreamUrl);
        Assert.Equal("https://cdn.example.com/audio.m4a", info.AudioStreamUrl);
        Assert.Equal("audio/mp4", info.AudioContentType);
        Assert.Equal("yt-dlp", info.ResolverUsed);
        Assert.NotNull(info.HttpHeaders);
        Assert.Equal("Mozilla/5.0", info.HttpHeaders!["User-Agent"]);
    }

    [Theory]
    [InlineData("webm", "audio/webm")]
    [InlineData("opus", "audio/webm")]
    [InlineData("mp3", "audio/mpeg")]
    [InlineData("ogg", "audio/ogg")]
    [InlineData("3gp", "audio/3gpp")]
    [InlineData("aac", "audio/aac")]
    [InlineData("wav", "audio/wav")]
    [InlineData("flac", "audio/flac")]
    public async Task TryResolveWithYtDlpAsync_MuxedRootFormat_MapsAudioContentTypesAndFallbackAuthor(string ext, string expectedMime)
    {
        string json = $$"""
        {
          "url": "https://cdn.example.com/muxed.{{ext}}",
          "acodec": "opus",
          "ext": "{{ext}}",
          "channel": "Fallback Channel",
          "width": 854,
          "height": 480
        }
        """;

        var resolver = CreateResolver(HttpStatusCode.OK, json);
        VideoInfo? info = await resolver.TryResolveWithYtDlpAsync("dQw4w9WgXcQ", "dQw4w9WgXcQ", CancellationToken.None);

        Assert.NotNull(info);
        Assert.Equal("YouTube (dQw4w9WgXcQ)", info!.Title);
        Assert.Equal("Fallback Channel", info.Author);
        Assert.Equal(expectedMime, info.AudioContentType);
        Assert.Equal($"https://cdn.example.com/muxed.{ext}", info.AudioStreamUrl);
    }

    [Fact]
    public async Task TryResolveWithYtDlpAsync_AudioOnlyRequestedFormatsAndDefaults_FallsBackGracefully()
    {
        const string json = """
        {
          "requested_formats": [
            {
              "url": "https://cdn.example.com/only-audio.webm",
              "vcodec": "none",
              "acodec": "opus",
              "ext": "webm",
              "http_headers": {
                "Origin": "https://youtube.com"
              }
            }
          ]
        }
        """;

        var resolver = CreateResolver(HttpStatusCode.OK, json);
        VideoInfo? info = await resolver.TryResolveWithYtDlpAsync("dQw4w9WgXcQ", "dQw4w9WgXcQ", CancellationToken.None);

        Assert.NotNull(info);
        Assert.Equal("YouTube", info!.Author);
        Assert.Equal(640, info.SourceWidth);
        Assert.Equal(360, info.SourceHeight);
        Assert.Equal("https://cdn.example.com/only-audio.webm", info.StreamUrl);
        Assert.Equal("https://cdn.example.com/only-audio.webm", info.AudioStreamUrl);
        Assert.Equal("https://youtube.com", info.HttpHeaders!["Origin"]);
    }

    [Fact]
    public async Task TryResolveWithYtDlpAsync_MuxedFormatInsideRequestedFormats_UsesAudioFallback()
    {
        const string json = """
        {
          "requested_formats": [
            {
              "url": "https://cdn.example.com/muxed.mp4",
              "vcodec": "avc1",
              "acodec": "mp4a",
              "ext": "mp4"
            }
          ]
        }
        """;

        var resolver = CreateResolver(HttpStatusCode.OK, json);
        VideoInfo? info = await resolver.TryResolveWithYtDlpAsync("dQw4w9WgXcQ", "dQw4w9WgXcQ", CancellationToken.None);

        Assert.NotNull(info);
        Assert.Equal("https://cdn.example.com/muxed.mp4", info!.StreamUrl);
        Assert.Equal("https://cdn.example.com/muxed.mp4", info.AudioStreamUrl);
        Assert.Equal("audio/mp4", info.AudioContentType);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadGateway, "")]
    [InlineData(HttpStatusCode.OK, "   ")]
    [InlineData(HttpStatusCode.OK, "not-valid-json")]
    [InlineData(HttpStatusCode.OK, "{\"title\":\"No URL\"}")]
    public async Task TryResolveWithYtDlpAsync_InvalidOrErrorResponses_ReturnNull(HttpStatusCode status, string body)
    {
        var resolver = CreateResolver(status, body);

        VideoInfo? info = await resolver.TryResolveWithYtDlpAsync("dQw4w9WgXcQ", "dQw4w9WgXcQ", CancellationToken.None);

        Assert.Null(info);
    }

    [Fact]
    public async Task TryResolveWithYtDlpAsync_NetworkFailureReturnsNull_AndCallerCancelPropagates()
    {
        var throwingFactory = new StubHttpClientFactory(() => throw new HttpRequestException("down"));
        var resolver = new YouTubeVideoSourceResolver(NullLogger<YouTubeVideoSourceResolver>.Instance, throwingFactory);
        Assert.Null(await resolver.TryResolveWithYtDlpAsync("dQw4w9WgXcQ", "dQw4w9WgXcQ", CancellationToken.None));

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var cancelFactory = new StubHttpClientFactory(() => throw new OperationCanceledException(cts.Token));
        var cancelResolver = new YouTubeVideoSourceResolver(NullLogger<YouTubeVideoSourceResolver>.Instance, cancelFactory);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            cancelResolver.TryResolveWithYtDlpAsync("dQw4w9WgXcQ", "dQw4w9WgXcQ", cts.Token));
    }

    [Theory]
    [InlineData("youtu.be/dQw4w9WgXcQ", "dQw4w9WgXcQ")]
    [InlineData("m.youtube.com/watch?foo=bar&v=dQw4w9WgXcQ", "dQw4w9WgXcQ")]
    [InlineData("music.youtube.com/watch?v=dQw4w9WgXcQ", "dQw4w9WgXcQ")]
    [InlineData("https://www.youtube-nocookie.com/embed/dQw4w9WgXcQ", "dQw4w9WgXcQ")]
    [InlineData("https://youtube.com/live/dQw4w9WgXcQ", "dQw4w9WgXcQ")]
    [InlineData("https://youtube.com/v/dQw4w9WgXcQ", "dQw4w9WgXcQ")]
    [InlineData("https://youtube.com/e/dQw4w9WgXcQ", "dQw4w9WgXcQ")]
    [InlineData("ftp://youtube.com/watch?v=dQw4w9WgXcQ", null)]
    [InlineData("https://youtu.be/short", null)]
    [InlineData("https://example.com/watch?v=dQw4w9WgXcQ", null)]
    public void TryExtractYouTubeVideoId_CoversAdditionalUrlVariants(string input, string? expected)
    {
        var resolver = new YouTubeVideoSourceResolver();
        Assert.Equal(expected, resolver.TryExtractYouTubeVideoId(input));
    }

    private static YouTubeVideoSourceResolver CreateResolver(HttpStatusCode status, string body)
    {
        var factory = new StubHttpClientFactory(() => new HttpResponseMessage(status)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        });
        return new YouTubeVideoSourceResolver(NullLogger<YouTubeVideoSourceResolver>.Instance, factory);
    }

    private sealed class StubHttpClientFactory(Func<HttpResponseMessage> responder) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) =>
            new(new StubHandler(responder)) { BaseAddress = new Uri("http://mediaworker") };
    }

    private sealed class StubHandler(Func<HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(responder());
        }
    }
}
