using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;
using YoutubeAsciiBlazor.Models;

namespace YoutubeAsciiBlazor.Services;

/// <summary>
/// Local-process <see cref="IAudioTranscoder"/> that spawns <c>ffmpeg</c> on the host machine
/// when running standalone without the Aspire <c>mediaworker</c> container.
/// </summary>
public sealed class LocalAudioTranscoder : IAudioTranscoder
{
    private readonly ILogger<LocalAudioTranscoder>? _logger;

    /// <summary>
    /// Initializes a new <see cref="LocalAudioTranscoder"/> instance.
    /// </summary>
    /// <param name="logger">Optional logger for FFmpeg audio proxy diagnostics.</param>
    public LocalAudioTranscoder(ILogger<LocalAudioTranscoder>? logger = null)
    {
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task StreamMp3Async(
        VideoInfo video,
        TimeSpan startOffset,
        Stream output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(video);
        ArgumentNullException.ThrowIfNull(output);

        if (!video.HasAudio || string.IsNullOrWhiteSpace(video.AudioStreamUrl))
        {
            throw new InvalidOperationException("Video does not have a playable audio stream.");
        }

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

        if (startOffset > TimeSpan.FromMilliseconds(50))
        {
            psi.ArgumentList.Add("-ss");
            psi.ArgumentList.Add(startOffset.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture));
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
            process = Process.Start(psi)
                ?? throw new InvalidOperationException("Failed to start local ffmpeg process for audio streaming.");

            stderrTask = process.StandardError.ReadToEndAsync();
            cancelReg = cancellationToken.Register(static state =>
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

            await process.StandardOutput.BaseStream.CopyToAsync(output, 16384, cancellationToken).ConfigureAwait(false);
            await output.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await cancelReg.DisposeAsync().ConfigureAwait(false);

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
                    string stderr = await stderrTask.WaitAsync(waitCts.Token).ConfigureAwait(false);
                    if (!cancellationToken.IsCancellationRequested && !string.IsNullOrWhiteSpace(stderr))
                    {
                        _logger?.LogDebug("Local ffmpeg audio stderr for '{Title}': {Stderr}", video.Title, stderr.Trim());
                    }
                }
                catch
                {
                    // Ignore stderr drain timeout
                }
            }
        }
    }
}
