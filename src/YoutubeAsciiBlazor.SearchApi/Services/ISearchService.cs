using YoutubeAsciiBlazor.SearchApi.Models;

namespace YoutubeAsciiBlazor.SearchApi.Services;

/// <summary>
/// Executes normalized YouTube search queries for the Aspire search sidecar API.
/// </summary>
public interface ISearchService
{
    /// <summary>
    /// Searches YouTube and returns normalized results suitable for auto-play or result-list rendering.
    /// </summary>
    /// <param name="query">Trimmed non-empty search query.</param>
    /// <param name="limit">Maximum number of items to return (clamped to supported bounds).</param>
    /// <param name="type">Result filter type (<c>video</c>, <c>all</c>, <c>channel</c>, or <c>playlist</c>).</param>
    /// <param name="excludeLive">When <see langword="true"/>, skips live video items before taking up to <paramref name="limit"/>.</param>
    /// <param name="nextPage">Optional opaque pagination cursor token.</param>
    /// <param name="cancellationToken">Token used to cancel the search request.</param>
    /// <returns>A normalized <see cref="SearchResponse"/> payload.</returns>
    Task<SearchResponse> SearchAsync(
        string query,
        int limit = 10,
        string type = "video",
        bool excludeLive = false,
        string? nextPage = null,
        CancellationToken cancellationToken = default);
}
