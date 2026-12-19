using System.Globalization;
using Microsoft.AspNetCore.Components;
using YoutubeAsciiBlazor.Models;

namespace YoutubeAsciiBlazor.Components.Studio;

/// <summary>
/// Studio control panel providing playback transport, theme selection, FPS/resolution/contrast tuning,
/// character set and background mode selectors, display effects, and live audio volume/mute controls.
/// </summary>
public partial class ControlDeck
{
    /// <summary>Gets or sets the active rendering options bound to the control deck.</summary>
    [Parameter] public AsciiRenderOptions Options { get; set; } = new();

    /// <summary>Gets or sets the live telemetry snapshot used to determine button states and audio availability.</summary>
    [Parameter] public StreamTelemetry Telemetry { get; set; } = StreamTelemetry.Initial();

    /// <summary>Gets or sets a value indicating whether a rendered ASCII frame is available for copy/download.</summary>
    [Parameter] public bool HasFrame { get; set; }

    /// <summary>Gets or sets a value indicating whether a source URL is entered in the top bar.</summary>
    [Parameter] public bool HasSourceUrl { get; set; }

    /// <summary>Gets or sets a value indicating whether the viewport is currently in fullscreen mode.</summary>
    [Parameter] public bool IsFullscreen { get; set; }

    /// <summary>Gets or sets a value indicating whether a frame was just copied to the clipboard.</summary>
    [Parameter] public bool CopiedRecently { get; set; }

    /// <summary>Gets or sets a value indicating whether audio playback is muted.</summary>
    [Parameter] public bool IsMuted { get; set; }

    /// <summary>Gets or sets the current audio volume percentage (0–100).</summary>
    [Parameter] public int Volume { get; set; } = 80;

    /// <summary>Gets or sets a value indicating whether browser autoplay policy blocked audio start.</summary>
    [Parameter] public bool AudioAutoplayBlocked { get; set; }

    /// <summary>Callback invoked when the user toggles play or pause.</summary>
    [Parameter] public EventCallback OnTogglePlayPause { get; set; }

    /// <summary>Callback invoked when the user stops the active stream.</summary>
    [Parameter] public EventCallback OnStop { get; set; }

    /// <summary>Callback invoked when the user copies the current ASCII frame.</summary>
    [Parameter] public EventCallback OnCopyFrame { get; set; }

    /// <summary>Callback invoked when the user downloads the current ASCII frame as a <c>.txt</c> file.</summary>
    [Parameter] public EventCallback OnDownloadFrame { get; set; }

    /// <summary>Callback invoked when the user toggles viewport fullscreen mode.</summary>
    [Parameter] public EventCallback OnToggleFullscreen { get; set; }

    /// <summary>Callback invoked whenever any rendering option changes.</summary>
    [Parameter] public EventCallback<AsciiRenderOptions> OnOptionsChanged { get; set; }

    /// <summary>Callback invoked when the user toggles audio mute.</summary>
    [Parameter] public EventCallback OnToggleMute { get; set; }

    /// <summary>Callback invoked when the user adjusts the audio volume slider (0–100).</summary>
    [Parameter] public EventCallback<int> OnVolumeChanged { get; set; }

    /// <summary>Callback invoked when the user clicks the autoplay-blocked unmute prompt.</summary>
    [Parameter] public EventCallback OnUnmutePrompt { get; set; }

    private bool CanTogglePlayPause =>
        Telemetry.Status is PlaybackStatus.Streaming or PlaybackStatus.Paused or PlaybackStatus.Ended
        || (Telemetry.Status == PlaybackStatus.Idle && HasSourceUrl);

    private bool HasActiveSource => Telemetry.CurrentVideo is not null;

    private bool HasAudio => Telemetry.CurrentVideo?.HasAudio == true;

    private bool IsAudioUnavailable => HasActiveSource && !HasAudio;

    private bool IsEffectivelyMuted => IsMuted || Volume <= 0;

    private Task SetThemeAsync(ColorTheme theme)
    {
        if (Options.Theme == theme)
        {
            return Task.CompletedTask;
        }

        return OnOptionsChanged.InvokeAsync(Options with { Theme = theme });
    }

    private Task HandleTargetFpsInputAsync(ChangeEventArgs e)
    {
        if (int.TryParse(e.Value?.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var fps))
        {
            return OnOptionsChanged.InvokeAsync((Options with { TargetFps = fps }).Normalized());
        }

        return Task.CompletedTask;
    }

    private Task HandleColumnsInputAsync(ChangeEventArgs e)
    {
        if (int.TryParse(e.Value?.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var cols))
        {
            return OnOptionsChanged.InvokeAsync((Options with { Columns = cols }).Normalized());
        }

        return Task.CompletedTask;
    }

    private Task HandleContrastInputAsync(ChangeEventArgs e)
    {
        if (double.TryParse(e.Value?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var contrast))
        {
            return OnOptionsChanged.InvokeAsync((Options with { Contrast = contrast }).Normalized());
        }

        return Task.CompletedTask;
    }

    private Task HandleCharacterSetChangeAsync(ChangeEventArgs e)
    {
        if (Enum.TryParse<CharacterSetPreset>(e.Value?.ToString(), out var preset))
        {
            return OnOptionsChanged.InvokeAsync(Options with { CharacterSet = preset });
        }

        return Task.CompletedTask;
    }

    private Task HandleBackgroundModeChangeAsync(ChangeEventArgs e)
    {
        if (Enum.TryParse<BackgroundMode>(e.Value?.ToString(), out var mode))
        {
            return OnOptionsChanged.InvokeAsync(Options with { BackgroundMode = mode });
        }

        return Task.CompletedTask;
    }

    private Task HandleBacklightInputAsync(ChangeEventArgs e)
    {
        if (int.TryParse(e.Value?.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var strength))
        {
            return OnOptionsChanged.InvokeAsync((Options with { BacklightStrength = strength }).Normalized());
        }

        return Task.CompletedTask;
    }

    private Task HandleVolumeInputAsync(ChangeEventArgs e)
    {
        if (int.TryParse(e.Value?.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var volume))
        {
            return OnVolumeChanged.InvokeAsync(Math.Clamp(volume, 0, 100));
        }

        return Task.CompletedTask;
    }

    private static string FormatBackgroundMode(BackgroundMode mode) => mode switch
    {
        BackgroundMode.Backlight => "Backlight",
        BackgroundMode.CellTint => "Cell Tint",
        BackgroundMode.Ambient => "Ambient",
        BackgroundMode.Terminal => "Terminal",
        _ => "Backlight"
    };

    private string GetBacklightLabel() => Options.BackgroundMode switch
    {
        BackgroundMode.CellTint => "Cell Tint",
        BackgroundMode.Ambient => "Ambient Glow",
        _ => "Backlight"
    };

    private Task HandleInvertChangeAsync(ChangeEventArgs e)
    {
        var invert = e.Value is bool b && b;
        return OnOptionsChanged.InvokeAsync(Options with { Invert = invert });
    }

    private Task HandleScanlinesChangeAsync(ChangeEventArgs e)
    {
        var scanlines = e.Value is bool b && b;
        return OnOptionsChanged.InvokeAsync(Options with { EnableScanlines = scanlines });
    }
}
