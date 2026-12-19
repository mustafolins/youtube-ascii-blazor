using Microsoft.AspNetCore.Components;
using YoutubeAsciiBlazor.ViewModels;

namespace YoutubeAsciiBlazor.Components.Studio;

/// <summary>
/// Top toolbar component providing URL/ID input, FFmpeg readiness status, built-in demo presets,
/// featured YouTube samples, and one-click random YouTube streaming.
/// </summary>
public partial class UrlSourceBar
{
    /// <summary>Gets or sets the source bar view model bound to this component.</summary>
    [Parameter, EditorRequired]
    public SourceBarViewModel ViewModel { get; set; } = default!;

    private void HandleInput(ChangeEventArgs e)
    {
        ViewModel.SetSourceUrl(e.Value?.ToString());
    }
}
