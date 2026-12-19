using Microsoft.AspNetCore.Components;
using YoutubeAsciiBlazor.Services;
using YoutubeAsciiBlazor.ViewModels;

namespace YoutubeAsciiBlazor.Components.Studio;

/// <summary>
/// Centerpiece monitor component hosting the monochrome <c>&lt;pre&gt;</c> + underlay stage,
/// the True Color RGB <c>&lt;canvas&gt;</c>, live status badge, scanline overlay, and standby/error states.
/// </summary>
public partial class AsciiViewport
{
    private ElementReference _viewportContainer;
    private ElementReference _viewportScreen;
    private ElementReference _preElement;
    private ElementReference _underlayCanvasElement;
    private ElementReference _canvasElement;

    /// <summary>Gets or sets the viewport view model bound to this component.</summary>
    [Parameter, EditorRequired]
    public ViewportViewModel ViewModel { get; set; } = default!;

    /// <summary>Gets the bundled DOM element references required by browser JS interop.</summary>
    public ViewportSurfaces SurfaceRefs => new(
        _viewportContainer,
        _viewportScreen,
        _preElement,
        _underlayCanvasElement,
        _canvasElement);
}
