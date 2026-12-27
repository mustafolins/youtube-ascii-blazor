using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using YoutubeAsciiBlazor.MediaWorker.Services;

namespace YoutubeAsciiBlazor.Tests.MediaWorker;

public sealed class YtDlpResolverServiceTests : IDisposable
{
    private readonly string _tempDir;

    public YtDlpResolverServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ytdlp-tests-{Guid.NewGuid():N}");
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
    [InlineData("short")]
    [InlineData("invalid!123")]
    public async Task ResolveMetadataJsonAsync_InvalidVideoId_ThrowsArgumentException(string? videoId)
    {
        var service = new YtDlpResolverService(NullLogger<YtDlpResolverService>.Instance);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.ResolveMetadataJsonAsync(videoId!));
    }

    [Fact]
    public async Task ResolveMetadataJsonAsync_ValidScript_PassesExpectedArgumentsAndReturnsStdout()
    {
        string argsFile = Path.Combine(_tempDir, "args.txt");
        string script = CreateExecutableScript("fake-ytdlp.sh", $$"""
            #!/bin/sh
            printf '%s\n' "$@" > "{{argsFile}}"
            printf '{"id":"dQw4w9WgXcQ","title":"Sample"}'
            exit 0
            """);

        var service = new YtDlpResolverService(
            script,
            TimeSpan.FromSeconds(5),
            NullLogger<YtDlpResolverService>.Instance);

        string? json = await service.ResolveMetadataJsonAsync("  dQw4w9WgXcQ  ");

        Assert.Equal("{\"id\":\"dQw4w9WgXcQ\",\"title\":\"Sample\"}", json);

        string[] recordedArgs = await File.ReadAllLinesAsync(argsFile);
        Assert.Equal(
            [
                "--no-playlist",
                "--no-warnings",
                "-f",
                "bestvideo[height<=480][height>=144]+bestaudio/best[height<=480]/worst",
                "-J",
                "https://www.youtube.com/watch?v=dQw4w9WgXcQ"
            ],
            recordedArgs);
    }

    [Fact]
    public async Task ResolveMetadataJsonAsync_NonZeroExitCode_ReturnsNull()
    {
        string script = CreateExecutableScript("fail-ytdlp.sh", """
            #!/bin/sh
            echo "ERROR: Video unavailable" >&2
            exit 1
            """);

        var service = new YtDlpResolverService(
            script,
            TimeSpan.FromSeconds(5),
            NullLogger<YtDlpResolverService>.Instance);

        string? result = await service.ResolveMetadataJsonAsync("dQw4w9WgXcQ");

        Assert.Null(result);
    }

    [Fact]
    public async Task ResolveMetadataJsonAsync_ZeroExitWithBlankStdout_ReturnsNull()
    {
        string script = CreateExecutableScript("empty-ytdlp.sh", """
            #!/bin/sh
            printf '   \n'
            exit 0
            """);

        var service = new YtDlpResolverService(
            script,
            TimeSpan.FromSeconds(5),
            NullLogger<YtDlpResolverService>.Instance);

        string? result = await service.ResolveMetadataJsonAsync("dQw4w9WgXcQ");

        Assert.Null(result);
    }

    [Fact]
    public async Task ResolveMetadataJsonAsync_MissingExecutable_ReturnsNull()
    {
        var service = new YtDlpResolverService(
            Path.Combine(_tempDir, "missing-yt-dlp"),
            TimeSpan.FromSeconds(5),
            NullLogger<YtDlpResolverService>.Instance);

        string? result = await service.ResolveMetadataJsonAsync("dQw4w9WgXcQ");

        Assert.Null(result);
    }

    [Fact]
    public async Task ResolveMetadataJsonAsync_ExceedsTimeout_KillsProcessAndReturnsNull()
    {
        string script = CreateExecutableScript("slow-ytdlp.sh", """
            #!/bin/sh
            sleep 5
            echo '{"id":"dQw4w9WgXcQ"}'
            """);

        var service = new YtDlpResolverService(
            script,
            TimeSpan.FromMilliseconds(150),
            NullLogger<YtDlpResolverService>.Instance);

        string? result = await service.ResolveMetadataJsonAsync("dQw4w9WgXcQ");

        Assert.Null(result);
    }

    [Fact]
    public async Task ResolveMetadataJsonAsync_CallerCancels_ThrowsOperationCanceledException()
    {
        string script = CreateExecutableScript("cancel-ytdlp.sh", """
            #!/bin/sh
            sleep 5
            echo '{"id":"dQw4w9WgXcQ"}'
            """);

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(120));
        var service = new YtDlpResolverService(
            script,
            TimeSpan.FromSeconds(5),
            NullLogger<YtDlpResolverService>.Instance);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.ResolveMetadataJsonAsync("dQw4w9WgXcQ", cts.Token));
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
