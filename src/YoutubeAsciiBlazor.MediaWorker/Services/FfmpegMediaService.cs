using System.Diagnostics;
using System.Globalization;
using System.Text;
using YoutubeAsciiBlazor.MediaWorker.Models;

namespace YoutubeAsciiBlazor.MediaWorker.Services;

/// <summary>
/// Builds FFmpeg command-line pipelines and streams raw RGB24 video frames or transcoded MP3 audio
/// with guaranteed process-tree teardown and asynchronous <c>stderr</c> draining.
/// </summary>
public sealed class FfmpegMediaService : IFfmpegMediaService
{
    private const int MinColumns = 40;
    private const int MaxColumns = 200;
    private const int MinRows = 16;
    private const int MaxRows = 80;
    private const int MinFps = 1;
    private const int MaxFps = 60;
    private const double MinSeekOffsetSeconds = 0.05;
    private const int AudioStreamBufferSize = 16384;

    private readonly ILogger<FfmpegMediaService>? _logger;

    /// <summary>
    /// Initializes a new <see cref="FfmpegMediaService"/> instance.
    /// </summary>
    /// <param name="logger">Optional logger for FFmpeg execution and <c>stderr</c> diagnostics.</param>
    public FfmpegMediaService(ILogger<FfmpegMediaService>? logger = null)
    {
        _logger = logger;
    }

    /// <summary>
    /// Builds the ordered FFmpeg CLI argument list for streaming scaled raw RGB24 video frames.
    /// </summary>
    /// <param name="request">Frame stream parameters including source URL, synthetic flag, target dimensions, FPS, seek offset, and headers.</param>
    /// <returns>The ordered list of arguments to pass to <c>ffmpeg</c>.</returns>
    public static IReadOnlyList<string> BuildFrameArguments(FrameStreamRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.StreamUrl);

        int columns = Math.Clamp(request.Columns, MinColumns, MaxColumns);
        int rows = Math.Clamp(request.Rows, MinRows, MaxRows);
        int safeFps = Math.Clamp(request.TargetFps, MinFps, MaxFps);
        double safeOffset = SanitizeSeekOffset(request.StartOffsetSeconds);

        var args = new List<string>(32)
        {
            "-hide_banner",
            "-loglevel",
            "error",
            "-nostdin",
            "-re"
        };

        if (request.IsSyntheticDemo)
        {
            args.Add("-f");
            args.Add("lavfi");
            args.Add("-i");
            args.Add(request.StreamUrl);
        }
        else
        {
            if (IsHttpUrl(request.StreamUrl))
            {
                AppendHttpReconnectArguments(args);
            }

            AppendHeaders(args, request.HttpHeaders);

            if (safeOffset > 0)
            {
                args.Add("-ss");
                args.Add(safeOffset.ToString("0.###", CultureInfo.InvariantCulture));
            }

            args.Add("-i");
            args.Add(request.StreamUrl);
        }

        args.Add("-an");
        args.Add("-sn");
        args.Add("-dn");
        args.Add("-vf");
        args.Add($"fps={safeFps},scale={columns}:{rows}:flags=bilinear");
        args.Add("-pix_fmt");
        args.Add("rgb24");
        args.Add("-f");
        args.Add("rawvideo");
        args.Add("pipe:1");

        return args;
    }

    /// <summary>
    /// Builds the ordered FFmpeg CLI argument list for transcoding an audio source into a live MP3 stream.
    /// </summary>
    /// <param name="request">Audio stream parameters including source URL, seek offset, and optional HTTP headers.</param>
    /// <returns>The ordered list of arguments to pass to <c>ffmpeg</c>.</returns>
    public static IReadOnlyList<string> BuildAudioArguments(AudioStreamRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.AudioStreamUrl);

        double safeOffset = SanitizeSeekOffset(request.StartOffsetSeconds);

        var args = new List<string>(28)
        {
            "-hide_banner",
            "-loglevel",
            "error",
            "-nostdin"
        };

        if (IsHttpUrl(request.AudioStreamUrl))
        {
            AppendHttpReconnectArguments(args);
        }

        AppendHeaders(args, request.HttpHeaders);

        if (safeOffset > 0)
        {
            args.Add("-ss");
            args.Add(safeOffset.ToString("0.###", CultureInfo.InvariantCulture));
        }

        args.Add("-i");
        args.Add(request.AudioStreamUrl);
        args.Add("-vn");
        args.Add("-ac");
        args.Add("2");
        args.Add("-ar");
        args.Add("44100");
        args.Add("-c:a");
        args.Add("libmp3lame");
        args.Add("-b:a");
        args.Add("128k");
        args.Add("-f");
        args.Add("mp3");
        args.Add("pipe:1");

        return args;
    }

    /// <inheritdoc />
    public Task StreamFramesAsync(
        FrameStreamRequest request,
        Stream destination,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(destination);

        int columns = Math.Clamp(request.Columns, MinColumns, MaxColumns);
        int rows = Math.Clamp(request.Rows, MinRows, MaxRows);
        int bufferSize = Math.Max(4096, columns * rows * 3);
        IReadOnlyList<string> arguments = BuildFrameArguments(request);

        return StreamFfmpegOutputAsync(arguments, bufferSize, destination, "video frames", cancellationToken);
    }

    /// <inheritdoc />
    public Task StreamAudioAsync(
        AudioStreamRequest request,
        Stream destination,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(destination);

        IReadOnlyList<string> arguments = BuildAudioArguments(request);

        return StreamFfmpegOutputAsync(arguments, AudioStreamBufferSize, destination, "audio mp3", cancellationToken);
    }

    private async Task StreamFfmpegOutputAsync(
        IReadOnlyList<string> arguments,
        int bufferSize,
        Stream destination,
        string operationLabel,
        CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo("ffmpeg")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        foreach (string arg in arguments)
        {
            psi.ArgumentList.Add(arg);
        }

        Process? process = null;
        Task<string>? stderrTask = null;
        CancellationTokenRegistration cancelReg = default;

        try
        {
            process = Process.Start(psi);
            if (process is null)
            {
                _logger?.LogError("Failed to spawn ffmpeg process for {Operation}.", operationLabel);
                throw new InvalidOperationException($"Failed to spawn ffmpeg process for {operationLabel}.");
            }

            stderrTask = process.StandardError.ReadToEndAsync();
            cancelReg = cancellationToken.Register(static state => ProcessTreeHelper.Kill((Process)state!), process);

            await process.StandardOutput.BaseStream.CopyToAsync(destination, bufferSize, cancellationToken);
            await destination.FlushAsync(cancellationToken);
        }
        finally
        {
            await cancelReg.DisposeAsync();
            ProcessTreeHelper.KillAndDispose(process);

            if (stderrTask is not null)
            {
                try
                {
                    using var waitCts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                    string stderr = await stderrTask.WaitAsync(waitCts.Token);
                    if (!cancellationToken.IsCancellationRequested && !string.IsNullOrWhiteSpace(stderr))
                    {
                        _logger?.LogDebug("ffmpeg {Operation} stderr: {Stderr}", operationLabel, stderr.Trim());
                    }
                }
                catch
                {
                    // Ignore stderr drain timeout
                }
            }
        }
    }

    private static double SanitizeSeekOffset(double startOffsetSeconds) =>
        !double.IsNaN(startOffsetSeconds) &&
        !double.IsInfinity(startOffsetSeconds) &&
        startOffsetSeconds > MinSeekOffsetSeconds
            ? startOffsetSeconds
            : 0;

    private static bool IsHttpUrl(string url) =>
        url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
        url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    private static void AppendHttpReconnectArguments(List<string> args)
    {
        args.Add("-reconnect");
        args.Add("1");
        args.Add("-reconnect_streamed");
        args.Add("1");
        args.Add("-reconnect_delay_max");
        args.Add("2");
    }

    private static void AppendHeaders(List<string> args, IReadOnlyDictionary<string, string>? headers)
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
            args.Add("-headers");
            args.Add(sb.ToString());
        }
    }
}
