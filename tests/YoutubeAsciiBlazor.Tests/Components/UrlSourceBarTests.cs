using Bunit;
using Microsoft.AspNetCore.Components;
using Xunit;
using YoutubeAsciiBlazor.Components.Studio;
using YoutubeAsciiBlazor.Models;
using YoutubeAsciiBlazor.Services;
using YoutubeAsciiBlazor.ViewModels;

namespace YoutubeAsciiBlazor.Tests.Components;

public sealed class UrlSourceBarTests : BunitContext
{
    private static readonly IReadOnlyList<DemoPreset> SampleDemos =
    [
        new("testsrc", "Test Pattern", "SMPTE test card pattern", "demo://testsrc"),
        new("plasma", "Plasma Wave", "Procedural color plasma", "demo://plasma")
    ];

    private static StreamTelemetry CreateTelemetry(PlaybackStatus status, string? sourceInput = null)
    {
        VideoInfo? video = sourceInput is null
            ? null
            : new VideoInfo(
                SourceInput: sourceInput,
                Title: "Sample Video",
                Author: "Sample Author",
                Duration: TimeSpan.FromMinutes(3),
                SourceWidth: 1280,
                SourceHeight: 720,
                StreamUrl: "https://cdn.example.com/stream.mp4",
                IsSyntheticDemo: sourceInput.StartsWith("demo://", StringComparison.OrdinalIgnoreCase),
                ResolverUsed: "Test");

        return new StreamTelemetry(
            Status: status,
            ActualFps: status == PlaybackStatus.Streaming ? 20.0 : 0.0,
            TargetFps: 20,
            FramesRendered: 0,
            FramesDropped: 0,
            Columns: 120,
            Rows: 32,
            AverageConversionMs: 1.0,
            Elapsed: TimeSpan.Zero,
            CurrentVideo: video,
            ErrorMessage: null);
    }

    [Fact]
    public void InputBindingAndOnInput_UpdatesViewModelSourceUrlForNonEmptyEmptyAndNullValues()
    {
        var observedChanges = new List<string>();
        var vm = new SourceBarViewModel(
            SampleDemos,
            _ => Task.CompletedTask,
            changed => observedChanges.Add(changed));
        vm.SourceUrl = "https://youtu.be/FtutLA63Cp8";

        var cut = Render<UrlSourceBar>(p => p.Add(c => c.ViewModel, vm));

        var input = cut.Find("input.source-input");
        Assert.Equal("https://youtu.be/FtutLA63Cp8", input.GetAttribute("value"));

        input.Input("demo://plasma");
        Assert.Equal("demo://plasma", vm.SourceUrl);
        Assert.Equal("demo://plasma", cut.Find("input.source-input").GetAttribute("value"));

        input.Input(string.Empty);
        Assert.Equal(string.Empty, vm.SourceUrl);

        input.Input("bad apple");
        Assert.Equal("bad apple", vm.SourceUrl);

        input.Input(new ChangeEventArgs { Value = null });
        Assert.Equal(string.Empty, vm.SourceUrl);

        Assert.Equal(
            ["https://youtu.be/FtutLA63Cp8", "demo://plasma", string.Empty, "bad apple", string.Empty],
            observedChanges);
    }

    [Fact]
    public void FormSubmit_InvokesStartStreamCallbackWithTrimmedSourceUrl()
    {
        var submitted = new List<string>();
        var vm = new SourceBarViewModel(
            SampleDemos,
            uri =>
            {
                submitted.Add(uri);
                return Task.CompletedTask;
            });

        var cut = Render<UrlSourceBar>(p => p.Add(c => c.ViewModel, vm));

        cut.Find("form.source-form").Submit();
        Assert.Empty(submitted);

        cut.Find("input.source-input").Input("  https://www.youtube.com/watch?v=FtutLA63Cp8  ");
        cut.Find("form.source-form").Submit();

        Assert.Equal(["https://www.youtube.com/watch?v=FtutLA63Cp8"], submitted);
    }

    [Fact]
    public void SubmitButton_UpdatesDisabledStateAndLabelAcrossIdleSearchResolvingAndSearchingStates()
    {
        var vm = new SourceBarViewModel(SampleDemos, _ => Task.CompletedTask);

        var cut = Render<UrlSourceBar>(p => p.Add(c => c.ViewModel, vm));

        // Idle + empty URL
        var submitButton = cut.Find("button[type='submit']");
        Assert.True(submitButton.HasAttribute("disabled"));
        Assert.Equal("\u25B6 Stream Live", submitButton.TextContent.Trim());

        // Idle + direct URL
        vm.SourceUrl = "https://www.youtube.com/watch?v=FtutLA63Cp8";
        cut.Render();
        submitButton = cut.Find("button[type='submit']");
        Assert.False(submitButton.HasAttribute("disabled"));
        Assert.Equal("\u25B6 Stream Live", submitButton.TextContent.Trim());

        // Idle + search query
        vm.SourceUrl = "bad apple shadow art";
        cut.Render();
        submitButton = cut.Find("button[type='submit']");
        Assert.False(submitButton.HasAttribute("disabled"));
        Assert.Equal("\u2315 Search & Play", submitButton.TextContent.Trim());

        // Resolving
        vm.UpdateTelemetry(CreateTelemetry(PlaybackStatus.Resolving));
        cut.Render();
        submitButton = cut.Find("button[type='submit']");
        Assert.True(submitButton.HasAttribute("disabled"));
        Assert.Equal("Resolving...", submitButton.TextContent.Trim());

        // Searching
        vm.UpdateTelemetry(CreateTelemetry(PlaybackStatus.Idle));
        vm.UpdateSearchState(SearchState.Searching("bad apple shadow art"));
        cut.Render();
        submitButton = cut.Find("button[type='submit']");
        Assert.True(submitButton.HasAttribute("disabled"));
        Assert.Equal("Searching...", submitButton.TextContent.Trim());
    }

    [Theory]
    [InlineData(true, true, "checking", "FFMPEG...", "Checking FFmpeg media backend availability...")]
    [InlineData(true, false, "ok", "FFMPEG READY", "FFmpeg media backend is ready for live frame decoding.")]
    [InlineData(false, false, "missing", "FFMPEG MISSING", "FFmpeg media backend is unavailable. Start via Aspire or install FFmpeg on PATH.")]
    public void FfmpegStatusPill_RendersExpectedClassTooltipAndLabel(
        bool isAvailable,
        bool isChecking,
        string expectedClass,
        string expectedLabel,
        string expectedTooltip)
    {
        var vm = new SourceBarViewModel(SampleDemos, _ => Task.CompletedTask);
        vm.UpdateFfmpegStatus(isAvailable, isChecking);

        var cut = Render<UrlSourceBar>(p => p.Add(c => c.ViewModel, vm));

        var pill = cut.Find(".ffmpeg-pill");
        Assert.Contains(expectedClass, pill.ClassList);
        Assert.Equal(expectedTooltip, pill.GetAttribute("title"));
        Assert.Equal(expectedLabel, pill.QuerySelectorAll("span")[1].TextContent);
    }

    [Fact]
    public void DemoPresetButtons_RenderActiveStateAndInvokeSelectPresetOnClick()
    {
        var started = new List<string>();
        var vm = new SourceBarViewModel(
            SampleDemos,
            uri =>
            {
                started.Add(uri);
                return Task.CompletedTask;
            });
        vm.UpdateTelemetry(CreateTelemetry(PlaybackStatus.Streaming, sourceInput: "demo://plasma"));

        var cut = Render<UrlSourceBar>(p => p.Add(c => c.ViewModel, vm));

        var demoButtons = cut.FindAll("button.preset-pill:not(.youtube-sample)");
        Assert.Equal(SampleDemos.Count, demoButtons.Count);

        Assert.Equal("Test Pattern", demoButtons[0].TextContent.Trim());
        Assert.Equal("SMPTE test card pattern", demoButtons[0].GetAttribute("title"));
        Assert.DoesNotContain("active", demoButtons[0].ClassList);

        Assert.Equal("Plasma Wave", demoButtons[1].TextContent.Trim());
        Assert.Equal("Procedural color plasma", demoButtons[1].GetAttribute("title"));
        Assert.Contains("active", demoButtons[1].ClassList);

        demoButtons[0].Click();

        Assert.Equal("demo://testsrc", vm.SourceUrl);
        Assert.Equal(["demo://testsrc"], started);
    }

    [Fact]
    public void FeaturedYouTubeSamples_RenderActiveStateAndInvokeSelectPresetOnClick()
    {
        var started = new List<string>();
        var vm = new SourceBarViewModel(
            SampleDemos,
            uri =>
            {
                started.Add(uri);
                return Task.CompletedTask;
            });

        // Match the second featured sample ("Bad Apple!!") via short URL to verify active matching.
        vm.UpdateTelemetry(CreateTelemetry(PlaybackStatus.Streaming, sourceInput: "https://youtu.be/FtutLA63Cp8"));

        var cut = Render<UrlSourceBar>(p => p.Add(c => c.ViewModel, vm));

        var sampleButtons = cut.FindAll("button.preset-pill.youtube-sample:not(.random-sample)");
        Assert.Equal(YouTubeSampleCatalog.FeaturedSamples.Count, sampleButtons.Count);

        for (int i = 0; i < YouTubeSampleCatalog.FeaturedSamples.Count; i++)
        {
            YouTubeSample expected = YouTubeSampleCatalog.FeaturedSamples[i];
            Assert.Equal(expected.Label, sampleButtons[i].TextContent.Trim());
            Assert.Equal(expected.Url, sampleButtons[i].GetAttribute("title"));
        }

        Assert.DoesNotContain("active", sampleButtons[0].ClassList);
        Assert.Contains("active", sampleButtons[1].ClassList);
        Assert.DoesNotContain("active", sampleButtons[2].ClassList);

        sampleButtons[0].Click();

        Assert.Equal(YouTubeSampleCatalog.FeaturedSamples[0].Url, vm.SourceUrl);
        Assert.Equal([YouTubeSampleCatalog.FeaturedSamples[0].Url], started);
    }

    [Fact]
    public void RandomButton_ReflectsBusyDisabledStateAndInvokesSelectRandomOnClick()
    {
        var started = new List<string>();
        var vm = new SourceBarViewModel(
            SampleDemos,
            uri =>
            {
                started.Add(uri);
                return Task.CompletedTask;
            });

        var cut = Render<UrlSourceBar>(p => p.Add(c => c.ViewModel, vm));

        var randomButton = cut.Find("button.random-sample");
        Assert.False(randomButton.HasAttribute("disabled"));
        Assert.Equal("Pick and stream a random YouTube video", randomButton.GetAttribute("title"));

        randomButton.Click();

        Assert.Single(started);
        Assert.Contains(YouTubeSampleCatalog.RandomPool, s => s.Url == started[0]);
        Assert.Equal(started[0], vm.SourceUrl);

        // Disabled while resolving
        vm.UpdateTelemetry(CreateTelemetry(PlaybackStatus.Resolving));
        cut.Render();
        Assert.True(cut.Find("button.random-sample").HasAttribute("disabled"));

        // Disabled while searching
        vm.UpdateTelemetry(CreateTelemetry(PlaybackStatus.Idle));
        vm.UpdateSearchState(SearchState.Searching("test"));
        cut.Render();
        Assert.True(cut.Find("button.random-sample").HasAttribute("disabled"));
    }
}
