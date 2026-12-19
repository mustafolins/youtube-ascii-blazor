using Microsoft.AspNetCore.Components;
using YoutubeAsciiBlazor.Models;

namespace YoutubeAsciiBlazor.Components.Studio;

public partial class UrlSourceBar
{
    private sealed record SampleVideo(string Label, string Url);

    private static readonly SampleVideo[] YouTubeSamples =
    [
        new("Big Buck Bunny", "https://www.youtube.com/watch?v=aqz-KE-bpKQ"),
        new("Rick Astley", "https://www.youtube.com/watch?v=dQw4w9WgXcQ")
    ];

    [Parameter] public string SourceUrl { get; set; } = string.Empty;
    [Parameter] public EventCallback<string> SourceUrlChanged { get; set; }
    [Parameter] public IReadOnlyList<DemoPreset> DemoPresets { get; set; } = [];
    [Parameter] public bool IsFfmpegAvailable { get; set; }
    [Parameter] public bool IsCheckingFfmpeg { get; set; }
    [Parameter] public PlaybackStatus Status { get; set; } = PlaybackStatus.Idle;
    [Parameter] public string? ActiveSourceInput { get; set; }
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

    private string GetFfmpegPillClass() =>
        IsCheckingFfmpeg ? "checking" : IsFfmpegAvailable ? "ok" : "missing";

    private string GetFfmpegLabel() =>
        IsCheckingFfmpeg ? "FFMPEG..." : IsFfmpegAvailable ? "FFMPEG READY" : "FFMPEG MISSING";

    private string GetFfmpegTooltip() =>
        IsCheckingFfmpeg
            ? "Checking local FFmpeg availability..."
            : IsFfmpegAvailable
                ? "FFmpeg detected on PATH and ready for live frame decoding."
                : "FFmpeg was not found on PATH. Install FFmpeg to stream video.";
}
