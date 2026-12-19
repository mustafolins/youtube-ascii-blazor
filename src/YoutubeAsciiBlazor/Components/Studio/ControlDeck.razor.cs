using System.Globalization;
using Microsoft.AspNetCore.Components;
using YoutubeAsciiBlazor.Models;

namespace YoutubeAsciiBlazor.Components.Studio;

public partial class ControlDeck
{
    [Parameter] public AsciiRenderOptions Options { get; set; } = new();
    [Parameter] public StreamTelemetry Telemetry { get; set; } = StreamTelemetry.Initial();
    [Parameter] public bool HasFrame { get; set; }
    [Parameter] public bool HasSourceUrl { get; set; }
    [Parameter] public bool IsFullscreen { get; set; }
    [Parameter] public bool CopiedRecently { get; set; }
    [Parameter] public bool IsMuted { get; set; }
    [Parameter] public int Volume { get; set; } = 80;
    [Parameter] public bool AudioAutoplayBlocked { get; set; }

    [Parameter] public EventCallback OnTogglePlayPause { get; set; }
    [Parameter] public EventCallback OnStop { get; set; }
    [Parameter] public EventCallback OnCopyFrame { get; set; }
    [Parameter] public EventCallback OnDownloadFrame { get; set; }
    [Parameter] public EventCallback OnToggleFullscreen { get; set; }
    [Parameter] public EventCallback<AsciiRenderOptions> OnOptionsChanged { get; set; }
    [Parameter] public EventCallback OnToggleMute { get; set; }
    [Parameter] public EventCallback<int> OnVolumeChanged { get; set; }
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
