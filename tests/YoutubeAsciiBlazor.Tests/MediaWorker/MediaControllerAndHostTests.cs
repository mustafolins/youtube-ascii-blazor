using System.IO.Pipelines;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;
using YoutubeAsciiBlazor.MediaWorker.Controllers;
using YoutubeAsciiBlazor.MediaWorker.Models;
using YoutubeAsciiBlazor.MediaWorker.Services;

namespace YoutubeAsciiBlazor.Tests.MediaWorker;

public sealed class MediaControllerAndHostTests
{
    [Fact]
    public void MediaController_ConstructorNullArguments_ThrowArgumentNullException()
    {
        var probe = new StubProbe((_, _) => true);
        var ffmpeg = new StubFfmpeg();
        var ytDlp = new StubYtDlp((_, _) => Task.FromResult<string?>("{}"));

        Assert.Throws<ArgumentNullException>(() => new MediaController(null!, ffmpeg, ytDlp));
        Assert.Throws<ArgumentNullException>(() => new MediaController(probe, null!, ytDlp));
        Assert.Throws<ArgumentNullException>(() => new MediaController(probe, ffmpeg, null!));
    }

    [Fact]
    public void FfmpegHealthCheck_NullProbe_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => new FfmpegHealthCheck(null!));
    }

    [Fact]
    public async Task StreamFramesAsync_NullRequest_Returns400BadRequest()
    {
        MediaController controller = CreateController();

        IActionResult result = await controller.StreamFramesAsync(null!);

        var bad = Assert.IsType<BadRequestObjectResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, bad.StatusCode);
    }

    [Fact]
    public async Task StreamFramesAsync_IOException_ReturnsEmptyResult()
    {
        var ffmpeg = new StubFfmpeg(onFrames: (_, _, _) => throw new IOException("client disconnected"));
        MediaController controller = CreateController(ffmpeg: ffmpeg);

        IActionResult result = await controller.StreamFramesAsync(
            new FrameStreamRequest("https://example.com/v.mp4", false, 80, 24, 20));

        Assert.IsType<EmptyResult>(result);
    }

    [Fact]
    public async Task StreamFramesAsync_UnhandledExceptionBeforeResponseStarts_Returns500()
    {
        var ffmpeg = new StubFfmpeg(onFrames: (_, _, _) => throw new InvalidOperationException("spawn failed"));
        MediaController controller = CreateController(ffmpeg: ffmpeg, hasStarted: false);

        IActionResult result = await controller.StreamFramesAsync(
            new FrameStreamRequest("https://example.com/v.mp4", false, 80, 24, 20));

        var status = Assert.IsType<StatusCodeResult>(result);
        Assert.Equal(StatusCodes.Status500InternalServerError, status.StatusCode);
    }

    [Fact]
    public async Task StreamFramesAsync_UnhandledExceptionAfterResponseStarts_ReturnsEmptyResult()
    {
        var ffmpeg = new StubFfmpeg(onFrames: (_, _, _) => throw new InvalidOperationException("mid-stream error"));
        MediaController controller = CreateController(ffmpeg: ffmpeg, hasStarted: true);

        IActionResult result = await controller.StreamFramesAsync(
            new FrameStreamRequest("https://example.com/v.mp4", false, 80, 24, 20));

        Assert.IsType<EmptyResult>(result);
    }

    [Fact]
    public async Task StreamAudioAsync_NullRequest_Returns400BadRequest()
    {
        MediaController controller = CreateController();

        IActionResult result = await controller.StreamAudioAsync(null!);

        var bad = Assert.IsType<BadRequestObjectResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, bad.StatusCode);
    }

    [Fact]
    public async Task StreamAudioAsync_CancellationAndIOException_ReturnEmptyResult()
    {
        var canceledController = CreateController(
            ffmpeg: new StubFfmpeg(onAudio: (_, _, _) => throw new OperationCanceledException()));
        var ioController = CreateController(
            ffmpeg: new StubFfmpeg(onAudio: (_, _, _) => throw new IOException("pipe broken")));

        var request = new AudioStreamRequest("https://example.com/a.m4a");

        Assert.IsType<EmptyResult>(await canceledController.StreamAudioAsync(request));
        Assert.IsType<EmptyResult>(await ioController.StreamAudioAsync(request));
    }

    [Fact]
    public async Task StreamAudioAsync_UnhandledExceptionBeforeAndAfterResponseStarts()
    {
        var ffmpeg = new StubFfmpeg(onAudio: (_, _, _) => throw new InvalidOperationException("audio error"));
        var request = new AudioStreamRequest("https://example.com/a.m4a");

        MediaController beforeStart = CreateController(ffmpeg: ffmpeg, hasStarted: false);
        var status = Assert.IsType<StatusCodeResult>(await beforeStart.StreamAudioAsync(request));
        Assert.Equal(StatusCodes.Status500InternalServerError, status.StatusCode);

        MediaController afterStart = CreateController(ffmpeg: ffmpeg, hasStarted: true);
        Assert.IsType<EmptyResult>(await afterStart.StreamAudioAsync(request));
    }

    [Fact]
    public async Task ResolveYtDlpAsync_NullRequestAndWhitespaceJsonAndCancellation()
    {
        MediaController nullReqController = CreateController();
        var bad = Assert.IsType<BadRequestObjectResult>(await nullReqController.ResolveYtDlpAsync(null!));
        Assert.Equal(StatusCodes.Status400BadRequest, bad.StatusCode);

        MediaController whitespaceController = CreateController(
            ytDlp: new StubYtDlp((_, _) => Task.FromResult<string?>("   ")));
        var badGw = Assert.IsType<StatusCodeResult>(
            await whitespaceController.ResolveYtDlpAsync(new YtDlpResolveRequest("dQw4w9WgXcQ")));
        Assert.Equal(StatusCodes.Status502BadGateway, badGw.StatusCode);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        MediaController cancelController = CreateController(
            ytDlp: new StubYtDlp((_, ct) => Task.FromCanceled<string?>(ct)));
        Assert.IsType<EmptyResult>(
            await cancelController.ResolveYtDlpAsync(new YtDlpResolveRequest("dQw4w9WgXcQ"), cts.Token));
    }

    [Fact]
    public async Task MediaWorkerHost_ProgramWiringAndEndpoints_WorkEndToEnd()
    {
        bool ffmpegAvailable = true;
        bool ytDlpAvailable = true;

        await using var factory = new WebApplicationFactory<MediaController>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<IExecutableProbe>();
                    services.RemoveAll<IFfmpegMediaService>();
                    services.RemoveAll<IYtDlpResolverService>();

                    services.AddSingleton<IExecutableProbe>(new StubProbe((exe, _) =>
                        exe == "ffmpeg" ? ffmpegAvailable : ytDlpAvailable));
                    services.AddSingleton<IFfmpegMediaService>(new StubFfmpeg(
                        onFrames: async (_, dest, ct) => await dest.WriteAsync(new byte[] { 10, 20, 30 }, ct),
                        onAudio: async (_, dest, ct) => await dest.WriteAsync(Encoding.ASCII.GetBytes("MP3"), ct)));
                    services.AddSingleton<IYtDlpResolverService>(new StubYtDlp((id, _) =>
                        Task.FromResult<string?>($"{{\"id\":\"{id}\"}}")));
                });
            });

        // Verify DI registrations from Program.cs
        using (IServiceScope scope = factory.Services.CreateScope())
        {
            Assert.NotNull(scope.ServiceProvider.GetRequiredService<IOptions<FfmpegWorkerOptions>>());
            Assert.NotNull(scope.ServiceProvider.GetRequiredService<IExecutableProbe>());
            Assert.NotNull(scope.ServiceProvider.GetRequiredService<IFfmpegMediaService>());
            Assert.NotNull(scope.ServiceProvider.GetRequiredService<IYtDlpResolverService>());
        }

        using HttpClient client = factory.CreateClient();

        // GET /health (healthy) and /alive
        HttpResponseMessage healthyResp = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, healthyResp.StatusCode);

        HttpResponseMessage aliveResp = await client.GetAsync("/alive");
        Assert.Equal(HttpStatusCode.OK, aliveResp.StatusCode);

        // GET /health (unhealthy)
        ffmpegAvailable = false;
        HttpResponseMessage unhealthyResp = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unhealthyResp.StatusCode);
        ffmpegAvailable = true;

        // GET /status
        ytDlpAvailable = false;
        MediaWorkerStatusResponse? statusPayload = await client.GetFromJsonAsync<MediaWorkerStatusResponse>("/status");
        Assert.NotNull(statusPayload);
        Assert.True(statusPayload!.FfmpegAvailable);
        Assert.False(statusPayload.YtDlpAvailable);

        // POST /frames
        HttpResponseMessage framesResp = await client.PostAsJsonAsync(
            "/frames",
            new FrameStreamRequest("testsrc2", true, 40, 16, 15));
        Assert.Equal(HttpStatusCode.OK, framesResp.StatusCode);
        Assert.Equal("application/octet-stream", framesResp.Content.Headers.ContentType?.MediaType);
        Assert.Equal([10, 20, 30], await framesResp.Content.ReadAsByteArrayAsync());

        // POST /audio
        HttpResponseMessage audioResp = await client.PostAsJsonAsync(
            "/audio",
            new AudioStreamRequest("https://example.com/a.m4a"));
        Assert.Equal(HttpStatusCode.OK, audioResp.StatusCode);
        Assert.Equal("audio/mpeg", audioResp.Content.Headers.ContentType?.MediaType);
        Assert.Equal("MP3", await audioResp.Content.ReadAsStringAsync());

        // POST /resolve/ytdlp
        HttpResponseMessage resolveResp = await client.PostAsJsonAsync(
            "/resolve/ytdlp",
            new YtDlpResolveRequest("dQw4w9WgXcQ"));
        Assert.Equal(HttpStatusCode.OK, resolveResp.StatusCode);
        Assert.Equal("application/json", resolveResp.Content.Headers.ContentType?.MediaType);
        Assert.Equal("{\"id\":\"dQw4w9WgXcQ\"}", await resolveResp.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task MediaWorkerHost_ProductionEnvironment_MapsHealthEndpoint()
    {
        await using var factory = new WebApplicationFactory<MediaController>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Production");
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<IExecutableProbe>();
                    services.AddSingleton<IExecutableProbe>(new StubProbe((_, _) => true));
                });
            });

        using HttpClient client = factory.CreateClient();
        HttpResponseMessage healthResp = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, healthResp.StatusCode);
    }

    private static MediaController CreateController(
        IExecutableProbe? probe = null,
        IFfmpegMediaService? ffmpeg = null,
        IYtDlpResolverService? ytDlp = null,
        bool hasStarted = false)
    {
        var httpContext = new DefaultHttpContext();
        if (hasStarted)
        {
            httpContext.Features.Set<IHttpResponseFeature>(new StartedHttpResponseFeature());
        }
        httpContext.Response.Body = new MemoryStream();

        return new MediaController(
            probe ?? new StubProbe((_, _) => true),
            ffmpeg ?? new StubFfmpeg(),
            ytDlp ?? new StubYtDlp((_, _) => Task.FromResult<string?>("{}")),
            NullLogger<MediaController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext }
        };
    }

    private sealed class StubProbe(Func<string, string, bool> predicate) : IExecutableProbe
    {
        public Task<bool> IsAvailableAsync(string executable, string versionArgument, CancellationToken cancellationToken = default) =>
            Task.FromResult(predicate(executable, versionArgument));
    }

    private sealed class StubFfmpeg(
        Func<FrameStreamRequest, Stream, CancellationToken, Task>? onFrames = null,
        Func<AudioStreamRequest, Stream, CancellationToken, Task>? onAudio = null) : IFfmpegMediaService
    {
        public Task StreamFramesAsync(FrameStreamRequest request, Stream destination, CancellationToken cancellationToken = default) =>
            onFrames is not null ? onFrames(request, destination, cancellationToken) : Task.CompletedTask;

        public Task StreamAudioAsync(AudioStreamRequest request, Stream destination, CancellationToken cancellationToken = default) =>
            onAudio is not null ? onAudio(request, destination, cancellationToken) : Task.CompletedTask;
    }

    private sealed class StubYtDlp(Func<string, CancellationToken, Task<string?>> resolver) : IYtDlpResolverService
    {
        public Task<string?> ResolveMetadataJsonAsync(string videoId, CancellationToken cancellationToken = default) =>
            resolver(videoId, cancellationToken);
    }

    private sealed class StartedHttpResponseFeature : IHttpResponseFeature
    {
        public int StatusCode { get; set; } = StatusCodes.Status200OK;
        public string? ReasonPhrase { get; set; }
        public IHeaderDictionary Headers { get; set; } = new HeaderDictionary();
        public Stream Body { get; set; } = new MemoryStream();
        public bool HasStarted => true;
        public void OnStarting(Func<object, Task> callback, object state) { }
        public void OnCompleted(Func<object, Task> callback, object state) { }
    }
}
