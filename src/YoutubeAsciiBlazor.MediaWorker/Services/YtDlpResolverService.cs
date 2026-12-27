using System.Diagnostics;
using System.Text.RegularExpressions;

namespace YoutubeAsciiBlazor.MediaWorker.Services;

/// <summary>
/// Validates YouTube video IDs and executes the containerized <c>yt-dlp</c> CLI with a 20-second timeout
/// and guaranteed process-tree teardown.
/// </summary>
public sealed partial class YtDlpResolverService : IYtDlpResolverService
{
    private static readonly TimeSpan DefaultResolveTimeout = TimeSpan.FromSeconds(20);
    private const string FormatSelector = "bestvideo[height<=480][height>=144]+bestaudio/best[height<=480]/worst";

    private readonly string _executablePath;
    private readonly TimeSpan _resolveTimeout;
    private readonly ILogger<YtDlpResolverService>? _logger;

    /// <summary>
    /// Initializes a new <see cref="YtDlpResolverService"/> instance.
    /// </summary>
    /// <param name="logger">Optional logger for <c>yt-dlp</c> execution warnings and diagnostics.</param>
    public YtDlpResolverService(ILogger<YtDlpResolverService>? logger = null)
        : this("yt-dlp", DefaultResolveTimeout, logger)
    {
    }

    internal YtDlpResolverService(
        string executablePath,
        TimeSpan resolveTimeout,
        ILogger<YtDlpResolverService>? logger = null)
    {
        _executablePath = executablePath;
        _resolveTimeout = resolveTimeout;
        _logger = logger;
    }

    /// <summary>
    /// Validates whether <paramref name="videoId"/> is a canonical 11-character YouTube video identifier.
    /// </summary>
    /// <param name="videoId">Candidate YouTube video identifier to validate.</param>
    /// <returns><see langword="true"/> if <paramref name="videoId"/> matches <c>^[A-Za-z0-9_-]{11}$</c> after trimming; otherwise <see langword="false"/>.</returns>
    public static bool IsValidVideoId(string? videoId) =>
        !string.IsNullOrWhiteSpace(videoId) &&
        VideoIdRegex().IsMatch(videoId.Trim());

    /// <inheritdoc />
    public async Task<string?> ResolveMetadataJsonAsync(
        string videoId,
        CancellationToken cancellationToken = default)
    {
        if (!IsValidVideoId(videoId))
        {
            throw new ArgumentException("A valid 11-character YouTube video ID is required.", nameof(videoId));
        }

        string normalizedId = videoId.Trim();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_resolveTimeout);

        var psi = new ProcessStartInfo(_executablePath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        psi.ArgumentList.Add("--no-playlist");
        psi.ArgumentList.Add("--no-warnings");
        psi.ArgumentList.Add("-f");
        psi.ArgumentList.Add(FormatSelector);
        psi.ArgumentList.Add("-J");
        psi.ArgumentList.Add($"https://www.youtube.com/watch?v={normalizedId}");

        Process? process = null;
        try
        {
            process = Process.Start(psi);
            if (process is null)
            {
                _logger?.LogWarning("Failed to start containerized yt-dlp process for {VideoId}.", normalizedId);
                return null;
            }

            Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            Task<string> stderrTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);

            await process.WaitForExitAsync(timeoutCts.Token);

            string stdout = await stdoutTask;
            string stderr = await stderrTask;

            if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(stdout))
            {
                _logger?.LogWarning("Containerized yt-dlp exited with code {ExitCode}: {Stderr}", process.ExitCode, stderr.Trim());
                return null;
            }

            return stdout;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Containerized yt-dlp resolution failed for {VideoId}.", normalizedId);
            return null;
        }
        finally
        {
            ProcessTreeHelper.KillAndDispose(process);
        }
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{11}$", RegexOptions.CultureInvariant)]
    private static partial Regex VideoIdRegex();
}
