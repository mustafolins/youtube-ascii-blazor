using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Xunit;
using YoutubeAsciiBlazor.Models;
using YoutubeAsciiBlazor.Services;
using YoutubeAsciiBlazor.ViewModels;

namespace YoutubeAsciiBlazor.Tests;

public class StudioViewModelsTests
{
    private static readonly ViewportSurfaces TestSurfaces = new(
        new ElementReference("viewport-container"),
        new ElementReference("viewport-screen"),
        new ElementReference("pre-el"),
        new ElementReference("underlay-canvas"),
        new ElementReference("rgb-canvas"));

    private static VideoInfo CreateVideo(
        string sourceInput = "https://www.youtube.com/watch?v=FtutLA63Cp8",
        string title = "Bad Apple!! [HD]",
        string author = "Test Channel",
        TimeSpan? duration = null,
        bool isSyntheticDemo = false,
        string? audioStreamUrl = "https://cdn.example.com/audio.webm") =>
        new(
            SourceInput: sourceInput,
            Title: title,
            Author: author,
            Duration: duration,
            SourceWidth: 1280,
            SourceHeight: 720,
            StreamUrl: isSyntheticDemo ? "testsrc2=size=640x360:rate=30" : "https://cdn.example.com/video.mp4",
            IsSyntheticDemo: isSyntheticDemo,
            ResolverUsed: isSyntheticDemo ? "DemoLavfi" : "YoutubeExplode",
            AudioStreamUrl: audioStreamUrl);

    private static StreamTelemetry CreateTelemetry(
        PlaybackStatus status,
        double actualFps = 0,
        int targetFps = 20,
        long framesRendered = 0,
        long framesDropped = 0,
        int columns = 120,
        int rows = 32,
        double averageConversionMs = 1.5,
        TimeSpan? elapsed = null,
        VideoInfo? video = null,
        string? errorMessage = null,
        double bufferedSeconds = 0,
        double targetBufferSeconds = 0,
        int bufferedFrames = 0,
        double audioSyncDriftMs = 0) =>
        new(
            Status: status,
            ActualFps: actualFps,
            TargetFps: targetFps,
            FramesRendered: framesRendered,
            FramesDropped: framesDropped,
            Columns: columns,
            Rows: rows,
            AverageConversionMs: averageConversionMs,
            Elapsed: elapsed ?? TimeSpan.Zero,
            CurrentVideo: video,
            ErrorMessage: errorMessage,
            BufferedSeconds: bufferedSeconds,
            TargetBufferSeconds: targetBufferSeconds,
            BufferedFrames: bufferedFrames,
            AudioSyncDriftMs: audioSyncDriftMs);

    private static AsciiFrame CreateFrame(
        long frameNumber = 1,
        string text = "###\n...",
        int columns = 3,
        int rows = 2,
        byte[]? rgbBytes = null,
        TimeSpan? timestamp = null) =>
        new(
            FrameNumber: frameNumber,
            Columns: columns,
            Rows: rows,
            Text: text,
            RgbBytes: rgbBytes,
            Timestamp: timestamp ?? TimeSpan.FromSeconds(1.25),
            ConversionMs: 0.8);

    // =========================================================================
    // SourceBarViewModel Tests
    // =========================================================================

    [Fact]
    public void SourceBar_CanSubmit_ReflectsInputAndResolvingState()
    {
        var vm = new SourceBarViewModel(FakeVideoSourceResolver.DefaultDemos, _ => Task.CompletedTask);

        Assert.False(vm.HasSourceUrl);
        Assert.False(vm.CanSubmit);
        Assert.True(vm.CanSelectRandom);

        vm.SourceUrl = "   ";
        Assert.False(vm.HasSourceUrl);
        Assert.False(vm.CanSubmit);

        vm.SourceUrl = "https://youtu.be/FtutLA63Cp8";
        Assert.True(vm.HasSourceUrl);
        Assert.True(vm.CanSubmit);

        vm.UpdateTelemetry(CreateTelemetry(PlaybackStatus.Resolving));
        Assert.True(vm.IsResolving);
        Assert.False(vm.CanSubmit);
        Assert.False(vm.CanSelectRandom);

        vm.UpdateTelemetry(CreateTelemetry(PlaybackStatus.Streaming));
        Assert.False(vm.IsResolving);
        Assert.True(vm.CanSubmit);
        Assert.True(vm.CanSelectRandom);
    }

    [Theory]
    [InlineData(true, true, "FFMPEG...", "checking")]
    [InlineData(false, true, "FFMPEG...", "checking")]
    [InlineData(true, false, "FFMPEG READY", "ok")]
    [InlineData(false, false, "FFMPEG MISSING", "missing")]
    public void SourceBar_FfmpegLabelAndPillClass_MatchStatus(
        bool isAvailable,
        bool isChecking,
        string expectedLabel,
        string expectedClass)
    {
        var vm = new SourceBarViewModel(FakeVideoSourceResolver.DefaultDemos, _ => Task.CompletedTask);

        vm.UpdateFfmpegStatus(isAvailable, isChecking);

        Assert.Equal(expectedLabel, vm.FfmpegLabel);
        Assert.Equal(expectedClass, vm.FfmpegPillClass);
        Assert.False(string.IsNullOrWhiteSpace(vm.FfmpegTooltip));
    }

    [Theory]
    [InlineData("https://www.youtube.com/watch?v=FtutLA63Cp8", true)]
    [InlineData("HTTPS://WWW.YOUTUBE.COM/WATCH?V=FtutLA63Cp8", true)]
    [InlineData("https://youtu.be/FtutLA63Cp8?t=42", true)]
    [InlineData("FtutLA63Cp8", true)]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ", false)]
    [InlineData("demo://testsrc", false)]
    public void SourceBar_IsSampleActive_MatchesExactUrlAndCanonicalVideoId(string activeInput, bool expectedActive)
    {
        var vm = new SourceBarViewModel(FakeVideoSourceResolver.DefaultDemos, _ => Task.CompletedTask);
        var sample = new YouTubeSample("Bad Apple!!", "https://www.youtube.com/watch?v=FtutLA63Cp8");

        Assert.False(vm.IsSampleActive(sample));

        vm.UpdateTelemetry(CreateTelemetry(
            PlaybackStatus.Streaming,
            video: CreateVideo(sourceInput: activeInput)));

        Assert.Equal(expectedActive, vm.IsSampleActive(sample));
    }

    [Fact]
    public async Task SourceBar_SelectRandomAsync_CallsStartWithNonRepeatingSample()
    {
        var started = new List<string>();
        var vm = new SourceBarViewModel(
            FakeVideoSourceResolver.DefaultDemos,
            uri =>
            {
                started.Add(uri);
                return Task.CompletedTask;
            });

        var currentSample = YouTubeSampleCatalog.RandomPool[0];
        string currentId = YouTubeSampleCatalog.TryExtractVideoId(currentSample.Url)!;

        vm.UpdateTelemetry(CreateTelemetry(
            PlaybackStatus.Streaming,
            video: CreateVideo(sourceInput: currentSample.Url)));

        var rng = new Random(12345);
        for (int i = 0; i < 25; i++)
        {
            await vm.SelectRandomAsync(rng);

            string lastUrl = started[^1];
            Assert.Equal(lastUrl, vm.SourceUrl);
            Assert.NotEqual(currentId, YouTubeSampleCatalog.TryExtractVideoId(lastUrl));
            Assert.Contains(YouTubeSampleCatalog.RandomPool, s => s.Url == lastUrl);
        }

        Assert.Equal(25, started.Count);
    }

    [Fact]
    public async Task SourceBar_SubmitAsync_TrimsAndSkipsBlankInput()
    {
        var started = new List<string>();
        var vm = new SourceBarViewModel(
            FakeVideoSourceResolver.DefaultDemos,
            uri =>
            {
                started.Add(uri);
                return Task.CompletedTask;
            });

        vm.SourceUrl = "   ";
        await vm.SubmitAsync();
        Assert.Empty(started);

        vm.SourceUrl = "  demo://waves  ";
        await vm.SubmitAsync();
        Assert.Equal(["demo://waves"], started);
    }

    // =========================================================================
    // ViewportViewModel Tests
    // =========================================================================

    [Theory]
    [InlineData(ColorTheme.PhosphorGreen, "theme-phosphor")]
    [InlineData(ColorTheme.AmberCrt, "theme-amber")]
    [InlineData(ColorTheme.ClassicWhite, "theme-white")]
    [InlineData(ColorTheme.LightPaper, "theme-paper")]
    [InlineData(ColorTheme.TrueColorRgb, "theme-rgb")]
    public void Viewport_ThemeCssClass_CoversAllFiveThemes(ColorTheme theme, string expectedClass)
    {
        var vm = new ViewportViewModel();
        vm.UpdateState(StreamTelemetry.Initial(), new AsciiRenderOptions { Theme = theme }, hasFrame: false);

        Assert.Equal(expectedClass, vm.ThemeCssClass);
        Assert.Equal(theme == ColorTheme.TrueColorRgb, vm.IsTrueColor);
    }

    [Theory]
    [InlineData(PlaybackStatus.Idle, 0.0, "STANDBY", "idle")]
    [InlineData(PlaybackStatus.Resolving, 0.0, "RESOLVING", "resolving")]
    [InlineData(PlaybackStatus.Buffering, 0.0, "BUFFERING", "buffering")]
    [InlineData(PlaybackStatus.Streaming, 19.75, "LIVE 19.8 FPS", "live")]
    [InlineData(PlaybackStatus.Paused, 0.0, "PAUSED", "paused")]
    [InlineData(PlaybackStatus.Ended, 0.0, "ENDED", "ended")]
    [InlineData(PlaybackStatus.Error, 0.0, "ERROR", "error")]
    public void Viewport_BadgeTextAndCssClass_CoverAllSevenPlaybackStatuses(
        PlaybackStatus status,
        double actualFps,
        string expectedText,
        string expectedCssClass)
    {
        var vm = new ViewportViewModel();
        vm.UpdateState(CreateTelemetry(status, actualFps: actualFps), new AsciiRenderOptions(), hasFrame: false);

        Assert.Equal(expectedText, vm.BadgeText);
        Assert.Equal(expectedCssClass, vm.BadgeCssClass);
    }

    [Fact]
    public async Task Viewport_OverlayVisibilityFlagsAndRetryCommand_BehaveCorrectly()
    {
        int retryCount = 0;
        var vm = new ViewportViewModel(() =>
        {
            retryCount++;
            return Task.CompletedTask;
        });

        Assert.True(vm.CanRetry);
        Assert.True(vm.ShowSplashOverlay);
        Assert.False(vm.ShowResolvingOverlay);
        Assert.False(vm.ShowErrorOverlay);

        // Idle with a frame hides splash
        vm.UpdateState(CreateTelemetry(PlaybackStatus.Idle), new AsciiRenderOptions(), hasFrame: true);
        Assert.False(vm.ShowSplashOverlay);

        // Resolving without frame shows resolving overlay; with frame hides it
        vm.UpdateState(CreateTelemetry(PlaybackStatus.Resolving), new AsciiRenderOptions(), hasFrame: false);
        Assert.False(vm.ShowSplashOverlay);
        Assert.True(vm.ShowResolvingOverlay);
        Assert.False(vm.ShowErrorOverlay);

        vm.UpdateState(CreateTelemetry(PlaybackStatus.Resolving), new AsciiRenderOptions(), hasFrame: true);
        Assert.False(vm.ShowResolvingOverlay);

        // Error overlay always shows on Error status, with default fallback or custom message
        vm.UpdateState(CreateTelemetry(PlaybackStatus.Error, errorMessage: null), new AsciiRenderOptions(), hasFrame: true);
        Assert.True(vm.ShowErrorOverlay);
        Assert.Equal("Unable to stream the requested video source.", vm.ErrorMessage);

        vm.UpdateState(CreateTelemetry(PlaybackStatus.Error, errorMessage: "Network timeout"), new AsciiRenderOptions(), hasFrame: false);
        Assert.True(vm.ShowErrorOverlay);
        Assert.Equal("Network timeout", vm.ErrorMessage);

        await vm.RetryAsync();
        Assert.Equal(1, retryCount);
    }

    [Fact]
    public void Viewport_BufferingStatus_ShowsBufferingOverlayAndProgressSubtitles()
    {
        var vm = new ViewportViewModel();

        vm.UpdateState(
            CreateTelemetry(PlaybackStatus.Buffering, bufferedSeconds: 4.2, targetBufferSeconds: 15),
            new AsciiRenderOptions(),
            hasFrame: false);

        Assert.True(vm.IsBuffering);
        Assert.True(vm.ShowResolvingOverlay);
        Assert.Equal("BUFFERING STREAM", vm.ResolvingOverlayTitle);
        Assert.Equal("Pre-rolling frames into Redis buffer (4.2s / 15s)...", vm.ResolvingOverlaySubtitle);

        vm.UpdateState(
            CreateTelemetry(PlaybackStatus.Buffering, bufferedFrames: 32),
            new AsciiRenderOptions(),
            hasFrame: false);
        Assert.Equal("Pre-rolling frames into Redis buffer (32 frames)...", vm.ResolvingOverlaySubtitle);

        vm.UpdateState(
            CreateTelemetry(PlaybackStatus.Buffering),
            new AsciiRenderOptions(),
            hasFrame: false);
        Assert.Equal("Pre-rolling frames into Redis buffer...", vm.ResolvingOverlaySubtitle);

        vm.UpdateState(
            CreateTelemetry(PlaybackStatus.Buffering, bufferedSeconds: 5, targetBufferSeconds: 15),
            new AsciiRenderOptions(),
            hasFrame: true);
        Assert.False(vm.ShowResolvingOverlay);
    }

    // =========================================================================
    // StreamHudViewModel Tests
    // =========================================================================

    [Theory]
    [InlineData(-5, "00:00")]
    [InlineData(0, "00:00")]
    [InlineData(65, "01:05")]
    [InlineData(3599, "59:59")]
    [InlineData(3661, "1:01:01")]
    public void StreamHud_FormatTime_FormatsCorrectly(double seconds, string expected)
    {
        Assert.Equal(expected, StreamHudViewModel.FormatTime(TimeSpan.FromSeconds(seconds)));
    }

    [Fact]
    public void StreamHud_ElapsedAndDurationText_ReflectTelemetryAndVodDuration()
    {
        var vm = new StreamHudViewModel(_ => Task.CompletedTask);

        // Live/demo source without finite duration
        vm.UpdateTelemetry(CreateTelemetry(
            PlaybackStatus.Streaming,
            elapsed: TimeSpan.FromSeconds(125),
            video: CreateVideo(duration: null, isSyntheticDemo: true)));

        Assert.False(vm.IsSeekable);
        Assert.Equal("02:05", vm.ElapsedText);
        Assert.Equal(string.Empty, vm.DurationText);
        Assert.Equal("DEMO LOOP", vm.LiveTagText);

        // VOD source with finite duration
        vm.UpdateTelemetry(CreateTelemetry(
            PlaybackStatus.Streaming,
            elapsed: TimeSpan.FromSeconds(90),
            video: CreateVideo(duration: TimeSpan.FromMinutes(3) + TimeSpan.FromSeconds(39))));

        Assert.True(vm.IsSeekable);
        Assert.Equal("01:30", vm.ElapsedText);
        Assert.Equal("03:39", vm.DurationText);
        Assert.Equal("LIVE", vm.LiveTagText);
    }

    [Theory]
    [InlineData(PlaybackStatus.Idle, 20.0, 20, "")]
    [InlineData(PlaybackStatus.Paused, 20.0, 20, "")]
    [InlineData(PlaybackStatus.Streaming, 10.0, 0, "")]
    [InlineData(PlaybackStatus.Streaming, 20.0, 20, "good")]
    [InlineData(PlaybackStatus.Streaming, 16.0, 20, "good")] // Exact 80% boundary
    [InlineData(PlaybackStatus.Streaming, 15.9, 20, "warn")] // Just below 80%
    [InlineData(PlaybackStatus.Streaming, 5.0, 20, "warn")]
    public void StreamHud_FpsColorClass_Applies80PercentThreshold(
        PlaybackStatus status,
        double actualFps,
        int targetFps,
        string expectedClass)
    {
        var vm = new StreamHudViewModel(_ => Task.CompletedTask);
        vm.UpdateTelemetry(CreateTelemetry(status, actualFps: actualFps, targetFps: targetFps));

        Assert.Equal(expectedClass, vm.FpsColorClass);
    }

    [Fact]
    public async Task StreamHud_DragSeekWorkflow_UpdatesPreviewAndCommitsClampedPosition()
    {
        var seeks = new List<TimeSpan>();
        var vm = new StreamHudViewModel(pos =>
        {
            seeks.Add(pos);
            return Task.CompletedTask;
        });

        var video = CreateVideo(duration: TimeSpan.FromSeconds(200));
        vm.UpdateTelemetry(CreateTelemetry(PlaybackStatus.Streaming, elapsed: TimeSpan.FromSeconds(30), video: video));

        Assert.False(vm.IsDragging);
        Assert.Equal(30, vm.CurrentSeekSeconds);
        Assert.Equal("00:30", vm.ElapsedText);

        vm.BeginDrag();
        Assert.True(vm.IsDragging);
        Assert.Equal(30, vm.DragSeconds);

        vm.UpdateDrag(95.5);
        Assert.True(vm.IsDragging);
        Assert.Equal(95.5, vm.DragSeconds);
        Assert.Equal(95.5, vm.CurrentSeekSeconds);
        Assert.Equal("01:35", vm.ElapsedText);

        // Incoming telemetry while dragging does not override preview
        vm.UpdateTelemetry(CreateTelemetry(PlaybackStatus.Streaming, elapsed: TimeSpan.FromSeconds(32), video: video));
        Assert.Equal(95.5, vm.CurrentSeekSeconds);

        await vm.CommitSeekAsync(120);
        Assert.False(vm.IsDragging);
        Assert.Single(seeks);
        Assert.Equal(TimeSpan.FromSeconds(120), seeks[0]);

        // Negative seek clamps to zero
        vm.UpdateDragFromInput("45.25");
        Assert.True(vm.IsDragging);
        Assert.Equal(45.25, vm.DragSeconds);
        await vm.CommitSeekFromInputAsync("-10");
        Assert.False(vm.IsDragging);
        Assert.Equal(2, seeks.Count);
        Assert.Equal(TimeSpan.Zero, seeks[1]);
    }

    [Fact]
    public void StreamHud_BufferMetricsAndTimelinePercent_FormatAndClampCorrectly()
    {
        var vm = new StreamHudViewModel(_ => Task.CompletedTask);

        // Idle without buffer telemetry
        vm.UpdateTelemetry(StreamTelemetry.Initial());
        Assert.False(vm.ShowBufferMetric);
        Assert.Equal("—", vm.BufferedSecondsText);
        Assert.Equal(string.Empty, vm.BufferTargetText);
        Assert.Equal(0, vm.BufferedTimelinePercent);
        Assert.Equal("—", vm.AudioDriftText);

        // Seekable VOD with active buffer & audio drift
        var vod = CreateVideo(duration: TimeSpan.FromSeconds(100), audioStreamUrl: "https://cdn.example.com/a.webm");
        vm.UpdateTelemetry(CreateTelemetry(
            PlaybackStatus.Streaming,
            elapsed: TimeSpan.FromSeconds(30),
            video: vod,
            bufferedSeconds: 12.5,
            targetBufferSeconds: 15,
            bufferedFrames: 250,
            audioSyncDriftMs: -18.6));

        Assert.True(vm.ShowBufferMetric);
        Assert.Equal("12.5s", vm.BufferedSecondsText);
        Assert.Equal("/ 15s", vm.BufferTargetText);
        Assert.Equal("good", vm.BufferColorClass);
        Assert.Equal(42.5, vm.BufferedTimelinePercent, 3);
        Assert.Equal("-19 ms", vm.AudioDriftText);

        // Clamps BufferedTimelinePercent at 100% near end of VOD
        vm.UpdateTelemetry(CreateTelemetry(
            PlaybackStatus.Streaming,
            elapsed: TimeSpan.FromSeconds(95),
            video: vod,
            bufferedSeconds: 20,
            targetBufferSeconds: 15,
            audioSyncDriftMs: 7.4));
        Assert.Equal(100, vm.BufferedTimelinePercent);
        Assert.Equal("+7 ms", vm.AudioDriftText);

        // Non-seekable live stream reports 0% timeline buffer
        vm.UpdateTelemetry(CreateTelemetry(
            PlaybackStatus.Buffering,
            video: CreateVideo(duration: null, audioStreamUrl: null),
            bufferedSeconds: 1.5,
            targetBufferSeconds: 15));
        Assert.True(vm.ShowBufferMetric);
        Assert.Equal("warn", vm.BufferColorClass);
        Assert.Equal(0, vm.BufferedTimelinePercent);
        Assert.Equal("—", vm.AudioDriftText);
    }

    // =========================================================================
    // ControlDeckViewModel Tests
    // =========================================================================

    private static ControlDeckViewModel CreateControlDeck(
        Func<AsciiRenderOptions, Task>? updateOptionsAsync = null,
        Func<int, Task>? setVolumeAsync = null) =>
        new(
            togglePlayPauseAsync: () => Task.CompletedTask,
            stopAsync: () => Task.CompletedTask,
            copyFrameAsync: () => Task.CompletedTask,
            downloadFrameAsync: () => Task.CompletedTask,
            toggleFullscreenAsync: () => Task.CompletedTask,
            updateOptionsAsync: updateOptionsAsync ?? (_ => Task.CompletedTask),
            toggleMuteAsync: () => Task.CompletedTask,
            setVolumeAsync: setVolumeAsync ?? (_ => Task.CompletedTask),
            unmutePromptAsync: () => Task.CompletedTask);

    [Theory]
    [InlineData(PlaybackStatus.Idle, false, false, "\u25B6 Play")]
    [InlineData(PlaybackStatus.Idle, true, true, "\u25B6 Play")]
    [InlineData(PlaybackStatus.Resolving, true, false, "\u25B6 Play")]
    [InlineData(PlaybackStatus.Buffering, false, true, "\u275A\u275A Pause")]
    [InlineData(PlaybackStatus.Streaming, false, true, "\u275A\u275A Pause")]
    [InlineData(PlaybackStatus.Paused, false, true, "\u25B6 Resume")]
    [InlineData(PlaybackStatus.Ended, false, true, "\u25B6 Play")]
    [InlineData(PlaybackStatus.Error, true, false, "\u25B6 Play")]
    public void ControlDeck_PlayPauseStateAndLabel_MatchPlaybackStatus(
        PlaybackStatus status,
        bool hasSourceUrl,
        bool expectedCanToggle,
        string expectedLabel)
    {
        var vm = CreateControlDeck();
        vm.UpdateState(
            new AsciiRenderOptions(),
            CreateTelemetry(status),
            hasFrame: false,
            hasSourceUrl: hasSourceUrl,
            isFullscreen: false,
            copiedRecently: false,
            isMuted: false,
            volume: 80,
            audioAutoplayBlocked: false);

        Assert.Equal(expectedCanToggle, vm.CanTogglePlayPause);
        Assert.Equal(expectedLabel, vm.PlayPauseLabel);
        if (status == PlaybackStatus.Buffering)
        {
            Assert.True(vm.CanStop);
            Assert.Equal("btn", vm.PlayPauseButtonClass);
        }
    }

    [Fact]
    public void ControlDeck_AudioFlags_ReflectMuteVolumeAndVideoAudioAvailability()
    {
        var vm = CreateControlDeck();

        // No active source: audio is NOT marked unavailable yet
        vm.UpdateState(new AsciiRenderOptions(), CreateTelemetry(PlaybackStatus.Idle, video: null),
            false, false, false, false, isMuted: false, volume: 80, audioAutoplayBlocked: false);
        Assert.False(vm.IsAudioUnavailable);
        Assert.False(vm.IsEffectivelyMuted);
        Assert.Equal("80%", vm.AudioLevelText);

        // Active demo video without audio
        vm.UpdateState(new AsciiRenderOptions(),
            CreateTelemetry(PlaybackStatus.Streaming, video: CreateVideo(isSyntheticDemo: true, audioStreamUrl: null)),
            true, true, false, false, isMuted: false, volume: 80, audioAutoplayBlocked: false);
        Assert.True(vm.IsAudioUnavailable);

        // Active YouTube video with audio, muted flag true
        vm.UpdateState(new AsciiRenderOptions(),
            CreateTelemetry(PlaybackStatus.Streaming, video: CreateVideo(audioStreamUrl: "https://cdn.example.com/a.webm")),
            true, true, false, false, isMuted: true, volume: 75, audioAutoplayBlocked: false);
        Assert.False(vm.IsAudioUnavailable);
        Assert.True(vm.IsEffectivelyMuted);
        Assert.Equal("Muted", vm.AudioLevelText);

        // Unmuted but volume = 0 is effectively muted
        vm.UpdateState(new AsciiRenderOptions(),
            CreateTelemetry(PlaybackStatus.Streaming, video: CreateVideo(audioStreamUrl: "https://cdn.example.com/a.webm")),
            true, true, false, false, isMuted: false, volume: 0, audioAutoplayBlocked: false);
        Assert.True(vm.IsEffectivelyMuted);
        Assert.Equal("Muted", vm.AudioLevelText);
    }

    [Theory]
    [InlineData(BackgroundMode.Backlight, 45, "Backlight", false, "45%")]
    [InlineData(BackgroundMode.CellTint, 60, "Cell Tint", false, "60%")]
    [InlineData(BackgroundMode.Ambient, 30, "Ambient Glow", false, "30%")]
    [InlineData(BackgroundMode.Terminal, 45, "Backlight", true, "Off")]
    public void ControlDeck_BacklightPresentation_MatchesBackgroundMode(
        BackgroundMode mode,
        int strength,
        string expectedLabel,
        bool expectedDisabled,
        string expectedValueText)
    {
        var vm = CreateControlDeck();
        vm.UpdateState(
            new AsciiRenderOptions { BackgroundMode = mode, BacklightStrength = strength },
            StreamTelemetry.Initial(),
            false, false, false, false, false, 80, false);

        Assert.Equal(expectedLabel, vm.BacklightLabel);
        Assert.Equal(expectedDisabled, vm.IsBacklightDisabled);
        Assert.Equal(expectedValueText, vm.BacklightValueText);
    }

    [Fact]
    public async Task ControlDeck_OptionSetterCommands_NormalizeAndForwardUpdates()
    {
        var updates = new List<AsciiRenderOptions>();
        var volumes = new List<int>();
        var vm = CreateControlDeck(
            opts =>
            {
                updates.Add(opts);
                return Task.CompletedTask;
            },
            vol =>
            {
                volumes.Add(vol);
                return Task.CompletedTask;
            });

        // Setting already-active default theme is a no-op
        await vm.SetThemeAsync(ColorTheme.PhosphorGreen);
        Assert.Empty(updates);

        await vm.SetThemeAsync(ColorTheme.TrueColorRgb);
        Assert.Equal(ColorTheme.TrueColorRgb, updates[^1].Theme);

        await vm.SetTargetFpsAsync(999);
        Assert.Equal(30, updates[^1].TargetFps);

        await vm.SetColumnsAsync(10);
        Assert.Equal(40, updates[^1].Columns);

        await vm.SetContrastAsync(9.0);
        Assert.Equal(2.5, updates[^1].Contrast);

        await vm.SetCharacterSetAsync(CharacterSetPreset.Blocks);
        Assert.Equal(CharacterSetPreset.Blocks, updates[^1].CharacterSet);

        await vm.SetBackgroundModeAsync(BackgroundMode.CellTint);
        Assert.Equal(BackgroundMode.CellTint, updates[^1].BackgroundMode);

        await vm.SetBacklightStrengthAsync(150);
        Assert.Equal(100, updates[^1].BacklightStrength);

        await vm.SetInvertAsync(true);
        Assert.True(updates[^1].Invert);

        await vm.SetEnableScanlinesAsync(true);
        Assert.True(updates[^1].EnableScanlines);

        await vm.SetVolumeAsync(140);
        await vm.SetVolumeAsync(-10);
        Assert.Equal([100, 0], volumes);
    }

    // =========================================================================
    // StudioViewModel Tests
    // =========================================================================

    private static (
        StudioViewModel Vm,
        FakePlaybackSession Session,
        FakeVideoSourceResolver Resolver,
        FakeFfmpegFrameStream Ffmpeg,
        FakeAsciiConverter Converter,
        FakeStudioBrowserInterop Interop) CreateStudio(bool attachViewport = true)
    {
        var (vm, session, resolver, ffmpeg, converter, interop, _) = CreateStudioWithSearch(
            attachViewport: attachViewport,
            searchService: null);
        return (vm, session, resolver, ffmpeg, converter, interop);
    }

    private static (
        StudioViewModel Vm,
        FakePlaybackSession Session,
        FakeVideoSourceResolver Resolver,
        FakeFfmpegFrameStream Ffmpeg,
        FakeAsciiConverter Converter,
        FakeStudioBrowserInterop Interop,
        FakeYouTubeSearchService Search) CreateStudioWithSearch(
        bool attachViewport = true,
        FakeYouTubeSearchService? searchService = null,
        bool useSearchService = true)
    {
        var session = new FakePlaybackSession();
        var resolver = new FakeVideoSourceResolver();
        var ffmpeg = new FakeFfmpegFrameStream();
        var converter = new FakeAsciiConverter();
        var interop = new FakeStudioBrowserInterop();
        var search = searchService ?? new FakeYouTubeSearchService();

        var vm = new StudioViewModel(
            session,
            resolver,
            ffmpeg,
            converter,
            interop,
            useSearchService ? search : null)
        {
            OptionsDebounceDelay = TimeSpan.FromMilliseconds(25),
            CopyFeedbackDuration = TimeSpan.FromMilliseconds(40)
        };

        if (attachViewport)
        {
            vm.AttachViewport(TestSurfaces);
        }

        return (vm, session, resolver, ffmpeg, converter, interop, search);
    }

    private static YouTubeSearchItem CreateSearchItem(
        string id = "FtutLA63Cp8",
        string title = "Bad Apple!! [HD]",
        string channelTitle = "Test Channel",
        bool isLive = false,
        string type = "video",
        string? url = null) =>
        new(
            Id: id,
            Url: url ?? $"https://www.youtube.com/watch?v={id}",
            Title: title,
            ChannelTitle: channelTitle,
            ChannelId: "UC123",
            ThumbnailUrl: $"https://i.ytimg.com/vi/{id}/hqdefault.jpg",
            DurationText: isLive ? "LIVE" : "3:39",
            DurationSeconds: isLive ? null : 219,
            PublishedTime: null,
            ViewCountText: null,
            IsLive: isLive,
            Type: type);

    [Theory]
    [InlineData(true, false, true, "FFMPEG READY", "ok")]
    [InlineData(false, false, false, "FFMPEG MISSING", "missing")]
    [InlineData(true, true, false, "FFMPEG MISSING", "missing")]
    public async Task Studio_InitializeAsync_ChecksFfmpegAndUpdatesSourceBar(
        bool ffmpegAvailable,
        bool throwOnCheck,
        bool expectedAvailable,
        string expectedLabel,
        string expectedPillClass)
    {
        var (vm, _, _, ffmpeg, _, _) = CreateStudio();
        await using var _ = vm;

        ffmpeg.IsAvailable = ffmpegAvailable;
        ffmpeg.ThrowOnCheck = throwOnCheck;

        Assert.True(vm.IsCheckingFfmpeg);
        await vm.InitializeAsync();

        Assert.False(vm.IsCheckingFfmpeg);
        Assert.Equal(expectedAvailable, vm.IsFfmpegAvailable);
        Assert.Equal(expectedLabel, vm.SourceBar.FfmpegLabel);
        Assert.Equal(expectedPillClass, vm.SourceBar.FfmpegPillClass);
    }

    [Fact]
    public async Task Studio_StartStreamAndFrameRendering_PushesFramesWithoutPerFramePropertyChangedAndStartsSyncedAudio()
    {
        var (vm, session, _, _, _, interop) = CreateStudio();
        await using var _ = vm;

        await vm.InitializeAsync();

        var video = CreateVideo(sourceInput: "https://youtu.be/FtutLA63Cp8", audioStreamUrl: "https://cdn.example.com/audio.webm");
        await vm.StartStreamAsync("  https://youtu.be/FtutLA63Cp8  ");

        Assert.Equal("https://youtu.be/FtutLA63Cp8", vm.SourceUrl);
        Assert.Equal(1, interop.StopAudioCalls);
        Assert.Equal(1, interop.UnlockAudioCalls);
        Assert.Equal(1, interop.ClearViewportCalls);
        Assert.Single(session.StartCalls);
        Assert.Equal("https://youtu.be/FtutLA63Cp8", session.StartCalls[0].SourceInput);

        // Transition session to Streaming
        await session.EmitTelemetryAsync(CreateTelemetry(PlaybackStatus.Streaming, actualFps: 20, video: video));

        int propertyChangedCount = 0;
        vm.PropertyChanged += (_, _) => Interlocked.Increment(ref propertyChangedCount);

        // Emit 20 frames -> MUST NOT raise StudioViewModel.PropertyChanged per frame!
        for (int i = 1; i <= 20; i++)
        {
            var frame = CreateFrame(
                frameNumber: i,
                text: $"FRAME-{i}",
                timestamp: TimeSpan.FromSeconds(2.5 + (i - 1) * 0.05));
            await session.EmitFrameAsync(frame);
        }

        // Wait briefly for fire-and-forget StartAudioAsync to complete
        await WaitUntilAsync(() => interop.PlayAudioCalls.Count == 1);

        Assert.Equal(0, propertyChangedCount);
        Assert.True(vm.HasFrame);
        Assert.Equal(20, interop.MonoEnqueueCalls.Count);
        Assert.Equal("FRAME-1", interop.MonoEnqueueCalls[0].Text);
        Assert.Equal(" .:-=+*#%@", interop.MonoEnqueueCalls[0].RampChars);
        Assert.Equal(2500.0, interop.MonoEnqueueCalls[0].TimestampMs, 3);
        Assert.Equal(20, interop.MonoEnqueueCalls[0].TargetFps);
        Assert.Equal(1, interop.MonoEnqueueCalls[0].Generation);
        Assert.Empty(interop.MonoRenderCalls);

        // Audio started exactly once for this generation with matching token & timestamp
        Assert.Single(interop.PlayAudioCalls);
        var audioCall = interop.PlayAudioCalls[0];
        Assert.StartsWith($"/api/audio/{session.AudioToken}?t=2.5&g=", audioCall.Url, StringComparison.Ordinal);
        Assert.Equal(0.8, audioCall.NormalizedVolume, 3);
        Assert.False(audioCall.Muted);
    }

    [Fact]
    public async Task Studio_TrueColorFrameRendering_CallsRenderColorFrameAsyncWithoutPropertyChanged()
    {
        var (vm, session, _, _, _, interop) = CreateStudio();
        await using var _ = vm;

        await vm.InitializeAsync();
        await vm.UpdateOptionsAsync(vm.Options with { Theme = ColorTheme.TrueColorRgb });

        int propertyChangedCount = 0;
        vm.PropertyChanged += (_, _) => Interlocked.Increment(ref propertyChangedCount);

        byte[] rgb = [255, 0, 128, 0, 255, 64];
        await session.EmitFrameAsync(CreateFrame(frameNumber: 1, text: "AB", columns: 2, rows: 1, rgbBytes: rgb));

        Assert.Equal(0, propertyChangedCount);
        Assert.Single(interop.ColorEnqueueCalls);
        Assert.Equal(rgb, interop.ColorEnqueueCalls[0].RgbBytes);
        Assert.Equal(1250.0, interop.ColorEnqueueCalls[0].TimestampMs, 3);
        Assert.Empty(interop.ColorRenderCalls);
        Assert.Empty(interop.MonoEnqueueCalls);
        Assert.Empty(interop.MonoRenderCalls);
    }

    [Fact]
    public async Task Studio_FrameGenerationFlushesOnStartPauseSeekAndStop_AndPausesFromBuffering()
    {
        var (vm, session, _, _, _, interop) = CreateStudio();
        await using var _ = vm;

        await vm.InitializeAsync();
        var video = CreateVideo(audioStreamUrl: "https://cdn.example.com/audio.webm");

        // Start increments generation to 1 and flushes
        await vm.StartStreamAsync(video.SourceInput);
        Assert.Equal(1, interop.FlushFrameBufferCalls);
        await session.EmitFrameAsync(CreateFrame(frameNumber: 1, text: "G1"));
        Assert.Equal(1, interop.MonoEnqueueCalls[^1].Generation);

        // Pause from Buffering increments generation to 2 and flushes
        await session.EmitTelemetryAsync(CreateTelemetry(PlaybackStatus.Buffering, video: video));
        await vm.TogglePlayPauseAsync();
        Assert.Equal(1, session.PauseCalls);
        Assert.Equal(1, interop.PauseAudioCalls);
        Assert.Equal(2, interop.FlushFrameBufferCalls);

        await session.EmitFrameAsync(CreateFrame(frameNumber: 2, text: "G2"));
        Assert.Equal(2, interop.MonoEnqueueCalls[^1].Generation);

        // Seek increments generation to 3 and flushes
        await vm.SeekAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(3, interop.FlushFrameBufferCalls);
        await session.EmitFrameAsync(CreateFrame(frameNumber: 3, text: "G3"));
        Assert.Equal(3, interop.MonoEnqueueCalls[^1].Generation);

        // Stop increments generation to 4 and flushes
        await vm.StopAsync();
        Assert.Equal(4, interop.FlushFrameBufferCalls);
    }

    [Fact]
    public async Task Studio_TelemetryChanged_QueriesAndForwardsAudioClockOnlyWhenStreamingWithAudio()
    {
        var (vm, session, _, _, _, interop) = CreateStudio();
        await using var _ = vm;

        await vm.InitializeAsync();
        interop.NextAudioClock = new AudioClockSnapshot(CurrentTimeSeconds: 18.75, IsPlaying: true, IsBuffering: false, BufferedSeconds: 9.0);

        var videoWithAudio = CreateVideo(audioStreamUrl: "https://cdn.example.com/audio.webm");
        var videoWithoutAudio = CreateVideo(isSyntheticDemo: true, audioStreamUrl: null);

        // Buffering or Paused or video without audio should NOT query audio clock
        await session.EmitTelemetryAsync(CreateTelemetry(PlaybackStatus.Buffering, video: videoWithAudio));
        await session.EmitTelemetryAsync(CreateTelemetry(PlaybackStatus.Paused, video: videoWithAudio));
        await session.EmitTelemetryAsync(CreateTelemetry(PlaybackStatus.Streaming, video: videoWithoutAudio));
        Assert.Equal(0, interop.GetAudioClockCalls);
        Assert.Empty(session.AudioClockReports);

        // Streaming with audio queries GetAudioClockAsync and forwards to session.ReportAudioClock
        await session.EmitTelemetryAsync(CreateTelemetry(PlaybackStatus.Streaming, actualFps: 20, video: videoWithAudio));
        Assert.Equal(1, interop.GetAudioClockCalls);
        Assert.Single(session.AudioClockReports);
        Assert.Equal((18.75, true), session.AudioClockReports[0]);
    }

    [Fact]
    public async Task Studio_TogglePlayPause_PauseDisarmsAudioSoInFlightFramesCannotTriggerSpuriousAudioPlay()
    {
        var (vm, session, _, _, _, interop) = CreateStudio();
        await using var _ = vm;

        await vm.InitializeAsync();
        var video = CreateVideo(audioStreamUrl: "https://cdn.example.com/audio.webm");

        // Start & transition to Streaming (arms audio generation, but no frame has arrived yet!)
        await vm.StartStreamAsync(video.SourceInput);
        await session.EmitTelemetryAsync(CreateTelemetry(PlaybackStatus.Streaming, actualFps: 20, video: video));

        // User clicks Pause BEFORE first frame arrives
        await vm.TogglePlayPauseAsync();

        Assert.Equal(1, interop.PauseAudioCalls);
        Assert.Equal(1, session.PauseCalls);

        // Simulate an in-flight frame arriving right after Pause while session.Telemetry still briefly reports Streaming
        await session.EmitFrameAsync(CreateFrame(frameNumber: 1, timestamp: TimeSpan.FromSeconds(0.5)));
        await Task.Delay(30);

        // Disarmed generation MUST prevent any spurious PlayAudioAsync call!
        Assert.Empty(interop.PlayAudioCalls);

        // Transition telemetry to Paused, then Resume -> re-arms audio and starts on next frame
        await session.EmitTelemetryAsync(CreateTelemetry(PlaybackStatus.Paused, video: video));
        await vm.TogglePlayPauseAsync();

        Assert.Equal(1, session.ResumeCalls);
        await session.EmitTelemetryAsync(CreateTelemetry(PlaybackStatus.Streaming, actualFps: 20, video: video));
        await session.EmitFrameAsync(CreateFrame(frameNumber: 2, timestamp: TimeSpan.FromSeconds(5.25)));

        await WaitUntilAsync(() => interop.PlayAudioCalls.Count == 1);
        Assert.Single(interop.PlayAudioCalls);
        Assert.Contains("?t=5.25&g=", interop.PlayAudioCalls[0].Url);
    }

    [Fact]
    public async Task Studio_PauseDuringPendingPlayAudioAsync_StopsStaleStartedAudio()
    {
        var (vm, session, _, _, _, interop) = CreateStudio();
        await using var _ = vm;

        await vm.InitializeAsync();
        var video = CreateVideo(audioStreamUrl: "https://cdn.example.com/audio.webm");

        var pendingPlay = new TaskCompletionSource<AudioPlayResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        interop.NextPlayAudioTask = pendingPlay.Task;

        await vm.StartStreamAsync(video.SourceInput);
        int stopsBeforeStream = interop.StopAudioCalls;
        await session.EmitTelemetryAsync(CreateTelemetry(PlaybackStatus.Streaming, actualFps: 20, video: video));
        await session.EmitFrameAsync(CreateFrame(frameNumber: 1, timestamp: TimeSpan.FromSeconds(1.0)));

        await WaitUntilAsync(() => interop.PlayAudioCalls.Count == 1);

        // User pauses while PlayAudioAsync is still in flight
        await vm.TogglePlayPauseAsync();

        // Now the stale PlayAudioAsync resolves saying audio started -> VM must immediately StopAudioAsync!
        pendingPlay.SetResult(new AudioPlayResult(Started: true, AutoplayBlocked: false));

        await WaitUntilAsync(() => interop.StopAudioCalls > stopsBeforeStream);
        Assert.Equal(stopsBeforeStream + 1, interop.StopAudioCalls);
    }

    [Fact]
    public async Task Studio_ToggleMuteAndSetVolume_ManageMuteVolumeAndAutoplayRecovery()
    {
        var (vm, _, _, _, _, interop) = CreateStudio();
        await using var _ = vm;

        await vm.InitializeAsync();
        Assert.False(vm.IsMuted);
        Assert.Equal(80, vm.Volume);

        // Mute
        await vm.ToggleMuteAsync();
        Assert.True(vm.IsMuted);
        Assert.Equal([true], interop.SetMutedCalls);

        // Raising volume while muted auto-unmutes and clamps
        await vm.SetVolumeAsync(135);
        Assert.False(vm.IsMuted);
        Assert.Equal(100, vm.Volume);
        Assert.Equal([true, false], interop.SetMutedCalls);
        Assert.Equal([1.0], interop.SetVolumeCalls);

        // Setting volume to 0 then toggling mute restores volume to 80%
        await vm.SetVolumeAsync(0);
        Assert.Equal(0, vm.Volume);
        Assert.True(vm.Controls.IsEffectivelyMuted);

        await vm.ToggleMuteAsync();
        Assert.False(vm.IsMuted);
        Assert.Equal(80, vm.Volume);
        Assert.Equal(0.8, interop.SetVolumeCalls[^1], 3);
    }

    [Fact]
    public async Task Studio_CopyFrameAsync_CopiesTextAndResetsFeedbackTimer()
    {
        var (vm, session, _, _, _, interop) = CreateStudio();
        await using var _ = vm;

        await vm.InitializeAsync();

        // No frame yet -> no-op
        await vm.CopyFrameAsync();
        Assert.Empty(interop.CopyCalls);
        Assert.False(vm.CopiedRecently);

        session.SetLatestFrame(CreateFrame(frameNumber: 7, text: "ASCII-ART-FRAME"));

        await vm.CopyFrameAsync();
        Assert.Equal(["ASCII-ART-FRAME"], interop.CopyCalls);
        Assert.True(vm.CopiedRecently);
        Assert.Equal("✓ Copied!", vm.Controls.CopyButtonLabel);

        // Feedback resets automatically after CopyFeedbackDuration (40ms)
        await WaitUntilAsync(() => !vm.CopiedRecently);
        Assert.False(vm.CopiedRecently);
        Assert.Equal("Copy Frame", vm.Controls.CopyButtonLabel);
    }

    [Theory]
    [InlineData("Bad Apple!! [HD]", 42, "bad-apple----hd-f42.txt")]
    [InlineData(null, 1, "ascii-frame-f1.txt")]
    [InlineData("!!! --- ???", 9, "ascii-frame-f9.txt")]
    [InlineData("A Very Long Video Title That Exceeds Forty Characters Easily Here", 123, "a-very-long-video-title-that-exceeds-for-f123.txt")]
    public void Studio_BuildFrameFilename_SlugsAndSanitizesCorrectly(string? title, long frameNumber, string expected)
    {
        Assert.Equal(expected, StudioViewModel.BuildFrameFilename(title, frameNumber));
    }

    [Fact]
    public async Task Studio_DownloadFrameAsync_UsesSluggedFilenameAndLatestFrameText()
    {
        var (vm, session, _, _, _, interop) = CreateStudio();
        await using var _ = vm;

        await vm.InitializeAsync();
        await session.EmitTelemetryAsync(CreateTelemetry(
            PlaybackStatus.Streaming,
            video: CreateVideo(title: "Big Buck Bunny (60fps)!")));
        session.SetLatestFrame(CreateFrame(frameNumber: 99, text: "LINE1\nLINE2"));

        await vm.DownloadFrameAsync();

        Assert.Single(interop.DownloadCalls);
        Assert.Equal("big-buck-bunny--60fps-f99.txt", interop.DownloadCalls[0].Filename);
        Assert.Equal("LINE1\nLINE2", interop.DownloadCalls[0].Text);
    }

    [Fact]
    public async Task Studio_HandleShortcutAsync_DispatchesAllFourShortcuts()
    {
        var (vm, session, _, _, _, interop) = CreateStudio();
        await using var _ = vm;

        await vm.InitializeAsync();
        await session.EmitTelemetryAsync(CreateTelemetry(PlaybackStatus.Streaming, video: CreateVideo()));
        session.SetLatestFrame(CreateFrame(frameNumber: 5, text: "SHORTCUT-FRAME"));

        // togglePlay while Streaming -> pauses
        await vm.HandleShortcutAsync("togglePlay");
        Assert.Equal(1, session.PauseCalls);
        Assert.Equal(1, interop.PauseAudioCalls);

        // toggleMute -> mutes
        await vm.HandleShortcutAsync("toggleMute");
        Assert.True(vm.IsMuted);
        Assert.Equal([true], interop.SetMutedCalls);

        // copy -> copies latest frame
        await vm.HandleShortcutAsync("copy");
        Assert.Equal(["SHORTCUT-FRAME"], interop.CopyCalls);
        Assert.True(vm.CopiedRecently);

        // fullscreen -> toggles fullscreen on viewport container
        interop.FullscreenResult = true;
        await vm.HandleShortcutAsync("fullscreen");
        Assert.Equal(1, interop.FullscreenCalls);
        Assert.True(vm.IsFullscreen);
        Assert.Equal("Exit Fullscreen", vm.Controls.FullscreenButtonLabel);
    }

    [Fact]
    public async Task Studio_HandleFullscreenChanged_SyncsExternalFullscreenExitAndEntry()
    {
        var (vm, _, _, _, _, interop) = CreateStudio();
        await using var _ = vm;

        await vm.InitializeAsync();
        Assert.False(vm.IsFullscreen);
        Assert.False(vm.Controls.IsFullscreen);
        Assert.Equal("Fullscreen", vm.Controls.FullscreenButtonLabel);

        // Enter fullscreen via toggle
        interop.FullscreenResult = true;
        await vm.ToggleFullscreenAsync();
        Assert.True(vm.IsFullscreen);
        Assert.True(vm.Controls.IsFullscreen);
        Assert.Equal("Exit Fullscreen", vm.Controls.FullscreenButtonLabel);

        int propertyChangedCount = 0;
        vm.PropertyChanged += (_, _) => propertyChangedCount++;

        // External fullscreen exit (e.g., Escape key or browser UI) syncs button label back to "Fullscreen"
        vm.HandleFullscreenChanged(false);
        Assert.False(vm.IsFullscreen);
        Assert.False(vm.Controls.IsFullscreen);
        Assert.Equal("Fullscreen", vm.Controls.FullscreenButtonLabel);
        Assert.Equal(1, propertyChangedCount);

        // Duplicate notification with unchanged state is a no-op
        vm.HandleFullscreenChanged(false);
        Assert.Equal(1, propertyChangedCount);

        // External fullscreen entry updates button label to "Exit Fullscreen"
        vm.HandleFullscreenChanged(true);
        Assert.True(vm.IsFullscreen);
        Assert.True(vm.Controls.IsFullscreen);
        Assert.Equal("Exit Fullscreen", vm.Controls.FullscreenButtonLabel);
        Assert.Equal(2, propertyChangedCount);
    }

    [Fact]
    public async Task Studio_HandleFullscreenChanged_IgnoredAfterDispose()
    {
        var (vm, _, _, _, _, _) = CreateStudio();
        await vm.InitializeAsync();

        int propertyChangedCount = 0;
        vm.PropertyChanged += (_, _) => propertyChangedCount++;

        await vm.DisposeAsync();

        vm.HandleFullscreenChanged(true);
        Assert.False(vm.IsFullscreen);
        Assert.Equal("Fullscreen", vm.Controls.FullscreenButtonLabel);
        Assert.Equal(0, propertyChangedCount);
    }

    [Fact]
    public async Task Studio_UpdateOptionsAsync_RepaintsVisualChangesImmediatelyAndDebouncesPipelineChanges()
    {
        var (vm, session, _, _, _, interop) = CreateStudio();
        await using var _ = vm;

        await vm.InitializeAsync();
        var latest = CreateFrame(frameNumber: 3, text: "VISUAL-TEST");
        session.SetLatestFrame(latest);

        // Visual-only theme change updates session immediately and repaints latest frame
        await vm.UpdateOptionsAsync(vm.Options with { Theme = ColorTheme.LightPaper });
        Assert.Single(session.UpdateOptionsCalls);
        Assert.Equal(ColorTheme.LightPaper, session.UpdateOptionsCalls[0].Theme);
        Assert.Single(interop.MonoRenderCalls);
        Assert.Equal(ColorTheme.LightPaper, interop.MonoRenderCalls[0].Theme);

        // Rapid pipeline-restarting changes (Columns) are debounced so only the final value hits the session
        await vm.UpdateOptionsAsync(vm.Options with { Columns = 140 });
        await vm.UpdateOptionsAsync(vm.Options with { Columns = 160 });
        await vm.UpdateOptionsAsync(vm.Options with { Columns = 180 });

        Assert.Single(session.UpdateOptionsCalls);

        await WaitUntilAsync(() => session.UpdateOptionsCalls.Count == 2);
        Assert.Equal(2, session.UpdateOptionsCalls.Count);
        Assert.Equal(180, session.UpdateOptionsCalls[1].Columns);
    }

    // =========================================================================
    // YouTube Search Integration & Omnibox ViewModel Tests
    // =========================================================================

    [Fact]
    public void SourceBar_DynamicInputClassificationAndSubmitButtonLabel_ReflectInputAndBusyStates()
    {
        var vm = new SourceBarViewModel(FakeVideoSourceResolver.DefaultDemos, _ => Task.CompletedTask);

        Assert.Equal("\u25B6 Stream Live", vm.SubmitButtonLabel);
        Assert.False(vm.IsSearchInput);

        vm.SourceUrl = "bad apple";
        Assert.Equal(SourceInputKind.SearchQuery, vm.DetectedInputKind);
        Assert.True(vm.IsSearchInput);
        Assert.Equal("\u2315 Search & Play", vm.SubmitButtonLabel);

        vm.SourceUrl = "programming";
        Assert.Equal(SourceInputKind.SearchQuery, vm.DetectedInputKind);
        Assert.True(vm.IsSearchInput);

        vm.SourceUrl = "https://youtu.be/FtutLA63Cp8";
        Assert.Equal(SourceInputKind.YouTubeUrl, vm.DetectedInputKind);
        Assert.False(vm.IsSearchInput);
        Assert.Equal("\u25B6 Stream Live", vm.SubmitButtonLabel);

        vm.UpdateSearchState(SearchState.Searching("bad apple"));
        Assert.True(vm.IsSearching);
        Assert.False(vm.CanSubmit);
        Assert.False(vm.CanSelectRandom);
        Assert.Equal("Searching...", vm.SubmitButtonLabel);
    }

    [Fact]
    public async Task Studio_SearchHappyPath_RetainsQueryAndResultsAndAutoPlaysFirstVod()
    {
        var (vm, session, _, _, _, _, search) = CreateStudioWithSearch();
        await using var _ = vm;

        await vm.InitializeAsync();
        YouTubeSearchItem first = CreateSearchItem(id: "FtutLA63Cp8", title: "Bad Apple!! [HD]");
        YouTubeSearchItem second = CreateSearchItem(id: "aqz-KE-bpKQ", title: "Big Buck Bunny");
        search.NextResult = new YouTubeSearchResult("bad apple", [first, second], NextPage: "page-2", Engine: "youtubeexplode");

        await vm.StartStreamAsync("  bad apple  ");

        Assert.Single(search.SearchCalls);
        Assert.Equal("bad apple", search.SearchCalls[0].Query);
        Assert.Equal("bad apple", vm.SourceUrl);
        Assert.Equal(2, vm.SearchState.Results.Count);
        Assert.Equal(first, vm.SearchState.SelectedItem);
        Assert.Equal("page-2", vm.SearchState.NextPage);
        Assert.Equal(2, vm.SourceBar.SearchResults.Count);

        Assert.Single(session.StartCalls);
        Assert.Equal("https://www.youtube.com/watch?v=FtutLA63Cp8", session.StartCalls[0].SourceInput);
    }

    [Fact]
    public async Task Studio_SearchCandidateSelection_SkipsNonVideosAndPrefersVodOverLive()
    {
        var (vm, session, _, _, _, _, search) = CreateStudioWithSearch();
        await using var _ = vm;

        await vm.InitializeAsync();
        YouTubeSearchItem channel = CreateSearchItem(id: "UCchannel123", title: "Music Channel", type: "channel");
        YouTubeSearchItem playlist = CreateSearchItem(id: "PLplaylist12", title: "Mix Playlist", type: "playlist");
        YouTubeSearchItem live = CreateSearchItem(id: "jfKfPfyJRdk", title: "Lofi Girl Live", isLive: true);
        YouTubeSearchItem vod = CreateSearchItem(id: "dQw4w9WgXcQ", title: "Official Video", isLive: false);

        search.NextResult = new YouTubeSearchResult("lofi", [channel, playlist, live, vod]);

        await vm.StartStreamAsync("lofi");

        Assert.Single(session.StartCalls);
        Assert.Equal("https://www.youtube.com/watch?v=dQw4w9WgXcQ", session.StartCalls[0].SourceInput);

        // If all playable videos are live, falls back to the first live stream
        session.StartCalls.Clear();
        search.NextResult = new YouTubeSearchResult("lofi live", [channel, live]);
        await vm.StartStreamAsync("lofi live");

        Assert.Single(session.StartCalls);
        Assert.Equal("https://www.youtube.com/watch?v=jfKfPfyJRdk", session.StartCalls[0].SourceInput);
    }

    [Fact]
    public async Task Studio_RawElevenCharTokenFailure_FallsBackToSearchWhileExplicitYouTubeUrlDoesNot()
    {
        var (vm, session, _, _, _, _, search) = CreateStudioWithSearch();
        await using var _ = vm;

        await vm.InitializeAsync();
        YouTubeSearchItem fallbackHit = CreateSearchItem(id: "jfKfPfyJRdk", title: "Lofi HipHop Mix");
        search.NextResult = new YouTubeSearchResult("lofi-hiphop", [fallbackHit]);

        session.OnStartAsync = (input, _) =>
        {
            if (input == "lofi-hiphop")
            {
                return session.EmitTelemetryAsync(CreateTelemetry(PlaybackStatus.Error, errorMessage: "Video unavailable"));
            }

            return session.EmitTelemetryAsync(CreateTelemetry(PlaybackStatus.Streaming, video: CreateVideo(sourceInput: input)));
        };

        await vm.StartStreamAsync("lofi-hiphop");

        Assert.Equal(2, session.StartCalls.Count);
        Assert.Equal("lofi-hiphop", session.StartCalls[0].SourceInput);
        Assert.Equal("https://www.youtube.com/watch?v=jfKfPfyJRdk", session.StartCalls[1].SourceInput);
        Assert.Single(search.SearchCalls);
        Assert.Equal("lofi-hiphop", search.SearchCalls[0].Query);

        // Explicit YouTube URL must NEVER fall back to keyword search when resolution fails
        session.StartCalls.Clear();
        search.SearchCalls.Clear();
        session.OnStartAsync = (_, _) =>
            session.EmitTelemetryAsync(CreateTelemetry(PlaybackStatus.Error, errorMessage: "Private video"));

        await vm.StartStreamAsync("https://youtu.be/dQw4w9WgXcQ");

        Assert.Single(session.StartCalls);
        Assert.Empty(search.SearchCalls);
        Assert.True(vm.Viewport.ShowErrorOverlay);
    }

    [Fact]
    public async Task Studio_SearchFirstCandidateResolutionFailure_AdvancesToNextCandidateUpToCap()
    {
        var (vm, session, _, _, _, _, search) = CreateStudioWithSearch();
        await using var _ = vm;

        await vm.InitializeAsync();
        YouTubeSearchItem c1 = CreateSearchItem(id: "aaaaaaaaa1A", title: "Blocked 1");
        YouTubeSearchItem c2 = CreateSearchItem(id: "bbbbbbbbb2B", title: "Playable 2");
        YouTubeSearchItem c3 = CreateSearchItem(id: "ccccccccc3C", title: "Playable 3");
        YouTubeSearchItem c4 = CreateSearchItem(id: "ddddddddd4D", title: "Playable 4");
        search.NextResult = new YouTubeSearchResult("synthwave", [c1, c2, c3, c4]);

        session.OnStartAsync = (input, _) =>
        {
            if (input.Contains("aaaaaaaaa1A", StringComparison.Ordinal))
            {
                return session.EmitTelemetryAsync(CreateTelemetry(PlaybackStatus.Error, errorMessage: "Age restricted"));
            }

            return session.EmitTelemetryAsync(CreateTelemetry(PlaybackStatus.Streaming, video: CreateVideo(sourceInput: input)));
        };

        await vm.StartStreamAsync("synthwave");

        Assert.Equal(2, session.StartCalls.Count);
        Assert.Equal(c1.Url, session.StartCalls[0].SourceInput);
        Assert.Equal(c2.Url, session.StartCalls[1].SourceInput);
        Assert.Equal(c2, vm.SearchState.SelectedItem);

        // When all candidates fail, stops after max 3 attempts
        session.StartCalls.Clear();
        session.OnStartAsync = (_, _) =>
            session.EmitTelemetryAsync(CreateTelemetry(PlaybackStatus.Error, errorMessage: "All failed"));

        await vm.StartStreamAsync("synthwave");
        Assert.Equal(3, session.StartCalls.Count);
        Assert.True(vm.Viewport.ShowErrorOverlay);
    }

    [Fact]
    public async Task Studio_SearchingUiStateAndCancellationViaStop_TransitionCleanly()
    {
        var (vm, session, _, _, _, _, search) = CreateStudioWithSearch();
        await using var _ = vm;

        await vm.InitializeAsync();
        var pendingSearch = new TaskCompletionSource<YouTubeSearchResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        search.CustomSearchAsync = (_, _, ct) =>
        {
            ct.Register(() => pendingSearch.TrySetCanceled(ct));
            return pendingSearch.Task;
        };

        Task searchTask = vm.StartStreamAsync("programming");

        await WaitUntilAsync(() => vm.SearchState.IsSearching);

        Assert.True(vm.SourceBar.IsSearching);
        Assert.False(vm.SourceBar.CanSubmit);
        Assert.Equal("SEARCHING", vm.Viewport.BadgeText);
        Assert.True(vm.Viewport.ShowSearchingOverlay);
        Assert.True(vm.Viewport.ShowResolvingOverlay);
        Assert.False(vm.Viewport.ShowSplashOverlay);
        Assert.False(vm.Controls.CanTogglePlayPause);
        Assert.True(vm.Controls.CanStop);

        // User clicks Stop while search is still in flight -> cancels cleanly without starting any stream
        await vm.StopAsync();
        await searchTask;

        Assert.False(vm.SearchState.IsSearching);
        Assert.False(vm.SearchState.HasError);
        Assert.Equal("STANDBY", vm.Viewport.BadgeText);
        Assert.Empty(session.StartCalls);
    }

    [Fact]
    public async Task Studio_SearchEmptyAndErrorStates_ShowErrorOverlayAndRetryRetriesQuery()
    {
        var (vm, session, _, _, _, _, search) = CreateStudioWithSearch();
        await using var _ = vm;

        await vm.InitializeAsync();
        search.NextResult = YouTubeSearchResult.Empty("zzznomatch");

        await vm.StartStreamAsync("zzznomatch");

        Assert.True(vm.SearchState.HasError);
        Assert.True(vm.Viewport.ShowErrorOverlay);
        Assert.Equal("ERROR", vm.Viewport.BadgeText);
        Assert.Contains("zzznomatch", vm.Viewport.ErrorMessage);
        Assert.Empty(session.StartCalls);

        // Retry after sidecar recovers succeeds
        YouTubeSearchItem recovered = CreateSearchItem(id: "dQw4w9WgXcQ", title: "Recovered Video");
        search.NextResult = new YouTubeSearchResult("zzznomatch", [recovered]);

        await vm.RetryStreamAsync();

        Assert.Equal(2, search.SearchCalls.Count);
        Assert.Single(session.StartCalls);
        Assert.Equal(recovered.Url, session.StartCalls[0].SourceInput);

        // Sidecar exception surfaces clean message
        search.NextException = new YouTubeSearchException("Search sidecar unreachable.", isUnavailable: true);
        await vm.StartStreamAsync("cats");

        Assert.True(vm.SearchState.HasError);
        Assert.True(vm.Viewport.ShowErrorOverlay);
        Assert.Equal("Search sidecar unreachable.", vm.Viewport.ErrorMessage);
    }

    [Fact]
    public async Task Studio_SearchWhenUnconfigured_SurfacesActionableError()
    {
        var (vm, session, _, _, _, _, _) = CreateStudioWithSearch(useSearchService: false);
        await using var _ = vm;

        await vm.InitializeAsync();
        await vm.StartStreamAsync("bad apple");

        Assert.True(vm.SearchState.HasError);
        Assert.True(vm.Viewport.ShowErrorOverlay);
        Assert.Contains("Search API", vm.Viewport.ErrorMessage);
        Assert.Empty(session.StartCalls);
    }

    [Fact]
    public async Task Studio_TogglePlayPauseAfterEnded_ReplaysActiveVideoWithoutReSearching()
    {
        var (vm, session, _, _, _, _, search) = CreateStudioWithSearch();
        await using var _ = vm;

        await vm.InitializeAsync();
        YouTubeSearchItem hit = CreateSearchItem(id: "FtutLA63Cp8", title: "Bad Apple!! [HD]");
        search.NextResult = new YouTubeSearchResult("bad apple", [hit]);

        await vm.StartStreamAsync("bad apple");
        Assert.Single(search.SearchCalls);
        Assert.Single(session.StartCalls);

        VideoInfo resolvedVideo = CreateVideo(sourceInput: hit.Url, title: hit.Title);
        await session.EmitTelemetryAsync(CreateTelemetry(PlaybackStatus.Ended, video: resolvedVideo));

        await vm.TogglePlayPauseAsync();

        // Must replay the active video URL directly, keeping the query in SourceUrl and NOT re-searching
        Assert.Single(search.SearchCalls);
        Assert.Equal(2, session.StartCalls.Count);
        Assert.Equal(hit.Url, session.StartCalls[1].SourceInput);
        Assert.Equal("bad apple", vm.SourceUrl);
    }

    [Theory]
    [InlineData("demo://waves")]
    [InlineData("https://youtu.be/FtutLA63Cp8")]
    [InlineData("https://example.com/sample.mp4")]
    public async Task Studio_DirectSources_NeverInvokeSearchService(string input)
    {
        var (vm, session, _, _, _, _, search) = CreateStudioWithSearch();
        await using var _ = vm;

        await vm.InitializeAsync();
        await vm.StartStreamAsync(input);

        Assert.Empty(search.SearchCalls);
        Assert.Single(session.StartCalls);
        Assert.Equal(input, session.StartCalls[0].SourceInput);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 1500)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
            {
                break;
            }

            await Task.Delay(10);
        }
    }

    // =========================================================================
    // Clean In-Memory Test Fakes
    // =========================================================================

    private sealed class FakePlaybackSession : IAsciiPlaybackSession
    {
        public string AudioToken { get; } = "test-audio-token";
        public AsciiRenderOptions Options { get; private set; } = new AsciiRenderOptions().Normalized();
        public StreamTelemetry Telemetry { get; private set; } = StreamTelemetry.Initial();
        public AsciiFrame? LatestFrame { get; private set; }

        public event Func<AsciiFrame, Task>? OnFrameAsync;
        public event Func<StreamTelemetry, Task>? OnTelemetryChangedAsync;

        public List<(string SourceInput, AsciiRenderOptions? Options, TimeSpan? StartOffset)> StartCalls { get; } = [];
        public Func<string, CancellationToken, Task>? OnStartAsync { get; set; }
        public int PauseCalls { get; private set; }
        public int ResumeCalls { get; private set; }
        public int StopCalls { get; private set; }
        public List<TimeSpan> SeekCalls { get; } = [];
        public List<AsciiRenderOptions> UpdateOptionsCalls { get; } = [];
        public List<(double PositionSeconds, bool IsPlaying)> AudioClockReports { get; } = [];

        public void ReportAudioClock(double playbackPositionSeconds, bool isPlaying) =>
            AudioClockReports.Add((playbackPositionSeconds, isPlaying));

        public void SetLatestFrame(AsciiFrame? frame) => LatestFrame = frame;

        public Task EmitFrameAsync(AsciiFrame frame)
        {
            LatestFrame = frame;
            return OnFrameAsync?.Invoke(frame) ?? Task.CompletedTask;
        }

        public Task EmitTelemetryAsync(StreamTelemetry telemetry)
        {
            Telemetry = telemetry;
            return OnTelemetryChangedAsync?.Invoke(telemetry) ?? Task.CompletedTask;
        }

        public async Task StartAsync(
            string sourceInput,
            AsciiRenderOptions? options = null,
            TimeSpan? startOffset = null,
            CancellationToken cancellationToken = default)
        {
            StartCalls.Add((sourceInput, options, startOffset));
            if (options is not null)
            {
                Options = options.Normalized();
            }

            if (OnStartAsync is not null)
            {
                await OnStartAsync(sourceInput, cancellationToken);
            }
        }

        public Task PauseAsync()
        {
            PauseCalls++;
            return Task.CompletedTask;
        }

        public Task ResumeAsync()
        {
            ResumeCalls++;
            return Task.CompletedTask;
        }

        public Task StopAsync()
        {
            StopCalls++;
            LatestFrame = null;
            Telemetry = StreamTelemetry.Initial(Options.TargetFps);
            return Task.CompletedTask;
        }

        public Task SeekAsync(TimeSpan position)
        {
            SeekCalls.Add(position);
            return Task.CompletedTask;
        }

        public Task UpdateOptionsAsync(AsciiRenderOptions newOptions)
        {
            Options = newOptions.Normalized();
            UpdateOptionsCalls.Add(Options);
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeVideoSourceResolver : IVideoSourceResolver
    {
        public static readonly IReadOnlyList<DemoPreset> DefaultDemos =
        [
            new DemoPreset("testsrc", "SMPTE Motion Test", "SMPTE bars", "demo://testsrc"),
            new DemoPreset("waves", "RGB Color Waves", "Color waves", "demo://waves")
        ];

        public IReadOnlyList<DemoPreset> DemoPresets => DefaultDemos;

        public string? TryExtractYouTubeVideoId(string input) => YouTubeSampleCatalog.TryExtractVideoId(input);

        public Task<VideoInfo> ResolveAsync(string input, CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateVideo(sourceInput: input));
    }

    private sealed class FakeFfmpegFrameStream : IFfmpegFrameStream
    {
        public bool IsAvailable { get; set; } = true;
        public bool ThrowOnCheck { get; set; }

        public Task<bool> IsFfmpegAvailableAsync(CancellationToken cancellationToken = default)
        {
            if (ThrowOnCheck)
            {
                throw new InvalidOperationException("Simulated FFmpeg probe failure.");
            }

            return Task.FromResult(IsAvailable);
        }

        public async IAsyncEnumerable<RawVideoFrame> StreamFramesAsync(
            VideoInfo video,
            int columns,
            int rows,
            int targetFps,
            TimeSpan startOffset,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask;
            yield break;
        }
    }

    private sealed class FakeAsciiConverter : IAsciiConverter
    {
        public string GetCharacterRamp(CharacterSetPreset preset) => preset switch
        {
            CharacterSetPreset.Blocks => " ░▒▓█",
            CharacterSetPreset.Matrix => " .:01",
            CharacterSetPreset.Minimal => " .+*#",
            _ => " .:-=+*#%@"
        };

        public (int Columns, int Rows) CalculateGridSize(
            int targetColumns,
            int sourceWidth,
            int sourceHeight,
            double charAspectRatio = 0.48) => (targetColumns, 32);

        public AsciiFrame ConvertRgb24(
            ReadOnlySpan<byte> rgb24,
            int columns,
            int rows,
            AsciiRenderOptions options,
            long frameNumber,
            TimeSpan timestamp) =>
            CreateFrame(frameNumber, "#", columns, rows, timestamp: timestamp);
    }

    private sealed class FakeStudioBrowserInterop : IStudioBrowserInterop
    {
        public sealed record MonoRenderCall(
            string Text,
            int Columns,
            int Rows,
            ColorTheme Theme,
            string RampChars,
            BackgroundMode BackgroundMode,
            int BacklightStrength);

        public sealed record ColorRenderCall(
            string Text,
            byte[] RgbBytes,
            int Columns,
            int Rows,
            BackgroundMode BackgroundMode,
            int BacklightStrength);

        public sealed record MonoEnqueueCall(
            string Text,
            int Columns,
            int Rows,
            ColorTheme Theme,
            string RampChars,
            BackgroundMode BackgroundMode,
            int BacklightStrength,
            double TimestampMs,
            int TargetFps,
            int Generation);

        public sealed record ColorEnqueueCall(
            string Text,
            byte[] RgbBytes,
            int Columns,
            int Rows,
            BackgroundMode BackgroundMode,
            int BacklightStrength,
            double TimestampMs,
            int TargetFps,
            int Generation);

        public sealed record PlayAudioCall(string Url, double NormalizedVolume, bool Muted);
        public sealed record DownloadCall(string Filename, string Text);

        public List<MonoRenderCall> MonoRenderCalls { get; } = [];
        public List<ColorRenderCall> ColorRenderCalls { get; } = [];
        public List<MonoEnqueueCall> MonoEnqueueCalls { get; } = [];
        public List<ColorEnqueueCall> ColorEnqueueCalls { get; } = [];
        public List<PlayAudioCall> PlayAudioCalls { get; } = [];
        public List<string> CopyCalls { get; } = [];
        public List<DownloadCall> DownloadCalls { get; } = [];
        public List<double> SetVolumeCalls { get; } = [];
        public List<bool> SetMutedCalls { get; } = [];

        public int ClearViewportCalls { get; private set; }
        public int FlushFrameBufferCalls { get; private set; }
        public int GetAudioClockCalls { get; private set; }
        public int FullscreenCalls { get; private set; }
        public int UnlockAudioCalls { get; private set; }
        public int PauseAudioCalls { get; private set; }
        public int StopAudioCalls { get; private set; }
        public int RegisterShortcutsCalls { get; private set; }
        public int UnregisterShortcutsCalls { get; private set; }

        public bool CopyResult { get; set; } = true;
        public bool FullscreenResult { get; set; }
        public AudioPlayResult? DefaultPlayAudioResult { get; set; } = new(Started: true, AutoplayBlocked: false);
        public Task<AudioPlayResult?>? NextPlayAudioTask { get; set; }
        public AudioClockSnapshot? NextAudioClock { get; set; }

        public Task RegisterShortcutsAsync<T>(DotNetObjectReference<T> dotNetRef) where T : class
        {
            RegisterShortcutsCalls++;
            return Task.CompletedTask;
        }

        public Task UnregisterShortcutsAsync()
        {
            UnregisterShortcutsCalls++;
            return Task.CompletedTask;
        }

        public Task RenderColorFrameAsync(
            ViewportSurfaces surfaces,
            string text,
            byte[] rgbBytes,
            int columns,
            int rows,
            BackgroundMode backgroundMode,
            int backlightStrength)
        {
            ColorRenderCalls.Add(new ColorRenderCall(text, rgbBytes, columns, rows, backgroundMode, backlightStrength));
            return Task.CompletedTask;
        }

        public Task RenderMonoFrameAsync(
            ViewportSurfaces surfaces,
            string text,
            int columns,
            int rows,
            ColorTheme theme,
            string rampChars,
            BackgroundMode backgroundMode,
            int backlightStrength)
        {
            MonoRenderCalls.Add(new MonoRenderCall(text, columns, rows, theme, rampChars, backgroundMode, backlightStrength));
            return Task.CompletedTask;
        }

        public Task ClearViewportAsync(ViewportSurfaces surfaces)
        {
            ClearViewportCalls++;
            return Task.CompletedTask;
        }

        public Task<bool> CopyTextAsync(string text)
        {
            CopyCalls.Add(text);
            return Task.FromResult(CopyResult);
        }

        public Task DownloadTextAsync(string filename, string text)
        {
            DownloadCalls.Add(new DownloadCall(filename, text));
            return Task.CompletedTask;
        }

        public Task<bool> ToggleFullscreenAsync(ElementReference viewportContainer)
        {
            FullscreenCalls++;
            return Task.FromResult(FullscreenResult);
        }

        public Task UnlockAudioAsync()
        {
            UnlockAudioCalls++;
            return Task.CompletedTask;
        }

        public Task<AudioPlayResult?> PlayAudioAsync(string url, double normalizedVolume, bool muted)
        {
            PlayAudioCalls.Add(new PlayAudioCall(url, normalizedVolume, muted));
            if (NextPlayAudioTask is { } customTask)
            {
                NextPlayAudioTask = null;
                return customTask;
            }

            return Task.FromResult(DefaultPlayAudioResult);
        }

        public Task PauseAudioAsync()
        {
            PauseAudioCalls++;
            return Task.CompletedTask;
        }

        public Task StopAudioAsync()
        {
            StopAudioCalls++;
            return Task.CompletedTask;
        }

        public Task<AudioPlayResult?> SetAudioVolumeAsync(double normalizedVolume)
        {
            SetVolumeCalls.Add(normalizedVolume);
            return Task.FromResult<AudioPlayResult?>(new AudioPlayResult(Started: true, AutoplayBlocked: false));
        }

        public Task<AudioPlayResult?> SetAudioMutedAsync(bool muted)
        {
            SetMutedCalls.Add(muted);
            return Task.FromResult<AudioPlayResult?>(new AudioPlayResult(Started: !muted, AutoplayBlocked: false));
        }

        public Task EnqueueColorFrameAsync(
            ViewportSurfaces surfaces,
            string text,
            byte[] rgbBytes,
            int columns,
            int rows,
            BackgroundMode backgroundMode,
            int backlightStrength,
            double timestampMs,
            int targetFps,
            int generation)
        {
            ColorEnqueueCalls.Add(new ColorEnqueueCall(
                text, rgbBytes, columns, rows, backgroundMode, backlightStrength, timestampMs, targetFps, generation));
            return Task.CompletedTask;
        }

        public Task EnqueueMonoFrameAsync(
            ViewportSurfaces surfaces,
            string text,
            int columns,
            int rows,
            ColorTheme theme,
            string rampChars,
            BackgroundMode backgroundMode,
            int backlightStrength,
            double timestampMs,
            int targetFps,
            int generation)
        {
            MonoEnqueueCalls.Add(new MonoEnqueueCall(
                text, columns, rows, theme, rampChars, backgroundMode, backlightStrength, timestampMs, targetFps, generation));
            return Task.CompletedTask;
        }

        public Task FlushFrameBufferAsync()
        {
            FlushFrameBufferCalls++;
            return Task.CompletedTask;
        }

        public Task<AudioClockSnapshot?> GetAudioClockAsync()
        {
            GetAudioClockCalls++;
            return Task.FromResult(NextAudioClock);
        }
    }

    private sealed class FakeYouTubeSearchService : IYouTubeSearchService
    {
        public bool IsConfigured { get; set; } = true;
        public bool IsAvailable { get; set; } = true;
        public YouTubeSearchResult? NextResult { get; set; }
        public Exception? NextException { get; set; }
        public Func<string, YouTubeSearchOptions?, CancellationToken, Task<YouTubeSearchResult>>? CustomSearchAsync { get; set; }
        public List<(string Query, YouTubeSearchOptions? Options)> SearchCalls { get; } = [];

        public Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(IsAvailable);

        public Task<YouTubeSearchResult> SearchAsync(
            string query,
            YouTubeSearchOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            SearchCalls.Add((query, options));

            if (CustomSearchAsync is not null)
            {
                return CustomSearchAsync(query, options, cancellationToken);
            }

            if (NextException is { } ex)
            {
                NextException = null;
                return Task.FromException<YouTubeSearchResult>(ex);
            }

            return Task.FromResult(NextResult ?? YouTubeSearchResult.Empty(query));
        }
    }
}
