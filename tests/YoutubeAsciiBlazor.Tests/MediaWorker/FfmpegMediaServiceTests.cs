using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;
using YoutubeAsciiBlazor.MediaWorker.Models;
using YoutubeAsciiBlazor.MediaWorker.Services;

namespace YoutubeAsciiBlazor.Tests.MediaWorker;

public sealed class FfmpegMediaServiceTests : IDisposable
{
    private readonly string _tempDir;

    public FfmpegMediaServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ffmpeg-svc-tests-{Guid.NewGuid():N}");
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

    [Fact]
    public void BuildArguments_NullRequests_ThrowArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => FfmpegMediaService.BuildFrameArguments(null!));
        Assert.Throws<ArgumentNullException>(() => FfmpegMediaService.BuildAudioArguments(null!));
    }

    [Fact]
    public void BuildFrameArguments_NonHttpUrlAndBlankHeaders_OmitsReconnectAndHeaders()
    {
        var request = new FrameStreamRequest(
            StreamUrl: "/tmp/local-video.mp4",
            IsSyntheticDemo: false,
            Columns: 80,
            Rows: 24,
            TargetFps: 15,
            StartOffsetSeconds: 0,
            HttpHeaders: new Dictionary<string, string>
            {
                ["   "] = "ignored",
                ["X-Null"] = null!
            });

        IReadOnlyList<string> args = FfmpegMediaService.BuildFrameArguments(request);

        Assert.DoesNotContain("-reconnect", args);
        Assert.DoesNotContain("-headers", args);
        Assert.Contains("/tmp/local-video.mp4", args);
    }

    [Fact]
    public void BuildAudioArguments_NonHttpUrlAndEmptyHeaders_OmitsReconnectAndHeaders()
    {
        var request = new AudioStreamRequest(
            AudioStreamUrl: "/tmp/local-audio.m4a",
            StartOffsetSeconds: 0,
            HttpHeaders: new Dictionary<string, string>());

        IReadOnlyList<string> args = FfmpegMediaService.BuildAudioArguments(request);

        Assert.DoesNotContain("-reconnect", args);
        Assert.DoesNotContain("-headers", args);
        Assert.Contains("/tmp/local-audio.m4a", args);
    }

    [Fact]
    public async Task StreamMethods_NullArguments_ThrowArgumentNullException()
    {
        var service = new FfmpegMediaService();
        var frameReq = new FrameStreamRequest("testsrc2", true, 40, 16, 10);
        var audioReq = new AudioStreamRequest("https://example.com/a.mp3");

        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            service.StreamFramesAsync(null!, new MemoryStream()));
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            service.StreamFramesAsync(frameReq, null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            service.StreamAudioAsync(null!, new MemoryStream()));
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            service.StreamAudioAsync(audioReq, null!));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("None", false)]
    [InlineData("invalid-mode", false)]
    [InlineData("Cuda", true)]
    [InlineData("Vaapi", true)]
    public async Task StreamFramesAsync_ConfiguredHardwareMode_EmitsExpectedHwAccelAndStreamsBytes(
        string? configuredMode,
        bool expectHwAccel)
    {
        string argsFile = Path.Combine(_tempDir, $"args-{Guid.NewGuid():N}.txt");
        string script = CreateExecutableScript($"ffmpeg-{Guid.NewGuid():N}.sh", $"""
            #!/bin/sh
            printf '%s\n' "$@" > "{argsFile}"
            printf 'RGB24FRAMEBYTES'
            echo "non-fatal ffmpeg warning" >&2
            exit 0
            """);

        IOptions<FfmpegWorkerOptions>? opts = configuredMode is null
            ? null
            : Options.Create(new FfmpegWorkerOptions { HardwareAcceleration = configuredMode });

        var service = new FfmpegMediaService(
            script,
            NullLogger<FfmpegMediaService>.Instance,
            opts);

        using var dest = new MemoryStream();
        var request = new FrameStreamRequest(
            StreamUrl: "https://example.com/video.mp4",
            IsSyntheticDemo: false,
            Columns: 40,
            Rows: 16,
            TargetFps: 15);

        await service.StreamFramesAsync(request, dest);

        Assert.Equal("RGB24FRAMEBYTES", Encoding.ASCII.GetString(dest.ToArray()));
        string[] recorded = await File.ReadAllLinesAsync(argsFile);
        if (expectHwAccel)
        {
            Assert.Contains("-hwaccel", recorded);
            Assert.Contains(configuredMode!.ToLowerInvariant(), recorded);
        }
        else
        {
            Assert.DoesNotContain("-hwaccel", recorded);
        }
    }

    [Fact]
    public async Task StreamFramesAsync_SyntheticDemoWithCudaConfigured_SkipsHwAccel()
    {
        string argsFile = Path.Combine(_tempDir, "demo-args.txt");
        string script = CreateExecutableScript("ffmpeg-demo.sh", $"""
            #!/bin/sh
            printf '%s\n' "$@" > "{argsFile}"
            printf 'DEMO'
            exit 0
            """);

        var service = new FfmpegMediaService(
            script,
            NullLogger<FfmpegMediaService>.Instance,
            Options.Create(new FfmpegWorkerOptions { HardwareAcceleration = "Cuda" }));

        using var dest = new MemoryStream();
        var request = new FrameStreamRequest("testsrc2", IsSyntheticDemo: true, 40, 16, 15);

        await service.StreamFramesAsync(request, dest);

        Assert.Equal("DEMO", Encoding.ASCII.GetString(dest.ToArray()));
        string[] recorded = await File.ReadAllLinesAsync(argsFile);
        Assert.DoesNotContain("-hwaccel", recorded);
    }

    [Fact]
    public async Task StreamFramesAsync_AutoMode_ProbesOnceAndCachesCudaResult()
    {
        string probeCountFile = Path.Combine(_tempDir, "probe-count.txt");
        string argsFile = Path.Combine(_tempDir, "auto-args.txt");
        string script = CreateExecutableScript("ffmpeg-auto-cuda.sh", $"""
            #!/bin/sh
            for a in "$@"; do
              if [ "$a" = "-hwaccels" ]; then
                echo "1" >> "{probeCountFile}"
                printf 'Hardware acceleration methods:\ncuda\nvaapi\n'
                exit 0
              fi
            done
            printf '%s\n' "$@" > "{argsFile}"
            printf 'CUDAFRAMES'
            exit 0
            """);

        var service = new FfmpegMediaService(
            script,
            NullLogger<FfmpegMediaService>.Instance,
            Options.Create(new FfmpegWorkerOptions { HardwareAcceleration = "Auto" }),
            hasNvidiaDevice: () => true,
            hasVaapiDevice: () => true);

        var request = new FrameStreamRequest("https://example.com/v.mp4", false, 40, 16, 15);

        using var dest1 = new MemoryStream();
        using var dest2 = new MemoryStream();
        await service.StreamFramesAsync(request, dest1);
        await service.StreamFramesAsync(request, dest2);

        Assert.Equal("CUDAFRAMES", Encoding.ASCII.GetString(dest1.ToArray()));
        Assert.Equal("CUDAFRAMES", Encoding.ASCII.GetString(dest2.ToArray()));
        Assert.Single(await File.ReadAllLinesAsync(probeCountFile));

        string[] recorded = await File.ReadAllLinesAsync(argsFile);
        Assert.Contains("-hwaccel", recorded);
        Assert.Contains("cuda", recorded);
    }

    [Fact]
    public async Task StreamFramesAsync_AutoMode_ConcurrentCalls_ProbesOnlyOnce()
    {
        string probeCountFile = Path.Combine(_tempDir, "concurrent-probe.txt");
        string script = CreateExecutableScript("ffmpeg-auto-vaapi.sh", $"""
            #!/bin/sh
            for a in "$@"; do
              if [ "$a" = "-hwaccels" ]; then
                echo "1" >> "{probeCountFile}"
                sleep 0.1
                printf 'Hardware acceleration methods:\nvaapi\n'
                exit 0
              fi
            done
            printf 'VAAPIFRAMES'
            exit 0
            """);

        var service = new FfmpegMediaService(
            script,
            NullLogger<FfmpegMediaService>.Instance,
            Options.Create(new FfmpegWorkerOptions { HardwareAcceleration = "Auto" }),
            hasNvidiaDevice: () => false,
            hasVaapiDevice: () => true);

        var request = new FrameStreamRequest("https://example.com/v.mp4", false, 40, 16, 15);
        using var d1 = new MemoryStream();
        using var d2 = new MemoryStream();

        await Task.WhenAll(
            service.StreamFramesAsync(request, d1),
            service.StreamFramesAsync(request, d2));

        Assert.Equal("VAAPIFRAMES", Encoding.ASCII.GetString(d1.ToArray()));
        Assert.Equal("VAAPIFRAMES", Encoding.ASCII.GetString(d2.ToArray()));
        Assert.Single(await File.ReadAllLinesAsync(probeCountFile));
    }

    [Fact]
    public async Task StreamFramesAsync_AutoMode_ProbeExitsNonZero_FallsBackToSoftware()
    {
        string argsFile = Path.Combine(_tempDir, "probe-fail-args.txt");
        string script = CreateExecutableScript("ffmpeg-probe-fail.sh", $"""
            #!/bin/sh
            for a in "$@"; do
              if [ "$a" = "-hwaccels" ]; then
                exit 1
              fi
            done
            printf '%s\n' "$@" > "{argsFile}"
            printf 'SWFRAMES'
            exit 0
            """);

        var service = new FfmpegMediaService(
            script,
            NullLogger<FfmpegMediaService>.Instance,
            Options.Create(new FfmpegWorkerOptions { HardwareAcceleration = "Auto" }),
            hasNvidiaDevice: () => true,
            hasVaapiDevice: () => true);

        using var dest = new MemoryStream();
        await service.StreamFramesAsync(
            new FrameStreamRequest("https://example.com/v.mp4", false, 40, 16, 15),
            dest);

        Assert.Equal("SWFRAMES", Encoding.ASCII.GetString(dest.ToArray()));
        Assert.DoesNotContain("-hwaccel", await File.ReadAllLinesAsync(argsFile));
    }

    [Fact]
    public async Task StreamFramesAsync_AutoMode_ProbeThrowsBecauseBinaryMissing_FallsBackAndThenFailsStart()
    {
        var service = new FfmpegMediaService(
            Path.Combine(_tempDir, "missing-ffmpeg"),
            NullLogger<FfmpegMediaService>.Instance,
            Options.Create(new FfmpegWorkerOptions { HardwareAcceleration = "Auto" }));

        using var dest = new MemoryStream();
        await Assert.ThrowsAnyAsync<Exception>(() =>
            service.StreamFramesAsync(
                new FrameStreamRequest("https://example.com/v.mp4", false, 40, 16, 15),
                dest));
    }

    [Fact]
    public async Task StreamFramesAsync_AutoMode_CallerCancelsDuringProbe_ThrowsOperationCanceledException()
    {
        string script = CreateExecutableScript("ffmpeg-probe-slow.sh", """
            #!/bin/sh
            sleep 5
            exit 0
            """);

        var service = new FfmpegMediaService(
            script,
            NullLogger<FfmpegMediaService>.Instance,
            Options.Create(new FfmpegWorkerOptions { HardwareAcceleration = "Auto" }));

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(120));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.StreamFramesAsync(
                new FrameStreamRequest("https://example.com/v.mp4", false, 40, 16, 15),
                new MemoryStream(),
                cts.Token));
    }

    [Theory]
    [InlineData("CUDA driver init error")]
    [InlineData("")]
    public async Task StreamFramesAsync_HwAccelFailsWithZeroBytes_FallsBackToSoftwareDecoding(string stderrMessage)
    {
        string invocationsFile = Path.Combine(_tempDir, $"inv-{Guid.NewGuid():N}.txt");
        string script = CreateExecutableScript($"ffmpeg-fallback-{Guid.NewGuid():N}.sh", $"""
            #!/bin/sh
            has_hw=0
            for a in "$@"; do
              if [ "$a" = "-hwaccel" ]; then
                has_hw=1
              fi
            done
            echo "hw=$has_hw" >> "{invocationsFile}"
            if [ "$has_hw" = "1" ]; then
              if [ -n "{stderrMessage}" ]; then
                echo "{stderrMessage}" >&2
              fi
              exit 1
            fi
            printf 'SOFTWARE-FALLBACK-OK'
            exit 0
            """);

        var service = new FfmpegMediaService(
            script,
            NullLogger<FfmpegMediaService>.Instance,
            Options.Create(new FfmpegWorkerOptions { HardwareAcceleration = "Cuda" }));

        using var dest = new MemoryStream();
        await service.StreamFramesAsync(
            new FrameStreamRequest("https://example.com/v.mp4", false, 40, 16, 15),
            dest);

        Assert.Equal("SOFTWARE-FALLBACK-OK", Encoding.ASCII.GetString(dest.ToArray()));
        string[] invocations = await File.ReadAllLinesAsync(invocationsFile);
        Assert.Equal(["hw=1", "hw=0"], invocations);
    }

    [Fact]
    public async Task StreamFramesAsync_HwAccelExitsZeroWithZeroBytes_DoesNotRetry()
    {
        string invocationsFile = Path.Combine(_tempDir, "zero-ok.txt");
        string script = CreateExecutableScript("ffmpeg-zero-ok.sh", $"""
            #!/bin/sh
            echo "call" >> "{invocationsFile}"
            exit 0
            """);

        var service = new FfmpegMediaService(
            script,
            NullLogger<FfmpegMediaService>.Instance,
            Options.Create(new FfmpegWorkerOptions { HardwareAcceleration = "Cuda" }));

        using var dest = new MemoryStream();
        await service.StreamFramesAsync(
            new FrameStreamRequest("https://example.com/v.mp4", false, 40, 16, 15),
            dest);

        Assert.Empty(dest.ToArray());
        Assert.Single(await File.ReadAllLinesAsync(invocationsFile));
    }

    [Fact]
    public async Task StreamFramesAsync_CallerCancelsMidStream_KillsProcessAndThrowsOperationCanceledException()
    {
        string script = CreateExecutableScript("ffmpeg-stream-cancel.sh", """
            #!/bin/sh
            printf 'CHUNK1'
            sleep 5
            """);

        var service = new FfmpegMediaService(script, NullLogger<FfmpegMediaService>.Instance);
        using var dest = new MemoryStream();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.StreamFramesAsync(
                new FrameStreamRequest("testsrc2", true, 40, 16, 15),
                dest,
                cts.Token));
    }

    [Fact]
    public async Task StreamAudioAsync_ValidScript_StreamsMp3BytesAndPassesAudioFlags()
    {
        string argsFile = Path.Combine(_tempDir, "audio-args.txt");
        string script = CreateExecutableScript("ffmpeg-audio.sh", $"""
            #!/bin/sh
            printf '%s\n' "$@" > "{argsFile}"
            printf 'ID3MP3STREAMDATA'
            echo "audio stderr note" >&2
            exit 0
            """);

        var service = new FfmpegMediaService(script, NullLogger<FfmpegMediaService>.Instance);
        using var dest = new MemoryStream();

        await service.StreamAudioAsync(
            new AudioStreamRequest("https://example.com/a.m4a", StartOffsetSeconds: 5.5),
            dest);

        Assert.Equal("ID3MP3STREAMDATA", Encoding.ASCII.GetString(dest.ToArray()));
        string[] recorded = await File.ReadAllLinesAsync(argsFile);
        Assert.Contains("libmp3lame", recorded);
        Assert.Contains("5.5", recorded);
    }

    [Fact]
    public async Task StreamAudioAsync_CallerCancels_ThrowsOperationCanceledException()
    {
        string script = CreateExecutableScript("ffmpeg-audio-cancel.sh", """
            #!/bin/sh
            sleep 5
            """);

        var service = new FfmpegMediaService(script, NullLogger<FfmpegMediaService>.Instance);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(120));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.StreamAudioAsync(
                new AudioStreamRequest("https://example.com/a.m4a"),
                new MemoryStream(),
                cts.Token));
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
