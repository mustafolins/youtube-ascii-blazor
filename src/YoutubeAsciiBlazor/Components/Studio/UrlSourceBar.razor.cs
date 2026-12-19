using Microsoft.AspNetCore.Components;
using YoutubeAsciiBlazor.Models;
using YoutubeAsciiBlazor.Services;

namespace YoutubeAsciiBlazor.Components.Studio;

/// <summary>
/// Top toolbar component providing URL/ID input, FFmpeg readiness status, built-in demo presets,
/// featured YouTube samples, and one-click random YouTube streaming.
/// </summary>
public partial class UrlSourceBar
{
    /// <summary>Gets or sets the current source URL or video ID entered by the user.</summary>
    [Parameter] public string SourceUrl { get; set; } = string.Empty;

    /// <summary>Two-way binding callback raised whenever <see cref="SourceUrl"/> changes.</summary>
    [Parameter] public EventCallback<string> SourceUrlChanged { get; set; }

    /// <summary>Gets or sets the list of built-in procedural FFmpeg demo presets.</summary>
    [Parameter] public IReadOnlyList<DemoPreset> DemoPresets { get; set; } = [];

    /// <summary>Gets or sets a value indicating whether FFmpeg is available on the host.</summary>
    [Parameter] public bool IsFfmpegAvailable { get; set; }

    /// <summary>Gets or sets a value indicating whether the FFmpeg availability check is still running.</summary>
    [Parameter] public bool IsCheckingFfmpeg { get; set; }

    /// <summary>Gets or sets the current playback lifecycle status.</summary>
    [Parameter] public PlaybackStatus Status { get; set; } = PlaybackStatus.Idle;

    /// <summary>Gets or sets the currently active source input string for preset highlighting.</summary>
    [Parameter] public string? ActiveSourceInput { get; set; }

    /// <summary>Callback invoked when the user submits a URL or selects a demo/YouTube sample.</summary>
    [Parameter] public EventCallback<string> OnStartStream { get; set; }

    private async Task HandleInput(ChangeEventArgs e)
    {
        var value = e.Value?.ToString() ?? string.Empty;
        SourceUrl = value;
        await SourceUrlChanged.InvokeAsync(value);
    }

    private async Task HandleSubmitAsync()
    {
        var trimmed = SourceUrl.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return;
        }

        await OnStartStream.InvokeAsync(trimmed);
    }

    private async Task SelectPresetAsync(string uri)
    {
        SourceUrl = uri;
        await SourceUrlChanged.InvokeAsync(uri);
        await OnStartStream.InvokeAsync(uri);
    }

    private async Task SelectRandomYouTubeAsync()
    {
        string? currentSource = string.IsNullOrWhiteSpace(ActiveSourceInput)
            ? SourceUrl
            : ActiveSourceInput;

        YouTubeSample picked = YouTubeSampleCatalog.PickRandom(currentSource);
        await SelectPresetAsync(picked.Url);
    }

    private bool IsSampleActive(YouTubeSample sample)
    {
        if (string.IsNullOrWhiteSpace(ActiveSourceInput))
        {
            return false;
        }

        if (string.Equals(ActiveSourceInput, sample.Url, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string? activeId = YouTubeSampleCatalog.TryExtractVideoId(ActiveSourceInput);
        string? sampleId = YouTubeSampleCatalog.TryExtractVideoId(sample.Url);
        return activeId is not null && string.Equals(activeId, sampleId, StringComparison.Ordinal);
    }

    private string GetFfmpegPillClass() =>
        IsCheckingFfmpeg ? "checking" : IsFfmpegAvailable ? "ok" : "missing";

    private string GetFfmpegLabel() =>
        IsCheckingFfmpeg ? "FFMPEG..." : IsFfmpegAvailable ? "FFMPEG READY" : "FFMPEG MISSING";

    private string GetFfmpegTooltip() =>
        IsCheckingFfmpeg
            ? "Checking FFmpeg media backend availability..."
            : IsFfmpegAvailable
                ? "FFmpeg media backend is ready for live frame decoding."
                : "FFmpeg media backend is unavailable. Start via Aspire or install FFmpeg on PATH.";
}
