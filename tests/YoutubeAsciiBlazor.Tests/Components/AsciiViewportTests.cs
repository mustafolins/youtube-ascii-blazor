using Bunit;
using Xunit;
using YoutubeAsciiBlazor.Components.Studio;
using YoutubeAsciiBlazor.Models;
using YoutubeAsciiBlazor.Services;
using YoutubeAsciiBlazor.ViewModels;

namespace YoutubeAsciiBlazor.Tests.Components;

public sealed class AsciiViewportTests : BunitContext
{
    private static StreamTelemetry CreateTelemetry(
        PlaybackStatus status,
        double actualFps = 0,
        string? errorMessage = null,
        double bufferedSeconds = 0,
        double targetBufferSeconds = 0,
        int bufferedFrames = 0) =>
        new(
            Status: status,
            ActualFps: actualFps,
            TargetFps: 20,
            FramesRendered: 0,
            FramesDropped: 0,
            Columns: 120,
            Rows: 32,
            AverageConversionMs: 1.2,
            Elapsed: TimeSpan.Zero,
            CurrentVideo: null,
            ErrorMessage: errorMessage,
            BufferedSeconds: bufferedSeconds,
            TargetBufferSeconds: targetBufferSeconds,
            BufferedFrames: bufferedFrames);

    [Fact]
    public void SurfaceRefs_ReturnsCapturedNonDefaultDistinctElementReferences()
    {
        var vm = new ViewportViewModel();

        var cut = Render<AsciiViewport>(p => p.Add(c => c.ViewModel, vm));

        ViewportSurfaces surfaces = cut.Instance.SurfaceRefs;

        Assert.False(string.IsNullOrWhiteSpace(surfaces.ViewportContainer.Id));
        Assert.False(string.IsNullOrWhiteSpace(surfaces.ViewportScreen.Id));
        Assert.False(string.IsNullOrWhiteSpace(surfaces.PreElement.Id));
        Assert.False(string.IsNullOrWhiteSpace(surfaces.UnderlayCanvasElement.Id));
        Assert.False(string.IsNullOrWhiteSpace(surfaces.CanvasElement.Id));

        string[] ids =
        [
            surfaces.ViewportContainer.Id,
            surfaces.ViewportScreen.Id,
            surfaces.PreElement.Id,
            surfaces.UnderlayCanvasElement.Id,
            surfaces.CanvasElement.Id
        ];
        Assert.Equal(ids.Length, ids.Distinct(StringComparer.Ordinal).Count());
    }

    [Theory]
    [InlineData(ColorTheme.PhosphorGreen, "theme-phosphor")]
    [InlineData(ColorTheme.AmberCrt, "theme-amber")]
    [InlineData(ColorTheme.ClassicWhite, "theme-white")]
    [InlineData(ColorTheme.LightPaper, "theme-paper")]
    [InlineData(ColorTheme.TrueColorRgb, "theme-rgb")]
    public void ThemeCssClass_AppliesExpectedClassToViewportScreen(ColorTheme theme, string expectedClass)
    {
        var vm = new ViewportViewModel();
        vm.UpdateState(
            CreateTelemetry(PlaybackStatus.Idle),
            new AsciiRenderOptions { Theme = theme },
            hasFrame: false);

        var cut = Render<AsciiViewport>(p => p.Add(c => c.ViewModel, vm));

        var screen = cut.Find(".viewport-screen");
        Assert.Contains(expectedClass, screen.ClassList);
    }

    [Theory]
    [InlineData(PlaybackStatus.Idle, 0.0, "idle", "STANDBY")]
    [InlineData(PlaybackStatus.Resolving, 0.0, "resolving", "RESOLVING")]
    [InlineData(PlaybackStatus.Buffering, 0.0, "buffering", "BUFFERING")]
    [InlineData(PlaybackStatus.Streaming, 19.8, "live", "LIVE 19.8 FPS")]
    [InlineData(PlaybackStatus.Paused, 0.0, "paused", "PAUSED")]
    [InlineData(PlaybackStatus.Error, 0.0, "error", "ERROR")]
    [InlineData(PlaybackStatus.Ended, 0.0, "ended", "ENDED")]
    public void StatusBadge_RendersExpectedClassAndTextForPlaybackStatus(
        PlaybackStatus status,
        double actualFps,
        string expectedBadgeClass,
        string expectedBadgeText)
    {
        var vm = new ViewportViewModel();
        vm.UpdateState(
            CreateTelemetry(status, actualFps: actualFps),
            new AsciiRenderOptions(),
            hasFrame: status is PlaybackStatus.Streaming or PlaybackStatus.Paused or PlaybackStatus.Ended);

        var cut = Render<AsciiViewport>(p => p.Add(c => c.ViewModel, vm));

        var badge = cut.Find(".viewport-badge");
        Assert.Contains(expectedBadgeClass, badge.ClassList);
        Assert.Equal("polite", badge.GetAttribute("aria-live"));
        Assert.Equal(expectedBadgeText, badge.QuerySelectorAll("span")[1].TextContent);
    }

    [Fact]
    public void StatusBadge_RendersSearchingWhenSearchIsActive()
    {
        var vm = new ViewportViewModel();
        vm.UpdateState(
            CreateTelemetry(PlaybackStatus.Idle),
            new AsciiRenderOptions(),
            hasFrame: false,
            searchState: SearchState.Searching("bad apple"));

        var cut = Render<AsciiViewport>(p => p.Add(c => c.ViewModel, vm));

        var badge = cut.Find(".viewport-badge");
        Assert.Contains("resolving", badge.ClassList);
        Assert.Equal("SEARCHING", badge.QuerySelectorAll("span")[1].TextContent);
    }

    [Fact]
    public void StatusBadge_RendersErrorWhenSearchHasError()
    {
        var vm = new ViewportViewModel();
        vm.UpdateState(
            CreateTelemetry(PlaybackStatus.Idle),
            new AsciiRenderOptions(),
            hasFrame: false,
            searchState: SearchState.Failed("bad apple", "Search API unavailable"));

        var cut = Render<AsciiViewport>(p => p.Add(c => c.ViewModel, vm));

        var badge = cut.Find(".viewport-badge");
        Assert.Contains("error", badge.ClassList);
        Assert.Equal("ERROR", badge.QuerySelectorAll("span")[1].TextContent);
    }

    [Fact]
    public void MonochromeMode_ShowsMonoStageAndHidesRgbCanvas()
    {
        var vm = new ViewportViewModel();
        vm.UpdateState(
            CreateTelemetry(PlaybackStatus.Streaming, actualFps: 20.0),
            new AsciiRenderOptions { Theme = ColorTheme.PhosphorGreen },
            hasFrame: true);

        var cut = Render<AsciiViewport>(p => p.Add(c => c.ViewModel, vm));

        var monoStage = cut.Find(".mono-stage");
        var rgbCanvas = cut.Find(".ascii-canvas");
        var underlay = cut.Find(".ascii-underlay");

        Assert.DoesNotContain("is-hidden", monoStage.ClassList);
        Assert.Contains("is-hidden", rgbCanvas.ClassList);
        Assert.Contains("is-hidden", underlay.ClassList);
    }

    [Fact]
    public void TrueColorMode_HidesMonoStageAndShowsRgbCanvas()
    {
        var vm = new ViewportViewModel();
        vm.UpdateState(
            CreateTelemetry(PlaybackStatus.Streaming, actualFps: 20.0),
            new AsciiRenderOptions { Theme = ColorTheme.TrueColorRgb },
            hasFrame: true);

        var cut = Render<AsciiViewport>(p => p.Add(c => c.ViewModel, vm));

        var monoStage = cut.Find(".mono-stage");
        var rgbCanvas = cut.Find(".ascii-canvas");

        Assert.Contains("is-hidden", monoStage.ClassList);
        Assert.DoesNotContain("is-hidden", rgbCanvas.ClassList);
    }

    [Fact]
    public void ScanlinesOverlay_RenderedOnlyWhenShowScanlinesIsTrue()
    {
        var vm = new ViewportViewModel();
        vm.UpdateState(
            CreateTelemetry(PlaybackStatus.Idle),
            new AsciiRenderOptions { EnableScanlines = false },
            hasFrame: false);

        var cut = Render<AsciiViewport>(p => p.Add(c => c.ViewModel, vm));
        Assert.Empty(cut.FindAll(".scanlines-overlay"));

        vm.UpdateState(
            CreateTelemetry(PlaybackStatus.Idle),
            new AsciiRenderOptions { EnableScanlines = true },
            hasFrame: false);
        cut.Render();

        var overlay = cut.Find(".scanlines-overlay");
        Assert.Equal("true", overlay.GetAttribute("aria-hidden"));
    }

    [Fact]
    public void SplashOverlay_RendersArtSubtitleAndShortcutHintsWhenIdleWithoutFrame()
    {
        var vm = new ViewportViewModel();

        var cut = Render<AsciiViewport>(p => p.Add(c => c.ViewModel, vm));

        Assert.Single(cut.FindAll(".viewport-overlay"));
        Assert.Equal(vm.SplashArt, cut.Find(".splash-art").TextContent);
        Assert.Contains("live 20 FPS ASCII video", cut.Find(".splash-subtitle").TextContent);

        var keys = cut.FindAll(".shortcut-hints .kbd").Select(e => e.TextContent).ToArray();
        Assert.Equal(["Space", "M", "F", "C"], keys);
        Assert.Empty(cut.FindAll(".resolving-spinner"));
        Assert.Empty(cut.FindAll(".error-banner"));
    }

    [Fact]
    public void ResolvingOverlay_RendersStreamResolvingTitleAndSubtitle()
    {
        var vm = new ViewportViewModel();
        vm.UpdateState(
            CreateTelemetry(PlaybackStatus.Resolving),
            new AsciiRenderOptions(),
            hasFrame: false);

        var cut = Render<AsciiViewport>(p => p.Add(c => c.ViewModel, vm));

        Assert.Single(cut.FindAll(".viewport-overlay"));
        Assert.Single(cut.FindAll(".resolving-spinner"));
        Assert.Equal("RESOLVING VIDEO STREAM", cut.Find(".resolving-title").TextContent);
        Assert.Equal(
            "Negotiating media source and warming up FFmpeg raw RGB24 pipeline...",
            cut.Find(".resolving-sub").TextContent);
        Assert.Empty(cut.FindAll(".splash-art"));
        Assert.Empty(cut.FindAll(".error-banner"));
    }

    [Theory]
    [InlineData("bad apple", "Finding playable videos for \"bad apple\"...")]
    [InlineData("   ", "Finding playable YouTube videos...")]
    public void ResolvingOverlay_RendersYouTubeSearchTitleAndSubtitle(string query, string expectedSubtitle)
    {
        var vm = new ViewportViewModel();
        vm.UpdateState(
            CreateTelemetry(PlaybackStatus.Idle),
            new AsciiRenderOptions(),
            hasFrame: false,
            searchState: SearchState.Searching(query));

        var cut = Render<AsciiViewport>(p => p.Add(c => c.ViewModel, vm));

        Assert.Single(cut.FindAll(".viewport-overlay"));
        Assert.Single(cut.FindAll(".resolving-spinner"));
        Assert.Equal("SEARCHING YOUTUBE", cut.Find(".resolving-title").TextContent);
        Assert.Equal(expectedSubtitle, cut.Find(".resolving-sub").TextContent);
    }

    [Fact]
    public void ErrorOverlay_WithRetryHandler_RendersErrorAndInvokesRetryOnClick()
    {
        int retryCalls = 0;
        var vm = new ViewportViewModel(() =>
        {
            retryCalls++;
            return Task.CompletedTask;
        });
        vm.UpdateState(
            CreateTelemetry(PlaybackStatus.Error, errorMessage: "FFmpeg pipeline disconnected."),
            new AsciiRenderOptions(),
            hasFrame: false);

        var cut = Render<AsciiViewport>(p => p.Add(c => c.ViewModel, vm));

        var banner = cut.Find(".error-banner");
        Assert.Equal("alert", banner.GetAttribute("role"));
        Assert.Equal("Signal Acquisition Error", cut.Find(".error-banner-title").TextContent);
        Assert.Equal("FFmpeg pipeline disconnected.", cut.Find(".error-banner-message").TextContent);

        var retryButton = cut.Find(".error-banner button.btn.btn-primary");
        Assert.Equal("Retry Stream", retryButton.TextContent.Trim());

        retryButton.Click();

        Assert.Equal(1, retryCalls);
    }

    [Fact]
    public void ErrorOverlay_WithoutRetryHandler_OmitsRetryButtonAndDisplaysSearchError()
    {
        var vm = new ViewportViewModel();
        vm.UpdateState(
            CreateTelemetry(PlaybackStatus.Idle),
            new AsciiRenderOptions(),
            hasFrame: false,
            searchState: SearchState.Failed("rick astley", "No playable videos found."));

        var cut = Render<AsciiViewport>(p => p.Add(c => c.ViewModel, vm));

        Assert.Equal("Signal Acquisition Error", cut.Find(".error-banner-title").TextContent);
        Assert.Equal("No playable videos found.", cut.Find(".error-banner-message").TextContent);
        Assert.Empty(cut.FindAll(".error-banner button"));
    }

    [Fact]
    public void ActiveFrame_HidesAllOverlays()
    {
        var vm = new ViewportViewModel(() => Task.CompletedTask);
        vm.UpdateState(
            CreateTelemetry(PlaybackStatus.Streaming, actualFps: 20.0),
            new AsciiRenderOptions(),
            hasFrame: true);

        var cut = Render<AsciiViewport>(p => p.Add(c => c.ViewModel, vm));

        Assert.Empty(cut.FindAll(".viewport-overlay"));
        Assert.Empty(cut.FindAll(".splash-art"));
        Assert.Empty(cut.FindAll(".resolving-spinner"));
        Assert.Empty(cut.FindAll(".error-banner"));
    }

    [Fact]
    public void BufferingOverlay_RendersBufferingTitleSpinnerAndProgressSubtitleUntilFrameArrives()
    {
        var vm = new ViewportViewModel();
        vm.UpdateState(
            CreateTelemetry(PlaybackStatus.Buffering, bufferedSeconds: 3.5, targetBufferSeconds: 15, bufferedFrames: 70),
            new AsciiRenderOptions(),
            hasFrame: false);

        var cut = Render<AsciiViewport>(p => p.Add(c => c.ViewModel, vm));

        Assert.Single(cut.FindAll(".viewport-overlay"));
        var spinner = cut.Find(".resolving-spinner");
        Assert.Contains("is-buffering", spinner.ClassList);
        Assert.Equal("BUFFERING STREAM", cut.Find(".resolving-title").TextContent);
        Assert.Equal(
            "Pre-rolling frames into Redis buffer (3.5s / 15s)...",
            cut.Find(".resolving-sub").TextContent);

        // Once a frame is rendered, buffering overlay hides while badge stays BUFFERING
        vm.UpdateState(
            CreateTelemetry(PlaybackStatus.Buffering, bufferedSeconds: 3.5, targetBufferSeconds: 15),
            new AsciiRenderOptions(),
            hasFrame: true);
        cut.Render();

        Assert.Empty(cut.FindAll(".viewport-overlay"));
        Assert.Contains("buffering", cut.Find(".viewport-badge").ClassList);
        Assert.Equal("BUFFERING", cut.Find(".viewport-badge").QuerySelectorAll("span")[1].TextContent);
    }
}
