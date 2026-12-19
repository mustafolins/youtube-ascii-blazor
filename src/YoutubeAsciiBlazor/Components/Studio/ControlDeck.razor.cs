using System.Globalization;
using Microsoft.AspNetCore.Components;
using YoutubeAsciiBlazor.Models;
using YoutubeAsciiBlazor.ViewModels;

namespace YoutubeAsciiBlazor.Components.Studio;

/// <summary>
/// Studio control panel providing playback transport, theme selection, FPS/resolution/contrast tuning,
/// character set and background mode selectors, display effects, and live audio volume/mute controls.
/// </summary>
public partial class ControlDeck
{
    /// <summary>Gets or sets the control deck view model bound to this component.</summary>
    [Parameter, EditorRequired]
    public ControlDeckViewModel ViewModel { get; set; } = default!;

    private Task HandleTargetFpsInputAsync(ChangeEventArgs e) =>
        int.TryParse(e.Value?.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int fps)
            ? ViewModel.SetTargetFpsAsync(fps)
            : Task.CompletedTask;

    private Task HandleColumnsInputAsync(ChangeEventArgs e) =>
        int.TryParse(e.Value?.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int cols)
            ? ViewModel.SetColumnsAsync(cols)
            : Task.CompletedTask;

    private Task HandleContrastInputAsync(ChangeEventArgs e) =>
        double.TryParse(e.Value?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double contrast)
            ? ViewModel.SetContrastAsync(contrast)
            : Task.CompletedTask;

    private Task HandleCharacterSetChangeAsync(ChangeEventArgs e) =>
        Enum.TryParse<CharacterSetPreset>(e.Value?.ToString(), out CharacterSetPreset preset)
            ? ViewModel.SetCharacterSetAsync(preset)
            : Task.CompletedTask;

    private Task HandleBackgroundModeChangeAsync(ChangeEventArgs e) =>
        Enum.TryParse<BackgroundMode>(e.Value?.ToString(), out BackgroundMode mode)
            ? ViewModel.SetBackgroundModeAsync(mode)
            : Task.CompletedTask;

    private Task HandleBacklightInputAsync(ChangeEventArgs e) =>
        int.TryParse(e.Value?.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int strength)
            ? ViewModel.SetBacklightStrengthAsync(strength)
            : Task.CompletedTask;

    private Task HandleVolumeInputAsync(ChangeEventArgs e) =>
        int.TryParse(e.Value?.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int volume)
            ? ViewModel.SetVolumeAsync(volume)
            : Task.CompletedTask;

    private Task HandleInvertChangeAsync(ChangeEventArgs e) =>
        ViewModel.SetInvertAsync(e.Value is bool b && b);

    private Task HandleScanlinesChangeAsync(ChangeEventArgs e) =>
        ViewModel.SetEnableScanlinesAsync(e.Value is bool b && b);
}
