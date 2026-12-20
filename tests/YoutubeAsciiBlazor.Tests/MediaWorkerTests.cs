using System.IO.Pipelines;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Xunit;
using YoutubeAsciiBlazor.MediaWorker.Controllers;
using YoutubeAsciiBlazor.MediaWorker.Models;
using YoutubeAsciiBlazor.MediaWorker.Services;

namespace YoutubeAsciiBlazor.Tests;

public class MediaWorkerTests
{
    [Fact]
    public void BuildFrameArguments_SyntheticDemo_IncludesLavfiAndRgb24FlagsWithoutReconnect()
    {
        var request = new FrameStreamRequest(
            StreamUrl: "testsrc2=size=640x360:rate=20",
            IsSyntheticDemo: true,
            Columns: 120,
            Rows: 36,
            TargetFps: 20,
            StartOffsetSeconds: 12.5,
            HttpHeaders: new Dictionary<string, string> { ["User-Agent"] = "TestAgent" });

        IReadOnlyList<string> args = FfmpegMediaService.BuildFrameArguments(request);

        Assert.Contains("-re", args);
        AssertSequentialPair(args, "-f", "lavfi");
        AssertSequentialPair(args, "-i", "testsrc2=size=640x360:rate=20");
        AssertSequentialPair(args, "-vf", "fps=20,scale=120:36:flags=bilinear");
        AssertSequentialPair(args, "-pix_fmt", "rgb24");
        AssertSequentialPair(args, "-f", "rawvideo");
        Assert.Equal("pipe:1", args[^1]);

        Assert.DoesNotContain("-reconnect", args);
        Assert.DoesNotContain("-headers", args);
        Assert.DoesNotContain("-ss", args);
    }

    [Theory]
    [InlineData(10, 4, 0, 40, 16, 1)]
    [InlineData(500, 999, 120, 200, 80, 60)]
    [InlineData(40, 16, 1, 40, 16, 1)]
    [InlineData(200, 80, 60, 200, 80, 60)]
    public void BuildFrameArguments_ClampsColumnsRowsAndFps(
        int inputCols,
        int inputRows,
        int inputFps,
        int expectedCols,
        int expectedRows,
        int expectedFps)
    {
        var request = new FrameStreamRequest(
            StreamUrl: "testsrc2=size=320x180:rate=15",
            IsSyntheticDemo: true,
            Columns: inputCols,
            Rows: inputRows,
            TargetFps: inputFps);

        IReadOnlyList<string> args = FfmpegMediaService.BuildFrameArguments(request);

        AssertSequentialPair(args, "-vf", $"fps={expectedFps},scale={expectedCols}:{expectedRows}:flags=bilinear");
    }

    [Fact]
    public void BuildFrameArguments_HttpStreamWithSeekAndHeaders_IncludesReconnectHeadersAndSeek()
    {
        var headers = new Dictionary<string, string>
        {
            ["User-Agent"] = "Mozilla/5.0",
            ["Referer"] = "https://www.youtube.com/"
        };
        var request = new FrameStreamRequest(
            StreamUrl: "https://rr1---sn-example.googlevideo.com/videoplayback?id=1",
            IsSyntheticDemo: false,
            Columns: 100,
            Rows: 30,
            TargetFps: 24,
            StartOffsetSeconds: 12.345,
            HttpHeaders: headers);

        IReadOnlyList<string> args = FfmpegMediaService.BuildFrameArguments(request);

        Assert.Contains("-re", args);
        AssertSequentialPair(args, "-reconnect", "1");
        AssertSequentialPair(args, "-reconnect_streamed", "1");
        AssertSequentialPair(args, "-reconnect_delay_max", "2");
        AssertSequentialPair(args, "-ss", "12.345");
        AssertSequentialPair(args, "-i", request.StreamUrl);
        AssertSequentialPair(args, "-vf", "fps=24,scale=100:30:flags=bilinear");
        AssertSequentialPair(args, "-pix_fmt", "rgb24");
        AssertSequentialPair(args, "-f", "rawvideo");
        Assert.Equal("pipe:1", args[^1]);

        int headersIdx = IndexOf(args, "-headers");
        Assert.True(headersIdx >= 0 && headersIdx + 1 < args.Count);
        string formattedHeaders = args[headersIdx + 1];
        Assert.Contains("User-Agent: Mozilla/5.0\r\n", formattedHeaders);
        Assert.Contains("Referer: https://www.youtube.com/\r\n", formattedHeaders);
        Assert.EndsWith("\r\n", formattedHeaders);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(0.05)]
    [InlineData(-5.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void BuildFrameArguments_SeekOffsetAtOrBelowThreshold_OmitsSeekFlag(double offsetSeconds)
    {
        var request = new FrameStreamRequest(
            StreamUrl: "https://example.com/video.mp4",
            IsSyntheticDemo: false,
            Columns: 80,
            Rows: 24,
            TargetFps: 20,
            StartOffsetSeconds: offsetSeconds);

        IReadOnlyList<string> args = FfmpegMediaService.BuildFrameArguments(request);

        Assert.DoesNotContain("-ss", args);
    }

    [Fact]
    public void BuildFrameArguments_BlankStreamUrl_ThrowsArgumentException()
    {
        var request = new FrameStreamRequest(
            StreamUrl: "   ",
            IsSyntheticDemo: false,
            Columns: 80,
            Rows: 24,
            TargetFps: 20);

        Assert.Throws<ArgumentException>(() => FfmpegMediaService.BuildFrameArguments(request));
    }

    [Fact]
    public void FfmpegWorkerOptions_DefaultValues_MatchExpectedSectionAndNoneMode()
    {
        var options = new FfmpegWorkerOptions();

        Assert.Equal("Ffmpeg", FfmpegWorkerOptions.SectionName);
        Assert.Equal("None", options.HardwareAcceleration);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("None")]
    [InlineData("Auto")]
    [InlineData("unknown")]
    public void BuildFrameArguments_NoneOrUnresolvedHwAccel_EmitsNoHwAccelFlags(string? hwAccel)
    {
        var request = new FrameStreamRequest(
            StreamUrl: "https://example.com/video.mp4",
            IsSyntheticDemo: false,
            Columns: 100,
            Rows: 30,
            TargetFps: 20,
            StartOffsetSeconds: 10.5);

        IReadOnlyList<string> args = FfmpegMediaService.BuildFrameArguments(request, hwAccel);

        Assert.DoesNotContain("-hwaccel", args);
        Assert.Equal(FfmpegMediaService.BuildFrameArguments(request), args);
    }

    [Theory]
    [InlineData("Cuda", "cuda")]
    [InlineData("cuda", "cuda")]
    [InlineData("Vaapi", "vaapi")]
    [InlineData("VAAPI", "vaapi")]
    public void BuildFrameArguments_HardwareAccel_NonSynthetic_EmitsHwAccelBeforeInputFlags(
        string hwAccelInput,
        string expectedBackend)
    {
        var request = new FrameStreamRequest(
            StreamUrl: "https://rr1---sn-example.googlevideo.com/videoplayback?id=1",
            IsSyntheticDemo: false,
            Columns: 120,
            Rows: 36,
            TargetFps: 24,
            StartOffsetSeconds: 12.5,
            HttpHeaders: new Dictionary<string, string> { ["User-Agent"] = "Mozilla/5.0" });

        IReadOnlyList<string> args = FfmpegMediaService.BuildFrameArguments(request, hwAccelInput);

        AssertSequentialPair(args, "-hwaccel", expectedBackend);
        Assert.DoesNotContain("-hwaccel_output_format", args);

        int hwAccelIdx = IndexOf(args, "-hwaccel");
        int reconnectIdx = IndexOf(args, "-reconnect");
        int headersIdx = IndexOf(args, "-headers");
        int seekIdx = IndexOf(args, "-ss");
        int inputIdx = IndexOf(args, "-i");

        Assert.True(hwAccelIdx >= 0);
        Assert.True(hwAccelIdx < reconnectIdx, "Expected -hwaccel before -reconnect.");
        Assert.True(hwAccelIdx < headersIdx, "Expected -hwaccel before -headers.");
        Assert.True(hwAccelIdx < seekIdx, "Expected -hwaccel before -ss.");
        Assert.True(hwAccelIdx < inputIdx, "Expected -hwaccel before -i.");
    }

    [Theory]
    [InlineData("None")]
    [InlineData("Auto")]
    [InlineData("Cuda")]
    [InlineData("Vaapi")]
    public void BuildFrameArguments_SyntheticDemo_NeverEmitsHwAccelFlags(string hwAccel)
    {
        var request = new FrameStreamRequest(
            StreamUrl: "testsrc2=size=640x360:rate=20",
            IsSyntheticDemo: true,
            Columns: 80,
            Rows: 24,
            TargetFps: 20);

        IReadOnlyList<string> args = FfmpegMediaService.BuildFrameArguments(request, hwAccel);

        Assert.DoesNotContain("-hwaccel", args);
        AssertSequentialPair(args, "-f", "lavfi");
        AssertSequentialPair(args, "-i", "testsrc2=size=640x360:rate=20");
    }

    [Theory]
    [InlineData("Hardware acceleration methods:\nvdpau\ncuda\nvaapi\n", true, true, "cuda")]
    [InlineData("Hardware acceleration methods:\r\n  CUDA \r\n  VAAPI \r\n", true, true, "cuda")]
    [InlineData("Hardware acceleration methods:\ncuda\nvaapi\n", false, true, "vaapi")]
    [InlineData("Hardware acceleration methods:\nvaapi\n", true, true, "vaapi")]
    [InlineData("Hardware acceleration methods:\ncuda\n", true, false, "cuda")]
    [InlineData("Hardware acceleration methods:\ncuda\n", false, false, null)]
    [InlineData("Hardware acceleration methods:\nvaapi\n", true, false, null)]
    [InlineData("Hardware acceleration methods:\nvdpau\ndrm\n", true, true, null)]
    [InlineData("", true, true, null)]
    [InlineData(null, true, true, null)]
    public void ParseBestHwAccel_SelectsHighestPrioritySupportedBackend(
        string? hwaccelsOutput,
        bool hasNvidiaDevice,
        bool hasVaapiDevice,
        string? expected)
    {
        string? actual = FfmpegMediaService.ParseBestHwAccel(
            hwaccelsOutput,
            hasNvidiaDevice,
            hasVaapiDevice);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void BuildAudioArguments_HttpStreamWithSeekAndHeaders_IncludesReconnectHeadersSeekAndMp3Flags()
    {
        var headers = new Dictionary<string, string>
        {
            ["User-Agent"] = "YoutubeAsciiBlazor/1.0",
            ["Origin"] = "https://www.youtube.com"
        };
        var request = new AudioStreamRequest(
            AudioStreamUrl: "https://rr1---sn-example.googlevideo.com/audio?id=1",
            StartOffsetSeconds: 42.5,
            HttpHeaders: headers);

        IReadOnlyList<string> args = FfmpegMediaService.BuildAudioArguments(request);

        AssertSequentialPair(args, "-reconnect", "1");
        AssertSequentialPair(args, "-reconnect_streamed", "1");
        AssertSequentialPair(args, "-reconnect_delay_max", "2");
        AssertSequentialPair(args, "-ss", "42.5");
        AssertSequentialPair(args, "-i", request.AudioStreamUrl);
        Assert.Contains("-vn", args);
        AssertSequentialPair(args, "-ac", "2");
        AssertSequentialPair(args, "-ar", "44100");
        AssertSequentialPair(args, "-c:a", "libmp3lame");
        AssertSequentialPair(args, "-b:a", "128k");
        AssertSequentialPair(args, "-f", "mp3");
        Assert.Equal("pipe:1", args[^1]);

        int headersIdx = IndexOf(args, "-headers");
        Assert.True(headersIdx >= 0 && headersIdx + 1 < args.Count);
        string formattedHeaders = args[headersIdx + 1];
        Assert.Contains("User-Agent: YoutubeAsciiBlazor/1.0\r\n", formattedHeaders);
        Assert.Contains("Origin: https://www.youtube.com\r\n", formattedHeaders);
        Assert.EndsWith("\r\n", formattedHeaders);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(0.05)]
    [InlineData(-1.0)]
    public void BuildAudioArguments_SeekOffsetAtOrBelowThreshold_OmitsSeekFlag(double offsetSeconds)
    {
        var request = new AudioStreamRequest(
            AudioStreamUrl: "https://example.com/audio.webm",
            StartOffsetSeconds: offsetSeconds);

        IReadOnlyList<string> args = FfmpegMediaService.BuildAudioArguments(request);

        Assert.DoesNotContain("-ss", args);
    }

    [Fact]
    public void BuildAudioArguments_BlankUrl_ThrowsArgumentException()
    {
        var request = new AudioStreamRequest(AudioStreamUrl: "");

        Assert.Throws<ArgumentException>(() => FfmpegMediaService.BuildAudioArguments(request));
    }

    [Theory]
    [InlineData("dQw4w9WgXcQ", true)]
    [InlineData("aqz-KE-bpKQ", true)]
    [InlineData("abc_123-XYZ", true)]
    [InlineData("  dQw4w9WgXcQ  ", true)]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("short12345", false)]
    [InlineData("toolong12345", false)]
    [InlineData("bad!char123", false)]
    [InlineData("bad/char123", false)]
    [InlineData("bad char123", false)]
    [InlineData("https://youtu.be/dQw4w9WgXcQ", false)]
    public void IsValidVideoId_ValidatesCanonicalElevenCharIds(string? candidate, bool expected)
    {
        Assert.Equal(expected, YtDlpResolverService.IsValidVideoId(candidate));
    }

    [Fact]
    public async Task FfmpegHealthCheck_ReturnsHealthy_WhenProbeSucceeds()
    {
        var probe = new StubExecutableProbe((exe, arg) => exe == "ffmpeg" && arg == "-version");
        var check = new FfmpegHealthCheck(probe);

        HealthCheckResult result = await check.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Healthy, result.Status);
        Assert.Single(probe.Calls);
        Assert.Equal(("ffmpeg", "-version"), probe.Calls[0]);
    }

    [Fact]
    public async Task FfmpegHealthCheck_ReturnsUnhealthy_WhenProbeFails()
    {
        var probe = new StubExecutableProbe((_, _) => false);
        var check = new FfmpegHealthCheck(probe);

        HealthCheckResult result = await check.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
    }

    [Fact]
    public async Task MediaController_GetStatusAsync_ReturnsToolAvailability()
    {
        var probe = new StubExecutableProbe((exe, _) => exe == "ffmpeg");
        MediaController controller = CreateController(probe: probe);

        IActionResult actionResult = await controller.GetStatusAsync();

        var ok = Assert.IsType<OkObjectResult>(actionResult);
        var payload = Assert.IsType<MediaWorkerStatusResponse>(ok.Value);
        Assert.True(payload.FfmpegAvailable);
        Assert.False(payload.YtDlpAvailable);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task MediaController_StreamFramesAsync_BlankUrl_Returns400BadRequest(string streamUrl)
    {
        MediaController controller = CreateController();
        var request = new FrameStreamRequest(streamUrl, IsSyntheticDemo: false, Columns: 80, Rows: 24, TargetFps: 20);

        IActionResult result = await controller.StreamFramesAsync(request);

        var badRequest = Assert.IsType<BadRequestObjectResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, badRequest.StatusCode);
    }

    [Fact]
    public async Task MediaController_StreamFramesAsync_ValidRequest_DisablesBufferingSetsHeadersAndStreamsBytes()
    {
        byte[] expectedBytes = [1, 2, 3, 4, 5, 6];
        var ffmpeg = new StubFfmpegMediaService(
            onStreamFrames: async (_, dest, ct) => await dest.WriteAsync(expectedBytes, ct));
        var bodyFeature = new TrackingResponseBodyFeature();
        MediaController controller = CreateController(ffmpeg: ffmpeg, bodyFeature: bodyFeature);

        var request = new FrameStreamRequest("testsrc2=size=320x180:rate=10", IsSyntheticDemo: true, Columns: 80, Rows: 24, TargetFps: 10);

        IActionResult result = await controller.StreamFramesAsync(request);

        Assert.IsType<EmptyResult>(result);
        Assert.True(bodyFeature.BufferingDisabled);
        Assert.Equal(StatusCodes.Status200OK, controller.Response.StatusCode);
        Assert.Equal("application/octet-stream", controller.Response.ContentType);
        Assert.Equal("no-store", controller.Response.Headers.CacheControl.ToString());
        Assert.Equal("nosniff", controller.Response.Headers.XContentTypeOptions.ToString());
        Assert.Equal(expectedBytes, ((MemoryStream)controller.Response.Body).ToArray());
    }

    [Fact]
    public async Task MediaController_StreamFramesAsync_CancellationOrDisconnect_ReturnsEmptyResult()
    {
        var ffmpeg = new StubFfmpegMediaService(
            onStreamFrames: (_, _, _) => throw new OperationCanceledException());
        MediaController controller = CreateController(ffmpeg: ffmpeg);

        var request = new FrameStreamRequest("https://example.com/video.mp4", IsSyntheticDemo: false, Columns: 80, Rows: 24, TargetFps: 20);

        IActionResult result = await controller.StreamFramesAsync(request);

        Assert.IsType<EmptyResult>(result);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task MediaController_StreamAudioAsync_BlankUrl_Returns400BadRequest(string audioUrl)
    {
        MediaController controller = CreateController();
        var request = new AudioStreamRequest(audioUrl);

        IActionResult result = await controller.StreamAudioAsync(request);

        var badRequest = Assert.IsType<BadRequestObjectResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, badRequest.StatusCode);
    }

    [Fact]
    public async Task MediaController_StreamAudioAsync_ValidRequest_DisablesBufferingSetsHeadersAndStreamsMp3()
    {
        byte[] expectedMp3 = Encoding.ASCII.GetBytes("ID3-AUDIO-TEST");
        var ffmpeg = new StubFfmpegMediaService(
            onStreamAudio: async (_, dest, ct) => await dest.WriteAsync(expectedMp3, ct));
        var bodyFeature = new TrackingResponseBodyFeature();
        MediaController controller = CreateController(ffmpeg: ffmpeg, bodyFeature: bodyFeature);

        var request = new AudioStreamRequest("https://example.com/audio.m4a", StartOffsetSeconds: 3.5);

        IActionResult result = await controller.StreamAudioAsync(request);

        Assert.IsType<EmptyResult>(result);
        Assert.True(bodyFeature.BufferingDisabled);
        Assert.Equal(StatusCodes.Status200OK, controller.Response.StatusCode);
        Assert.Equal("audio/mpeg", controller.Response.ContentType);
        Assert.Equal("no-store", controller.Response.Headers.CacheControl.ToString());
        Assert.Equal("nosniff", controller.Response.Headers.XContentTypeOptions.ToString());
        Assert.Equal(expectedMp3, ((MemoryStream)controller.Response.Body).ToArray());
    }

    [Theory]
    [InlineData("")]
    [InlineData("short")]
    [InlineData("invalid!id1")]
    public async Task MediaController_ResolveYtDlpAsync_InvalidId_Returns400BadRequest(string videoId)
    {
        MediaController controller = CreateController();

        IActionResult result = await controller.ResolveYtDlpAsync(new YtDlpResolveRequest(videoId));

        var badRequest = Assert.IsType<BadRequestObjectResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, badRequest.StatusCode);
    }

    [Fact]
    public async Task MediaController_ResolveYtDlpAsync_ValidId_Returns200OkJson()
    {
        const string expectedJson = "{\"id\":\"dQw4w9WgXcQ\",\"title\":\"Sample\"}";
        var resolver = new StubYtDlpResolverService((id, _) => Task.FromResult<string?>(expectedJson));
        MediaController controller = CreateController(ytDlp: resolver);

        IActionResult result = await controller.ResolveYtDlpAsync(new YtDlpResolveRequest("  dQw4w9WgXcQ  "));

        var content = Assert.IsType<ContentResult>(result);
        Assert.Equal(StatusCodes.Status200OK, content.StatusCode);
        Assert.Equal("application/json", content.ContentType);
        Assert.Equal(expectedJson, content.Content);
        Assert.Equal("dQw4w9WgXcQ", resolver.LastVideoId);
    }

    [Fact]
    public async Task MediaController_ResolveYtDlpAsync_ResolverReturnsNull_Returns502BadGateway()
    {
        var resolver = new StubYtDlpResolverService((_, _) => Task.FromResult<string?>(null));
        MediaController controller = CreateController(ytDlp: resolver);

        IActionResult result = await controller.ResolveYtDlpAsync(new YtDlpResolveRequest("dQw4w9WgXcQ"));

        var status = Assert.IsType<StatusCodeResult>(result);
        Assert.Equal(StatusCodes.Status502BadGateway, status.StatusCode);
    }

    [Fact]
    public async Task MediaController_ResolveYtDlpAsync_ResolverThrows_Returns502BadGateway()
    {
        var resolver = new StubYtDlpResolverService((_, _) => throw new InvalidOperationException("yt-dlp error"));
        MediaController controller = CreateController(ytDlp: resolver);

        IActionResult result = await controller.ResolveYtDlpAsync(new YtDlpResolveRequest("dQw4w9WgXcQ"));

        var status = Assert.IsType<StatusCodeResult>(result);
        Assert.Equal(StatusCodes.Status502BadGateway, status.StatusCode);
    }

    private static MediaController CreateController(
        IExecutableProbe? probe = null,
        IFfmpegMediaService? ffmpeg = null,
        IYtDlpResolverService? ytDlp = null,
        TrackingResponseBodyFeature? bodyFeature = null)
    {
        var httpContext = new DefaultHttpContext();
        if (bodyFeature is not null)
        {
            httpContext.Features.Set<IHttpResponseBodyFeature>(bodyFeature);
        }
        else
        {
            httpContext.Response.Body = new MemoryStream();
        }

        return new MediaController(
            probe ?? new StubExecutableProbe((_, _) => true),
            ffmpeg ?? new StubFfmpegMediaService(),
            ytDlp ?? new StubYtDlpResolverService((_, _) => Task.FromResult<string?>("{}")))
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext }
        };
    }

    private static int IndexOf(IReadOnlyList<string> args, string value)
    {
        for (int i = 0; i < args.Count; i++)
        {
            if (args[i] == value)
            {
                return i;
            }
        }

        return -1;
    }

    private static void AssertSequentialPair(IReadOnlyList<string> args, string flag, string expectedValue)
    {
        for (int i = 0; i < args.Count - 1; i++)
        {
            if (args[i] == flag && args[i + 1] == expectedValue)
            {
                return;
            }
        }

        Assert.Fail($"Expected sequential arguments '{flag} {expectedValue}' in [{string.Join(", ", args)}].");
    }

    private sealed class StubExecutableProbe(Func<string, string, bool> predicate) : IExecutableProbe
    {
        public List<(string Executable, string VersionArgument)> Calls { get; } = [];

        public Task<bool> IsAvailableAsync(string executable, string versionArgument, CancellationToken cancellationToken = default)
        {
            Calls.Add((executable, versionArgument));
            return Task.FromResult(predicate(executable, versionArgument));
        }
    }

    private sealed class StubFfmpegMediaService(
        Func<FrameStreamRequest, Stream, CancellationToken, Task>? onStreamFrames = null,
        Func<AudioStreamRequest, Stream, CancellationToken, Task>? onStreamAudio = null) : IFfmpegMediaService
    {
        public Task StreamFramesAsync(FrameStreamRequest request, Stream destination, CancellationToken cancellationToken = default) =>
            onStreamFrames is not null ? onStreamFrames(request, destination, cancellationToken) : Task.CompletedTask;

        public Task StreamAudioAsync(AudioStreamRequest request, Stream destination, CancellationToken cancellationToken = default) =>
            onStreamAudio is not null ? onStreamAudio(request, destination, cancellationToken) : Task.CompletedTask;
    }

    private sealed class StubYtDlpResolverService(Func<string, CancellationToken, Task<string?>> resolver) : IYtDlpResolverService
    {
        public string? LastVideoId { get; private set; }

        public Task<string?> ResolveMetadataJsonAsync(string videoId, CancellationToken cancellationToken = default)
        {
            LastVideoId = videoId;
            return resolver(videoId, cancellationToken);
        }
    }

    private sealed class TrackingResponseBodyFeature : IHttpResponseBodyFeature
    {
        private readonly MemoryStream _body = new();
        public bool BufferingDisabled { get; private set; }
        public Stream Stream => _body;
        public PipeWriter Writer => throw new NotSupportedException();
        public void DisableBuffering() => BufferingDisabled = true;
        public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SendFileAsync(string path, long offset, long? count, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task CompleteAsync() => Task.CompletedTask;
    }
}
