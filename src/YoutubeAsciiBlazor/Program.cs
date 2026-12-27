using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using YoutubeAsciiBlazor.Components;
using YoutubeAsciiBlazor.Models;
using YoutubeAsciiBlazor.Services;
using YoutubeAsciiBlazor.ViewModels;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services.AddSignalR(options =>
{
    options.MaximumReceiveMessageSize = 512 * 1024;
});

// Disable standard resilience timeouts (10s/30s) so long-running video/audio streams stay open indefinitely.
#pragma warning disable EXTEXP0001
builder.Services.AddHttpClient(MediaWorkerDefaults.HttpClientName, client =>
    {
        client.BaseAddress = new Uri(
            builder.Configuration["MediaWorker:BaseUrl"] ?? "http://mediaworker");
        client.Timeout = Timeout.InfiniteTimeSpan;
    })
    .RemoveAllResilienceHandlers()
    .AddServiceDiscovery();
#pragma warning restore EXTEXP0001

builder.Services.AddSingleton<IFfmpegFrameStream, RemoteMediaFrameStream>();
builder.Services.AddSingleton<IAudioTranscoder, RemoteAudioTranscoder>();

#pragma warning disable EXTEXP0001
builder.Services.AddHttpClient(SearchApiDefaults.HttpClientName, client =>
    {
        client.BaseAddress = new Uri(
            builder.Configuration["SearchApi:BaseUrl"] ?? "https+http://searchapi");
    })
    .RemoveAllResilienceHandlers()
    .AddServiceDiscovery()
    .AddStandardResilienceHandler(options =>
    {
        options.AttemptTimeout.Timeout = TimeSpan.FromSeconds(6);
        options.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(15);
        options.Retry.MaxRetryAttempts = 2;
    });
#pragma warning restore EXTEXP0001

builder.Services.AddSingleton<IYouTubeSearchService, RemoteYouTubeSearchClient>();

builder.Services.Configure<FrameBufferOptions>(
    builder.Configuration.GetSection(FrameBufferOptions.SectionName));

if (!string.IsNullOrWhiteSpace(builder.Configuration.GetConnectionString("framecache")))
{
    builder.AddRedisClient("framecache");
    builder.Services.AddSingleton<IFrameBufferStore, RedisFrameBufferStore>();
}
else
{
    builder.Services.AddSingleton<IFrameBufferStore, InMemoryFrameBufferStore>();
}

builder.Services.AddSingleton<IAsciiConverter, AsciiConverter>();
builder.Services.AddSingleton<IVideoSourceResolver>(sp => new YouTubeVideoSourceResolver(
    sp.GetService<ILogger<YouTubeVideoSourceResolver>>(),
    sp.GetRequiredService<IHttpClientFactory>()));
builder.Services.AddSingleton<IAudioStreamRegistry, AudioStreamRegistry>();
builder.Services.AddScoped<IAsciiPlaybackSession, AsciiPlaybackSession>();
builder.Services.AddScoped<IStudioBrowserInterop, StudioBrowserInterop>();
builder.Services.AddScoped<StudioViewModel>();

builder.Services.AddHealthChecks()
    .Add(new HealthCheckRegistration(
        "ffmpeg",
        sp => new FfmpegBackendHealthCheck(sp.GetRequiredService<IFfmpegFrameStream>()),
        failureStatus: HealthStatus.Degraded,
        tags: null))
    .Add(new HealthCheckRegistration(
        "searchapi",
        sp => new SearchApiBackendHealthCheck(sp.GetRequiredService<IYouTubeSearchService>()),
        failureStatus: HealthStatus.Degraded,
        tags: null));

var app = builder.Build();

app.MapDefaultEndpoints();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

app.UseAntiforgery();

app.MapGet("/api/audio/{token}", async (
    string token,
    double? t,
    IAudioStreamRegistry registry,
    IAudioTranscoder audioTranscoder,
    HttpContext httpContext,
    ILoggerFactory loggerFactory) =>
{
    if (!registry.TryGet(token, out VideoInfo? video) ||
        video is null ||
        !video.HasAudio ||
        string.IsNullOrWhiteSpace(video.AudioStreamUrl))
    {
        return Results.NotFound();
    }

    ILogger logger = loggerFactory.CreateLogger("AudioStreamEndpoint");
    CancellationToken ct = httpContext.RequestAborted;
    TimeSpan startOffset = t is { } startSeconds && !double.IsNaN(startSeconds) && !double.IsInfinity(startSeconds) && startSeconds > 0.05
        ? TimeSpan.FromSeconds(startSeconds)
        : TimeSpan.Zero;

    try
    {
        httpContext.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        httpContext.Response.StatusCode = StatusCodes.Status200OK;
        httpContext.Response.ContentType = "audio/mpeg";
        httpContext.Response.Headers.CacheControl = "no-store";
        httpContext.Response.Headers.XContentTypeOptions = "nosniff";

        await audioTranscoder.StreamMp3Async(video, startOffset, httpContext.Response.Body, ct);
    }
    catch (OperationCanceledException)
    {
        // Normal when client pauses, seeks, stops, or disconnects
    }
    catch (IOException)
    {
        // Normal when client closes audio stream connection
    }
    catch (Exception ex)
    {
        logger.LogWarning(ex, "Audio stream proxy failed for '{Title}'.", video.Title);
        if (!httpContext.Response.HasStarted)
        {
            return Results.StatusCode(StatusCodes.Status500InternalServerError);
        }
    }

    return Results.Empty;
});

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();

file sealed class FfmpegBackendHealthCheck(IFfmpegFrameStream frameStream) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        bool available = await frameStream.IsFfmpegAvailableAsync(cancellationToken).ConfigureAwait(false);
        return available
            ? HealthCheckResult.Healthy("Containerized mediaworker FFmpeg backend is healthy.")
            : HealthCheckResult.Degraded("Containerized mediaworker FFmpeg backend is unreachable.");
    }
}

file sealed class SearchApiBackendHealthCheck(IYouTubeSearchService searchService) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        bool available = await searchService.IsAvailableAsync(cancellationToken).ConfigureAwait(false);
        return available
            ? HealthCheckResult.Healthy("Aspire searchapi sidecar is healthy.")
            : HealthCheckResult.Degraded("Aspire searchapi sidecar is unreachable.");
    }
}
