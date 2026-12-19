using System.Globalization;
using Microsoft.AspNetCore.Components;
using YoutubeAsciiBlazor.Models;

namespace YoutubeAsciiBlazor.Components.Studio;

/// <summary>
/// Telemetry HUD strip displaying video metadata, actual vs target FPS, grid dimensions,
/// conversion latency, frame counters, and an interactive seek bar for VOD streams.
/// </summary>
public partial class StreamHud
{
    private bool _isDragging;
    private double _dragSeconds;

    /// <summary>Gets or sets the current telemetry snapshot rendered in the HUD.</summary>
    [Parameter] public StreamTelemetry Telemetry { get; set; } = StreamTelemetry.Initial();

    /// <summary>Callback invoked when the user commits a seek position on the timeline slider.</summary>
    [Parameter] public EventCallback<TimeSpan> OnSeek { get; set; }

    private void BeginDrag()
    {
        _isDragging = true;
        _dragSeconds = Telemetry.Elapsed.TotalSeconds;
    }

    private void HandleSeekInput(ChangeEventArgs e)
    {
        _isDragging = true;
        if (double.TryParse(e.Value?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
        {
            _dragSeconds = Math.Max(0, seconds);
        }
    }

    private async Task HandleSeekCommitAsync(ChangeEventArgs e)
    {
        _isDragging = false;
        if (double.TryParse(e.Value?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
        {
            var clamped = Math.Max(0, seconds);
            await OnSeek.InvokeAsync(TimeSpan.FromSeconds(clamped));
        }
    }

    private string GetFpsColorClass()
    {
        if (Telemetry.Status != PlaybackStatus.Streaming || Telemetry.TargetFps <= 0)
        {
            return string.Empty;
        }

        var ratio = Telemetry.ActualFps / Telemetry.TargetFps;
        return ratio >= 0.8 ? "good" : "warn";
    }

    private static string FormatTime(TimeSpan time)
    {
        if (time < TimeSpan.Zero)
        {
            time = TimeSpan.Zero;
        }

        return time.TotalHours >= 1
            ? time.ToString(@"h\:mm\:ss")
            : time.ToString(@"mm\:ss");
    }
}
