using System.Globalization;
using YoutubeAsciiBlazor.Models;

namespace YoutubeAsciiBlazor.ViewModels;

/// <summary>
/// View model for the studio control deck encapsulating transport button states, theme selection,
/// rendering option commands, display effect toggles, and live audio volume/mute presentation.
/// </summary>
/// <remarks>
/// Initializes a new instance of <see cref="ControlDeckViewModel"/>.
/// </remarks>
/// <param name="togglePlayPauseAsync">Command delegate for play/pause toggling.</param>
/// <param name="stopAsync">Command delegate for stopping playback.</param>
/// <param name="copyFrameAsync">Command delegate for copying the latest ASCII frame.</param>
/// <param name="downloadFrameAsync">Command delegate for downloading the latest ASCII frame as text.</param>
/// <param name="toggleFullscreenAsync">Command delegate for toggling viewport fullscreen mode.</param>
/// <param name="updateOptionsAsync">Command delegate invoked whenever any rendering option changes.</param>
/// <param name="toggleMuteAsync">Command delegate for toggling audio mute.</param>
/// <param name="setVolumeAsync">Command delegate for setting audio volume (0–100).</param>
/// <param name="unmutePromptAsync">Command delegate invoked when clicking the autoplay-blocked unmute prompt.</param>
public sealed class ControlDeckViewModel(
    Func<Task> togglePlayPauseAsync,
    Func<Task> stopAsync,
    Func<Task> copyFrameAsync,
    Func<Task> downloadFrameAsync,
    Func<Task> toggleFullscreenAsync,
    Func<AsciiRenderOptions, Task> updateOptionsAsync,
    Func<Task> toggleMuteAsync,
    Func<int, Task> setVolumeAsync,
    Func<Task> unmutePromptAsync) : ViewModelBase
{
    private readonly Func<Task> _togglePlayPauseAsync = togglePlayPauseAsync ?? throw new ArgumentNullException(nameof(togglePlayPauseAsync));
    private readonly Func<Task> _stopAsync = stopAsync ?? throw new ArgumentNullException(nameof(stopAsync));
    private readonly Func<Task> _copyFrameAsync = copyFrameAsync ?? throw new ArgumentNullException(nameof(copyFrameAsync));
    private readonly Func<Task> _downloadFrameAsync = downloadFrameAsync ?? throw new ArgumentNullException(nameof(downloadFrameAsync));
    private readonly Func<Task> _toggleFullscreenAsync = toggleFullscreenAsync ?? throw new ArgumentNullException(nameof(toggleFullscreenAsync));
    private readonly Func<AsciiRenderOptions, Task> _updateOptionsAsync = updateOptionsAsync ?? throw new ArgumentNullException(nameof(updateOptionsAsync));
    private readonly Func<Task> _toggleMuteAsync = toggleMuteAsync ?? throw new ArgumentNullException(nameof(toggleMuteAsync));
    private readonly Func<int, Task> _setVolumeAsync = setVolumeAsync ?? throw new ArgumentNullException(nameof(setVolumeAsync));
    private readonly Func<Task> _unmutePromptAsync = unmutePromptAsync ?? throw new ArgumentNullException(nameof(unmutePromptAsync));

    private AsciiRenderOptions _options = new();
    private StreamTelemetry _telemetry = StreamTelemetry.Initial();
    private bool _hasFrame;
    private bool _hasSourceUrl;
    private bool _isFullscreen;
    private bool _copiedRecently;
    private bool _isMuted;
    private int _volume = 80;
    private bool _audioAutoplayBlocked;
    private bool _isSearching;

    /// <summary>Gets the active rendering options.</summary>
    public AsciiRenderOptions Options => _options;

    /// <summary>Gets the latest playback telemetry snapshot.</summary>
    public StreamTelemetry Telemetry => _telemetry;

    /// <summary>Gets a value indicating whether a rendered ASCII frame is available.</summary>
    public bool HasFrame => _hasFrame;

    /// <summary>Gets a value indicating whether a source URL is entered in the source bar.</summary>
    public bool HasSourceUrl => _hasSourceUrl;

    /// <summary>Gets a value indicating whether the viewport is currently in fullscreen mode.</summary>
    public bool IsFullscreen => _isFullscreen;

    /// <summary>Gets a value indicating whether a frame was recently copied to the clipboard.</summary>
    public bool CopiedRecently => _copiedRecently;

    /// <summary>Gets a value indicating whether audio playback is muted.</summary>
    public bool IsMuted => _isMuted;

    /// <summary>Gets the current audio volume percentage (0–100).</summary>
    public int Volume => _volume;

    /// <summary>Gets a value indicating whether browser autoplay policy blocked audio start.</summary>
    public bool AudioAutoplayBlocked => _audioAutoplayBlocked;

    /// <summary>Gets a value indicating whether a YouTube search request is currently running.</summary>
    public bool IsSearching => _isSearching;

    /// <summary>Gets a value indicating whether playback is currently streaming.</summary>
    public bool IsStreaming => _telemetry.Status == PlaybackStatus.Streaming;

    /// <summary>Gets a value indicating whether playback is currently paused.</summary>
    public bool IsPaused => _telemetry.Status == PlaybackStatus.Paused;

    /// <summary>Gets a value indicating whether the play/pause transport button is enabled.</summary>
    public bool CanTogglePlayPause =>
        !_isSearching &&
        (_telemetry.Status is PlaybackStatus.Streaming or PlaybackStatus.Buffering or PlaybackStatus.Paused or PlaybackStatus.Ended
        || (_telemetry.Status == PlaybackStatus.Idle && _hasSourceUrl));

    /// <summary>Gets a value indicating whether the Stop button is enabled.</summary>
    public bool CanStop => _isSearching || _telemetry.Status != PlaybackStatus.Idle;

    /// <summary>Gets a value indicating whether an active video metadata source is loaded.</summary>
    public bool HasActiveSource => _telemetry.CurrentVideo is not null;

    /// <summary>Gets a value indicating whether the active video includes an audio track.</summary>
    public bool HasAudio => _telemetry.CurrentVideo?.HasAudio == true;

    /// <summary>Gets a value indicating whether audio controls should be disabled because the active source has no audio.</summary>
    public bool IsAudioUnavailable => HasActiveSource && !HasAudio;

    /// <summary>Gets a value indicating whether audio is effectively muted (muted flag set or volume at 0).</summary>
    public bool IsEffectivelyMuted => _isMuted || _volume <= 0;

    /// <summary>Gets the CSS class string for the play/pause transport button.</summary>
    public string PlayPauseButtonClass => _telemetry.Status is PlaybackStatus.Streaming or PlaybackStatus.Buffering
        ? "btn"
        : "btn btn-primary";

    /// <summary>Gets the display label for the play/pause transport button.</summary>
    public string PlayPauseLabel => _telemetry.Status switch
    {
        PlaybackStatus.Streaming or PlaybackStatus.Buffering => "\u275A\u275A Pause",
        PlaybackStatus.Paused => "\u25B6 Resume",
        _ => "\u25B6 Play"
    };

    /// <summary>Gets the CSS class string for the copy frame button.</summary>
    public string CopyButtonClass => _copiedRecently ? "btn btn-success" : "btn";

    /// <summary>Gets the display label for the copy frame button.</summary>
    public string CopyButtonLabel => _copiedRecently ? "✓ Copied!" : "Copy Frame";

    /// <summary>Gets the display label for the fullscreen toggle button.</summary>
    public string FullscreenButtonLabel => _isFullscreen ? "Exit Fullscreen" : "Fullscreen";

    /// <summary>Gets the invariant-formatted contrast value string (e.g. <c>1.00</c>).</summary>
    public string ContrastText => _options.Contrast.ToString("0.00", CultureInfo.InvariantCulture);

    /// <summary>Gets the display label for the active background mode.</summary>
    public string BackgroundModeText => FormatBackgroundMode(_options.BackgroundMode);

    /// <summary>Gets the context-sensitive label for the background intensity slider.</summary>
    public string BacklightLabel => _options.BackgroundMode switch
    {
        BackgroundMode.CellTint => "Cell Tint",
        BackgroundMode.Ambient => "Ambient Glow",
        _ => "Backlight"
    };

    /// <summary>Gets a value indicating whether the background intensity slider is disabled.</summary>
    public bool IsBacklightDisabled => _options.BackgroundMode == BackgroundMode.Terminal;

    /// <summary>Gets the formatted value label for the background intensity slider.</summary>
    public string BacklightValueText => IsBacklightDisabled ? "Off" : $"{_options.BacklightStrength}%";

    /// <summary>Gets the formatted audio volume or muted status label.</summary>
    public string AudioLevelText => IsEffectivelyMuted ? "Muted" : $"{_volume}%";

    /// <summary>Gets the accessible label for the mute toggle button.</summary>
    public string MuteButtonAriaLabel => IsEffectivelyMuted ? "Unmute audio" : "Mute audio";

    /// <summary>Gets the tooltip text for the mute toggle button.</summary>
    public string MuteButtonTitle => IsEffectivelyMuted ? "Unmute audio (M)" : "Mute audio (M)";

    /// <summary>Gets the CSS class string for the mute toggle button.</summary>
    public string MuteButtonCssClass => IsEffectivelyMuted ? "audio-mute-btn is-muted" : "audio-mute-btn";

    /// <summary>Gets the CSS class string for the volume range slider.</summary>
    public string VolumeSliderCssClass => IsEffectivelyMuted
        ? "control-range audio-volume-slider is-muted"
        : "control-range audio-volume-slider";

    /// <summary>
    /// Determines whether the specified color theme is currently active.
    /// </summary>
    /// <param name="theme">Color theme to check.</param>
    /// <returns><see langword="true"/> if active; otherwise <see langword="false"/>.</returns>
    public bool IsThemeActive(ColorTheme theme) => _options.Theme == theme;

    /// <summary>Toggles between playing, pausing, resuming, or starting the entered source.</summary>
    public Task TogglePlayPauseAsync() => _togglePlayPauseAsync();

    /// <summary>Stops the active stream and clears the viewport.</summary>
    public Task StopAsync() => _stopAsync();

    /// <summary>Copies the current ASCII frame to the clipboard.</summary>
    public Task CopyFrameAsync() => _copyFrameAsync();

    /// <summary>Downloads the current ASCII frame as a <c>.txt</c> file.</summary>
    public Task DownloadFrameAsync() => _downloadFrameAsync();

    /// <summary>Toggles viewport fullscreen mode.</summary>
    public Task ToggleFullscreenAsync() => _toggleFullscreenAsync();

    /// <summary>Toggles audio mute state.</summary>
    public Task ToggleMuteAsync() => _toggleMuteAsync();

    /// <summary>Unmutes and starts audio after a browser autoplay block prompt.</summary>
    public Task UnmutePromptAsync() => _unmutePromptAsync();

    /// <summary>
    /// Selects a new color theme if different from the active theme.
    /// </summary>
    /// <param name="theme">Target color theme.</param>
    public Task SetThemeAsync(ColorTheme theme)
    {
        if (_options.Theme == theme)
        {
            return Task.CompletedTask;
        }

        return _updateOptionsAsync(_options with { Theme = theme });
    }

    /// <summary>
    /// Updates the target frame rate in FPS.
    /// </summary>
    /// <param name="targetFps">Requested frame rate (clamped to supported bounds).</param>
    public Task SetTargetFpsAsync(int targetFps) =>
        _updateOptionsAsync((_options with { TargetFps = targetFps }).Normalized());

    /// <summary>
    /// Updates the ASCII grid column width.
    /// </summary>
    /// <param name="columns">Requested width in columns (clamped to supported bounds).</param>
    public Task SetColumnsAsync(int columns) =>
        _updateOptionsAsync((_options with { Columns = columns }).Normalized());

    /// <summary>
    /// Updates the luminance contrast multiplier.
    /// </summary>
    /// <param name="contrast">Requested contrast multiplier (clamped to supported bounds).</param>
    public Task SetContrastAsync(double contrast) =>
        _updateOptionsAsync((_options with { Contrast = contrast }).Normalized());

    /// <summary>
    /// Updates the character ramp preset.
    /// </summary>
    /// <param name="preset">Target character ramp preset.</param>
    public Task SetCharacterSetAsync(CharacterSetPreset preset) =>
        _updateOptionsAsync(_options with { CharacterSet = preset });

    /// <summary>
    /// Updates the viewport background rendering mode.
    /// </summary>
    /// <param name="mode">Target background mode.</param>
    public Task SetBackgroundModeAsync(BackgroundMode mode) =>
        _updateOptionsAsync(_options with { BackgroundMode = mode });

    /// <summary>
    /// Updates the background glow/tint intensity percentage.
    /// </summary>
    /// <param name="strength">Requested intensity percentage (0–100).</param>
    public Task SetBacklightStrengthAsync(int strength) =>
        _updateOptionsAsync((_options with { BacklightStrength = strength }).Normalized());

    /// <summary>
    /// Toggles luminance inversion.
    /// </summary>
    /// <param name="invert"><see langword="true"/> to invert luminance; otherwise <see langword="false"/>.</param>
    public Task SetInvertAsync(bool invert) =>
        _updateOptionsAsync(_options with { Invert = invert });

    /// <summary>
    /// Toggles the CRT scanline overlay.
    /// </summary>
    /// <param name="enableScanlines"><see langword="true"/> to enable scanlines; otherwise <see langword="false"/>.</param>
    public Task SetEnableScanlinesAsync(bool enableScanlines) =>
        _updateOptionsAsync(_options with { EnableScanlines = enableScanlines });

    /// <summary>
    /// Updates the audio playback volume percentage (clamped to 0–100).
    /// </summary>
    /// <param name="volume">Requested volume percentage.</param>
    public Task SetVolumeAsync(int volume) =>
        _setVolumeAsync(Math.Clamp(volume, 0, 100));

    /// <summary>
    /// Synchronizes all control deck state fields from the owning studio view model.
    /// </summary>
    /// <param name="options">Active rendering options.</param>
    /// <param name="telemetry">Latest playback telemetry snapshot.</param>
    /// <param name="hasFrame">Whether at least one ASCII frame has been rendered.</param>
    /// <param name="hasSourceUrl">Whether a source URL is entered.</param>
    /// <param name="isFullscreen">Whether fullscreen mode is active.</param>
    /// <param name="copiedRecently">Whether the clipboard copy confirmation state is active.</param>
    /// <param name="isMuted">Whether audio is muted.</param>
    /// <param name="volume">Current volume percentage (0–100).</param>
    /// <param name="audioAutoplayBlocked">Whether browser autoplay policy blocked audio start.</param>
    /// <param name="isSearching">Whether a YouTube search request is currently running.</param>
    public void UpdateState(
        AsciiRenderOptions options,
        StreamTelemetry telemetry,
        bool hasFrame,
        bool hasSourceUrl,
        bool isFullscreen,
        bool copiedRecently,
        bool isMuted,
        int volume,
        bool audioAutoplayBlocked,
        bool isSearching = false)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(telemetry);

        _options = options;
        _telemetry = telemetry;
        _hasFrame = hasFrame;
        _hasSourceUrl = hasSourceUrl;
        _isFullscreen = isFullscreen;
        _copiedRecently = copiedRecently;
        _isMuted = isMuted;
        _volume = volume;
        _audioAutoplayBlocked = audioAutoplayBlocked;
        _isSearching = isSearching;
        OnPropertyChanged(string.Empty);
    }

    /// <summary>
    /// Updates whether a source URL is entered without rewriting unrelated state.
    /// </summary>
    /// <param name="hasSourceUrl">Whether a non-whitespace source URL is entered.</param>
    public void UpdateHasSourceUrl(bool hasSourceUrl)
    {
        if (!SetProperty(ref _hasSourceUrl, hasSourceUrl, nameof(HasSourceUrl)))
        {
            return;
        }

        OnPropertyChanged(nameof(CanTogglePlayPause));
    }

    /// <summary>
    /// Formats a <see cref="BackgroundMode"/> enum value into its human-readable control label.
    /// </summary>
    /// <param name="mode">Background mode value.</param>
    /// <returns>Human-readable display string.</returns>
    public static string FormatBackgroundMode(BackgroundMode mode) => mode switch
    {
        BackgroundMode.Backlight => "Backlight",
        BackgroundMode.CellTint => "Cell Tint",
        BackgroundMode.Ambient => "Ambient",
        BackgroundMode.Terminal => "Terminal",
        _ => "Backlight"
    };

    internal void SetHasFrameSilent(bool hasFrame)
    {
        _hasFrame = hasFrame;
    }
}
