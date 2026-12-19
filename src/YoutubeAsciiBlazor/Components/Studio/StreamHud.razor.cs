using Microsoft.AspNetCore.Components;
using YoutubeAsciiBlazor.ViewModels;

namespace YoutubeAsciiBlazor.Components.Studio;

/// <summary>
/// Telemetry HUD strip displaying video metadata, actual vs target FPS, grid dimensions,
/// conversion latency, frame counters, and an interactive seek bar for VOD streams.
/// </summary>
public partial class StreamHud
{
    /// <summary>Gets or sets the stream HUD view model bound to this component.</summary>
    [Parameter, EditorRequired]
    public StreamHudViewModel ViewModel { get; set; } = default!;

    private void HandleSeekInput(ChangeEventArgs e)
    {
        ViewModel.UpdateDragFromInput(e.Value?.ToString());
    }

    private Task HandleSeekCommitAsync(ChangeEventArgs e)
    {
        return ViewModel.CommitSeekFromInputAsync(e.Value?.ToString());
    }
}
