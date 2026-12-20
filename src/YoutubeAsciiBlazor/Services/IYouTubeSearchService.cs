using YoutubeAsciiBlazor.Models;

namespace YoutubeAsciiBlazor.Services;

/// <summary>
/// Shared constants for communicating with the Aspire-orchestrated <c>searchapi</c> service.
/// </summary>
public static class SearchApiDefaults
{
    /// <summary>Named <see cref="HttpClient"/> key configured for calls to the <c>searchapi</c> service.</summary>
    public const string HttpClientName = "searchapi";
}

/// <summary>
/// Searches YouTube for videos and related entities via either the Aspire <c>searchapi</c> sidecar
/// or an in-process standalone fallback.
/// </summary>
public interface IYouTubeSearchService
{
    /// <summary>
    /// Gets a value indicating whether YouTube search is configured and enabled for this host.
    /// </summary>
    bool IsConfigured { get; }

    /// <summary>
    /// Probes whether the underlying YouTube search backend is healthy and reachable.
    /// </summary>
    /// <param name="cancellationToken">Token used to cancel the health probe.</param>
    /// <returns><see langword="true"/> if search is ready; otherwise <see langword="false"/>.</returns>
    Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Executes a YouTube search query and returns normalized structured search results.
    /// </summary>
    /// <param name="query">User-entered search keywords.</param>
    /// <param name="options">Optional filtering, limit, and pagination options.</param>
    /// <param name="cancellationToken">Token used to cancel the search request.</param>
    /// <returns>A normalized <see cref="YouTubeSearchResult"/> containing matching items.</returns>
    Task<YouTubeSearchResult> SearchAsync(
        string query,
        YouTubeSearchOptions? options = null,
        CancellationToken cancellationToken = default);
}
