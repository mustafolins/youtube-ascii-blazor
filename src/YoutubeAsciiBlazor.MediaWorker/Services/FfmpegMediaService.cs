using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.Extensions.Options;
using YoutubeAsciiBlazor.MediaWorker.Models;

namespace YoutubeAsciiBlazor.MediaWorker.Services;

/// <summary>
/// Configuration options for the MediaWorker FFmpeg execution service.
/// </summary>
public sealed class FfmpegWorkerOptions
{
    /// <summary>Configuration section name (<c>Ffmpeg</c>) bound from application settings.</summary>
    public const string SectionName = "Ffmpeg";

    /// <summary>
    /// Hardware-accelerated decoding mode (<c>None</c>, <c>Auto</c>, <c>Cuda</c>, or <c>Vaapi</c>).
    /// Defaults to <c>None</c>.
    /// </summary>
    public string HardwareAcceleration { get; set; } = "None";
}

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

    private static readonly TimeSpan DefaultProbeTimeout = TimeSpan.FromSeconds(3);

    private readonly string _ffmpegExecutable;
    private readonly ILogger<FfmpegMediaService>? _logger;
    private readonly string _configuredHardwareAcceleration;
    private readonly Func<bool> _hasNvidiaDevice;
    private readonly Func<bool> _hasVaapiDevice;
    private readonly TimeSpan _probeTimeout;
    private readonly SemaphoreSlim _hwAccelProbeLock = new(1, 1);
    private bool _hwAccelProbed;
    private string? _detectedHardwareAcceleration;

    /// <summary>
    /// Initializes a new <see cref="FfmpegMediaService"/> instance.
    /// </summary>
    /// <param name="logger">Optional logger for FFmpeg execution and <c>stderr</c> diagnostics.</param>
    /// <param name="options">Optional FFmpeg worker configuration controlling hardware-accelerated decoding.</param>
    public FfmpegMediaService(
        ILogger<FfmpegMediaService>? logger = null,
        IOptions<FfmpegWorkerOptions>? options = null)
        : this("ffmpeg", logger, options)
    {
    }

    internal FfmpegMediaService(
        string ffmpegExecutable,
        ILogger<FfmpegMediaService>? logger = null,
        IOptions<FfmpegWorkerOptions>? options = null,
        Func<bool>? hasNvidiaDevice = null,
        Func<bool>? hasVaapiDevice = null,
        TimeSpan? probeTimeout = null)
    {
        _ffmpegExecutable = ffmpegExecutable;
        _logger = logger;
        _configuredHardwareAcceleration = NormalizeConfiguredMode(options?.Value.HardwareAcceleration);
        _hasNvidiaDevice = hasNvidiaDevice ?? DefaultHasNvidiaDevice;
        _hasVaapiDevice = hasVaapiDevice ?? DefaultHasVaapiDevice;
        _probeTimeout = probeTimeout ?? DefaultProbeTimeout;
    }

    private static bool DefaultHasNvidiaDevice() =>
        OperatingSystem.IsWindows() ||
        (OperatingSystem.IsLinux() && File.Exists("/dev/nvidia0"));

    private static bool DefaultHasVaapiDevice() =>
        OperatingSystem.IsLinux() && File.Exists("/dev/dri/renderD128");

    /// <summary>
    /// Builds the ordered FFmpeg CLI argument list for streaming scaled raw RGB24 video frames.
    /// </summary>
    /// <param name="request">Frame stream parameters including source URL, synthetic flag, target dimensions, FPS, seek offset, and headers.</param>
    /// <returns>The ordered list of arguments to pass to <c>ffmpeg</c>.</returns>
    public static IReadOnlyList<string> BuildFrameArguments(FrameStreamRequest request) =>
        BuildFrameArguments(request, hardwareAcceleration: null);

    /// <summary>
    /// Builds the ordered FFmpeg CLI argument list for streaming scaled raw RGB24 video frames
    /// with optional hardware-accelerated decoding.
    /// </summary>
    /// <param name="request">Frame stream parameters including source URL, synthetic flag, target dimensions, FPS, seek offset, and headers.</param>
    /// <param name="hardwareAcceleration">
    /// Optional resolved hardware acceleration backend (<c>cuda</c> or <c>vaapi</c>).
    /// Ignored for synthetic <c>lavfi</c> streams; <see langword="null"/>, <c>none</c>, or <c>auto</c> emit no <c>-hwaccel</c> flag.
    /// </param>
    /// <returns>The ordered list of arguments to pass to <c>ffmpeg</c>.</returns>
    public static IReadOnlyList<string> BuildFrameArguments(
        FrameStreamRequest request,
        string? hardwareAcceleration)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.StreamUrl);

        int columns = Math.Clamp(request.Columns, MinColumns, MaxColumns);
        int rows = Math.Clamp(request.Rows, MinRows, MaxRows);
        int safeFps = Math.Clamp(request.TargetFps, MinFps, MaxFps);
        double safeOffset = SanitizeSeekOffset(request.StartOffsetSeconds);
        string? resolvedHwAccel = NormalizeResolvedBackend(hardwareAcceleration);

        var args = new List<string>(34)
        {
            "-hide_banner",
            "-loglevel",
            "error",
            "-nostdin"
        };

        if (request.IsSyntheticDemo || request.RealTimePacing)
        {
            args.Add("-re");
        }

        if (request.IsSyntheticDemo)
        {
            args.Add("-f");
            args.Add("lavfi");
            args.Add("-i");
            args.Add(request.StreamUrl);
        }
        else
        {
            if (resolvedHwAccel is not null)
            {
                args.Add("-hwaccel");
                args.Add(resolvedHwAccel);
            }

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
    /// Parses the output of <c>ffmpeg -hide_banner -hwaccels</c> and selects the highest-priority
    /// hardware decoder available on the host.
    /// </summary>
    /// <param name="hwaccelsOutput">Raw stdout text returned by <c>ffmpeg -hide_banner -hwaccels</c>.</param>
    /// <param name="hasNvidiaDevice">Whether an NVIDIA GPU device is accessible on the host.</param>
    /// <param name="hasVaapiDevice">Whether a VAAPI DRM render node is accessible on the host.</param>
    /// <returns>
    /// <c>"cuda"</c> if CUDA is supported and <paramref name="hasNvidiaDevice"/> is <see langword="true"/>;
    /// otherwise <c>"vaapi"</c> if VAAPI is supported and <paramref name="hasVaapiDevice"/> is <see langword="true"/>;
    /// otherwise <see langword="null"/>.
    /// </returns>
    public static string? ParseBestHwAccel(
        string? hwaccelsOutput,
        bool hasNvidiaDevice,
        bool hasVaapiDevice)
    {
        if (string.IsNullOrWhiteSpace(hwaccelsOutput))
        {
            return null;
        }

        bool supportsCuda = false;
        bool supportsVaapi = false;

        foreach (string line in hwaccelsOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (line.Equals("cuda", StringComparison.OrdinalIgnoreCase))
            {
                supportsCuda = true;
            }
            else if (line.Equals("vaapi", StringComparison.OrdinalIgnoreCase))
            {
                supportsVaapi = true;
            }
        }

        if (supportsCuda && hasNvidiaDevice)
        {
            return "cuda";
        }

        if (supportsVaapi && hasVaapiDevice)
        {
            return "vaapi";
        }

        return null;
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
    public async Task StreamFramesAsync(
        FrameStreamRequest request,
        Stream destination,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(destination);

        int columns = Math.Clamp(request.Columns, MinColumns, MaxColumns);
        int rows = Math.Clamp(request.Rows, MinRows, MaxRows);
        int bufferSize = Math.Max(4096, columns * rows * 3);

        string? activeHwAccel = await ResolveHardwareAccelerationAsync(request.IsSyntheticDemo, cancellationToken)
            .ConfigureAwait(false);
        IReadOnlyList<string> arguments = BuildFrameArguments(request, activeHwAccel);

        StreamAttemptResult attempt = await StreamFfmpegOutputAsync(
            arguments,
            bufferSize,
            destination,
            "video frames",
            inspectExitOnZeroBytes: activeHwAccel is not null,
            cancellationToken).ConfigureAwait(false);

        if (activeHwAccel is not null &&
            attempt.BytesCopied == 0 &&
            attempt.ExitCode is not null and not 0 &&
            !cancellationToken.IsCancellationRequested)
        {
            string detail = string.IsNullOrWhiteSpace(attempt.Stderr)
                ? $"ffmpeg exited with code {attempt.ExitCode}."
                : attempt.Stderr.Trim();

            _logger?.LogWarning(
                "FFmpeg hardware-accelerated decoding ({HwAccel}) failed before emitting any frames (exit code {ExitCode}): {Detail}. Falling back to software decoding.",
                activeHwAccel,
                attempt.ExitCode,
                detail);

            IReadOnlyList<string> softwareArguments = BuildFrameArguments(request, hardwareAcceleration: null);
            await StreamFfmpegOutputAsync(
                softwareArguments,
                bufferSize,
                destination,
                "video frames",
                inspectExitOnZeroBytes: false,
                cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task StreamAudioAsync(
        AudioStreamRequest request,
        Stream destination,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(destination);

        IReadOnlyList<string> arguments = BuildAudioArguments(request);

        _ = await StreamFfmpegOutputAsync(
            arguments,
            AudioStreamBufferSize,
            destination,
            "audio mp3",
            inspectExitOnZeroBytes: false,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<StreamAttemptResult> StreamFfmpegOutputAsync(
        IReadOnlyList<string> arguments,
        int bufferSize,
        Stream destination,
        string operationLabel,
        bool inspectExitOnZeroBytes,
        CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo(_ffmpegExecutable)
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
        byte[] buffer = ArrayPool<byte>.Shared.Rent(bufferSize);
        long totalBytesCopied = 0;
        int? exitCode = null;
        string stderrText = string.Empty;
        bool stderrDrained = false;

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

            Stream stdout = process.StandardOutput.BaseStream;
            int bytesRead;
            while ((bytesRead = await stdout.ReadAsync(buffer.AsMemory(0, bufferSize), cancellationToken).ConfigureAwait(false)) > 0)
            {
                totalBytesCopied += bytesRead;
                await destination.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken).ConfigureAwait(false);
            }

            if (totalBytesCopied > 0)
            {
                await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            else if (inspectExitOnZeroBytes && !cancellationToken.IsCancellationRequested)
            {
                using var exitCts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                try
                {
                    await process.WaitForExitAsync(exitCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Process will be terminated in finally
                }

                if (process.HasExited)
                {
                    exitCode = process.ExitCode;
                }

                stderrText = await DrainStderrAsync(stderrTask).ConfigureAwait(false);
                stderrDrained = true;
            }

            return new StreamAttemptResult(totalBytesCopied, exitCode, stderrText);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
            await cancelReg.DisposeAsync().ConfigureAwait(false);
            ProcessTreeHelper.KillAndDispose(process);

            if (stderrTask is not null && !stderrDrained)
            {
                string stderr = await DrainStderrAsync(stderrTask).ConfigureAwait(false);
                if (!cancellationToken.IsCancellationRequested && !string.IsNullOrWhiteSpace(stderr))
                {
                    _logger?.LogDebug("ffmpeg {Operation} stderr: {Stderr}", operationLabel, stderr.Trim());
                }
            }
        }
    }

    private async Task<string?> ResolveHardwareAccelerationAsync(
        bool isSyntheticDemo,
        CancellationToken cancellationToken)
    {
        if (isSyntheticDemo)
        {
            return null;
        }

        if (_configuredHardwareAcceleration is "cuda" or "vaapi")
        {
            return _configuredHardwareAcceleration;
        }

        if (_configuredHardwareAcceleration != "auto")
        {
            return null;
        }

        if (Volatile.Read(ref _hwAccelProbed))
        {
            return Volatile.Read(ref _detectedHardwareAcceleration);
        }

        await _hwAccelProbeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _hwAccelProbed))
            {
                return Volatile.Read(ref _detectedHardwareAcceleration);
            }

            string? detected = await ProbeBestHwAccelAsync(cancellationToken).ConfigureAwait(false);
            Volatile.Write(ref _detectedHardwareAcceleration, detected);
            Volatile.Write(ref _hwAccelProbed, true);
            _logger?.LogInformation("FFmpeg hardware acceleration auto-detection selected {HwAccel}.", detected ?? "none");
            return detected;
        }
        finally
        {
            _hwAccelProbeLock.Release();
        }
    }

    private async Task<string?> ProbeBestHwAccelAsync(CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_probeTimeout);

        var psi = new ProcessStartInfo(_ffmpegExecutable)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("-hide_banner");
        psi.ArgumentList.Add("-hwaccels");

        Process? process = null;
        try
        {
            process = Process.Start(psi);
            if (process is null)
            {
                return null;
            }

            Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            Task<string> stderrTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);

            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            if (process.ExitCode != 0)
            {
                return null;
            }

            string output = await stdoutTask.ConfigureAwait(false);
            _ = await DrainStderrAsync(stderrTask).ConfigureAwait(false);

            bool hasNvidiaDevice = _hasNvidiaDevice();
            bool hasVaapiDevice = _hasVaapiDevice();

            return ParseBestHwAccel(output, hasNvidiaDevice, hasVaapiDevice);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "FFmpeg hardware acceleration probe failed; falling back to software decoding.");
            return null;
        }
        finally
        {
            ProcessTreeHelper.KillAndDispose(process);
        }
    }

    private static async Task<string> DrainStderrAsync(Task<string> stderrTask)
    {
        try
        {
            using var waitCts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            return await stderrTask.WaitAsync(waitCts.Token).ConfigureAwait(false);
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string NormalizeConfiguredMode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "none";
        }

        string trimmed = value.Trim();
        if (trimmed.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            return "auto";
        }

        if (trimmed.Equals("cuda", StringComparison.OrdinalIgnoreCase))
        {
            return "cuda";
        }

        if (trimmed.Equals("vaapi", StringComparison.OrdinalIgnoreCase))
        {
            return "vaapi";
        }

        return "none";
    }

    private static string? NormalizeResolvedBackend(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        string trimmed = value.Trim();
        if (trimmed.Equals("cuda", StringComparison.OrdinalIgnoreCase))
        {
            return "cuda";
        }

        if (trimmed.Equals("vaapi", StringComparison.OrdinalIgnoreCase))
        {
            return "vaapi";
        }

        return null;
    }

    private readonly record struct StreamAttemptResult(long BytesCopied, int? ExitCode, string Stderr);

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
