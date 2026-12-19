using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace YoutubeAsciiBlazor.MediaWorker.Services;

/// <summary>
/// ASP.NET Core health check verifying that the containerized <c>ffmpeg</c> executable is available.
/// </summary>
public sealed class FfmpegHealthCheck : IHealthCheck
{
    private readonly IExecutableProbe _executableProbe;

    /// <summary>
    /// Initializes a new <see cref="FfmpegHealthCheck"/> backed by the given executable probe.
    /// </summary>
    /// <param name="executableProbe">Probe used to test <c>ffmpeg</c> availability.</param>
    public FfmpegHealthCheck(IExecutableProbe executableProbe)
    {
        ArgumentNullException.ThrowIfNull(executableProbe);
        _executableProbe = executableProbe;
    }

    /// <inheritdoc />
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        bool available = await _executableProbe.IsAvailableAsync("ffmpeg", "-version", cancellationToken);
        return available
            ? HealthCheckResult.Healthy("Containerized ffmpeg is available.")
            : HealthCheckResult.Unhealthy("ffmpeg was not found inside the mediaworker container.");
    }
}
