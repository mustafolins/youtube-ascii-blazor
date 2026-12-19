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
