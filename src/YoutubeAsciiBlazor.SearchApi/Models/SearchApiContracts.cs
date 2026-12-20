namespace YoutubeAsciiBlazor.SearchApi.Models;

/// <summary>
/// Normalized YouTube search result item returned by <c>GET /api/v1/search</c>.
/// </summary>
/// <param name="Id">Canonical YouTube identifier (11-character video ID, channel ID, or playlist ID).</param>
/// <param name="Url">Canonical YouTube watch, channel, or playlist URL.</param>
/// <param name="Title">Display title of the video, channel, or playlist.</param>
/// <param name="ChannelTitle">Owning channel or author display name.</param>
/// <param name="ChannelId">Optional YouTube channel identifier.</param>
/// <param name="ThumbnailUrl">Optional highest-resolution thumbnail image URL.</param>
/// <param name="DurationText">Formatted duration text (e.g. <c>3:33</c>, <c>1:02:15</c>, or <c>LIVE</c>), or <see langword="null"/> for non-video results.</param>
/// <param name="DurationSeconds">Whole-second duration for VOD videos, or <see langword="null"/> for live streams and non-video results.</param>
/// <param name="PublishedTime">Optional relative or formatted publish timestamp string when available from the engine.</param>
/// <param name="ViewCountText">Optional formatted view-count text when available from the engine.</param>
/// <param name="IsLive"><see langword="true"/> when the video item represents a live stream.</param>
/// <param name="Type">Normalized lowercase item type (<c>video</c>, <c>channel</c>, or <c>playlist</c>).</param>
public sealed record SearchResultItem(
    string Id,
    string Url,
    string Title,
    string ChannelTitle,
    string? ChannelId,
    string? ThumbnailUrl,
    string? DurationText,
    int? DurationSeconds,
    string? PublishedTime,
    string? ViewCountText,
    bool IsLive,
    string Type
);

/// <summary>
/// Normalized search response envelope returned by <c>GET /api/v1/search</c>.
/// </summary>
/// <param name="Query">Trimmed search query executed by the sidecar.</param>
/// <param name="Engine">Identifier of the backing search engine (e.g. <c>youtubeexplode</c>).</param>
/// <param name="Type">Normalized search filter type (<c>video</c>, <c>all</c>, <c>channel</c>, or <c>playlist</c>).</param>
/// <param name="Cached"><see langword="true"/> when served from the in-memory response cache.</param>
/// <param name="Items">Ordered list of normalized search result items.</param>
/// <param name="NextPage">Optional opaque pagination cursor token when supported by the backing engine.</param>
public sealed record SearchResponse(
    string Query,
    string Engine,
    string Type,
    bool Cached,
    IReadOnlyList<SearchResultItem> Items,
    string? NextPage = null
);
