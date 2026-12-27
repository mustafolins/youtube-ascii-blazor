using System.Runtime.CompilerServices;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using Xunit;
using YoutubeAsciiBlazor.Components;
using YoutubeAsciiBlazor.Components.Layout;
using YoutubeAsciiBlazor.Components.Pages;
using YoutubeAsciiBlazor.Components.Studio;
using YoutubeAsciiBlazor.Models;
using YoutubeAsciiBlazor.Services;
using YoutubeAsciiBlazor.ViewModels;

namespace YoutubeAsciiBlazor.Tests.Components;

public class HomeAndLayoutTests
{
    // =========================================================================
    // MainLayout Tests
    // =========================================================================

    [Fact]
    public void MainLayout_RendersStudioShellWithBodyAndBlazorErrorUi()
    {
        using var ctx = new BunitContext();

        var cut = ctx.Render<MainLayout>(parameters => parameters
            .Add(layout => layout.Body, builder =>
            {
                builder.OpenElement(0, "div");
                builder.AddAttribute(1, "class", "test-body-content");
                builder.AddContent(2, "Live ASCII Studio Body");
                builder.CloseElement();
            }));

        var shell = cut.Find("div.studio-shell");
        var bodyProbe = shell.QuerySelector("div.test-body-content");
        Assert.NotNull(bodyProbe);
        Assert.Equal("Live ASCII Studio Body", bodyProbe.TextContent);

        var errorUi = cut.Find("#blazor-error-ui");
        Assert.True(errorUi.HasAttribute("data-nosnippet"));
        Assert.Contains("An unhandled error has occurred.", errorUi.TextContent);

        var reloadLink = errorUi.QuerySelector("a.reload");
        Assert.NotNull(reloadLink);
        Assert.Equal(".", reloadLink.GetAttribute("href"));
        Assert.Equal("Reload", reloadLink.TextContent);

        var dismissButton = errorUi.QuerySelector("span.dismiss");
        Assert.NotNull(dismissButton);
        Assert.Equal("\u2715", dismissButton.TextContent);
        Assert.Contains("blazor-error-ui", dismissButton.GetAttribute("onclick") ?? string.Empty);
    }

    // =========================================================================
    // Home (Home.razor & Home.razor.cs) Tests
    // =========================================================================

    [Fact]
    public async Task Home_InitialRender_MountsStudioComponents_InitializesViewModel_AttachesViewport_AndRegistersShortcutsOnce()
    {
        await using var ctx = new BunitContext();
        var harness = RegisterStudioServices(ctx);

        var cut = ctx.Render<Home>();

        // Mounts workspace and all four studio child components
        Assert.NotNull(cut.Find("main.studio-workspace"));
        Assert.True(cut.HasComponent<UrlSourceBar>());
        Assert.True(cut.HasComponent<AsciiViewport>());
        Assert.True(cut.HasComponent<StreamHud>());
        Assert.True(cut.HasComponent<ControlDeck>());

        // Calls ViewModel.InitializeAsync() and updates FFmpeg readiness pill
        Assert.Equal(1, harness.Ffmpeg.IsFfmpegAvailableCalls);
        Assert.False(harness.ViewModel.IsCheckingFfmpeg);
        Assert.True(harness.ViewModel.IsFfmpegAvailable);
        cut.WaitForAssertion(() =>
        {
            var pill = cut.Find(".ffmpeg-pill");
            Assert.Contains("ok", pill.ClassList);
            Assert.Contains("FFMPEG READY", pill.TextContent);
        });

        // Attaches viewport SurfaceRefs
        Assert.True(harness.ViewModel.IsViewportAttached);
        var viewportRefs = cut.FindComponent<AsciiViewport>().Instance.SurfaceRefs;
        Assert.False(string.IsNullOrEmpty(viewportRefs.ViewportContainer.Id));
        Assert.False(string.IsNullOrEmpty(viewportRefs.ViewportScreen.Id));
        Assert.False(string.IsNullOrEmpty(viewportRefs.PreElement.Id));
        Assert.False(string.IsNullOrEmpty(viewportRefs.UnderlayCanvasElement.Id));
        Assert.False(string.IsNullOrEmpty(viewportRefs.CanvasElement.Id));

        // Registers shortcuts exactly once on first render
        Assert.Equal(1, harness.Interop.RegisterShortcutsCalls);
        Assert.NotNull(harness.Interop.LastRegisteredDotNetRef);

        // Subsequent re-renders must NOT re-register shortcuts
        cut.Render();
        await harness.Session.EmitTelemetryAsync(CreateTelemetry(
            PlaybackStatus.Streaming,
            actualFps: 18.0,
            framesRendered: 10,
            video: CreateVideo()));

        cut.WaitForAssertion(() =>
            Assert.Contains("LIVE 18.0 FPS", cut.Find(".viewport-badge").TextContent));

        Assert.Equal(1, harness.Interop.RegisterShortcutsCalls);
    }

    [Fact]
    public async Task Home_HandleShortcutAsync_DispatchesAllShortcuts_AndIsNoOpAfterDispose()
    {
        await using var ctx = new BunitContext();
        var harness = RegisterStudioServices(ctx);
        harness.ViewModel.CopyFeedbackDuration = TimeSpan.FromSeconds(10);
        harness.Interop.FullscreenResult = true;

        var cut = ctx.Render<Home>();

        // Prepare active streaming state and a rendered frame
        var frame = CreateFrame(frameNumber: 7, text: "@@#\n..*");
        harness.Session.SetLatestFrame(frame);
        await harness.Session.EmitTelemetryAsync(CreateTelemetry(
            PlaybackStatus.Streaming,
            actualFps: 20.0,
            framesRendered: 7,
            video: CreateVideo()));

        cut.WaitForAssertion(() =>
            Assert.Contains("LIVE 20.0 FPS", cut.Find(".viewport-badge").TextContent));

        // togglePlay -> pauses active stream & audio
        await cut.InvokeAsync(() => cut.Instance.HandleShortcutAsync("togglePlay"));
        Assert.Equal(1, harness.Interop.PauseAudioCalls);
        Assert.Equal(1, harness.Session.PauseCalls);

        // fullscreen -> toggles fullscreen via interop and updates DOM button
        await cut.InvokeAsync(() => cut.Instance.HandleShortcutAsync("fullscreen"));
        Assert.Equal(1, harness.Interop.FullscreenCalls);
        Assert.True(harness.ViewModel.IsFullscreen);
        cut.WaitForAssertion(() =>
            Assert.Equal("Exit Fullscreen", cut.Find("button[title='Toggle fullscreen viewport (F)']").TextContent.Trim()));

        // copy -> copies latest frame text and shows Copied! feedback
        await cut.InvokeAsync(() => cut.Instance.HandleShortcutAsync("copy"));
        Assert.Single(harness.Interop.CopyCalls);
        Assert.Equal(frame.Text, harness.Interop.CopyCalls[0]);
        Assert.True(harness.ViewModel.CopiedRecently);
        cut.WaitForAssertion(() =>
            Assert.Equal("✓ Copied!", cut.Find("button[title='Copy current ASCII frame to clipboard (C)']").TextContent.Trim()));

        // toggleMute -> mutes audio and updates mute button state
        await cut.InvokeAsync(() => cut.Instance.HandleShortcutAsync("toggleMute"));
        Assert.True(harness.ViewModel.IsMuted);
        Assert.Contains(true, harness.Interop.SetMutedCalls);
        cut.WaitForAssertion(() =>
            Assert.Contains("is-muted", cut.Find("button.audio-mute-btn").ClassList));

        // Dispose Home and verify HandleShortcutAsync becomes a no-op
        await cut.Instance.DisposeAsync();

        int pauseAudioBefore = harness.Interop.PauseAudioCalls;
        int pauseSessionBefore = harness.Session.PauseCalls;
        int fullscreenBefore = harness.Interop.FullscreenCalls;
        int copyBefore = harness.Interop.CopyCalls.Count;
        int muteBefore = harness.Interop.SetMutedCalls.Count;

        await cut.Instance.HandleShortcutAsync("togglePlay");
        await cut.Instance.HandleShortcutAsync("fullscreen");
        await cut.Instance.HandleShortcutAsync("copy");
        await cut.Instance.HandleShortcutAsync("toggleMute");

        Assert.Equal(pauseAudioBefore, harness.Interop.PauseAudioCalls);
        Assert.Equal(pauseSessionBefore, harness.Session.PauseCalls);
        Assert.Equal(fullscreenBefore, harness.Interop.FullscreenCalls);
        Assert.Equal(copyBefore, harness.Interop.CopyCalls.Count);
        Assert.Equal(muteBefore, harness.Interop.SetMutedCalls.Count);
    }

    [Fact]
    public async Task Home_HandleFullscreenChangedAsync_UpdatesFullscreenButtonLabel_AndIsNoOpAfterDispose()
    {
        await using var ctx = new BunitContext();
        var harness = RegisterStudioServices(ctx);

        var cut = ctx.Render<Home>();

        Assert.Equal("Fullscreen", cut.Find("button[title='Toggle fullscreen viewport (F)']").TextContent.Trim());

        await cut.InvokeAsync(() => cut.Instance.HandleFullscreenChangedAsync(true));
        cut.WaitForAssertion(() =>
        {
            Assert.True(harness.ViewModel.IsFullscreen);
            Assert.Equal("Exit Fullscreen", cut.Find("button[title='Toggle fullscreen viewport (F)']").TextContent.Trim());
        });

        await cut.InvokeAsync(() => cut.Instance.HandleFullscreenChangedAsync(false));
        cut.WaitForAssertion(() =>
        {
            Assert.False(harness.ViewModel.IsFullscreen);
            Assert.Equal("Fullscreen", cut.Find("button[title='Toggle fullscreen viewport (F)']").TextContent.Trim());
        });

        // After DisposeAsync(), HandleFullscreenChangedAsync is a no-op
        await cut.Instance.DisposeAsync();
        await cut.Instance.HandleFullscreenChangedAsync(true);
        Assert.False(harness.ViewModel.IsFullscreen);
    }

    [Fact]
    public async Task Home_ViewModelPropertyChanged_ReactivelyUpdatesRenderedDom()
    {
        await using var ctx = new BunitContext();
        var harness = RegisterStudioServices(ctx);

        var cut = ctx.Render<Home>();

        Assert.Equal("STANDBY", cut.Find(".viewport-badge").TextContent.Trim());
        Assert.Equal("No active stream", cut.Find(".hud-video-title").TextContent.Trim());

        await harness.Session.EmitTelemetryAsync(CreateTelemetry(
            PlaybackStatus.Streaming,
            actualFps: 19.6,
            targetFps: 20,
            framesRendered: 128,
            video: CreateVideo(title: "Synthwave Test Broadcast", author: "ASCII Studio")));

        cut.WaitForAssertion(() =>
        {
            var badge = cut.Find(".viewport-badge");
            Assert.Contains("live", badge.ClassList);
            Assert.Equal("LIVE 19.6 FPS", badge.TextContent.Trim());
            Assert.Equal("Synthwave Test Broadcast", cut.Find(".hud-video-title").TextContent.Trim());
            Assert.Contains("Pause", cut.Find("button[title='Play or Pause (Space)']").TextContent);
        });
    }

    [Fact]
    public async Task Home_DisposeAsync_UnsubscribesDisposesResources_IsIdempotent_AndIgnoresSubsequentPropertyChanged()
    {
        await using var ctx = new BunitContext();
        var harness = RegisterStudioServices(ctx);

        var cut = ctx.Render<Home>();
        var registeredRef = Assert.IsType<DotNetObjectReference<Home>>(harness.Interop.LastRegisteredDotNetRef);

        // First disposal unsubscribes, disposes ViewModel, and disposes _dotNetRef
        await cut.Instance.DisposeAsync();

        Assert.Equal(1, harness.Interop.UnregisterShortcutsCalls);
        Assert.Equal(1, harness.Interop.StopAudioCalls);
        Assert.Throws<ObjectDisposedException>(() => _ = registeredRef.Value);

        int renderCountAfterDispose = cut.RenderCount;

        // Second disposal is idempotent
        await cut.Instance.DisposeAsync();
        Assert.Equal(1, harness.Interop.UnregisterShortcutsCalls);
        Assert.Equal(1, harness.Interop.StopAudioCalls);

        // Subsequent PropertyChanged events on StudioViewModel must not throw or re-render Home
        int propertyChangedCount = 0;
        harness.ViewModel.PropertyChanged += (_, _) => propertyChangedCount++;
        harness.ViewModel.SourceUrl = "https://www.youtube.com/watch?v=dQw4w9WgXcQ";
        await harness.Session.EmitTelemetryAsync(CreateTelemetry(PlaybackStatus.Error, errorMessage: "After dispose"));

        Assert.Equal(1, propertyChangedCount);
        Assert.Equal(renderCountAfterDispose, cut.RenderCount);
    }

    [Fact]
    public async Task Home_DisposedWhileFfmpegCheckPending_DoesNotThrowWhenCheckCompletes()
    {
        await using var ctx = new BunitContext();
        var ffmpegTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var harness = RegisterStudioServices(ctx, ffmpeg => ffmpeg.PendingCheckTask = ffmpegTcs.Task);

        var cut = ctx.Render<Home>();
        Assert.True(harness.ViewModel.IsCheckingFfmpeg);

        await cut.Instance.DisposeAsync();

        // Completing the in-flight FFmpeg probe after Home disposal must not throw
        ffmpegTcs.SetResult(true);
        await Task.Yield();
        await Task.Delay(20);

        Assert.False(harness.ViewModel.IsCheckingFfmpeg);
        Assert.Equal(1, harness.Interop.UnregisterShortcutsCalls);
    }

    // =========================================================================
    // Routes.razor Tests
    // =========================================================================

    [Fact]
    public async Task Routes_RootRoute_RendersHomeInsideMainLayout()
    {
        await using var ctx = new BunitContext();
        var harness = RegisterStudioServices(ctx);
        var focusInvocation = ctx.JSInterop.SetupVoid("Blazor._internal.domWrapper.focusBySelector", "h1");

        var nav = ctx.Services.GetRequiredService<NavigationManager>();
        nav.NavigateTo("/");

        var cut = ctx.Render<Routes>();

        Assert.True(cut.HasComponent<MainLayout>());
        Assert.True(cut.HasComponent<Home>());

        var shell = cut.Find("div.studio-shell");
        Assert.NotNull(shell.QuerySelector("main.studio-workspace"));
        Assert.NotNull(cut.Find("#blazor-error-ui"));
        Assert.True(cut.HasComponent<UrlSourceBar>());
        Assert.True(cut.HasComponent<AsciiViewport>());
        Assert.True(cut.HasComponent<StreamHud>());
        Assert.True(cut.HasComponent<ControlDeck>());
        Assert.Equal(1, harness.Interop.RegisterShortcutsCalls);
        Assert.Single(focusInvocation.Invocations);
    }

    [Fact]
    public async Task Routes_UnknownRoute_RendersNotFoundInsideMainLayout()
    {
        await using var ctx = new BunitContext();
        RegisterStudioServices(ctx);
        ctx.JSInterop.SetupVoid("Blazor._internal.domWrapper.focusBySelector", _ => true);

        var nav = ctx.Services.GetRequiredService<NavigationManager>();
        nav.NavigateTo("/non-existent-route");

        var cut = ctx.Render<Routes>();

        Assert.True(cut.HasComponent<MainLayout>());
        Assert.False(cut.HasComponent<Home>());

        var shell = cut.Find("div.studio-shell");
        var notFoundPanel = shell.QuerySelector("div.studio-workspace div.studio-panel.not-found-panel");
        Assert.NotNull(notFoundPanel);

        var heading = notFoundPanel.QuerySelector("h1");
        Assert.NotNull(heading);
        Assert.Equal("404 // NO SIGNAL", heading.TextContent.Trim());

        var message = notFoundPanel.QuerySelector("p");
        Assert.NotNull(message);
        Assert.Equal("The requested broadcast channel does not exist.", message.TextContent.Trim());

        var returnLink = notFoundPanel.QuerySelector("a.btn.btn-primary");
        Assert.NotNull(returnLink);
        Assert.Equal("/", returnLink.GetAttribute("href"));
        Assert.Equal("Return to Studio", returnLink.TextContent.Trim());
    }

    [Fact]
    public async Task Routes_NavigateFromNotFoundToRoot_TransitionsToHome()
    {
        await using var ctx = new BunitContext();
        RegisterStudioServices(ctx);
        ctx.JSInterop.SetupVoid("Blazor._internal.domWrapper.focusBySelector", _ => true);

        var nav = ctx.Services.GetRequiredService<NavigationManager>();
        nav.NavigateTo("/unknown-channel");

        var cut = ctx.Render<Routes>();
        Assert.Equal("404 // NO SIGNAL", cut.Find(".not-found-panel h1").TextContent.Trim());
        Assert.False(cut.HasComponent<Home>());

        await cut.InvokeAsync(() => nav.NavigateTo("/"));

        cut.WaitForAssertion(() =>
        {
            Assert.True(cut.HasComponent<Home>());
            Assert.NotNull(cut.Find("div.studio-shell main.studio-workspace"));
        });
    }

    // =========================================================================
    // Test Harness & Clean In-Memory Fakes
    // =========================================================================

    private sealed record StudioTestHarness(
        StudioViewModel ViewModel,
        FakePlaybackSession Session,
        FakeVideoSourceResolver Resolver,
        FakeFfmpegFrameStream Ffmpeg,
        FakeAsciiConverter Converter,
        FakeStudioBrowserInterop Interop,
        FakeYouTubeSearchService Search);

    private static StudioTestHarness RegisterStudioServices(
        BunitContext ctx,
        Action<FakeFfmpegFrameStream>? configureFfmpeg = null)
    {
        var session = new FakePlaybackSession();
        var resolver = new FakeVideoSourceResolver();
        var ffmpeg = new FakeFfmpegFrameStream();
        configureFfmpeg?.Invoke(ffmpeg);
        var converter = new FakeAsciiConverter();
        var interop = new FakeStudioBrowserInterop();
        var search = new FakeYouTubeSearchService();
        var vm = new StudioViewModel(session, resolver, ffmpeg, converter, interop, search);

        ctx.Services.AddSingleton<IAsciiPlaybackSession>(session);
        ctx.Services.AddSingleton<IVideoSourceResolver>(resolver);
        ctx.Services.AddSingleton<IFfmpegFrameStream>(ffmpeg);
        ctx.Services.AddSingleton<IAsciiConverter>(converter);
        ctx.Services.AddSingleton<IStudioBrowserInterop>(interop);
        ctx.Services.AddSingleton<IYouTubeSearchService>(search);
        ctx.Services.AddSingleton(vm);

        return new StudioTestHarness(vm, session, resolver, ffmpeg, converter, interop, search);
    }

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
        double averageConversionMs = 1.2,
        TimeSpan? elapsed = null,
        VideoInfo? video = null,
        string? errorMessage = null) =>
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
            ErrorMessage: errorMessage);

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

    private sealed class FakePlaybackSession : IAsciiPlaybackSession
    {
        public string AudioToken { get; } = "test-audio-token";
        public AsciiRenderOptions Options { get; private set; } = new AsciiRenderOptions().Normalized();
        public StreamTelemetry Telemetry { get; private set; } = StreamTelemetry.Initial();
        public AsciiFrame? LatestFrame { get; private set; }

        public event Func<AsciiFrame, Task>? OnFrameAsync
        {
            add { }
            remove { }
        }
        public event Func<StreamTelemetry, Task>? OnTelemetryChangedAsync;

        public int PauseCalls { get; private set; }
        public int ResumeCalls { get; private set; }
        public int StopCalls { get; private set; }

        public void SetLatestFrame(AsciiFrame? frame) => LatestFrame = frame;

        public Task EmitTelemetryAsync(StreamTelemetry telemetry)
        {
            Telemetry = telemetry;
            return OnTelemetryChangedAsync?.Invoke(telemetry) ?? Task.CompletedTask;
        }

        public Task StartAsync(
            string sourceInput,
            AsciiRenderOptions? options = null,
            TimeSpan? startOffset = null,
            CancellationToken cancellationToken = default)
        {
            if (options is not null)
            {
                Options = options.Normalized();
            }

            return Task.CompletedTask;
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

        public Task SeekAsync(TimeSpan position) => Task.CompletedTask;

        public Task UpdateOptionsAsync(AsciiRenderOptions newOptions)
        {
            Options = newOptions.Normalized();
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
        public Task<bool>? PendingCheckTask { get; set; }
        public int IsFfmpegAvailableCalls { get; private set; }

        public Task<bool> IsFfmpegAvailableAsync(CancellationToken cancellationToken = default)
        {
            IsFfmpegAvailableCalls++;
            return PendingCheckTask ?? Task.FromResult(IsAvailable);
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
        public string GetCharacterRamp(CharacterSetPreset preset) => " .:-=+*#%@";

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
        public List<string> CopyCalls { get; } = [];
        public List<bool> SetMutedCalls { get; } = [];
        public object? LastRegisteredDotNetRef { get; private set; }

        public int RegisterShortcutsCalls { get; private set; }
        public int UnregisterShortcutsCalls { get; private set; }
        public int FullscreenCalls { get; private set; }
        public int PauseAudioCalls { get; private set; }
        public int StopAudioCalls { get; private set; }

        public bool FullscreenResult { get; set; }

        public Task RegisterShortcutsAsync<T>(DotNetObjectReference<T> dotNetRef) where T : class
        {
            RegisterShortcutsCalls++;
            LastRegisteredDotNetRef = dotNetRef;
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
            int backlightStrength) => Task.CompletedTask;

        public Task RenderMonoFrameAsync(
            ViewportSurfaces surfaces,
            string text,
            int columns,
            int rows,
            ColorTheme theme,
            string rampChars,
            BackgroundMode backgroundMode,
            int backlightStrength) => Task.CompletedTask;

        public Task ClearViewportAsync(ViewportSurfaces surfaces) => Task.CompletedTask;

        public Task<bool> CopyTextAsync(string text)
        {
            CopyCalls.Add(text);
            return Task.FromResult(true);
        }

        public Task DownloadTextAsync(string filename, string text) => Task.CompletedTask;

        public Task<bool> ToggleFullscreenAsync(ElementReference viewportContainer)
        {
            FullscreenCalls++;
            return Task.FromResult(FullscreenResult);
        }

        public Task UnlockAudioAsync() => Task.CompletedTask;

        public Task<AudioPlayResult?> PlayAudioAsync(string url, double normalizedVolume, bool muted) =>
            Task.FromResult<AudioPlayResult?>(new AudioPlayResult(Started: true, AutoplayBlocked: false));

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

        public Task<AudioPlayResult?> SetAudioVolumeAsync(double normalizedVolume) =>
            Task.FromResult<AudioPlayResult?>(new AudioPlayResult(Started: true, AutoplayBlocked: false));

        public Task<AudioPlayResult?> SetAudioMutedAsync(bool muted)
        {
            SetMutedCalls.Add(muted);
            return Task.FromResult<AudioPlayResult?>(new AudioPlayResult(Started: !muted, AutoplayBlocked: false));
        }
    }

    private sealed class FakeYouTubeSearchService : IYouTubeSearchService
    {
        public bool IsConfigured => true;

        public Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(true);

        public Task<YouTubeSearchResult> SearchAsync(
            string query,
            YouTubeSearchOptions? options = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(YouTubeSearchResult.Empty(query));
    }
}
