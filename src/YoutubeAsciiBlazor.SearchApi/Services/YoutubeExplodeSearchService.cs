using System.Runtime.CompilerServices;
using Microsoft.Extensions.Caching.Memory;
using YoutubeAsciiBlazor.SearchApi.Models;
using YoutubeExplode;
using YoutubeExplode.Common;
using YoutubeExplode.Search;

namespace YoutubeAsciiBlazor.SearchApi.Services;

/// <summary>
/// YouTube search service backed by <c>YoutubeExplode</c> with in-memory TTL caching,
/// bounded upstream concurrency, and request timeout enforcement.
/// </summary>
public sealed class YoutubeExplodeSearchService : ISearchService, IDisposable
{
    /// <summary>Canonical search engine identifier emitted in <see cref="SearchResponse.Engine"/>.</summary>
    public const string EngineName = "youtubeexplode";

    /// <summary>Default maximum item count when callers omit <c>limit</c>.</summary>
    public const int DefaultLimit = 10;

    /// <summary>Minimum allowed search result limit.</summary>
    public const int MinLimit = 1;

    /// <summary>Maximum allowed search result limit.</summary>
    public const int MaxLimit = 25;

    /// <summary>Maximum allowed trimmed query length in characters.</summary>
    public const int MaxQueryLength = 200;

    /// <summary>Default cache lifetime for normalized search responses.</summary>
    public static readonly TimeSpan DefaultCacheTtl = TimeSpan.FromSeconds(60);

    /// <summary>Default timeout for upstream YouTube search calls.</summary>
    public static readonly TimeSpan DefaultUpstreamTimeout = TimeSpan.FromSeconds(10);

    private readonly IMemoryCache _cache;
    private readonly ILogger<YoutubeExplodeSearchService>? _logger;
    private readonly YoutubeClient? _youtubeClient;
    private readonly Func<string, string, CancellationToken, IAsyncEnumerable<ISearchResult>> _searchFetcher;
    private readonly TimeSpan _cacheTtl;
    private readonly TimeSpan _upstreamTimeout;
    private readonly SemaphoreSlim _concurrencyLimiter = new(6, 6);

    /// <summary>
    /// Initializes a new <see cref="YoutubeExplodeSearchService"/> backed by a live <see cref="YoutubeClient"/>.
    /// </summary>
    /// <param name="cache">In-memory cache for short-lived normalized search responses.</param>
    /// <param name="logger">Optional logger for diagnostic messages.</param>
    public YoutubeExplodeSearchService(
        IMemoryCache cache,
        ILogger<YoutubeExplodeSearchService>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(cache);

        _cache = cache;
        _logger = logger;
        _youtubeClient = new YoutubeClient();
        _searchFetcher = FetchFromYoutubeExplodeAsync;
        _cacheTtl = DefaultCacheTtl;
        _upstreamTimeout = DefaultUpstreamTimeout;
    }

    internal YoutubeExplodeSearchService(
        IMemoryCache cache,
        Func<string, string, CancellationToken, IAsyncEnumerable<ISearchResult>> searchFetcher,
        TimeSpan? upstreamTimeout = null,
        TimeSpan? cacheTtl = null,
        ILogger<YoutubeExplodeSearchService>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(searchFetcher);

        _cache = cache;
        _searchFetcher = searchFetcher;
        _upstreamTimeout = upstreamTimeout ?? DefaultUpstreamTimeout;
        _cacheTtl = cacheTtl ?? DefaultCacheTtl;
        _logger = logger;
    }

    /// <summary>
    /// Clamps a caller-supplied <c>limit</c> parameter to [<see cref="MinLimit"/>, <see cref="MaxLimit"/>].
    /// </summary>
    /// <param name="limit">Optional requested item limit.</param>
    /// <returns>A valid item limit in the supported range.</returns>
    public static int NormalizeLimit(int? limit) =>
        Math.Clamp(limit ?? DefaultLimit, MinLimit, MaxLimit);

    /// <summary>
    /// Normalizes a caller-supplied <c>type</c> filter to its canonical lowercase value,
    /// or returns <see langword="null"/> when unsupported.
    /// </summary>
    /// <param name="type">Optional requested filter type.</param>
    /// <returns><c>video</c>, <c>all</c>, <c>channel</c>, <c>playlist</c>, or <see langword="null"/> if invalid.</returns>
    public static string? NormalizeType(string? type)
    {
        if (string.IsNullOrWhiteSpace(type))
        {
            return "video";
        }

        return type.Trim().ToLowerInvariant() switch
        {
            "video" => "video",
            "all" => "all",
            "channel" => "channel",
            "playlist" => "playlist",
            _ => null
        };
    }

    /// <summary>
    /// Formats a video duration as <c>m:ss</c> or <c>h:mm:ss</c> without wrapping total hours at 24h.
    /// </summary>
    /// <param name="duration">Video duration to format.</param>
    /// <returns>Human-readable duration string.</returns>
    public static string FormatDuration(TimeSpan duration)
    {
        long totalSeconds = duration > TimeSpan.Zero
            ? (long)Math.Floor(duration.TotalSeconds)
            : 0;

        long hours = totalSeconds / 3600;
        long minutes = (totalSeconds % 3600) / 60;
        long seconds = totalSeconds % 60;

        return hours > 0
            ? $"{hours}:{minutes:D2}:{seconds:D2}"
            : $"{minutes}:{seconds:D2}";
    }

    /// <summary>
    /// Maps a <see cref="VideoSearchResult"/> into a normalized <see cref="SearchResultItem"/>.
    /// </summary>
    /// <param name="video">Video search result returned by <c>YoutubeExplode</c>.</param>
    /// <returns>A normalized video <see cref="SearchResultItem"/>.</returns>
    public static SearchResultItem MapVideo(VideoSearchResult video)
    {
        ArgumentNullException.ThrowIfNull(video);

        string id = video.Id.Value;
        string url = !string.IsNullOrWhiteSpace(video.Url)
            ? video.Url
            : $"https://www.youtube.com/watch?v={id}";
        bool isLive = video.Duration is null;
        int? durationSeconds = video.Duration is { } duration
            ? (int)Math.Max(0, Math.Floor(duration.TotalSeconds))
            : null;
        string durationText = video.Duration is { } formattedDuration
            ? FormatDuration(formattedDuration)
            : "LIVE";
        string thumbnailUrl = GetHighestResolutionThumbnailUrl(video.Thumbnails)
            ?? $"https://i.ytimg.com/vi/{id}/hqdefault.jpg";

        return new SearchResultItem(
            Id: id,
            Url: url,
            Title: video.Title,
            ChannelTitle: video.Author.ChannelTitle,
            ChannelId: video.Author.ChannelId.Value,
            ThumbnailUrl: thumbnailUrl,
            DurationText: durationText,
            DurationSeconds: durationSeconds,
            PublishedTime: null,
            ViewCountText: null,
            IsLive: isLive,
            Type: "video");
    }

    /// <summary>
    /// Maps a <see cref="ChannelSearchResult"/> into a normalized <see cref="SearchResultItem"/>.
    /// </summary>
    /// <param name="channel">Channel search result returned by <c>YoutubeExplode</c>.</param>
    /// <returns>A normalized channel <see cref="SearchResultItem"/>.</returns>
    public static SearchResultItem MapChannel(ChannelSearchResult channel)
    {
        ArgumentNullException.ThrowIfNull(channel);

        string id = channel.Id.Value;
        return new SearchResultItem(
            Id: id,
            Url: channel.Url,
            Title: channel.Title,
            ChannelTitle: channel.Title,
            ChannelId: id,
            ThumbnailUrl: GetHighestResolutionThumbnailUrl(channel.Thumbnails),
            DurationText: null,
            DurationSeconds: null,
            PublishedTime: null,
            ViewCountText: null,
            IsLive: false,
            Type: "channel");
    }

    /// <summary>
    /// Maps a <see cref="PlaylistSearchResult"/> into a normalized <see cref="SearchResultItem"/>.
    /// </summary>
    /// <param name="playlist">Playlist search result returned by <c>YoutubeExplode</c>.</param>
    /// <returns>A normalized playlist <see cref="SearchResultItem"/>.</returns>
    public static SearchResultItem MapPlaylist(PlaylistSearchResult playlist)
    {
        ArgumentNullException.ThrowIfNull(playlist);

        return new SearchResultItem(
            Id: playlist.Id.Value,
            Url: playlist.Url,
            Title: playlist.Title,
            ChannelTitle: playlist.Author?.ChannelTitle ?? string.Empty,
            ChannelId: playlist.Author?.ChannelId.Value,
            ThumbnailUrl: GetHighestResolutionThumbnailUrl(playlist.Thumbnails),
            DurationText: null,
            DurationSeconds: null,
            PublishedTime: null,
            ViewCountText: null,
            IsLive: false,
            Type: "playlist");
    }

    /// <summary>
    /// Maps a polymorphic <see cref="ISearchResult"/> into a normalized <see cref="SearchResultItem"/>.
    /// </summary>
    /// <param name="result">Search result returned by <c>YoutubeExplode</c>.</param>
    /// <returns>A normalized <see cref="SearchResultItem"/>, or <see langword="null"/> for unrecognized types.</returns>
    public static SearchResultItem? MapResult(ISearchResult result) => result switch
    {
        VideoSearchResult video => MapVideo(video),
        ChannelSearchResult channel => MapChannel(channel),
        PlaylistSearchResult playlist => MapPlaylist(playlist),
        _ => null
    };

    /// <inheritdoc />
    public async Task<SearchResponse> SearchAsync(
        string query,
        int limit = DefaultLimit,
        string type = "video",
        bool excludeLive = false,
        string? nextPage = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);

        string trimmedQuery = query.Trim();
        int normalizedLimit = NormalizeLimit(limit);
        string normalizedType = NormalizeType(type)
            ?? throw new ArgumentException($"Unsupported search type '{type}'.", nameof(type));

        string cacheKey = BuildCacheKey(trimmedQuery, normalizedType, normalizedLimit, excludeLive);
        if (_cache.TryGetValue(cacheKey, out SearchResponse? cachedResponse) && cachedResponse is not null)
        {
            return cachedResponse with { Query = trimmedQuery, Cached = true };
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_upstreamTimeout);

        bool lockAcquired = false;
        try
        {
            await _concurrencyLimiter.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
            lockAcquired = true;

            if (_cache.TryGetValue(cacheKey, out cachedResponse) && cachedResponse is not null)
            {
                return cachedResponse with { Query = trimmedQuery, Cached = true };
            }

            int scanCap = Math.Max(normalizedLimit * 3, 30);
            int scanned = 0;
            var items = new List<SearchResultItem>(normalizedLimit);

            await foreach (ISearchResult raw in _searchFetcher(trimmedQuery, normalizedType, timeoutCts.Token)
                               .WithCancellation(timeoutCts.Token)
                               .ConfigureAwait(false))
            {
                scanned++;

                SearchResultItem? mapped = MapResult(raw);
                if (mapped is not null && (!excludeLive || !mapped.IsLive))
                {
                    items.Add(mapped);
                }

                if (items.Count >= normalizedLimit || scanned >= scanCap)
                {
                    break;
                }
            }

            var response = new SearchResponse(
                Query: trimmedQuery,
                Engine: EngineName,
                Type: normalizedType,
                Cached: false,
                Items: items,
                NextPage: null);

            _cache.Set(cacheKey, response, new MemoryCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = _cacheTtl
            });

            _logger?.LogDebug(
                "YouTube search completed for '{Query}' (type={Type}, limit={Limit}, excludeLive={ExcludeLive}): {Count} item(s).",
                trimmedQuery,
                normalizedType,
                normalizedLimit,
                excludeLive,
                items.Count);

            return response;
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested && timeoutCts.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"YouTube search timed out after {(int)_upstreamTimeout.TotalMilliseconds}ms.",
                ex);
        }
        finally
        {
            if (lockAcquired)
            {
                _concurrencyLimiter.Release();
            }
        }
    }

    /// <summary>
    /// Releases the internal upstream concurrency semaphore.
    /// </summary>
    public void Dispose()
    {
        _concurrencyLimiter.Dispose();
    }

    internal static string BuildCacheKey(string normalizedQuery, string normalizedType, int normalizedLimit, bool excludeLive) =>
        $"yt-search:{normalizedQuery.ToLowerInvariant()}|{normalizedType}|{normalizedLimit}|{excludeLive}";

    private static string? GetHighestResolutionThumbnailUrl(IReadOnlyList<Thumbnail>? thumbnails)
    {
        if (thumbnails is null || thumbnails.Count == 0)
        {
            return null;
        }

        return thumbnails
            .Where(t => !string.IsNullOrWhiteSpace(t.Url))
            .OrderByDescending(t => t.Resolution.Area)
            .FirstOrDefault()
            ?.Url;
    }

    private async IAsyncEnumerable<ISearchResult> FetchFromYoutubeExplodeAsync(
        string query,
        string normalizedType,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        YoutubeClient client = _youtubeClient
            ?? throw new InvalidOperationException("YoutubeClient is not initialized.");

        switch (normalizedType)
        {
            case "video":
                await foreach (VideoSearchResult video in client.Search.GetVideosAsync(query, cancellationToken).ConfigureAwait(false))
                {
                    yield return video;
                }
                break;

            case "channel":
                await foreach (ChannelSearchResult channel in client.Search.GetChannelsAsync(query, cancellationToken).ConfigureAwait(false))
                {
                    yield return channel;
                }
                break;

            case "playlist":
                await foreach (PlaylistSearchResult playlist in client.Search.GetPlaylistsAsync(query, cancellationToken).ConfigureAwait(false))
                {
                    yield return playlist;
                }
                break;

            default:
                await foreach (ISearchResult result in client.Search.GetResultsAsync(query, cancellationToken).ConfigureAwait(false))
                {
                    yield return result;
                }
                break;
        }
    }
}
