using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using YoutubeAsciiBlazor.Components;
using YoutubeAsciiBlazor.Models;
using YoutubeAsciiBlazor.Services;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services.AddSignalR(options =>
{
    options.MaximumReceiveMessageSize = 512 * 1024;
});

builder.Services.AddSingleton<IAsciiConverter, AsciiConverter>();
builder.Services.AddSingleton<IVideoSourceResolver, YouTubeVideoSourceResolver>();
builder.Services.AddSingleton<IFfmpegFrameStream, FfmpegFrameStream>();
builder.Services.AddSingleton<IAudioStreamRegistry, AudioStreamRegistry>();
builder.Services.AddScoped<IAsciiPlaybackSession, AsciiPlaybackSession>();

builder.Services.AddHealthChecks()
    .AddAsyncCheck("ffmpeg", async ct =>
    {
        var ffmpeg = new FfmpegFrameStream();
        return await ffmpeg.IsFfmpegAvailableAsync(ct)
            ? HealthCheckResult.Healthy("ffmpeg is available on PATH.")
            : HealthCheckResult.Degraded("ffmpeg was not found on PATH.");
    });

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

    var psi = new ProcessStartInfo("ffmpeg")
    {
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
        CreateNoWindow = true
    };

    psi.ArgumentList.Add("-hide_banner");
    psi.ArgumentList.Add("-loglevel");
    psi.ArgumentList.Add("error");
    psi.ArgumentList.Add("-nostdin");

    bool isHttp = video.AudioStreamUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                  video.AudioStreamUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    if (isHttp)
    {
        psi.ArgumentList.Add("-reconnect");
        psi.ArgumentList.Add("1");
        psi.ArgumentList.Add("-reconnect_streamed");
        psi.ArgumentList.Add("1");
        psi.ArgumentList.Add("-reconnect_delay_max");
        psi.ArgumentList.Add("2");
    }

    if (video.HttpHeaders is { Count: > 0 })
    {
        var sb = new StringBuilder();
        foreach (KeyValuePair<string, string> kvp in video.HttpHeaders)
        {
            if (!string.IsNullOrWhiteSpace(kvp.Key) && kvp.Value is not null)
            {
                sb.Append(kvp.Key).Append(": ").Append(kvp.Value).Append("\r\n");
            }
        }

        if (sb.Length > 0)
        {
            psi.ArgumentList.Add("-headers");
            psi.ArgumentList.Add(sb.ToString());
        }
    }

    if (t is { } startSeconds && !double.IsNaN(startSeconds) && !double.IsInfinity(startSeconds) && startSeconds > 0.05)
    {
        psi.ArgumentList.Add("-ss");
        psi.ArgumentList.Add(startSeconds.ToString("0.###", CultureInfo.InvariantCulture));
    }

    psi.ArgumentList.Add("-i");
    psi.ArgumentList.Add(video.AudioStreamUrl);
    psi.ArgumentList.Add("-vn");
    psi.ArgumentList.Add("-ac");
    psi.ArgumentList.Add("2");
    psi.ArgumentList.Add("-ar");
    psi.ArgumentList.Add("44100");
    psi.ArgumentList.Add("-c:a");
    psi.ArgumentList.Add("libmp3lame");
    psi.ArgumentList.Add("-b:a");
    psi.ArgumentList.Add("128k");
    psi.ArgumentList.Add("-f");
    psi.ArgumentList.Add("mp3");
    psi.ArgumentList.Add("pipe:1");

    Process? process = null;
    Task<string>? stderrTask = null;
    CancellationTokenRegistration cancelReg = default;

    try
    {
        process = Process.Start(psi);
        if (process is null)
        {
            logger.LogError("Failed to start ffmpeg audio proxy process for '{Title}'.", video.Title);
            return Results.StatusCode(StatusCodes.Status500InternalServerError);
        }

        stderrTask = process.StandardError.ReadToEndAsync();
        cancelReg = ct.Register(static state =>
        {
            var proc = (Process)state!;
            try
            {
                if (!proc.HasExited)
                {
                    proc.Kill(entireProcessTree: true);
                }
            }
            catch
            {
                // Ignore kill race
            }
        }, process);

        httpContext.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        httpContext.Response.StatusCode = StatusCodes.Status200OK;
        httpContext.Response.ContentType = "audio/mpeg";
        httpContext.Response.Headers.CacheControl = "no-store";
        httpContext.Response.Headers.XContentTypeOptions = "nosniff";

        await process.StandardOutput.BaseStream.CopyToAsync(httpContext.Response.Body, 16384, ct);
        await httpContext.Response.Body.FlushAsync(ct);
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
    finally
    {
        await cancelReg.DisposeAsync();

        if (process is not null)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(2000);
                }
            }
            catch
            {
                // Ignore kill race
            }
            finally
            {
                process.Dispose();
            }
        }

        if (stderrTask is not null)
        {
            try
            {
                using var waitCts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                string stderr = await stderrTask.WaitAsync(waitCts.Token);
                if (!ct.IsCancellationRequested && !string.IsNullOrWhiteSpace(stderr))
                {
                    logger.LogDebug("ffmpeg audio proxy stderr for '{Title}': {Stderr}", video.Title, stderr.Trim());
                }
            }
            catch
            {
                // Ignore stderr drain timeout
            }
        }
    }

    return Results.Empty;
});

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();
