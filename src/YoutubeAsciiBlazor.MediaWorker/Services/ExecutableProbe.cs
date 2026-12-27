using System.Diagnostics;

namespace YoutubeAsciiBlazor.MediaWorker.Services;

/// <summary>
/// Probes container-installed CLI executables by running their version command with a bounded 5-second timeout
/// and guaranteed process-tree cleanup.
/// </summary>
public sealed class ExecutableProbe : IExecutableProbe
{
    private static readonly TimeSpan DefaultProbeTimeout = TimeSpan.FromSeconds(5);
    private readonly TimeSpan _probeTimeout;

    /// <summary>
    /// Initializes a new <see cref="ExecutableProbe"/> with the default 5-second timeout.
    /// </summary>
    public ExecutableProbe()
        : this(DefaultProbeTimeout)
    {
    }

    internal ExecutableProbe(TimeSpan probeTimeout)
    {
        _probeTimeout = probeTimeout;
    }

    /// <inheritdoc />
    public async Task<bool> IsAvailableAsync(
        string executable,
        string versionArgument,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executable);
        ArgumentException.ThrowIfNullOrWhiteSpace(versionArgument);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_probeTimeout);

        var psi = new ProcessStartInfo(executable)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add(versionArgument);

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
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return false;
        }
        finally
        {
            ProcessTreeHelper.KillAndDispose(process);
        }
    }
}

/// <summary>
/// Shared process-tree termination helpers to prevent orphaned child processes inside the worker container.
/// </summary>
internal static class ProcessTreeHelper
{
    /// <summary>
    /// Terminates <paramref name="process"/> and its entire child process tree if still running.
    /// </summary>
    internal static void Kill(Process process)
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
            // Ignore race if process already exited or was disposed
        }
    }

    /// <summary>
    /// Terminates <paramref name="process"/> and its child tree if still running, waits briefly for exit, and disposes it.
    /// </summary>
    internal static void KillAndDispose(Process? process)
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
