using System.Diagnostics;
using Xunit;
using YoutubeAsciiBlazor.Models;
using YoutubeAsciiBlazor.Services;

namespace YoutubeAsciiBlazor.Tests;

public class FfmpegPipelineTests
{
    private readonly YouTubeVideoSourceResolver _resolver = new();
    private readonly FfmpegFrameStream _frameStream = new();
    private readonly AsciiConverter _converter = new();

    [Fact]
    public async Task StreamDemoTestsrc_At20Fps_ProducesValidAsciiFramesAndLeaksZeroFfmpegProcesses()
    {
        Assert.True(await _frameStream.IsFfmpegAvailableAsync(), "ffmpeg must be installed and available on PATH for pipeline integration tests.");

        var baselineFfmpegPids = SnapshotFfmpegPids();
        var video = await _resolver.ResolveAsync("demo://testsrc");
        var (cols, rows) = _converter.CalculateGridSize(80, video.SourceWidth, video.SourceHeight);
        var options = new AsciiRenderOptions
        {
            Columns = cols,
            TargetFps = 20,
            CharacterSet = CharacterSetPreset.Standard,
            Theme = ColorTheme.TrueColorRgb
        };

        var receivedFrames = new List<AsciiFrame>();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(1600));
        var stopwatch = Stopwatch.StartNew();

        try
        {
            long frameNumber = 0;
            await foreach (var rawFrame in _frameStream.StreamFramesAsync(video, cols, rows, targetFps: 20, TimeSpan.Zero, cts.Token))
            {
                using (rawFrame)
                {
                    Assert.Equal(cols * rows * 3, rawFrame.Length);
                    var asciiFrame = _converter.ConvertRgb24(rawFrame.Span, cols, rows, options, ++frameNumber, rawFrame.Timestamp);
                    receivedFrames.Add(asciiFrame);
                }
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // Expected on clean cancellation.
        }

        stopwatch.Stop();

        Assert.True(
            receivedFrames.Count >= 15,
            $"Expected >= 15 frames at 20 FPS in ~1.5s, but received {receivedFrames.Count} frames in {stopwatch.ElapsedMilliseconds}ms.");
        Assert.True(
            receivedFrames.Count <= 50,
            $"Expected real-time paced ~20 FPS stream (<= 50 frames in ~1.6s), but received {receivedFrames.Count} frames.");

        foreach (var frame in receivedFrames)
        {
            Assert.Equal(cols, frame.Columns);
            Assert.Equal(rows, frame.Rows);
            Assert.False(string.IsNullOrWhiteSpace(frame.Text));
            Assert.NotNull(frame.RgbBytes);
            Assert.Equal(cols * rows * 3, frame.RgbBytes!.Length);

            var lines = frame.Text.Split('\n');
            Assert.Equal(rows, lines.Length);
            Assert.All(lines, line => Assert.Equal(cols, line.Length));
        }

        // Verify testsrc produces visible non-blank characters across frames.
        Assert.Contains(receivedFrames, f => f.Text.Any(ch => ch != ' ' && ch != '\n'));

        await AssertNoLeakedFfmpegProcessesAsync(baselineFfmpegPids);
    }

    [Theory]
    [InlineData("demo://testsrc")]
    [InlineData("demo://mandelbrot")]
    [InlineData("demo://life")]
    [InlineData("demo://waves")]
    public async Task AllDemoPresets_StreamValidFramesAndExitCleanly(string demoUri)
    {
        Assert.True(await _frameStream.IsFfmpegAvailableAsync());

        var baselineFfmpegPids = SnapshotFfmpegPids();
        var video = await _resolver.ResolveAsync(demoUri);
        var (cols, rows) = _converter.CalculateGridSize(64, video.SourceWidth, video.SourceHeight);
        var options = new AsciiRenderOptions { Columns = cols, TargetFps = 20 };

        int count = 0;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        try
        {
            await foreach (var rawFrame in _frameStream.StreamFramesAsync(video, cols, rows, targetFps: 20, TimeSpan.Zero, cts.Token))
            {
                using (rawFrame)
                {
                    var frame = _converter.ConvertRgb24(rawFrame.Span, cols, rows, options, ++count, rawFrame.Timestamp);
                    Assert.Equal(rows, frame.Text.Split('\n').Length);
                    if (count >= 3)
                    {
                        await cts.CancelAsync();
                        break;
                    }
                }
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // Expected once we collected 3 frames.
        }

        Assert.True(count >= 3, $"Demo preset '{demoUri}' only yielded {count} frame(s).");
        await AssertNoLeakedFfmpegProcessesAsync(baselineFfmpegPids);
    }

    [Fact]
    public void FfmpegOptions_DefaultValues_MatchExpectedSectionAndNoneMode()
    {
        var options = new FfmpegOptions();

        Assert.Equal("Ffmpeg", FfmpegOptions.SectionName);
        Assert.Equal(FfmpegHardwareAcceleration.None, options.HardwareAcceleration);
    }

    [Fact]
    public void BuildFrameArguments_None_EmitsNoHwAccelFlags()
    {
        VideoInfo video = CreateHttpVideoInfo();

        IReadOnlyList<string> defaultArgs = FfmpegFrameStream.BuildFrameArguments(
            video, columns: 120, rows: 36, targetFps: 20, startOffset: TimeSpan.FromSeconds(12.5));
        IReadOnlyList<string> noneArgs = FfmpegFrameStream.BuildFrameArguments(
            video, columns: 120, rows: 36, targetFps: 20, startOffset: TimeSpan.FromSeconds(12.5), FfmpegHardwareAcceleration.None);

        Assert.DoesNotContain("-hwaccel", defaultArgs);
        Assert.DoesNotContain("-hwaccel", noneArgs);
        Assert.Equal(defaultArgs, noneArgs);
        AssertSequentialPair(noneArgs, "-reconnect", "1");
        AssertSequentialPair(noneArgs, "-ss", "12.5");
        AssertSequentialPair(noneArgs, "-i", video.StreamUrl);
    }

    [Fact]
    public void BuildFrameArguments_UnresolvedAuto_EmitsNoHwAccelFlags()
    {
        VideoInfo video = CreateHttpVideoInfo();

        IReadOnlyList<string> args = FfmpegFrameStream.BuildFrameArguments(
            video, columns: 100, rows: 30, targetFps: 24, startOffset: TimeSpan.Zero, FfmpegHardwareAcceleration.Auto);

        Assert.DoesNotContain("-hwaccel", args);
    }

    [Theory]
    [InlineData(FfmpegHardwareAcceleration.Cuda, "cuda")]
    [InlineData(FfmpegHardwareAcceleration.Vaapi, "vaapi")]
    public void BuildFrameArguments_HardwareAccel_NonSynthetic_EmitsHwAccelBeforeInputFlags(
        FfmpegHardwareAcceleration hwAccel,
        string expectedBackend)
    {
        VideoInfo video = CreateHttpVideoInfo();

        IReadOnlyList<string> args = FfmpegFrameStream.BuildFrameArguments(
            video, columns: 120, rows: 36, targetFps: 20, startOffset: TimeSpan.FromSeconds(15.25), hwAccel);

        AssertSequentialPair(args, "-hwaccel", expectedBackend);
        Assert.DoesNotContain("-hwaccel_output_format", args);

        int hwAccelIdx = IndexOf(args, "-hwaccel");
        int reconnectIdx = IndexOf(args, "-reconnect");
        int headersIdx = IndexOf(args, "-headers");
        int seekIdx = IndexOf(args, "-ss");
        int inputIdx = IndexOf(args, "-i");

        Assert.True(hwAccelIdx >= 0);
        Assert.True(hwAccelIdx < reconnectIdx, "Expected -hwaccel before -reconnect.");
        Assert.True(hwAccelIdx < headersIdx, "Expected -hwaccel before -headers.");
        Assert.True(hwAccelIdx < seekIdx, "Expected -hwaccel before -ss.");
        Assert.True(hwAccelIdx < inputIdx, "Expected -hwaccel before -i.");
    }

    [Theory]
    [InlineData(FfmpegHardwareAcceleration.None)]
    [InlineData(FfmpegHardwareAcceleration.Auto)]
    [InlineData(FfmpegHardwareAcceleration.Cuda)]
    [InlineData(FfmpegHardwareAcceleration.Vaapi)]
    public void BuildFrameArguments_SyntheticDemo_NeverEmitsHwAccelFlags(FfmpegHardwareAcceleration hwAccel)
    {
        var demoVideo = new VideoInfo(
            SourceInput: "demo://testsrc",
            Title: "Test Source",
            Author: "FFmpeg",
            Duration: null,
            SourceWidth: 640,
            SourceHeight: 360,
            StreamUrl: "lavfi:testsrc2=size=640x360:rate=20",
            IsSyntheticDemo: true,
            ResolverUsed: "DemoLavfi");

        IReadOnlyList<string> args = FfmpegFrameStream.BuildFrameArguments(
            demoVideo, columns: 80, rows: 24, targetFps: 20, startOffset: TimeSpan.FromSeconds(5), hwAccel);

        Assert.DoesNotContain("-hwaccel", args);
        AssertSequentialPair(args, "-f", "lavfi");
        AssertSequentialPair(args, "-i", "testsrc2=size=640x360:rate=20");
    }

    [Theory]
    [InlineData("Hardware acceleration methods:\nvdpau\ncuda\nvaapi\ndrm\n", true, true, FfmpegHardwareAcceleration.Cuda)]
    [InlineData("Hardware acceleration methods:\r\n  CUDA  \r\n  VAAPI  \r\n", true, true, FfmpegHardwareAcceleration.Cuda)]
    [InlineData("Hardware acceleration methods:\ncuda\nvaapi\n", false, true, FfmpegHardwareAcceleration.Vaapi)]
    [InlineData("Hardware acceleration methods:\nvdpau\nvaapi\n", true, true, FfmpegHardwareAcceleration.Vaapi)]
    [InlineData("Hardware acceleration methods:\ncuda\n", true, false, FfmpegHardwareAcceleration.Cuda)]
    [InlineData("Hardware acceleration methods:\ncuda\n", false, false, FfmpegHardwareAcceleration.None)]
    [InlineData("Hardware acceleration methods:\nvaapi\n", true, false, FfmpegHardwareAcceleration.None)]
    [InlineData("Hardware acceleration methods:\nvdpau\ndrm\nvulkan\n", true, true, FfmpegHardwareAcceleration.None)]
    [InlineData("", true, true, FfmpegHardwareAcceleration.None)]
    [InlineData(null, true, true, FfmpegHardwareAcceleration.None)]
    public void ParseBestHwAccel_SelectsHighestPrioritySupportedBackend(
        string? hwaccelsOutput,
        bool hasNvidiaDevice,
        bool hasVaapiDevice,
        FfmpegHardwareAcceleration expected)
    {
        FfmpegHardwareAcceleration actual = FfmpegFrameStream.ParseBestHwAccel(
            hwaccelsOutput,
            hasNvidiaDevice,
            hasVaapiDevice);

        Assert.Equal(expected, actual);
    }

    private static VideoInfo CreateHttpVideoInfo() => new(
        SourceInput: "https://www.youtube.com/watch?v=dQw4w9WgXcQ",
        Title: "Sample Video",
        Author: "Sample Channel",
        Duration: TimeSpan.FromMinutes(3),
        SourceWidth: 1280,
        SourceHeight: 720,
        StreamUrl: "https://rr1---sn-example.googlevideo.com/videoplayback?id=1",
        IsSyntheticDemo: false,
        ResolverUsed: "YoutubeExplode",
        HttpHeaders: new Dictionary<string, string>
        {
            ["User-Agent"] = "Mozilla/5.0",
            ["Referer"] = "https://www.youtube.com/"
        });

    private static int IndexOf(IReadOnlyList<string> args, string value)
    {
        for (int i = 0; i < args.Count; i++)
        {
            if (args[i] == value)
            {
                return i;
            }
        }

        return -1;
    }

    private static void AssertSequentialPair(IReadOnlyList<string> args, string flag, string expectedValue)
    {
        for (int i = 0; i < args.Count - 1; i++)
        {
            if (args[i] == flag && args[i + 1] == expectedValue)
            {
                return;
            }
        }

        Assert.Fail($"Expected sequential arguments '{flag} {expectedValue}' in [{string.Join(", ", args)}].");
    }

    private static HashSet<int> SnapshotFfmpegPids()
    {
        var pids = new HashSet<int>();
        foreach (var proc in Process.GetProcessesByName("ffmpeg"))
        {
            try
            {
                pids.Add(proc.Id);
            }
            catch
            {
                // Process may have exited concurrently.
            }
            finally
            {
                proc.Dispose();
            }
        }

        return pids;
    }

    private static async Task AssertNoLeakedFfmpegProcessesAsync(HashSet<int> baselinePids)
    {
        // Give the OS a brief moment to reap the killed child process.
        for (int attempt = 0; attempt < 10; attempt++)
        {
            var leaked = SnapshotFfmpegPids().Except(baselinePids).ToList();
            if (leaked.Count == 0)
            {
                return;
            }

            await Task.Delay(100);
        }

        var remaining = SnapshotFfmpegPids().Except(baselinePids).ToList();
        Assert.Empty(remaining);
    }
}
