using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using YoutubeAsciiBlazor.Models;

namespace YoutubeAsciiBlazor.Services;

/// <summary>
/// Spawns <c>ffmpeg</c> subprocesses to decode video sources into real-time paced raw RGB24 frames
/// using pooled buffers and guaranteed process-tree cleanup on cancellation.
/// </summary>
/// <remarks>
/// Initializes a new <see cref="FfmpegFrameStream"/> instance.
/// </remarks>
/// <param name="logger">Optional logger for FFmpeg diagnostics and stderr output.</param>
/// <param name="options">Optional FFmpeg configuration controlling hardware-accelerated decoding.</param>
public sealed class FfmpegFrameStream(
    ILogger<FfmpegFrameStream>? logger = null,
    IOptions<FfmpegOptions>? options = null) : IFfmpegFrameStream
{
    private readonly ILogger<FfmpegFrameStream>? _logger = logger;
    private readonly FfmpegHardwareAcceleration _configuredHwAccel =
        options?.Value.HardwareAcceleration ?? FfmpegHardwareAcceleration.None;
    private readonly SemaphoreSlim _hwAccelProbeLock = new(1, 1);
    private int _detectedHwAccel = -1;

    /// <inheritdoc />
    public async Task<bool> IsFfmpegAvailableAsync(CancellationToken cancellationToken = default)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));

        var psi = new ProcessStartInfo("ffmpeg")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("-version");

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

            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            return process.ExitCode == 0;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "FFmpeg availability check failed.");
            return false;
        }
        finally
        {
            KillAndDisposeProcess(process);
        }
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<RawVideoFrame> StreamFramesAsync(
        VideoInfo video,
        int columns,
        int rows,
        int targetFps,
        TimeSpan startOffset,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(video);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(columns);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rows);

        int safeFps = Math.Clamp(targetFps, 1, 60);
        int frameByteCount = columns * rows * 3;
        TimeSpan safeOffset = startOffset > TimeSpan.Zero ? startOffset : TimeSpan.Zero;

        FfmpegHardwareAcceleration activeHwAccel = await ResolveHardwareAccelerationAsync(video.IsSyntheticDemo, cancellationToken)
            .ConfigureAwait(false);

        while (true)
        {
            ProcessStartInfo psi = BuildProcessStartInfo(video, columns, rows, safeFps, safeOffset, activeHwAccel);

            Process? process = null;
            Task<string>? stderrTask = null;
            CancellationTokenRegistration cancelReg = default;
            bool retryWithSoftware = false;

            try
            {
                process = Process.Start(psi)
                    ?? throw new InvalidOperationException("Failed to launch ffmpeg process.");

                stderrTask = ReadStderrAsync(process.StandardError);
                cancelReg = cancellationToken.Register(static state => KillProcessSafely((Process)state!), process);

                Stream stdout = process.StandardOutput.BaseStream;
                long frameIndex = 0;
                TimeSpan frameInterval = TimeSpan.FromSeconds(1.0 / safeFps);

                while (!cancellationToken.IsCancellationRequested)
                {
                    byte[] buffer = ArrayPool<byte>.Shared.Rent(frameByteCount);
                    bool ownershipTransferred = false;

                    try
                    {
                        bool readOk = await ReadFrameExactAsync(stdout, buffer.AsMemory(0, frameByteCount), cancellationToken)
                            .ConfigureAwait(false);

                        if (!readOk)
                        {
                            break;
                        }

                        TimeSpan timestamp = safeOffset + TimeSpan.FromTicks(frameIndex * frameInterval.Ticks);
                        frameIndex++;

                        var frame = new RawVideoFrame(
                            buffer: buffer,
                            length: frameByteCount,
                            columns: columns,
                            rows: rows,
                            timestamp: timestamp,
                            returnAction: static b => ArrayPool<byte>.Shared.Return(b));

                        ownershipTransferred = true;
                        yield return frame;
                    }
                    finally
                    {
                        if (!ownershipTransferred)
                        {
                            ArrayPool<byte>.Shared.Return(buffer);
                        }
                    }
                }

                if (!cancellationToken.IsCancellationRequested)
                {
                    using var exitCts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    try
                    {
                        await process.WaitForExitAsync(exitCts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        // Will be killed in finally
                    }

                    string stderr = stderrTask is not null ? await AwaitStderrSafelyAsync(stderrTask).ConfigureAwait(false) : string.Empty;

                    if (frameIndex == 0 && process.HasExited && process.ExitCode != 0)
                    {
                        string detail = string.IsNullOrWhiteSpace(stderr)
                            ? $"ffmpeg exited with code {process.ExitCode}."
                            : stderr.Trim();

                        if (activeHwAccel != FfmpegHardwareAcceleration.None)
                        {
                            _logger?.LogWarning(
                                "FFmpeg hardware-accelerated decoding ({HwAccel}) failed before emitting any frames (exit code {ExitCode}): {Detail}. Falling back to software decoding.",
                                activeHwAccel,
                                process.ExitCode,
                                detail);
                            retryWithSoftware = true;
                        }
                        else
                        {
                            throw new InvalidOperationException($"FFmpeg failed to decode video stream: {detail}");
                        }
                    }
                }
            }
            finally
            {
                await cancelReg.DisposeAsync().ConfigureAwait(false);
                KillAndDisposeProcess(process);

                if (stderrTask is not null)
                {
                    _ = await AwaitStderrSafelyAsync(stderrTask).ConfigureAwait(false);
                }
            }

            if (retryWithSoftware)
            {
                activeHwAccel = FfmpegHardwareAcceleration.None;
                continue;
            }

            yield break;
        }
    }

    /// <summary>
    /// Builds the ordered FFmpeg CLI argument list for streaming scaled raw RGB24 video frames.
    /// </summary>
    /// <param name="video">Resolved video metadata and stream endpoint.</param>
    /// <param name="columns">Target width in pixels (ASCII columns).</param>
    /// <param name="rows">Target height in pixels (ASCII rows).</param>
    /// <param name="targetFps">Target output frame rate.</param>
    /// <param name="startOffset">Seek offset for non-synthetic streams.</param>
    /// <param name="hwAccel">
    /// Resolved hardware acceleration backend (<see cref="FfmpegHardwareAcceleration.Cuda"/> or
    /// <see cref="FfmpegHardwareAcceleration.Vaapi"/>). Ignored for synthetic <c>lavfi</c> streams;
    /// <see cref="FfmpegHardwareAcceleration.None"/> and unresolved <see cref="FfmpegHardwareAcceleration.Auto"/>
    /// emit no <c>-hwaccel</c> flag.
    /// </param>
    /// <returns>The ordered list of arguments to pass to <c>ffmpeg</c>.</returns>
    public static IReadOnlyList<string> BuildFrameArguments(
        VideoInfo video,
        int columns,
        int rows,
        int targetFps,
        TimeSpan startOffset,
        FfmpegHardwareAcceleration hwAccel = FfmpegHardwareAcceleration.None)
    {
        ArgumentNullException.ThrowIfNull(video);

        var args = new List<string>(32)
        {
            "-hide_banner",
            "-loglevel",
            "error",
            "-nostdin",
            "-re"
        };

        if (video.IsSyntheticDemo)
        {
            string lavfiSpec = video.StreamUrl.StartsWith("lavfi:", StringComparison.OrdinalIgnoreCase)
                ? video.StreamUrl["lavfi:".Length..]
                : video.StreamUrl;

            args.Add("-f");
            args.Add("lavfi");
            args.Add("-i");
            args.Add(lavfiSpec);
        }
        else
        {
            if (hwAccel == FfmpegHardwareAcceleration.Cuda)
            {
                args.Add("-hwaccel");
                args.Add("cuda");
            }
            else if (hwAccel == FfmpegHardwareAcceleration.Vaapi)
            {
                args.Add("-hwaccel");
                args.Add("vaapi");
            }

            bool isHttp = video.StreamUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                          video.StreamUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

            if (isHttp)
            {
                args.Add("-reconnect");
                args.Add("1");
                args.Add("-reconnect_streamed");
                args.Add("1");
                args.Add("-reconnect_delay_max");
                args.Add("2");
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
                    args.Add("-headers");
                    args.Add(sb.ToString());
                }
            }

            if (startOffset > TimeSpan.Zero)
            {
                args.Add("-ss");
                args.Add(startOffset.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture));
            }

            args.Add("-i");
            args.Add(video.StreamUrl);
        }

        args.Add("-an");
        args.Add("-sn");
        args.Add("-dn");
        args.Add("-vf");
        args.Add($"fps={targetFps},scale={columns}:{rows}:flags=bilinear");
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
    /// <see cref="FfmpegHardwareAcceleration.Cuda"/> if CUDA is supported and <paramref name="hasNvidiaDevice"/> is <see langword="true"/>;
    /// otherwise <see cref="FfmpegHardwareAcceleration.Vaapi"/> if VAAPI is supported and <paramref name="hasVaapiDevice"/> is <see langword="true"/>;
    /// otherwise <see cref="FfmpegHardwareAcceleration.None"/>.
    /// </returns>
    public static FfmpegHardwareAcceleration ParseBestHwAccel(
        string? hwaccelsOutput,
        bool hasNvidiaDevice,
        bool hasVaapiDevice)
    {
        if (string.IsNullOrWhiteSpace(hwaccelsOutput))
        {
            return FfmpegHardwareAcceleration.None;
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
            return FfmpegHardwareAcceleration.Cuda;
        }

        if (supportsVaapi && hasVaapiDevice)
        {
            return FfmpegHardwareAcceleration.Vaapi;
        }

        return FfmpegHardwareAcceleration.None;
    }

    internal static ProcessStartInfo BuildProcessStartInfo(
        VideoInfo video,
        int columns,
        int rows,
        int targetFps,
        TimeSpan startOffset,
        FfmpegHardwareAcceleration hwAccel = FfmpegHardwareAcceleration.None)
    {
        var psi = new ProcessStartInfo("ffmpeg")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        foreach (string arg in BuildFrameArguments(video, columns, rows, targetFps, startOffset, hwAccel))
        {
            psi.ArgumentList.Add(arg);
        }

        return psi;
    }

    private async Task<FfmpegHardwareAcceleration> ResolveHardwareAccelerationAsync(
        bool isSyntheticDemo,
        CancellationToken cancellationToken)
    {
        if (isSyntheticDemo)
        {
            return FfmpegHardwareAcceleration.None;
        }

        if (_configuredHwAccel != FfmpegHardwareAcceleration.Auto)
        {
            return _configuredHwAccel;
        }

        int cached = Volatile.Read(ref _detectedHwAccel);
        if (cached >= 0)
        {
            return (FfmpegHardwareAcceleration)cached;
        }

        await _hwAccelProbeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cached = Volatile.Read(ref _detectedHwAccel);
            if (cached >= 0)
            {
                return (FfmpegHardwareAcceleration)cached;
            }

            FfmpegHardwareAcceleration detected = await ProbeBestHwAccelAsync(cancellationToken).ConfigureAwait(false);
            Volatile.Write(ref _detectedHwAccel, (int)detected);
            _logger?.LogInformation("FFmpeg hardware acceleration auto-detection selected {HwAccel}.", detected);
            return detected;
        }
        finally
        {
            _hwAccelProbeLock.Release();
        }
    }

    private async Task<FfmpegHardwareAcceleration> ProbeBestHwAccelAsync(CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(3));

        var psi = new ProcessStartInfo("ffmpeg")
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
                return FfmpegHardwareAcceleration.None;
            }

            Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            Task<string> stderrTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);

            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            if (process.ExitCode != 0)
            {
                return FfmpegHardwareAcceleration.None;
            }

            string output = await stdoutTask.ConfigureAwait(false);
            _ = await AwaitStderrSafelyAsync(stderrTask).ConfigureAwait(false);

            bool hasNvidiaDevice = OperatingSystem.IsWindows() ||
                                   (OperatingSystem.IsLinux() && File.Exists("/dev/nvidia0"));
            bool hasVaapiDevice = OperatingSystem.IsLinux() && File.Exists("/dev/dri/renderD128");

            return ParseBestHwAccel(output, hasNvidiaDevice, hasVaapiDevice);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "FFmpeg hardware acceleration probe failed; falling back to software decoding.");
            return FfmpegHardwareAcceleration.None;
        }
        finally
        {
            KillAndDisposeProcess(process);
        }
    }

    private static async Task<bool> ReadFrameExactAsync(
        Stream stream,
        Memory<byte> destination,
        CancellationToken cancellationToken)
    {
        try
        {
            await stream.ReadExactlyAsync(destination, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (EndOfStreamException)
        {
            return false;
        }
    }

    private static async Task<string> ReadStderrAsync(StreamReader stderr)
    {
        try
        {
            var sb = new StringBuilder();
            char[] chunk = new char[1024];
            int read;
            while ((read = await stderr.ReadAsync(chunk, 0, chunk.Length).ConfigureAwait(false)) > 0)
            {
                if (sb.Length < 4096)
                {
                    int remaining = 4096 - sb.Length;
                    sb.Append(chunk, 0, Math.Min(read, remaining));
                }
            }

            return sb.ToString();
        }
        catch
        {
            return string.Empty;
        }
    }

    private static async Task<string> AwaitStderrSafelyAsync(Task<string> stderrTask)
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

    private static void KillProcessSafely(Process process)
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
            // Ignore race if process already exited or disposed
        }
    }

    private static void KillAndDisposeProcess(Process? process)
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
            // Ignore race if process already exited
        }
        finally
        {
            process.Dispose();
        }
    }
}
