using System.ComponentModel;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using YoutubeAsciiBlazor.Components.Studio;
using YoutubeAsciiBlazor.ViewModels;

namespace YoutubeAsciiBlazor.Components.Pages;

/// <summary>
/// Thin interactive studio page hosting the four studio child views and bridging
/// Blazor component lifecycle events with <see cref="StudioViewModel"/>.
/// </summary>
public partial class Home : IAsyncDisposable
{
    [Inject] private StudioViewModel ViewModel { get; set; } = default!;

    private AsciiViewport? _viewport;
    private DotNetObjectReference<Home>? _dotNetRef;
    private volatile bool _disposed;

    /// <inheritdoc />
    protected override async Task OnInitializedAsync()
    {
        ViewModel.PropertyChanged += HandleViewModelPropertyChanged;
        await ViewModel.InitializeAsync();
    }

    /// <inheritdoc />
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender || _disposed)
        {
            return;
        }

        if (_viewport is not null)
        {
            ViewModel.AttachViewport(_viewport.SurfaceRefs);
        }

        _dotNetRef = DotNetObjectReference.Create(this);
        await ViewModel.RegisterShortcutsAsync(_dotNetRef);
    }

    /// <summary>
    /// Handles keyboard shortcut actions dispatched from <c>window.asciiRenderer</c>.
    /// </summary>
    /// <param name="action">Shortcut action identifier (<c>togglePlay</c>, <c>fullscreen</c>, <c>copy</c>, or <c>toggleMute</c>).</param>
    [JSInvokable]
    public Task HandleShortcutAsync(string action)
    {
        return _disposed ? Task.CompletedTask : ViewModel.HandleShortcutAsync(action);
    }

    /// <summary>
    /// Handles browser fullscreen state change notifications dispatched from <c>window.asciiRenderer</c>
    /// (for example, when exiting fullscreen via Escape or browser UI controls).
    /// </summary>
    /// <param name="isFullscreen"><see langword="true"/> if the document is currently in fullscreen mode; otherwise <see langword="false"/>.</param>
    [JSInvokable]
    public Task HandleFullscreenChangedAsync(bool isFullscreen)
    {
        if (!_disposed)
        {
            ViewModel.HandleFullscreenChanged(isFullscreen);
        }

        return Task.CompletedTask;
    }

    private void HandleViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        _ = RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        try
        {
            await InvokeAsync(() =>
            {
                if (!_disposed)
                {
                    StateHasChanged();
                }
            });
        }
        catch (ObjectDisposedException) { }
        catch (TaskCanceledException) { }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        ViewModel.PropertyChanged -= HandleViewModelPropertyChanged;
        await ViewModel.DisposeAsync();
        _dotNetRef?.Dispose();
    }
}
