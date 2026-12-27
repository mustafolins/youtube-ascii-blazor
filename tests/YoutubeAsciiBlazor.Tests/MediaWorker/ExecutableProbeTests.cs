using System.Diagnostics;
using Xunit;
using YoutubeAsciiBlazor.MediaWorker.Services;

namespace YoutubeAsciiBlazor.Tests.MediaWorker;

public sealed class ExecutableProbeTests : IDisposable
{
    private readonly string _tempDir;

    public ExecutableProbeTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"exec-probe-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Ignore temp cleanup races
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task IsAvailableAsync_BlankExecutable_ThrowsArgumentException(string? executable)
    {
        var probe = new ExecutableProbe();

        await Assert.ThrowsAnyAsync<ArgumentException>(() =>
            probe.IsAvailableAsync(executable!, "-version"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task IsAvailableAsync_BlankVersionArgument_ThrowsArgumentException(string? versionArg)
    {
        var probe = new ExecutableProbe();

        await Assert.ThrowsAnyAsync<ArgumentException>(() =>
            probe.IsAvailableAsync("ffmpeg", versionArg!));
    }

    [Fact]
    public async Task IsAvailableAsync_ExecutableExitsZero_ReturnsTrue()
    {
        string script = CreateExecutableScript("ok.sh", """
            #!/bin/sh
            echo "version 1.0 ($1)"
            echo "diag" >&2
            exit 0
            """);

        var probe = new ExecutableProbe();
        bool available = await probe.IsAvailableAsync(script, "-version");

        Assert.True(available);
    }

    [Fact]
    public async Task IsAvailableAsync_ExecutableExitsNonZero_ReturnsFalse()
    {
        string script = CreateExecutableScript("fail.sh", """
            #!/bin/sh
            echo "error" >&2
            exit 1
            """);

        var probe = new ExecutableProbe();
        bool available = await probe.IsAvailableAsync(script, "-version");

        Assert.False(available);
    }

    [Fact]
    public async Task IsAvailableAsync_MissingExecutable_ReturnsFalse()
    {
        var probe = new ExecutableProbe();
        bool available = await probe.IsAvailableAsync(
            Path.Combine(_tempDir, "does-not-exist-binary"),
            "-version");

        Assert.False(available);
    }

    [Fact]
    public async Task IsAvailableAsync_SlowExecutableTimesOut_ReturnsFalse()
    {
        string script = CreateExecutableScript("slow.sh", """
            #!/bin/sh
            sleep 5
            exit 0
            """);

        var probe = new ExecutableProbe(TimeSpan.FromMilliseconds(150));
        bool available = await probe.IsAvailableAsync(script, "-version");

        Assert.False(available);
    }

    [Fact]
    public async Task IsAvailableAsync_CallerCancels_ThrowsOperationCanceledException()
    {
        string script = CreateExecutableScript("cancel.sh", """
            #!/bin/sh
            sleep 5
            exit 0
            """);

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(120));
        var probe = new ExecutableProbe(TimeSpan.FromSeconds(5));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            probe.IsAvailableAsync(script, "-version", cts.Token));
    }

    [Fact]
    public void ProcessTreeHelper_KillAndDispose_HandlesNullExitedRunningAndDisposedProcesses()
    {
        // Null process is a no-op
        ProcessTreeHelper.KillAndDispose(null);

        // Running process gets killed by Kill() and cleaned up by KillAndDispose()
        string slowScript = CreateExecutableScript("sleep_kill.sh", """
            #!/bin/sh
            sleep 10
            """);

        Process running1 = Process.Start(new ProcessStartInfo(slowScript)
        {
            UseShellExecute = false,
            CreateNoWindow = true
        })!;
        ProcessTreeHelper.Kill(running1);
        running1.WaitForExit(2000);
        Assert.True(running1.HasExited);
        // Calling Kill on already-exited and then disposed process does not throw
        ProcessTreeHelper.Kill(running1);
        ProcessTreeHelper.KillAndDispose(running1);
        ProcessTreeHelper.Kill(running1);

        // Running process passed directly to KillAndDispose() gets killed and disposed
        Process running2 = Process.Start(new ProcessStartInfo(slowScript)
        {
            UseShellExecute = false,
            CreateNoWindow = true
        })!;
        ProcessTreeHelper.KillAndDispose(running2);
    }

    private string CreateExecutableScript(string name, string content)
    {
        string path = Path.Combine(_tempDir, name);
        File.WriteAllText(path, content.Replace("\r\n", "\n") + "\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return path;
    }
}
