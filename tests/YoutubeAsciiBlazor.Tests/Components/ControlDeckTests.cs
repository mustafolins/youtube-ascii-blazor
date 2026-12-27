using Bunit;
using Microsoft.AspNetCore.Components;
using Xunit;
using YoutubeAsciiBlazor.Components.Studio;
using YoutubeAsciiBlazor.Models;
using YoutubeAsciiBlazor.ViewModels;

namespace YoutubeAsciiBlazor.Tests.Components;

public sealed class ControlDeckTests : BunitContext
{
    private sealed class ControlDeckHarness
    {
        public int PlayPauseCalls { get; private set; }
        public int StopCalls { get; private set; }
        public int CopyCalls { get; private set; }
        public int DownloadCalls { get; private set; }
        public int FullscreenCalls { get; private set; }
        public int ToggleMuteCalls { get; private set; }
        public int UnmutePromptCalls { get; private set; }
        public List<AsciiRenderOptions> UpdatedOptions { get; } = [];
        public List<int> SetVolumeCalls { get; } = [];

        public ControlDeckViewModel ViewModel { get; }

        public ControlDeckHarness()
        {
            ViewModel = new ControlDeckViewModel(
                togglePlayPauseAsync: () => { PlayPauseCalls++; return Task.CompletedTask; },
                stopAsync: () => { StopCalls++; return Task.CompletedTask; },
                copyFrameAsync: () => { CopyCalls++; return Task.CompletedTask; },
                downloadFrameAsync: () => { DownloadCalls++; return Task.CompletedTask; },
                toggleFullscreenAsync: () => { FullscreenCalls++; return Task.CompletedTask; },
                updateOptionsAsync: opts => { UpdatedOptions.Add(opts); return Task.CompletedTask; },
                toggleMuteAsync: () => { ToggleMuteCalls++; return Task.CompletedTask; },
                setVolumeAsync: vol => { SetVolumeCalls.Add(vol); return Task.CompletedTask; },
                unmutePromptAsync: () => { UnmutePromptCalls++; return Task.CompletedTask; });
        }
    }

    private static VideoInfo CreateVideo(bool hasAudio = true) => new(
        SourceInput: "https://www.youtube.com/watch?v=FtutLA63Cp8",
        Title: "Bad Apple!!",
        Author: "Test Channel",
        Duration: TimeSpan.FromMinutes(3),
        SourceWidth: 1280,
        SourceHeight: 720,
        StreamUrl: "https://cdn.example.com/video.mp4",
        IsSyntheticDemo: false,
        ResolverUsed: "YoutubeExplode",
        AudioStreamUrl: hasAudio ? "https://cdn.example.com/audio.webm" : null);

    private static StreamTelemetry CreateTelemetry(
        PlaybackStatus status,
        VideoInfo? video = null) => new(
        Status: status,
        ActualFps: status == PlaybackStatus.Streaming ? 20.0 : 0.0,
        TargetFps: 20,
        FramesRendered: 100,
        FramesDropped: 0,
        Columns: 120,
        Rows: 32,
        AverageConversionMs: 1.2,
        Elapsed: TimeSpan.FromSeconds(10),
        CurrentVideo: video,
        ErrorMessage: null);

    private static void Sync(
        ControlDeckViewModel vm,
        AsciiRenderOptions? options = null,
        StreamTelemetry? telemetry = null,
        bool hasFrame = false,
        bool hasSourceUrl = false,
        bool isFullscreen = false,
        bool copiedRecently = false,
        bool isMuted = false,
        int volume = 80,
        bool audioAutoplayBlocked = false,
        bool isSearching = false)
    {
        vm.UpdateState(
            options ?? new AsciiRenderOptions(),
            telemetry ?? StreamTelemetry.Initial(),
            hasFrame,
            hasSourceUrl,
            isFullscreen,
            copiedRecently,
            isMuted,
            volume,
            audioAutoplayBlocked,
            isSearching);
    }

    // =========================================================================
    // Transport Buttons
    // =========================================================================

    [Theory]
    [InlineData(PlaybackStatus.Idle, false, false, true, "btn btn-primary", "\u25B6 Play")]
    [InlineData(PlaybackStatus.Idle, true, false, false, "btn btn-primary", "\u25B6 Play")]
    [InlineData(PlaybackStatus.Idle, true, true, true, "btn btn-primary", "\u25B6 Play")]
    [InlineData(PlaybackStatus.Streaming, true, false, false, "btn", "\u275A\u275A Pause")]
    [InlineData(PlaybackStatus.Paused, true, false, false, "btn btn-primary", "\u25B6 Resume")]
    [InlineData(PlaybackStatus.Ended, false, false, false, "btn btn-primary", "\u25B6 Play")]
    [InlineData(PlaybackStatus.Resolving, true, false, true, "btn btn-primary", "\u25B6 Play")]
    public void PlayPauseButton_ReflectsState_AndInvokesDelegateOnClick(
        PlaybackStatus status,
        bool hasSourceUrl,
        bool isSearching,
        bool expectedDisabled,
        string expectedClass,
        string expectedLabel)
    {
        var harness = new ControlDeckHarness();
        Sync(harness.ViewModel, telemetry: CreateTelemetry(status), hasSourceUrl: hasSourceUrl, isSearching: isSearching);

        var cut = Render<ControlDeck>(p => p.Add(c => c.ViewModel, harness.ViewModel));
        var button = cut.Find(".transport-group button[title='Play or Pause (Space)']");

        Assert.Equal(expectedClass, button.GetAttribute("class"));
        Assert.Equal(expectedDisabled, button.HasAttribute("disabled"));
        Assert.Equal(expectedLabel, button.TextContent.Trim());

        if (!expectedDisabled)
        {
            button.Click();
            Assert.Equal(1, harness.PlayPauseCalls);
        }
    }

    [Theory]
    [InlineData(PlaybackStatus.Idle, false, true)]
    [InlineData(PlaybackStatus.Idle, true, false)]
    [InlineData(PlaybackStatus.Streaming, false, false)]
    [InlineData(PlaybackStatus.Paused, false, false)]
    public void StopButton_ReflectsEnabledState_AndInvokesDelegateOnClick(
        PlaybackStatus status,
        bool isSearching,
        bool expectedDisabled)
    {
        var harness = new ControlDeckHarness();
        Sync(harness.ViewModel, telemetry: CreateTelemetry(status), isSearching: isSearching);

        var cut = Render<ControlDeck>(p => p.Add(c => c.ViewModel, harness.ViewModel));
        var button = cut.Find(".transport-group button[title='Stop stream']");

        Assert.Equal(expectedDisabled, button.HasAttribute("disabled"));
        Assert.Contains("btn-danger", button.GetAttribute("class"));

        if (!expectedDisabled)
        {
            button.Click();
            Assert.Equal(1, harness.StopCalls);
        }
    }

    [Theory]
    [InlineData(false, false, true, "btn", "Copy Frame")]
    [InlineData(true, false, false, "btn", "Copy Frame")]
    [InlineData(true, true, false, "btn btn-success", "✓ Copied!")]
    public void CopyFrameButton_ReflectsHasFrameAndCopiedState_AndInvokesDelegateOnClick(
        bool hasFrame,
        bool copiedRecently,
        bool expectedDisabled,
        string expectedClass,
        string expectedLabel)
    {
        var harness = new ControlDeckHarness();
        Sync(harness.ViewModel, hasFrame: hasFrame, copiedRecently: copiedRecently);

        var cut = Render<ControlDeck>(p => p.Add(c => c.ViewModel, harness.ViewModel));
        var button = cut.Find(".transport-group button[title='Copy current ASCII frame to clipboard (C)']");

        Assert.Equal(expectedDisabled, button.HasAttribute("disabled"));
        Assert.Equal(expectedClass, button.GetAttribute("class"));
        Assert.Equal(expectedLabel, button.TextContent.Trim());

        if (!expectedDisabled)
        {
            button.Click();
            Assert.Equal(1, harness.CopyCalls);
        }
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void DownloadFrameButton_ReflectsHasFrame_AndInvokesDelegateOnClick(
        bool hasFrame,
        bool expectedDisabled)
    {
        var harness = new ControlDeckHarness();
        Sync(harness.ViewModel, hasFrame: hasFrame);

        var cut = Render<ControlDeck>(p => p.Add(c => c.ViewModel, harness.ViewModel));
        var button = cut.Find(".transport-group button[title='Download current ASCII frame as .txt']");

        Assert.Equal(expectedDisabled, button.HasAttribute("disabled"));
        Assert.Equal("Download .txt", button.TextContent.Trim());

        if (!expectedDisabled)
        {
            button.Click();
            Assert.Equal(1, harness.DownloadCalls);
        }
    }

    [Theory]
    [InlineData(false, "Fullscreen")]
    [InlineData(true, "Exit Fullscreen")]
    public void FullscreenButton_ReflectsIsFullscreen_AndInvokesDelegateOnClick(
        bool isFullscreen,
        string expectedLabel)
    {
        var harness = new ControlDeckHarness();
        Sync(harness.ViewModel, isFullscreen: isFullscreen);

        var cut = Render<ControlDeck>(p => p.Add(c => c.ViewModel, harness.ViewModel));
        var button = cut.Find(".transport-group button[title='Toggle fullscreen viewport (F)']");

        Assert.Equal(expectedLabel, button.TextContent.Trim());

        button.Click();
        Assert.Equal(1, harness.FullscreenCalls);
    }

    // =========================================================================
    // Theme Chips
    // =========================================================================

    [Theory]
    [InlineData(ColorTheme.PhosphorGreen, 0)]
    [InlineData(ColorTheme.AmberCrt, 1)]
    [InlineData(ColorTheme.ClassicWhite, 2)]
    [InlineData(ColorTheme.LightPaper, 3)]
    [InlineData(ColorTheme.TrueColorRgb, 4)]
    public void ThemeChips_ApplyActiveClassOnlyToSelectedTheme(ColorTheme activeTheme, int expectedActiveIndex)
    {
        var harness = new ControlDeckHarness();
        Sync(harness.ViewModel, options: new AsciiRenderOptions { Theme = activeTheme });

        var cut = Render<ControlDeck>(p => p.Add(c => c.ViewModel, harness.ViewModel));
        var chips = cut.FindAll(".theme-selector .theme-chip");

        Assert.Equal(5, chips.Count);
        for (int i = 0; i < chips.Count; i++)
        {
            bool hasActive = chips[i].ClassList.Contains("active");
            Assert.Equal(i == expectedActiveIndex, hasActive);
        }
    }

    [Fact]
    public void ThemeChips_ClickingEachChipInvokesSetThemeAsync()
    {
        var harness = new ControlDeckHarness();
        Sync(harness.ViewModel, options: new AsciiRenderOptions { Theme = ColorTheme.TrueColorRgb });

        var cut = Render<ControlDeck>(p => p.Add(c => c.ViewModel, harness.ViewModel));
        var chips = cut.FindAll(".theme-selector .theme-chip");

        // Click the first 4 chips (all inactive when TrueColorRgb is active)
        chips[0].Click();
        chips[1].Click();
        chips[2].Click();
        chips[3].Click();

        // Switch active theme to PhosphorGreen so clicking chip 4 (TrueColorRgb) also updates options
        Sync(harness.ViewModel, options: new AsciiRenderOptions { Theme = ColorTheme.PhosphorGreen });
        cut.Render();
        cut.FindAll(".theme-selector .theme-chip")[4].Click();

        Assert.Equal(
            [
                ColorTheme.PhosphorGreen,
                ColorTheme.AmberCrt,
                ColorTheme.ClassicWhite,
                ColorTheme.LightPaper,
                ColorTheme.TrueColorRgb
            ],
            harness.UpdatedOptions.Select(o => o.Theme).ToArray());
    }

    // =========================================================================
    // Range & Select Controls (Valid, Invalid, and Null Values)
    // =========================================================================

    [Fact]
    public void TargetFpsInput_ValidInvalidAndNullValues_InvokeHandlerCorrectly()
    {
        var harness = new ControlDeckHarness();
        Sync(harness.ViewModel, options: new AsciiRenderOptions { TargetFps = 18 });

        var cut = Render<ControlDeck>(p => p.Add(c => c.ViewModel, harness.ViewModel));
        var input = cut.Find("#ctrl-fps");

        Assert.Equal("18", input.GetAttribute("value"));
        Assert.Contains("18 FPS", cut.Markup);

        input.Input(new ChangeEventArgs { Value = "25" });
        Assert.Single(harness.UpdatedOptions);
        Assert.Equal(25, harness.UpdatedOptions[0].TargetFps);

        input.Input(new ChangeEventArgs { Value = "not-an-int" });
        input.Input(new ChangeEventArgs { Value = null });
        Assert.Single(harness.UpdatedOptions);
    }

    [Fact]
    public void ColumnsInput_ValidInvalidAndNullValues_InvokeHandlerCorrectly()
    {
        var harness = new ControlDeckHarness();
        Sync(harness.ViewModel, options: new AsciiRenderOptions { Columns = 140 });

        var cut = Render<ControlDeck>(p => p.Add(c => c.ViewModel, harness.ViewModel));
        var input = cut.Find("#ctrl-cols");

        Assert.Equal("140", input.GetAttribute("value"));
        Assert.Contains("140 cols", cut.Markup);

        input.Input(new ChangeEventArgs { Value = "160" });
        Assert.Single(harness.UpdatedOptions);
        Assert.Equal(160, harness.UpdatedOptions[0].Columns);

        input.Input(new ChangeEventArgs { Value = "abc" });
        input.Input(new ChangeEventArgs { Value = null });
        Assert.Single(harness.UpdatedOptions);
    }

    [Fact]
    public void ContrastInput_ValidInvalidAndNullValues_InvokeHandlerCorrectly()
    {
        var harness = new ControlDeckHarness();
        Sync(harness.ViewModel, options: new AsciiRenderOptions { Contrast = 1.25 });

        var cut = Render<ControlDeck>(p => p.Add(c => c.ViewModel, harness.ViewModel));
        var input = cut.Find("#ctrl-contrast");

        Assert.Equal("1.25", input.GetAttribute("value"));

        input.Input(new ChangeEventArgs { Value = "1.75" });
        Assert.Single(harness.UpdatedOptions);
        Assert.Equal(1.75, harness.UpdatedOptions[0].Contrast, precision: 2);

        input.Input(new ChangeEventArgs { Value = "nope" });
        input.Input(new ChangeEventArgs { Value = null });
        Assert.Single(harness.UpdatedOptions);
    }

    [Fact]
    public void CharacterSetSelect_ValidInvalidAndNullValues_InvokeHandlerCorrectly()
    {
        var harness = new ControlDeckHarness();
        Sync(harness.ViewModel, options: new AsciiRenderOptions { CharacterSet = CharacterSetPreset.Standard });

        var cut = Render<ControlDeck>(p => p.Add(c => c.ViewModel, harness.ViewModel));
        var select = cut.Find("#ctrl-charset");

        select.Change(new ChangeEventArgs { Value = nameof(CharacterSetPreset.Matrix) });
        Assert.Single(harness.UpdatedOptions);
        Assert.Equal(CharacterSetPreset.Matrix, harness.UpdatedOptions[0].CharacterSet);

        select.Change(new ChangeEventArgs { Value = "UnknownPreset" });
        select.Change(new ChangeEventArgs { Value = null });
        Assert.Single(harness.UpdatedOptions);
    }

    [Fact]
    public void BackgroundModeSelect_ValidInvalidAndNullValues_InvokeHandlerCorrectly()
    {
        var harness = new ControlDeckHarness();
        Sync(harness.ViewModel, options: new AsciiRenderOptions { BackgroundMode = BackgroundMode.Backlight });

        var cut = Render<ControlDeck>(p => p.Add(c => c.ViewModel, harness.ViewModel));
        var select = cut.Find("#ctrl-bgmode");

        select.Change(new ChangeEventArgs { Value = nameof(BackgroundMode.Ambient) });
        Assert.Single(harness.UpdatedOptions);
        Assert.Equal(BackgroundMode.Ambient, harness.UpdatedOptions[0].BackgroundMode);

        select.Change(new ChangeEventArgs { Value = "UnknownMode" });
        select.Change(new ChangeEventArgs { Value = null });
        Assert.Single(harness.UpdatedOptions);
    }

    [Theory]
    [InlineData(BackgroundMode.Backlight, "Backlight", "45%", false)]
    [InlineData(BackgroundMode.CellTint, "Cell Tint", "45%", false)]
    [InlineData(BackgroundMode.Ambient, "Ambient Glow", "45%", false)]
    [InlineData(BackgroundMode.Terminal, "Backlight", "Off", true)]
    public void BacklightControl_ReflectsBackgroundModeLabelValueAndDisabledState(
        BackgroundMode mode,
        string expectedLabel,
        string expectedValueText,
        bool expectedDisabled)
    {
        var harness = new ControlDeckHarness();
        Sync(harness.ViewModel, options: new AsciiRenderOptions { BackgroundMode = mode, BacklightStrength = 45 });

        var cut = Render<ControlDeck>(p => p.Add(c => c.ViewModel, harness.ViewModel));
        var label = cut.Find("label[for='ctrl-backlight']");
        var slider = cut.Find("#ctrl-backlight");
        var valueSpan = slider.ParentElement!.QuerySelector(".control-value")!;

        Assert.Equal(expectedLabel, label.TextContent.Trim());
        Assert.Equal(expectedValueText, valueSpan.TextContent.Trim());
        Assert.Equal(expectedDisabled, slider.HasAttribute("disabled"));
    }

    [Fact]
    public void BacklightInput_ValidInvalidAndNullValues_InvokeHandlerCorrectly()
    {
        var harness = new ControlDeckHarness();
        Sync(harness.ViewModel, options: new AsciiRenderOptions { BackgroundMode = BackgroundMode.Backlight, BacklightStrength = 45 });

        var cut = Render<ControlDeck>(p => p.Add(c => c.ViewModel, harness.ViewModel));
        var input = cut.Find("#ctrl-backlight");

        input.Input(new ChangeEventArgs { Value = "75" });
        Assert.Single(harness.UpdatedOptions);
        Assert.Equal(75, harness.UpdatedOptions[0].BacklightStrength);

        input.Input(new ChangeEventArgs { Value = "invalid" });
        input.Input(new ChangeEventArgs { Value = null });
        Assert.Single(harness.UpdatedOptions);
    }

    // =========================================================================
    // Audio Controls & Icon Branches
    // =========================================================================

    [Fact]
    public void AudioHeader_WhenAutoplayBlocked_RendersUnmutePillAndInvokesDelegateOnClick()
    {
        var harness = new ControlDeckHarness();
        Sync(
            harness.ViewModel,
            telemetry: CreateTelemetry(PlaybackStatus.Streaming, CreateVideo(hasAudio: true)),
            audioAutoplayBlocked: true);

        var cut = Render<ControlDeck>(p => p.Add(c => c.ViewModel, harness.ViewModel));

        var pill = cut.Find(".audio-unmute-pill");
        Assert.Equal("Click to Unmute", pill.TextContent.Trim());
        Assert.Empty(cut.FindAll(".audio-status-badge"));

        pill.Click();
        Assert.Equal(1, harness.UnmutePromptCalls);
    }

    [Fact]
    public void AudioControls_WhenAudioUnavailable_RendersNoAudioBadgeAndDisablesControls()
    {
        var harness = new ControlDeckHarness();
        Sync(
            harness.ViewModel,
            telemetry: CreateTelemetry(PlaybackStatus.Streaming, CreateVideo(hasAudio: false)),
            audioAutoplayBlocked: false);

        var cut = Render<ControlDeck>(p => p.Add(c => c.ViewModel, harness.ViewModel));

        var badge = cut.Find(".audio-status-badge");
        Assert.Equal("No Audio", badge.TextContent.Trim());
        Assert.Empty(cut.FindAll(".audio-unmute-pill"));

        var muteBtn = cut.Find(".audio-mute-btn");
        var volumeSlider = cut.Find("#ctrl-volume");

        Assert.True(muteBtn.HasAttribute("disabled"));
        Assert.True(volumeSlider.HasAttribute("disabled"));
    }

    [Theory]
    [InlineData(true, 80, "Muted", 2, 0, "Unmute audio", "audio-mute-btn is-muted")]
    [InlineData(false, 0, "Muted", 2, 0, "Unmute audio", "audio-mute-btn is-muted")]
    [InlineData(false, 35, "35%", 0, 1, "Mute audio", "audio-mute-btn")]
    [InlineData(false, 50, "50%", 0, 2, "Mute audio", "audio-mute-btn")]
    [InlineData(false, 80, "80%", 0, 2, "Mute audio", "audio-mute-btn")]
    public void AudioMuteButton_RendersExpectedIconLevelTextAndTogglesOnClick(
        bool isMuted,
        int volume,
        string expectedLevelText,
        int expectedLines,
        int expectedPaths,
        string expectedAriaLabel,
        string expectedMuteClass)
    {
        var harness = new ControlDeckHarness();
        Sync(
            harness.ViewModel,
            telemetry: CreateTelemetry(PlaybackStatus.Streaming, CreateVideo(hasAudio: true)),
            isMuted: isMuted,
            volume: volume,
            audioAutoplayBlocked: false);

        var cut = Render<ControlDeck>(p => p.Add(c => c.ViewModel, harness.ViewModel));

        var audioField = cut.Find(".audio-control-field");
        Assert.Equal(expectedLevelText, audioField.QuerySelector(".control-value")!.TextContent.Trim());

        var muteBtn = cut.Find(".audio-mute-btn");
        Assert.Equal(expectedMuteClass, muteBtn.GetAttribute("class"));
        Assert.Equal(expectedAriaLabel, muteBtn.GetAttribute("aria-label"));
        Assert.False(muteBtn.HasAttribute("disabled"));

        var svg = muteBtn.QuerySelector("svg.audio-icon")!;
        Assert.Equal(1, svg.QuerySelectorAll("polygon").Length);
        Assert.Equal(expectedLines, svg.QuerySelectorAll("line").Length);
        Assert.Equal(expectedPaths, svg.QuerySelectorAll("path").Length);

        muteBtn.Click();
        Assert.Equal(1, harness.ToggleMuteCalls);
    }

    [Fact]
    public void VolumeInput_ValidInvalidAndNullValues_InvokeHandlerCorrectly()
    {
        var harness = new ControlDeckHarness();
        Sync(
            harness.ViewModel,
            telemetry: CreateTelemetry(PlaybackStatus.Streaming, CreateVideo(hasAudio: true)),
            volume: 60);

        var cut = Render<ControlDeck>(p => p.Add(c => c.ViewModel, harness.ViewModel));
        var slider = cut.Find("#ctrl-volume");

        Assert.Equal("60", slider.GetAttribute("value"));
        Assert.False(slider.HasAttribute("disabled"));

        slider.Input(new ChangeEventArgs { Value = "42" });
        Assert.Single(harness.SetVolumeCalls);
        Assert.Equal(42, harness.SetVolumeCalls[0]);

        slider.Input(new ChangeEventArgs { Value = "not-a-volume" });
        slider.Input(new ChangeEventArgs { Value = null });
        Assert.Single(harness.SetVolumeCalls);
    }

    // =========================================================================
    // Display Effects Checkboxes
    // =========================================================================

    [Fact]
    public void InvertCheckbox_HandlesTrueFalseNonBoolAndNullValues()
    {
        var harness = new ControlDeckHarness();
        Sync(harness.ViewModel, options: new AsciiRenderOptions { Invert = true });

        var cut = Render<ControlDeck>(p => p.Add(c => c.ViewModel, harness.ViewModel));
        var checkboxes = cut.FindAll(".toggle-group input[type='checkbox']");
        var invertBox = checkboxes[0];

        Assert.True(invertBox.HasAttribute("checked"));

        invertBox.Change(new ChangeEventArgs { Value = true });
        invertBox.Change(new ChangeEventArgs { Value = false });
        invertBox.Change(new ChangeEventArgs { Value = "non-bool" });
        invertBox.Change(new ChangeEventArgs { Value = null });

        Assert.Equal(
            [true, false, false, false],
            harness.UpdatedOptions.Select(o => o.Invert).ToArray());
    }

    [Fact]
    public void ScanlinesCheckbox_HandlesTrueFalseNonBoolAndNullValues()
    {
        var harness = new ControlDeckHarness();
        Sync(harness.ViewModel, options: new AsciiRenderOptions { EnableScanlines = false });

        var cut = Render<ControlDeck>(p => p.Add(c => c.ViewModel, harness.ViewModel));
        var checkboxes = cut.FindAll(".toggle-group input[type='checkbox']");
        var scanlinesBox = checkboxes[1];

        Assert.False(scanlinesBox.HasAttribute("checked"));

        scanlinesBox.Change(new ChangeEventArgs { Value = true });
        scanlinesBox.Change(new ChangeEventArgs { Value = false });
        scanlinesBox.Change(new ChangeEventArgs { Value = "non-bool" });
        scanlinesBox.Change(new ChangeEventArgs { Value = null });

        Assert.Equal(
            [true, false, false, false],
            harness.UpdatedOptions.Select(o => o.EnableScanlines).ToArray());
    }
}
