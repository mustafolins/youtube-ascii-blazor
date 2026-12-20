using YoutubeAsciiBlazor.Models;
using YoutubeAsciiBlazor.Services;

namespace YoutubeAsciiBlazor.ViewModels;

/// <summary>
/// View model for the top source bar providing URL/ID input state, FFmpeg status presentation,
/// built-in demo presets, featured YouTube samples, and stream launch commands.
/// </summary>
/// <remarks>
/// Initializes a new instance of <see cref="SourceBarViewModel"/>.
/// </remarks>
/// <param name="demoPresets">Catalog of built-in procedural FFmpeg demo presets.</param>
/// <param name="startStreamAsync">Command delegate invoked when starting a stream from user input or a preset.</param>
/// <param name="onSourceUrlChanged">Optional callback notified whenever <see cref="SourceUrl"/> changes.</param>
public sealed class SourceBarViewModel(
    IReadOnlyList<DemoPreset> demoPresets,
    Func<string, Task> startStreamAsync,
    Action<string>? onSourceUrlChanged = null) : ViewModelBase
{
    private readonly Func<string, Task> _startStreamAsync = startStreamAsync ?? throw new ArgumentNullException(nameof(startStreamAsync));
    private readonly Action<string>? _onSourceUrlChanged = onSourceUrlChanged;

    private string _sourceUrl = string.Empty;
    private bool _isFfmpegAvailable = true;
    private bool _isCheckingFfmpeg = true;
    private PlaybackStatus _status = PlaybackStatus.Idle;
    private string? _activeSourceInput;
    private SearchState _searchState = SearchState.Idle;

    /// <summary>Gets the built-in procedural FFmpeg demo presets.</summary>
    public IReadOnlyList<DemoPreset> DemoPresets { get; } = demoPresets ?? throw new ArgumentNullException(nameof(demoPresets));

    /// <summary>Gets the curated featured YouTube samples shown as quick-launch pills.</summary>
    public IReadOnlyList<YouTubeSample> FeaturedSamples => YouTubeSampleCatalog.FeaturedSamples;

    /// <summary>Gets or sets the current source URL, YouTube video ID, or demo URI entered by the user.</summary>
    public string SourceUrl
    {
        get => _sourceUrl;
        set
        {
            string normalized = value ?? string.Empty;
            if (!SetProperty(ref _sourceUrl, normalized))
            {
                return;
            }

            OnPropertyChanged(nameof(HasSourceUrl));
            OnPropertyChanged(nameof(DetectedInputKind));
            OnPropertyChanged(nameof(IsSearchInput));
            OnPropertyChanged(nameof(SubmitButtonLabel));
            OnPropertyChanged(nameof(CanSubmit));
            _onSourceUrlChanged?.Invoke(normalized);
        }
    }

    /// <summary>Gets a value indicating whether FFmpeg is available on the host or media worker.</summary>
    public bool IsFfmpegAvailable => _isFfmpegAvailable;

    /// <summary>Gets a value indicating whether the FFmpeg readiness probe is still in progress.</summary>
    public bool IsCheckingFfmpeg => _isCheckingFfmpeg;

    /// <summary>Gets the current playback lifecycle status.</summary>
    public PlaybackStatus Status => _status;

    /// <summary>Gets the currently active source input string for preset/sample highlighting.</summary>
    public string? ActiveSourceInput => _activeSourceInput;

    /// <summary>Gets a value indicating whether a non-whitespace source URL is entered.</summary>
    public bool HasSourceUrl => !string.IsNullOrWhiteSpace(_sourceUrl);

    /// <summary>Gets the latest YouTube search state snapshot, including retained results for future results-list UI binding.</summary>
    public SearchState SearchState => _searchState;

    /// <summary>Gets the normalized search results retained from the most recent YouTube search.</summary>
    public IReadOnlyList<YouTubeSearchItem> SearchResults => _searchState.Results;

    /// <summary>Gets a value indicating whether a YouTube search request is currently running.</summary>
    public bool IsSearching => _searchState.IsSearching;

    /// <summary>Gets a value indicating whether the stream is currently resolving.</summary>
    public bool IsResolving => _status == PlaybackStatus.Resolving;

    /// <summary>Gets a value indicating whether either a YouTube search or video stream resolution is in progress.</summary>
    public bool IsBusy => IsSearching || IsResolving;

    /// <summary>Gets the semantic classification of the current <see cref="SourceUrl"/> omnibox text.</summary>
    public SourceInputKind DetectedInputKind => SourceInputClassifier.Classify(_sourceUrl).Kind;

    /// <summary>Gets a value indicating whether the current <see cref="SourceUrl"/> text will execute a YouTube search.</summary>
    public bool IsSearchInput => SourceInputClassifier.Classify(_sourceUrl).IsSearch;

    /// <summary>Gets the dynamic label displayed on the omnibox submit button.</summary>
    public string SubmitButtonLabel =>
        IsSearching
            ? "Searching..."
            : IsResolving
                ? "Resolving..."
                : IsSearchInput
                    ? "\u2315 Search & Play"
                    : "\u25B6 Stream Live";

    /// <summary>Gets a value indicating whether the submit button is enabled.</summary>
    public bool CanSubmit => HasSourceUrl && !IsBusy;

    /// <summary>Gets a value indicating whether the Random YouTube button is enabled.</summary>
    public bool CanSelectRandom => !IsBusy;

    /// <summary>Gets the CSS modifier class for the FFmpeg readiness pill.</summary>
    public string FfmpegPillClass =>
        _isCheckingFfmpeg ? "checking" : _isFfmpegAvailable ? "ok" : "missing";

    /// <summary>Gets the label text displayed inside the FFmpeg readiness pill.</summary>
    public string FfmpegLabel =>
        _isCheckingFfmpeg ? "FFMPEG..." : _isFfmpegAvailable ? "FFMPEG READY" : "FFMPEG MISSING";

    /// <summary>Gets the tooltip text describing the FFmpeg readiness state.</summary>
    public string FfmpegTooltip =>
        _isCheckingFfmpeg
            ? "Checking FFmpeg media backend availability..."
            : _isFfmpegAvailable
                ? "FFmpeg media backend is ready for live frame decoding."
                : "FFmpeg media backend is unavailable. Start via Aspire or install FFmpeg on PATH.";

    /// <summary>
    /// Updates <see cref="SourceUrl"/> from raw input text.
    /// </summary>
    /// <param name="value">Raw input string.</param>
    public void SetSourceUrl(string? value)
    {
        SourceUrl = value ?? string.Empty;
    }

    /// <summary>
    /// Submits the current <see cref="SourceUrl"/> to start streaming if non-empty.
    /// </summary>
    public Task SubmitAsync()
    {
        string trimmed = _sourceUrl.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return Task.CompletedTask;
        }

        return _startStreamAsync(trimmed);
    }

    /// <summary>
    /// Selects a demo preset or sample URL and starts streaming it immediately.
    /// </summary>
    /// <param name="uri">Target preset URI or video URL.</param>
    public Task SelectPresetAsync(string uri)
    {
        SourceUrl = uri;
        return _startStreamAsync(uri);
    }

    /// <summary>
    /// Picks a random curated YouTube video (excluding the currently active one when possible) and starts streaming it.
    /// </summary>
    /// <param name="random">Optional <see cref="Random"/> instance for deterministic testing.</param>
    public Task SelectRandomAsync(Random? random = null)
    {
        string? currentSource = string.IsNullOrWhiteSpace(_activeSourceInput)
            ? _sourceUrl
            : _activeSourceInput;

        YouTubeSample picked = YouTubeSampleCatalog.PickRandom(currentSource, random);
        return SelectPresetAsync(picked.Url);
    }

    /// <summary>
    /// Determines whether the specified demo preset matches the active stream source.
    /// </summary>
    /// <param name="preset">Demo preset to test.</param>
    /// <returns><see langword="true"/> if the preset is currently active; otherwise <see langword="false"/>.</returns>
    public bool IsPresetActive(DemoPreset preset)
    {
        return preset is not null
            && string.Equals(_activeSourceInput, preset.Uri, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Determines whether the specified YouTube sample matches the active stream source by URL or canonical video ID.
    /// </summary>
    /// <param name="sample">YouTube sample to test.</param>
    /// <returns><see langword="true"/> if the sample is currently active; otherwise <see langword="false"/>.</returns>
    public bool IsSampleActive(YouTubeSample sample)
    {
        if (sample is null || string.IsNullOrWhiteSpace(_activeSourceInput))
        {
            return false;
        }

        if (string.Equals(_activeSourceInput, sample.Url, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string? activeId = YouTubeSampleCatalog.TryExtractVideoId(_activeSourceInput);
        string? sampleId = YouTubeSampleCatalog.TryExtractVideoId(sample.Url);
        return activeId is not null && string.Equals(activeId, sampleId, StringComparison.Ordinal);
    }

    /// <summary>
    /// Updates the FFmpeg readiness indicator state.
    /// </summary>
    /// <param name="isAvailable">Whether FFmpeg is available.</param>
    /// <param name="isChecking">Whether the readiness check is still running.</param>
    public void UpdateFfmpegStatus(bool isAvailable, bool isChecking)
    {
        if (_isFfmpegAvailable == isAvailable && _isCheckingFfmpeg == isChecking)
        {
            return;
        }

        _isFfmpegAvailable = isAvailable;
        _isCheckingFfmpeg = isChecking;
        OnPropertyChanged(string.Empty);
    }

    /// <summary>
    /// Synchronizes playback status and active source input from the latest telemetry snapshot.
    /// </summary>
    /// <param name="telemetry">Latest playback telemetry snapshot.</param>
    public void UpdateTelemetry(StreamTelemetry telemetry)
    {
        ArgumentNullException.ThrowIfNull(telemetry);

        string? activeInput = telemetry.CurrentVideo?.SourceInput;
        if (_status == telemetry.Status && string.Equals(_activeSourceInput, activeInput, StringComparison.Ordinal))
        {
            return;
        }

        _status = telemetry.Status;
        _activeSourceInput = activeInput;
        OnPropertyChanged(string.Empty);
    }

    /// <summary>
    /// Synchronizes search lifecycle status and retained search results from the owning studio view model.
    /// </summary>
    /// <param name="searchState">Latest studio search state snapshot.</param>
    public void UpdateSearchState(SearchState searchState)
    {
        ArgumentNullException.ThrowIfNull(searchState);

        if (ReferenceEquals(_searchState, searchState) || _searchState == searchState)
        {
            return;
        }

        _searchState = searchState;
        OnPropertyChanged(string.Empty);
    }

    internal void SetSourceUrlWithoutCallback(string value)
    {
        if (EqualityComparer<string>.Default.Equals(_sourceUrl, value))
        {
            return;
        }

        _sourceUrl = value;
        OnPropertyChanged(nameof(SourceUrl));
        OnPropertyChanged(nameof(HasSourceUrl));
        OnPropertyChanged(nameof(DetectedInputKind));
        OnPropertyChanged(nameof(IsSearchInput));
        OnPropertyChanged(nameof(SubmitButtonLabel));
        OnPropertyChanged(nameof(CanSubmit));
    }
}
