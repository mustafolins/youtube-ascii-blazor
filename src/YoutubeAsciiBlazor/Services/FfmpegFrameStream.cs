using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Extensions.Logging;
using YoutubeAsciiBlazor.Models;

namespace YoutubeAsciiBlazor.Services;

/// <summary>
/// Spawns <c>ffmpeg</c> subprocesses to decode video sources into real-time paced raw RGB24 frames
/// using pooled buffers and guaranteed process-tree cleanup on cancellation.
/// </summary>
public sealed class FfmpegFrameStream : IFfmpegFrameStream
{
    private readonly ILogger<FfmpegFrameStream>? _logger;

    /// <summary>
    /// Initializes a new <see cref="FfmpegFrameStream"/> instance.
    /// </summary>
    /// <param name="logger">Optional logger for FFmpeg diagnostics and stderr output.</param>
    public FfmpegFrameStream(ILogger<FfmpegFrameStream>? logger = null)
    {
        _logger = logger;
    }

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

        ProcessStartInfo psi = BuildProcessStartInfo(video, columns, rows, safeFps, safeOffset);

        Process? process = null;
        Task<string>? stderrTask = null;
        CancellationTokenRegistration cancelReg = default;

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
                    throw new InvalidOperationException($"FFmpeg failed to decode video stream: {detail}");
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
    }

    private static ProcessStartInfo BuildProcessStartInfo(
        VideoInfo video,
        int columns,
        int rows,
        int targetFps,
        TimeSpan startOffset)
    {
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

        if (video.IsSyntheticDemo)
        {
            string lavfiSpec = video.StreamUrl.StartsWith("lavfi:", StringComparison.OrdinalIgnoreCase)
                ? video.StreamUrl["lavfi:".Length..]
                : video.StreamUrl;

            psi.ArgumentList.Add("-f");
            psi.ArgumentList.Add("lavfi");
            psi.ArgumentList.Add("-i");
            psi.ArgumentList.Add(lavfiSpec);
        }
        else
        {
            bool isHttp = video.StreamUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                          video.StreamUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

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

            if (startOffset > TimeSpan.Zero)
            {
                psi.ArgumentList.Add("-ss");
                psi.ArgumentList.Add(startOffset.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture));
            }

            psi.ArgumentList.Add("-i");
            psi.ArgumentList.Add(video.StreamUrl);
        }

        psi.ArgumentList.Add("-an");
        psi.ArgumentList.Add("-sn");
        psi.ArgumentList.Add("-dn");
        psi.ArgumentList.Add("-vf");
        psi.ArgumentList.Add($"fps={targetFps},scale={columns}:{rows}:flags=bilinear");
        psi.ArgumentList.Add("-pix_fmt");
        psi.ArgumentList.Add("rgb24");
        psi.ArgumentList.Add("-f");
        psi.ArgumentList.Add("rawvideo");
        psi.ArgumentList.Add("pipe:1");

        return psi;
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
