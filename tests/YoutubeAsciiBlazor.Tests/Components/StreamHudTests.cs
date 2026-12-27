using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Xunit;
using YoutubeAsciiBlazor.Components.Studio;
using YoutubeAsciiBlazor.Models;
using YoutubeAsciiBlazor.ViewModels;

namespace YoutubeAsciiBlazor.Tests.Components;

public sealed class StreamHudTests : BunitContext
{
    private static VideoInfo CreateVideo(
        string title = "Bad Apple!! [HD]",
        string author = "Test Channel",
        TimeSpan? duration = null,
        bool isSyntheticDemo = false,
        string resolverUsed = "YoutubeExplode") => new(
        SourceInput: isSyntheticDemo ? "demo://testsrc" : "https://www.youtube.com/watch?v=FtutLA63Cp8",
        Title: title,
        Author: author,
        Duration: duration,
        SourceWidth: 1280,
        SourceHeight: 720,
        StreamUrl: isSyntheticDemo ? "testsrc2=size=640x360:rate=30" : "https://cdn.example.com/video.mp4",
        IsSyntheticDemo: isSyntheticDemo,
        ResolverUsed: resolverUsed);

    private static StreamTelemetry CreateTelemetry(
        PlaybackStatus status = PlaybackStatus.Streaming,
        double actualFps = 19.5,
        int targetFps = 20,
        long framesRendered = 1234,
        long framesDropped = 7,
        int columns = 120,
        int rows = 32,
        double averageConversionMs = 2.4,
        TimeSpan? elapsed = null,
        VideoInfo? video = null,
        double bufferedSeconds = 0,
        double targetBufferSeconds = 0,
        int bufferedFrames = 0,
        double audioSyncDriftMs = 0) => new(
        Status: status,
        ActualFps: actualFps,
        TargetFps: targetFps,
        FramesRendered: framesRendered,
        FramesDropped: framesDropped,
        Columns: columns,
        Rows: rows,
        AverageConversionMs: averageConversionMs,
        Elapsed: elapsed ?? TimeSpan.FromSeconds(42),
        CurrentVideo: video,
        ErrorMessage: null,
        BufferedSeconds: bufferedSeconds,
        TargetBufferSeconds: targetBufferSeconds,
        BufferedFrames: bufferedFrames,
        AudioSyncDriftMs: audioSyncDriftMs);

    // =========================================================================
    // Video Metadata
    // =========================================================================

    [Fact]
    public void VideoMetadata_WhenNoActiveStream_RendersFallbackTitleOnly()
    {
        var vm = new StreamHudViewModel(_ => Task.CompletedTask);
        vm.UpdateTelemetry(StreamTelemetry.Initial());

        var cut = Render<StreamHud>(p => p.Add(c => c.ViewModel, vm));

        var title = cut.Find(".hud-video-title");
        Assert.Equal("No active stream", title.TextContent.Trim());
        Assert.Contains("var(--text-muted)", title.GetAttribute("style"));
        Assert.Empty(cut.FindAll(".hud-video-author"));
        Assert.Empty(cut.FindAll(".hud-resolver-badge"));
    }

    [Fact]
    public void VideoMetadata_WhenActiveVideoWithAuthor_RendersTitleAuthorAndResolverBadge()
    {
        var vm = new StreamHudViewModel(_ => Task.CompletedTask);
        var video = CreateVideo(title: "Synthwave Live", author: "Retro FM", resolverUsed: "yt-dlp");
        vm.UpdateTelemetry(CreateTelemetry(video: video));

        var cut = Render<StreamHud>(p => p.Add(c => c.ViewModel, vm));

        var title = cut.Find(".hud-video-title");
        Assert.Equal("Synthwave Live", title.TextContent.Trim());
        Assert.Equal("Synthwave Live", title.GetAttribute("title"));

        var author = cut.Find(".hud-video-author");
        Assert.Equal("by Retro FM", author.TextContent.Trim());
        Assert.Equal("Retro FM", author.GetAttribute("title"));

        var badge = cut.Find(".hud-resolver-badge");
        Assert.Equal("yt-dlp", badge.TextContent.Trim());
        Assert.Equal("Resolved via yt-dlp", badge.GetAttribute("title"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void VideoMetadata_WhenActiveVideoWithoutAuthor_OmitsAuthorElement(string blankAuthor)
    {
        var vm = new StreamHudViewModel(_ => Task.CompletedTask);
        var video = CreateVideo(title: "Direct MP4", author: blankAuthor, resolverUsed: "DirectUrl");
        vm.UpdateTelemetry(CreateTelemetry(video: video));

        var cut = Render<StreamHud>(p => p.Add(c => c.ViewModel, vm));

        Assert.Equal("Direct MP4", cut.Find(".hud-video-title").TextContent.Trim());
        Assert.Empty(cut.FindAll(".hud-video-author"));
        Assert.Equal("DirectUrl", cut.Find(".hud-resolver-badge").TextContent.Trim());
    }

    // =========================================================================
    // Telemetry Metrics
    // =========================================================================

    [Theory]
    [InlineData(PlaybackStatus.Streaming, 18.0, 20, "good")]
    [InlineData(PlaybackStatus.Streaming, 10.0, 20, "warn")]
    [InlineData(PlaybackStatus.Paused, 20.0, 20, "")]
    public void TelemetryMetrics_RenderFpsGridConvAndFrames(
        PlaybackStatus status,
        double actualFps,
        int targetFps,
        string expectedFpsClass)
    {
        var vm = new StreamHudViewModel(_ => Task.CompletedTask);
        vm.UpdateTelemetry(CreateTelemetry(
            status: status,
            actualFps: actualFps,
            targetFps: targetFps,
            framesRendered: 1234,
            framesDropped: 7,
            columns: 120,
            rows: 32,
            averageConversionMs: 2.4));

        var cut = Render<StreamHud>(p => p.Add(c => c.ViewModel, vm));
        var metrics = cut.FindAll(".hud-metrics .hud-metric");

        Assert.Equal(4, metrics.Count);

        // FPS
        var fpsValue = metrics[0].QuerySelector(".hud-metric-value")!;
        Assert.Equal(vm.ActualFpsText, fpsValue.TextContent.Trim());
        if (string.IsNullOrEmpty(expectedFpsClass))
        {
            Assert.False(fpsValue.ClassList.Contains("good"));
            Assert.False(fpsValue.ClassList.Contains("warn"));
        }
        else
        {
            Assert.True(fpsValue.ClassList.Contains(expectedFpsClass));
        }
        Assert.Equal($"/ {targetFps}", metrics[0].QuerySelector(".hud-metric-sub")!.TextContent.Trim());

        // GRID
        Assert.Equal("120×32", metrics[1].QuerySelector(".hud-metric-value")!.TextContent.Trim());

        // CONV
        Assert.Equal("2.4 ms", metrics[2].QuerySelector(".hud-metric-value")!.TextContent.Trim());

        // FRAMES + dropped
        Assert.Equal(vm.FramesRenderedText, metrics[3].QuerySelector(".hud-metric-value")!.TextContent.Trim());
        Assert.Equal($"({vm.FramesDroppedText} drop)", metrics[3].QuerySelector(".hud-metric-sub")!.TextContent.Trim());
    }

    [Fact]
    public void TelemetryMetrics_WhenIdleZeroGrid_RendersDashForGridDimensions()
    {
        var vm = new StreamHudViewModel(_ => Task.CompletedTask);
        vm.UpdateTelemetry(StreamTelemetry.Initial());

        var cut = Render<StreamHud>(p => p.Add(c => c.ViewModel, vm));
        var gridValue = cut.FindAll(".hud-metrics .hud-metric")[1].QuerySelector(".hud-metric-value")!;

        Assert.Equal("—", gridValue.TextContent.Trim());
    }

    // =========================================================================
    // Timeline: Seekable VOD
    // =========================================================================

    [Fact]
    public void Timeline_WhenSeekableVod_RendersSliderAndHandlesPointerDownInputAndCommit()
    {
        var committedSeeks = new List<TimeSpan>();
        var vm = new StreamHudViewModel(pos =>
        {
            committedSeeks.Add(pos);
            return Task.CompletedTask;
        });

        var video = CreateVideo(duration: TimeSpan.FromSeconds(219));
        vm.UpdateTelemetry(CreateTelemetry(
            status: PlaybackStatus.Streaming,
            elapsed: TimeSpan.FromSeconds(30),
            video: video));

        var cut = Render<StreamHud>(p => p.Add(c => c.ViewModel, vm));

        Assert.Empty(cut.FindAll(".hud-live-bar"));
        Assert.Empty(cut.FindAll(".hud-live-tag"));

        var times = cut.FindAll(".hud-timeline-row .hud-time");
        Assert.Equal(2, times.Count);
        Assert.Equal("00:30", times[0].TextContent.Trim());
        Assert.Equal("03:39", times[1].TextContent.Trim());
        Assert.True(times[1].ClassList.Contains("right"));

        var slider = cut.Find("input.hud-seek-slider");
        Assert.Equal("0", slider.GetAttribute("min"));
        Assert.Equal("219", slider.GetAttribute("max"));
        Assert.Equal("1", slider.GetAttribute("step"));
        Assert.Equal("30", slider.GetAttribute("value"));
        Assert.Equal("Seek video timeline", slider.GetAttribute("aria-label"));

        // Pointer down starts dragging
        slider.PointerDown(new PointerEventArgs());
        Assert.True(vm.IsDragging);
        Assert.Equal(30, vm.DragSeconds);

        // Input updates drag preview (valid, invalid, and null)
        slider.Input(new ChangeEventArgs { Value = "95" });
        Assert.True(vm.IsDragging);
        Assert.Equal(95, vm.DragSeconds);

        cut.Render();
        Assert.Equal("01:35", cut.FindAll(".hud-timeline-row .hud-time")[0].TextContent.Trim());

        slider.Input(new ChangeEventArgs { Value = "not-a-number" });
        Assert.Equal(95, vm.DragSeconds);

        slider.Input(new ChangeEventArgs { Value = null });
        Assert.Equal(95, vm.DragSeconds);

        // Commit seek with valid value
        slider.Change(new ChangeEventArgs { Value = "120.5" });
        Assert.False(vm.IsDragging);
        Assert.Single(committedSeeks);
        Assert.Equal(TimeSpan.FromSeconds(120.5), committedSeeks[0]);

        // Commit seek with invalid and null values does not invoke seek delegate
        slider.Change(new ChangeEventArgs { Value = "bad" });
        slider.Change(new ChangeEventArgs { Value = null });
        Assert.Single(committedSeeks);
    }

    // =========================================================================
    // Timeline: Non-Seekable / Live / Demo
    // =========================================================================

    [Theory]
    [InlineData(PlaybackStatus.Streaming, true, true, "DEMO LOOP")]
    [InlineData(PlaybackStatus.Paused, true, false, "DEMO LOOP")]
    [InlineData(PlaybackStatus.Streaming, false, true, "LIVE")]
    [InlineData(PlaybackStatus.Idle, false, false, "LIVE")]
    public void Timeline_WhenNonSeekable_RendersLiveBarFillAndTagAccordingToState(
        PlaybackStatus status,
        bool isSyntheticDemo,
        bool expectedShowFill,
        string expectedLiveTag)
    {
        var vm = new StreamHudViewModel(_ => Task.CompletedTask);
        var video = status == PlaybackStatus.Idle
            ? null
            : CreateVideo(duration: null, isSyntheticDemo: isSyntheticDemo, resolverUsed: isSyntheticDemo ? "DemoLavfi" : "YoutubeExplode");

        vm.UpdateTelemetry(CreateTelemetry(
            status: status,
            elapsed: TimeSpan.FromSeconds(12),
            video: video));

        var cut = Render<StreamHud>(p => p.Add(c => c.ViewModel, vm));

        Assert.Empty(cut.FindAll("input.hud-seek-slider"));
        Assert.NotNull(cut.Find(".hud-live-bar"));
        Assert.Equal(expectedShowFill ? 1 : 0, cut.FindAll(".hud-live-bar-fill").Count);
        Assert.Equal(expectedLiveTag, cut.Find(".hud-live-tag").TextContent.Trim());
        Assert.Equal("00:12", cut.Find(".hud-timeline-row .hud-time").TextContent.Trim());
    }

    // =========================================================================
    // Buffer Telemetry Metric & Seek Timeline Buffer Bar
    // =========================================================================

    [Fact]
    public void BufferMetric_WhenBufferTelemetryActive_RendersBufferMetricAndTimelineBar()
    {
        var vm = new StreamHudViewModel(_ => Task.CompletedTask);
        var video = CreateVideo(duration: TimeSpan.FromSeconds(200));

        vm.UpdateTelemetry(CreateTelemetry(
            status: PlaybackStatus.Streaming,
            elapsed: TimeSpan.FromSeconds(40),
            video: video,
            bufferedSeconds: 12.5,
            targetBufferSeconds: 15,
            bufferedFrames: 250,
            audioSyncDriftMs: 14.4));

        var cut = Render<StreamHud>(p => p.Add(c => c.ViewModel, vm));

        var metrics = cut.FindAll(".hud-metrics .hud-metric");
        Assert.Equal(5, metrics.Count);

        var bufferMetric = cut.Find(".hud-metric-buffer");
        Assert.Equal("BUFFER", bufferMetric.QuerySelector(".hud-metric-label")!.TextContent.Trim());
        Assert.Equal("12.5s", bufferMetric.QuerySelector(".hud-metric-value")!.TextContent.Trim());
        Assert.True(bufferMetric.QuerySelector(".hud-metric-value")!.ClassList.Contains("good"));
        Assert.Equal("/ 15s", bufferMetric.QuerySelector(".hud-metric-sub")!.TextContent.Trim());
        Assert.Contains("250 frames", bufferMetric.GetAttribute("title"));
        Assert.Contains("+14 ms", bufferMetric.GetAttribute("title"));

        // (40 + 12.5) / 200 * 100 = 26.25%
        var bufferBar = cut.Find(".hud-seek-track .hud-seek-buffer");
        Assert.Contains("width: 26.25%;", bufferBar.GetAttribute("style"));
    }

    [Fact]
    public void BufferMetric_WhenBufferingStatus_AppliesWarnClass()
    {
        var vm = new StreamHudViewModel(_ => Task.CompletedTask);
        vm.UpdateTelemetry(CreateTelemetry(
            status: PlaybackStatus.Buffering,
            bufferedSeconds: 2.0,
            targetBufferSeconds: 15,
            bufferedFrames: 40));

        var cut = Render<StreamHud>(p => p.Add(c => c.ViewModel, vm));
        var bufferValue = cut.Find(".hud-metric-buffer .hud-metric-value");

        Assert.Equal("2.0s", bufferValue.TextContent.Trim());
        Assert.True(bufferValue.ClassList.Contains("warn"));
    }
}
