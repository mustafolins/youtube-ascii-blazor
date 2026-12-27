using System.Net;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Xunit;
using YoutubeAsciiBlazor.Components;
using YoutubeAsciiBlazor.Models;
using YoutubeAsciiBlazor.Services;
using YoutubeAsciiBlazor.ViewModels;

namespace YoutubeAsciiBlazor.Tests;

public sealed class WebFrontendHostTests
{
    [Fact]
    public async Task WebFrontendHost_DiHealthAndAudioProxyEndpoint_CoverAllBranches()
    {
        bool ffmpegHealthy = true;
        bool searchHealthy = true;
        TimeSpan? capturedOffset = null;
        Func<VideoInfo, TimeSpan, Stream, CancellationToken, Task>? audioHandler = null;

        await using var factory = new WebApplicationFactory<App>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<IFfmpegFrameStream>();
                    services.RemoveAll<IAudioTranscoder>();
                    services.RemoveAll<IYouTubeSearchService>();

                    services.AddSingleton<IFfmpegFrameStream>(new StubFrameStream(() => ffmpegHealthy));
                    services.AddSingleton<IAudioTranscoder>(new StubAudioTranscoder((video, offset, dest, ct) =>
                    {
                        capturedOffset = offset;
                        return audioHandler is not null
                            ? audioHandler(video, offset, dest, ct)
                            : Task.CompletedTask;
                    }));
                    services.AddSingleton<IYouTubeSearchService>(new StubSearchService(() => searchHealthy));
                });
            });

        // Verify DI registrations from Program.cs
        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            Assert.NotNull(scope.ServiceProvider.GetRequiredService<IAsciiConverter>());
            Assert.NotNull(scope.ServiceProvider.GetRequiredService<IVideoSourceResolver>());
            Assert.NotNull(scope.ServiceProvider.GetRequiredService<IAudioStreamRegistry>());
            Assert.NotNull(scope.ServiceProvider.GetRequiredService<IAsciiPlaybackSession>());
            Assert.NotNull(scope.ServiceProvider.GetRequiredService<IStudioBrowserInterop>());
            Assert.NotNull(scope.ServiceProvider.GetRequiredService<StudioViewModel>());

            IFrameBufferStore bufferStore = scope.ServiceProvider.GetRequiredService<IFrameBufferStore>();
            Assert.IsType<InMemoryFrameBufferStore>(bufferStore);
            Assert.False(bufferStore.IsDistributed);

            FrameBufferOptions bufferOptions = scope.ServiceProvider.GetRequiredService<IOptions<FrameBufferOptions>>().Value;
            Assert.Equal(15.0, bufferOptions.TargetBufferSeconds);
            Assert.Equal(0.75, bufferOptions.PreRollSeconds);
            Assert.Equal(0.5, bufferOptions.ResumeBufferSeconds);
        }

        using HttpClient client = factory.CreateClient();

        // /health healthy and degraded
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);

        ffmpegHealthy = false;
        searchHealthy = false;
        HttpResponseMessage degradedResp = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, degradedResp.StatusCode);
        Assert.Equal("Degraded", await degradedResp.Content.ReadAsStringAsync());

        // /api/audio/{token}: unknown token -> 404
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/audio/unknown")).StatusCode);

        IAudioStreamRegistry registry = factory.Services.GetRequiredService<IAudioStreamRegistry>();

        // Video without audio -> 404
        var silentVideo = new VideoInfo("demo://testsrc", "Silent", "Author", null, 320, 180, "testsrc2", true, "DemoLavfi");
        registry.Register("silent-tok", silentVideo);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/audio/silent-tok")).StatusCode);

        // Video with audio -> 200 audio/mpeg with seek offset
        var audioVideo = new VideoInfo(
            "https://example.com/v.mp4",
            "Track",
            "Artist",
            TimeSpan.FromSeconds(120),
            640,
            360,
            "https://example.com/v.mp4",
            false,
            "DirectUrl",
            AudioStreamUrl: "https://example.com/a.m4a");
        registry.Register("valid-tok", audioVideo);

        audioHandler = async (_, _, dest, ct) =>
            await dest.WriteAsync(Encoding.ASCII.GetBytes("ID3-AUDIO"), ct);

        HttpResponseMessage okAudio = await client.GetAsync("/api/audio/valid-tok?t=12.5");
        Assert.Equal(HttpStatusCode.OK, okAudio.StatusCode);
        Assert.Equal("audio/mpeg", okAudio.Content.Headers.ContentType?.MediaType);
        Assert.Equal("ID3-AUDIO", await okAudio.Content.ReadAsStringAsync());
        Assert.Equal(TimeSpan.FromSeconds(12.5), capturedOffset);

        // Small/invalid offset falls back to TimeSpan.Zero
        await client.GetAsync("/api/audio/valid-tok?t=0.01");
        Assert.Equal(TimeSpan.Zero, capturedOffset);

        // OperationCanceledException & IOException handled gracefully
        audioHandler = (_, _, _, _) => throw new OperationCanceledException();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/audio/valid-tok")).StatusCode);

        audioHandler = (_, _, _, _) => throw new IOException("closed");
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/audio/valid-tok")).StatusCode);

        // Unhandled exception before response starts -> 500
        audioHandler = (_, _, _, _) => throw new InvalidOperationException("transcode failed");
        Assert.Equal(HttpStatusCode.InternalServerError, (await client.GetAsync("/api/audio/valid-tok")).StatusCode);
    }

    [Fact]
    public async Task WebFrontendHost_ProductionEnvironment_StartsCleanly()
    {
        await using var factory = new WebApplicationFactory<App>()
            .WithWebHostBuilder(builder => builder.UseEnvironment("Production"));

        using HttpClient client = factory.CreateClient();
        HttpResponseMessage resp = await client.GetAsync("/api/audio/missing");

        Assert.Equal(HttpStatusCode.NotFound, resp.StatusCode);
    }

    [Fact]
    public async Task WebFrontendHost_WithFrameCacheConnectionString_RegistersRedisFrameBufferStore()
    {
        await using var factory = new WebApplicationFactory<App>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.UseSetting("ConnectionStrings:framecache", "localhost:6379,abortConnect=false,connectTimeout=100");
            });

        IFrameBufferStore store = factory.Services.GetRequiredService<IFrameBufferStore>();
        Assert.IsType<RedisFrameBufferStore>(store);
        Assert.True(store.IsDistributed);
    }

    private sealed class StubFrameStream(Func<bool> isHealthy) : IFfmpegFrameStream
    {
        public Task<bool> IsFfmpegAvailableAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(isHealthy());

        public IAsyncEnumerable<RawVideoFrame> StreamFramesAsync(
            VideoInfo video, int columns, int rows, int targetFps, TimeSpan startOffset = default, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class StubAudioTranscoder(Func<VideoInfo, TimeSpan, Stream, CancellationToken, Task> stream) : IAudioTranscoder
    {
        public Task StreamMp3Async(VideoInfo video, TimeSpan startOffset, Stream destination, CancellationToken cancellationToken = default) =>
            stream(video, startOffset, destination, cancellationToken);
    }

    private sealed class StubSearchService(Func<bool> isHealthy) : IYouTubeSearchService
    {
        public bool IsConfigured => true;
        public Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default) => Task.FromResult(isHealthy());
        public Task<YouTubeSearchResult> SearchAsync(string query, YouTubeSearchOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
