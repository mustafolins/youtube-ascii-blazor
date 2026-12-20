using System.Text.Json.Serialization;

namespace YoutubeAsciiBlazor.Models;

/// <summary>
/// Represents a normalized YouTube search result item returned by the Search API sidecar or local search service.
/// </summary>
/// <param name="Id">Canonical YouTube resource identifier (11-character video ID for videos).</param>
/// <param name="Url">Canonical YouTube URL for this item.</param>
/// <param name="Title">Display title of the video, channel, or playlist.</param>
/// <param name="ChannelTitle">Author or channel display name.</param>
/// <param name="ChannelId">Optional YouTube channel identifier.</param>
/// <param name="ThumbnailUrl">Optional thumbnail image URL.</param>
/// <param name="DurationText">Optional formatted duration text (e.g. <c>3:33</c> or <c>LIVE</c>).</param>
/// <param name="DurationSeconds">Optional total duration in seconds, or <see langword="null"/> for live/non-video items.</param>
/// <param name="PublishedTime">Optional relative publish timestamp text (e.g. <c>2 years ago</c>).</param>
/// <param name="ViewCountText">Optional formatted view count text (e.g. <c>1.2M views</c>).</param>
/// <param name="IsLive"><see langword="true"/> when the item represents a live broadcast; otherwise <see langword="false"/>.</param>
/// <param name="Type">Normalized item type (<c>video</c>, <c>channel</c>, or <c>playlist</c>).</param>
public sealed record YouTubeSearchItem(
    string Id,
    string Url,
    string Title,
    string ChannelTitle,
    string? ChannelId = null,
    string? ThumbnailUrl = null,
    string? DurationText = null,
    int? DurationSeconds = null,
    string? PublishedTime = null,
    string? ViewCountText = null,
    bool IsLive = false,
    string Type = "video"
)
{
    /// <summary>
    /// Gets the parsed duration of the video, or <see langword="null"/> when unavailable or live.
    /// </summary>
    [JsonIgnore]
    public TimeSpan? Duration => DurationSeconds is > 0
        ? TimeSpan.FromSeconds(DurationSeconds.Value)
        : null;

    /// <summary>
    /// Gets a value indicating whether this search item is a playable YouTube video entry with a non-empty ID.
    /// </summary>
    [JsonIgnore]
    public bool IsPlayableVideo =>
        string.Equals(Type, "video", StringComparison.OrdinalIgnoreCase) &&
        !string.IsNullOrWhiteSpace(Id);
}

/// <summary>
/// Normalized response payload returned from a YouTube search query.
/// </summary>
/// <param name="Query">Normalized search query string.</param>
/// <param name="Items">Ordered list of matching search result items.</param>
/// <param name="NextPage">Optional opaque pagination cursor for fetching subsequent results.</param>
/// <param name="Engine">Optional search provider identifier (e.g. <c>youtubeexplode</c>).</param>
/// <param name="Type">Requested item filter type (<c>video</c>, <c>all</c>, <c>channel</c>, or <c>playlist</c>).</param>
/// <param name="Cached">Whether this response was served from an upstream cache.</param>
public sealed record YouTubeSearchResult(
    string Query,
    IReadOnlyList<YouTubeSearchItem> Items,
    string? NextPage = null,
    string? Engine = null,
    string Type = "video",
    bool Cached = false
)
{
    /// <summary>
    /// Creates an empty <see cref="YouTubeSearchResult"/> for the specified query.
    /// </summary>
    /// <param name="query">Search query string.</param>
    /// <returns>A result containing zero items.</returns>
    public static YouTubeSearchResult Empty(string query) => new(
        Query: query,
        Items: Array.Empty<YouTubeSearchItem>());
}

/// <summary>
/// Query options controlling result count, item type filtering, live stream handling, and pagination.
/// </summary>
/// <param name="Limit">Maximum number of items to return (clamped to 1–25).</param>
/// <param name="Type">Search filter type (<c>video</c>, <c>all</c>, <c>channel</c>, or <c>playlist</c>).</param>
/// <param name="ExcludeLive">Whether to exclude live broadcasts before applying <paramref name="Limit"/>.</param>
/// <param name="NextPage">Optional opaque pagination cursor from a previous search response.</param>
public sealed record YouTubeSearchOptions(
    int Limit = 10,
    string Type = "video",
    bool ExcludeLive = false,
    string? NextPage = null
)
{
    /// <summary>
    /// Returns a normalized copy of these options with <see cref="Limit"/> clamped to 1–25 and a valid <see cref="Type"/>.
    /// </summary>
    /// <returns>Normalized search options.</returns>
    public YouTubeSearchOptions Normalized()
    {
        string normalizedType = string.IsNullOrWhiteSpace(Type)
            ? "video"
            : Type.Trim().ToLowerInvariant();

        if (normalizedType is not ("video" or "all" or "channel" or "playlist"))
        {
            normalizedType = "video";
        }

        return this with
        {
            Limit = Math.Clamp(Limit, 1, 25),
            Type = normalizedType,
            NextPage = string.IsNullOrWhiteSpace(NextPage) ? null : NextPage.Trim()
        };
    }
}

/// <summary>
/// Lifecycle status for an interactive YouTube search request in the studio UI.
/// </summary>
public enum SearchStatus
{
    /// <summary>No search request is currently running and no search error is active.</summary>
    Idle,

    /// <summary>A YouTube search request is currently in flight.</summary>
    Searching,

    /// <summary>The most recent search request failed or produced no playable videos.</summary>
    Error
}

/// <summary>
/// Immutable snapshot of studio search state, retained results for future results-list UI binding, and error diagnostics.
/// </summary>
/// <param name="Status">Current search lifecycle status.</param>
/// <param name="ActiveQuery">The active or most recently executed search query, if any.</param>
/// <param name="Results">Normalized results returned by the most recent search query.</param>
/// <param name="SelectedItem">Currently selected or auto-played item from <paramref name="Results"/>, if any.</param>
/// <param name="NextPage">Optional pagination cursor for loading additional results.</param>
/// <param name="ErrorMessage">User-facing error message when <paramref name="Status"/> is <see cref="SearchStatus.Error"/>.</param>
public sealed record SearchState(
    SearchStatus Status,
    string? ActiveQuery,
    IReadOnlyList<YouTubeSearchItem> Results,
    YouTubeSearchItem? SelectedItem = null,
    string? NextPage = null,
    string? ErrorMessage = null
)
{
    /// <summary>Gets a shared idle <see cref="SearchState"/> instance with no active query or results.</summary>
    public static SearchState Idle { get; } = new(
        Status: SearchStatus.Idle,
        ActiveQuery: null,
        Results: Array.Empty<YouTubeSearchItem>());

    /// <summary>Gets a value indicating whether a search request is currently in progress.</summary>
    public bool IsSearching => Status == SearchStatus.Searching;

    /// <summary>Gets a value indicating whether the latest search resulted in an error.</summary>
    public bool HasError => Status == SearchStatus.Error;

    /// <summary>Gets a value indicating whether at least one search result is retained.</summary>
    public bool HasResults => Results.Count > 0;

    /// <summary>
    /// Creates a <see cref="SearchState"/> representing an in-flight search request.
    /// </summary>
    /// <param name="query">Query being searched.</param>
    /// <returns>A searching state snapshot.</returns>
    public static SearchState Searching(string query) => new(
        Status: SearchStatus.Searching,
        ActiveQuery: query,
        Results: Array.Empty<YouTubeSearchItem>());

    /// <summary>
    /// Creates a <see cref="SearchState"/> retaining search results and the selected item after a successful search.
    /// </summary>
    /// <param name="query">Executed search query.</param>
    /// <param name="results">Returned search result items.</param>
    /// <param name="selectedItem">Item selected for playback, if any.</param>
    /// <param name="nextPage">Optional pagination cursor.</param>
    /// <returns>An idle state snapshot carrying the search results.</returns>
    public static SearchState WithResults(
        string query,
        IReadOnlyList<YouTubeSearchItem> results,
        YouTubeSearchItem? selectedItem = null,
        string? nextPage = null) => new(
        Status: SearchStatus.Idle,
        ActiveQuery: query,
        Results: results,
        SelectedItem: selectedItem,
        NextPage: nextPage);

    /// <summary>
    /// Creates a <see cref="SearchState"/> representing a search failure or empty-results condition.
    /// </summary>
    /// <param name="query">Query that failed.</param>
    /// <param name="errorMessage">User-facing error message.</param>
    /// <returns>An error state snapshot.</returns>
    public static SearchState Failed(string query, string errorMessage) => new(
        Status: SearchStatus.Error,
        ActiveQuery: query,
        Results: Array.Empty<YouTubeSearchItem>(),
        ErrorMessage: errorMessage);
}

/// <summary>
/// Semantic classification of user input entered into the studio omnibox.
/// </summary>
public enum SourceInputKind
{
    /// <summary>Input is null, empty, or whitespace.</summary>
    Empty,

    /// <summary>Built-in procedural FFmpeg <c>demo://</c> preset URI.</summary>
    DemoUri,

    /// <summary>Recognized YouTube video URL (watch, short, shorts, embed, live, etc.).</summary>
    YouTubeUrl,

    /// <summary>Absolute <c>http://</c> or <c>https://</c> URL (direct media stream or non-video URL).</summary>
    DirectHttpUrl,

    /// <summary>Ambiguous 11-character token matching YouTube's video ID character set with non-word casing/digits/symbols.</summary>
    RawYouTubeVideoId,

    /// <summary>Free-text YouTube search query (including plain 11-letter uniform-case English words).</summary>
    SearchQuery,

    /// <summary>Explicitly prefixed search query (<c>ytsearch:</c>, <c>search:</c>, or <c>? </c>).</summary>
    ExplicitSearch
}

/// <summary>
/// Result of classifying raw omnibox text into a concrete media source or search query.
/// </summary>
/// <param name="Kind">Semantic classification of the input.</param>
/// <param name="RawInput">Original trimmed input string.</param>
/// <param name="NormalizedValue">Normalized source URL/ID or stripped search query text.</param>
public sealed record ClassifiedSourceInput(
    SourceInputKind Kind,
    string RawInput,
    string NormalizedValue
)
{
    /// <summary>Gets a value indicating whether this input should be handled as a YouTube search query.</summary>
    public bool IsSearch => Kind is SourceInputKind.SearchQuery or SourceInputKind.ExplicitSearch;
}

/// <summary>
/// Exception thrown when a YouTube search request fails due to invalid input, rate limiting, timeout, or sidecar unavailability.
/// </summary>
public sealed class YouTubeSearchException : Exception
{
    /// <summary>
    /// Initializes a new instance of <see cref="YouTubeSearchException"/>.
    /// </summary>
    /// <param name="message">User-friendly diagnostic message describing the search failure.</param>
    /// <param name="errorCode">Optional machine-readable error code (e.g. <c>INVALID_QUERY</c>, <c>UPSTREAM_TIMEOUT</c>).</param>
    /// <param name="statusCode">Optional HTTP status code returned by the Search API sidecar.</param>
    /// <param name="isUnavailable">Whether the failure indicates that the search service or upstream is temporarily unreachable.</param>
    /// <param name="innerException">Optional underlying exception.</param>
    public YouTubeSearchException(
        string message,
        string? errorCode = null,
        int? statusCode = null,
        bool isUnavailable = false,
        Exception? innerException = null)
        : base(message, innerException)
    {
        ErrorCode = errorCode;
        StatusCode = statusCode;
        IsUnavailable = isUnavailable;
    }

    /// <summary>Gets the optional machine-readable error code returned by the search backend.</summary>
    public string? ErrorCode { get; }

    /// <summary>Gets the optional HTTP status code returned by the Search API sidecar.</summary>
    public int? StatusCode { get; }

    /// <summary>Gets a value indicating whether the search service or upstream provider was unavailable.</summary>
    public bool IsUnavailable { get; }
}
