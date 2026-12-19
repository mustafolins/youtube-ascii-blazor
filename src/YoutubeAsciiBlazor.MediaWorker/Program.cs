using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using YoutubeAsciiBlazor.MediaWorker.Models;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();

builder.Services.AddHealthChecks()
    .AddAsyncCheck("ffmpeg", async ct =>
        await IsExecutableAvailableAsync("ffmpeg", "-version", ct)
            ? HealthCheckResult.Healthy("Containerized ffmpeg is available.")
            : HealthCheckResult.Unhealthy("ffmpeg was not found inside the mediaworker container."));

var app = builder.Build();

app.MapHealthChecks("/health");
app.MapDefaultEndpoints();

app.MapGet("/status", async (CancellationToken ct) =>
{
    bool ffmpegOk = await IsExecutableAvailableAsync("ffmpeg", "-version", ct);
    bool ytDlpOk = await IsExecutableAvailableAsync("yt-dlp", "--version", ct);
    return Results.Ok(new { ffmpegAvailable = ffmpegOk, ytDlpAvailable = ytDlpOk });
});

app.MapPost("/frames", async (
    FrameStreamRequest request,
    HttpContext httpContext,
    ILoggerFactory loggerFactory) =>
{
    if (string.IsNullOrWhiteSpace(request.StreamUrl))
    {
        return Results.BadRequest("StreamUrl is required.");
    }

    int columns = Math.Clamp(request.Columns, 40, 200);
    int rows = Math.Clamp(request.Rows, 16, 80);
    int safeFps = Math.Clamp(request.TargetFps, 1, 60);
    double safeOffset = !double.IsNaN(request.StartOffsetSeconds) && !double.IsInfinity(request.StartOffsetSeconds) && request.StartOffsetSeconds > 0.05
        ? request.StartOffsetSeconds
        : 0;

    ILogger logger = loggerFactory.CreateLogger("MediaWorker.Frames");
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
    psi.ArgumentList.Add("-re");

    if (request.IsSyntheticDemo)
    {
        psi.ArgumentList.Add("-f");
        psi.ArgumentList.Add("lavfi");
        psi.ArgumentList.Add("-i");
        psi.ArgumentList.Add(request.StreamUrl);
    }
    else
    {
        if (IsHttpUrl(request.StreamUrl))
        {
            psi.ArgumentList.Add("-reconnect");
            psi.ArgumentList.Add("1");
            psi.ArgumentList.Add("-reconnect_streamed");
            psi.ArgumentList.Add("1");
            psi.ArgumentList.Add("-reconnect_delay_max");
            psi.ArgumentList.Add("2");
        }

        AppendHeaders(psi, request.HttpHeaders);

        if (safeOffset > 0)
        {
            psi.ArgumentList.Add("-ss");
            psi.ArgumentList.Add(safeOffset.ToString("0.###", CultureInfo.InvariantCulture));
        }

        psi.ArgumentList.Add("-i");
        psi.ArgumentList.Add(request.StreamUrl);
    }

    psi.ArgumentList.Add("-an");
    psi.ArgumentList.Add("-sn");
    psi.ArgumentList.Add("-dn");
    psi.ArgumentList.Add("-vf");
    psi.ArgumentList.Add($"fps={safeFps},scale={columns}:{rows}:flags=bilinear");
    psi.ArgumentList.Add("-pix_fmt");
    psi.ArgumentList.Add("rgb24");
    psi.ArgumentList.Add("-f");
    psi.ArgumentList.Add("rawvideo");
    psi.ArgumentList.Add("pipe:1");

    return await StreamFfmpegOutputAsync(
        psi,
        contentType: "application/octet-stream",
        bufferSize: Math.Max(4096, columns * rows * 3),
        httpContext,
        logger,
        "video frames",
        ct);
});

app.MapPost("/audio", async (
    AudioStreamRequest request,
    HttpContext httpContext,
    ILoggerFactory loggerFactory) =>
{
    if (string.IsNullOrWhiteSpace(request.AudioStreamUrl))
    {
        return Results.BadRequest("AudioStreamUrl is required.");
    }

    ILogger logger = loggerFactory.CreateLogger("MediaWorker.Audio");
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

    if (IsHttpUrl(request.AudioStreamUrl))
    {
        psi.ArgumentList.Add("-reconnect");
        psi.ArgumentList.Add("1");
        psi.ArgumentList.Add("-reconnect_streamed");
        psi.ArgumentList.Add("1");
        psi.ArgumentList.Add("-reconnect_delay_max");
        psi.ArgumentList.Add("2");
    }

    AppendHeaders(psi, request.HttpHeaders);

    if (!double.IsNaN(request.StartOffsetSeconds) &&
        !double.IsInfinity(request.StartOffsetSeconds) &&
        request.StartOffsetSeconds > 0.05)
    {
        psi.ArgumentList.Add("-ss");
        psi.ArgumentList.Add(request.StartOffsetSeconds.ToString("0.###", CultureInfo.InvariantCulture));
    }

    psi.ArgumentList.Add("-i");
    psi.ArgumentList.Add(request.AudioStreamUrl);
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

    return await StreamFfmpegOutputAsync(
        psi,
        contentType: "audio/mpeg",
        bufferSize: 16384,
        httpContext,
        logger,
        "audio mp3",
        ct);
});

app.MapPost("/resolve/ytdlp", async (
    YtDlpResolveRequest request,
    CancellationToken ct,
    ILoggerFactory loggerFactory) =>
{
    if (string.IsNullOrWhiteSpace(request.VideoId) ||
        !Regex.IsMatch(request.VideoId.Trim(), "^[A-Za-z0-9_-]{11}$", RegexOptions.CultureInvariant))
    {
        return Results.BadRequest("A valid 11-character YouTube video ID is required.");
    }

    string videoId = request.VideoId.Trim();
    ILogger logger = loggerFactory.CreateLogger("MediaWorker.YtDlp");

    using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
    timeoutCts.CancelAfter(TimeSpan.FromSeconds(20));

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
    psi.ArgumentList.Add("bestvideo[height<=480][height>=144]+bestaudio/best[height<=480]/worst");
    psi.ArgumentList.Add("-J");
    psi.ArgumentList.Add($"https://www.youtube.com/watch?v={videoId}");

    Process? process = null;
    try
    {
        process = Process.Start(psi);
        if (process is null)
        {
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }

        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
        Task<string> stderrTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);

        await process.WaitForExitAsync(timeoutCts.Token);

        string stdout = await stdoutTask;
        string stderr = await stderrTask;

        if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(stdout))
        {
            logger.LogWarning("Containerized yt-dlp exited with code {ExitCode}: {Stderr}", process.ExitCode, stderr.Trim());
            return Results.StatusCode(StatusCodes.Status502BadGateway);
        }

        return Results.Content(stdout, "application/json");
    }
    catch (OperationCanceledException) when (ct.IsCancellationRequested)
    {
        return Results.Empty;
    }
    catch (Exception ex)
    {
        logger.LogWarning(ex, "Containerized yt-dlp resolution failed for {VideoId}.", videoId);
        return Results.StatusCode(StatusCodes.Status502BadGateway);
    }
    finally
    {
        KillAndDisposeProcess(process);
    }
});

app.Run();

static bool IsHttpUrl(string url) =>
    url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
    url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

static void AppendHeaders(ProcessStartInfo psi, IReadOnlyDictionary<string, string>? headers)
{
    if (headers is not { Count: > 0 })
    {
        return;
    }

    var sb = new StringBuilder();
    foreach (KeyValuePair<string, string> kvp in headers)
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

static async Task<IResult> StreamFfmpegOutputAsync(
    ProcessStartInfo psi,
    string contentType,
    int bufferSize,
    HttpContext httpContext,
    ILogger logger,
    string operationLabel,
    CancellationToken ct)
{
    Process? process = null;
    Task<string>? stderrTask = null;
    CancellationTokenRegistration cancelReg = default;

    try
    {
        process = Process.Start(psi);
        if (process is null)
        {
            logger.LogError("Failed to spawn ffmpeg process for {Operation}.", operationLabel);
            return Results.StatusCode(StatusCodes.Status500InternalServerError);
        }

        stderrTask = process.StandardError.ReadToEndAsync();
        cancelReg = ct.Register(static state => KillProcess((Process)state!), process);

        httpContext.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        httpContext.Response.StatusCode = StatusCodes.Status200OK;
        httpContext.Response.ContentType = contentType;
        httpContext.Response.Headers.CacheControl = "no-store";
        httpContext.Response.Headers.XContentTypeOptions = "nosniff";

        await process.StandardOutput.BaseStream.CopyToAsync(httpContext.Response.Body, bufferSize, ct);
        await httpContext.Response.Body.FlushAsync(ct);
    }
    catch (OperationCanceledException)
    {
        // Normal when caller pauses, seeks, stops, or disconnects
    }
    catch (IOException)
    {
        // Normal when caller closes the streaming HTTP connection
    }
    catch (Exception ex)
    {
        logger.LogWarning(ex, "FFmpeg {Operation} stream failed.", operationLabel);
        if (!httpContext.Response.HasStarted)
        {
            return Results.StatusCode(StatusCodes.Status500InternalServerError);
        }
    }
    finally
    {
        await cancelReg.DisposeAsync();
        KillAndDisposeProcess(process);

        if (stderrTask is not null)
        {
            try
            {
                using var waitCts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                string stderr = await stderrTask.WaitAsync(waitCts.Token);
                if (!ct.IsCancellationRequested && !string.IsNullOrWhiteSpace(stderr))
                {
                    logger.LogDebug("ffmpeg {Operation} stderr: {Stderr}", operationLabel, stderr.Trim());
                }
            }
            catch
            {
                // Ignore stderr drain timeout
            }
        }
    }

    return Results.Empty;
}

static async Task<bool> IsExecutableAvailableAsync(string executable, string arg, CancellationToken ct)
{
    using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
    timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));

    var psi = new ProcessStartInfo(executable)
    {
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
        CreateNoWindow = true
    };
    psi.ArgumentList.Add(arg);

    Process? process = null;
    try
    {
        process = Process.Start(psi);
        if (process is null)
        {
            return false;
        }

        _ = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
        _ = process.StandardError.ReadToEndAsync(timeoutCts.Token);
        await process.WaitForExitAsync(timeoutCts.Token);
        return process.ExitCode == 0;
    }
    catch (OperationCanceledException) when (ct.IsCancellationRequested)
    {
        throw;
    }
    catch
    {
        return false;
    }
    finally
    {
        KillAndDisposeProcess(process);
    }
}

static void KillProcess(Process process)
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
        // Ignore kill race
    }
}

static void KillAndDisposeProcess(Process? process)
{
    if (process is null)
    {
        return;
    }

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
