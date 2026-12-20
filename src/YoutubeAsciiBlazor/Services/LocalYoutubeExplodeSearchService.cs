using System.Globalization;
using System.Net;
using Microsoft.Extensions.Logging;
using YoutubeAsciiBlazor.Models;
using YoutubeExplode;
using YoutubeExplode.Common;
using YoutubeExplode.Search;

namespace YoutubeAsciiBlazor.Services;

/// <summary>
/// Standalone in-process YouTube search implementation backed by <c>YoutubeExplode</c>
/// when the Aspire <c>searchapi</c> sidecar is not configured.
/// </summary>
public sealed class LocalYoutubeExplodeSearchService : IYouTubeSearchService
{
    private static readonly TimeSpan UpstreamTimeout = TimeSpan.FromSeconds(10);

    private readonly YoutubeClient _youtubeClient;
    private readonly ILogger<LocalYoutubeExplodeSearchService>? _logger;

    /// <summary>
    /// Initializes a new instance of <see cref="LocalYoutubeExplodeSearchService"/>.
    /// </summary>
    /// <param name="logger">Optional logger for local search diagnostics.</param>
    public LocalYoutubeExplodeSearchService(ILogger<LocalYoutubeExplodeSearchService>? logger = null)
    {
        _logger = logger;
        _youtubeClient = new YoutubeClient();
    }

    /// <inheritdoc />
    public bool IsConfigured => true;

    /// <inheritdoc />
    public Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(true);
    }

    /// <inheritdoc />
    public async Task<YouTubeSearchResult> SearchAsync(
        string query,
        YouTubeSearchOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            throw new YouTubeSearchException(
                "Please enter keywords to search YouTube.",
                errorCode: "INVALID_QUERY",
                statusCode: (int)HttpStatusCode.BadRequest);
        }

        string trimmedQuery = query.Trim();
        if (trimmedQuery.Length > 200)
        {
            throw new YouTubeSearchException(
                "Search query must be 200 characters or fewer.",
                errorCode: "INVALID_QUERY",
                statusCode: (int)HttpStatusCode.BadRequest);
        }

        YouTubeSearchOptions normalized = (options ?? new YouTubeSearchOptions()).Normalized();
        int scanCap = Math.Max(normalized.Limit * 3, 30);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(UpstreamTimeout);

        try
        {
            var items = new List<YouTubeSearchItem>(normalized.Limit);
            int scanned = 0;

            switch (normalized.Type)
            {
                case "channel":
                    await foreach (ChannelSearchResult channel in _youtubeClient.Search
                        .GetChannelsAsync(trimmedQuery, timeoutCts.Token)
                        .ConfigureAwait(false))
                    {
                        items.Add(MapChannel(channel));
                        if (items.Count >= normalized.Limit)
                        {
                            break;
                        }
                    }

                    break;

                case "playlist":
                    await foreach (PlaylistSearchResult playlist in _youtubeClient.Search
                        .GetPlaylistsAsync(trimmedQuery, timeoutCts.Token)
                        .ConfigureAwait(false))
                    {
                        items.Add(MapPlaylist(playlist));
                        if (items.Count >= normalized.Limit)
                        {
                            break;
                        }
                    }

                    break;

                case "all":
                    await foreach (ISearchResult result in _youtubeClient.Search
                        .GetResultsAsync(trimmedQuery, timeoutCts.Token)
                        .ConfigureAwait(false))
                    {
                        scanned++;
                        YouTubeSearchItem? mapped = result switch
                        {
                            VideoSearchResult video when !normalized.ExcludeLive || video.Duration is not null => MapVideo(video),
                            ChannelSearchResult channel => MapChannel(channel),
                            PlaylistSearchResult playlist => MapPlaylist(playlist),
                            _ => null
                        };

                        if (mapped is not null)
                        {
                            items.Add(mapped);
                        }

                        if (items.Count >= normalized.Limit || scanned >= scanCap)
                        {
                            break;
                        }
                    }

                    break;

                default:
                    await foreach (VideoSearchResult video in _youtubeClient.Search
                        .GetVideosAsync(trimmedQuery, timeoutCts.Token)
                        .ConfigureAwait(false))
                    {
                        scanned++;
                        if (normalized.ExcludeLive && video.Duration is null)
                        {
                            if (scanned >= scanCap)
                            {
                                break;
                            }

                            continue;
                        }

                        items.Add(MapVideo(video));
                        if (items.Count >= normalized.Limit || scanned >= scanCap)
                        {
                            break;
                        }
                    }

                    break;
            }

            return new YouTubeSearchResult(
                Query: trimmedQuery,
                Items: items,
                NextPage: null,
                Engine: "youtubeexplode",
                Type: normalized.Type,
                Cached: false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex)
        {
            _logger?.LogWarning(ex, "Local YoutubeExplode search timed out for query '{Query}'.", trimmedQuery);
            throw new YouTubeSearchException(
                "YouTube search timed out. Please try again or paste a YouTube URL directly.",
                errorCode: "UPSTREAM_TIMEOUT",
                statusCode: (int)HttpStatusCode.GatewayTimeout,
                isUnavailable: true,
                innerException: ex);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Local YoutubeExplode search failed for query '{Query}'.", trimmedQuery);
            throw new YouTubeSearchException(
                $"YouTube search failed: {ex.Message}",
                errorCode: "UPSTREAM_ERROR",
                statusCode: (int)HttpStatusCode.BadGateway,
                isUnavailable: true,
                innerException: ex);
        }
    }

    internal static YouTubeSearchItem MapVideo(VideoSearchResult video)
    {
        string videoId = video.Id.Value;
        bool isLive = video.Duration is null;
        int? durationSeconds = video.Duration is { } dur && dur > TimeSpan.Zero
            ? (int)Math.Round(dur.TotalSeconds)
            : null;
        string durationText = isLive
            ? "LIVE"
            : FormatDuration(video.Duration!.Value);

        string thumbnailUrl = SelectBestThumbnailUrl(video.Thumbnails)
            ?? $"https://i.ytimg.com/vi/{videoId}/hqdefault.jpg";

        string url = string.IsNullOrWhiteSpace(video.Url)
            ? $"https://www.youtube.com/watch?v={videoId}"
            : video.Url;

        return new YouTubeSearchItem(
            Id: videoId,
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

    internal static YouTubeSearchItem MapChannel(ChannelSearchResult channel)
    {
        return new YouTubeSearchItem(
            Id: channel.Id.Value,
            Url: channel.Url,
            Title: channel.Title,
            ChannelTitle: channel.Title,
            ChannelId: channel.Id.Value,
            ThumbnailUrl: SelectBestThumbnailUrl(channel.Thumbnails),
            DurationText: null,
            DurationSeconds: null,
            PublishedTime: null,
            ViewCountText: null,
            IsLive: false,
            Type: "channel");
    }

    internal static YouTubeSearchItem MapPlaylist(PlaylistSearchResult playlist)
    {
        return new YouTubeSearchItem(
            Id: playlist.Id.Value,
            Url: playlist.Url,
            Title: playlist.Title,
            ChannelTitle: playlist.Author?.ChannelTitle ?? string.Empty,
            ChannelId: playlist.Author?.ChannelId.Value,
            ThumbnailUrl: SelectBestThumbnailUrl(playlist.Thumbnails),
            DurationText: null,
            DurationSeconds: null,
            PublishedTime: null,
            ViewCountText: null,
            IsLive: false,
            Type: "playlist");
    }

    internal static string FormatDuration(TimeSpan duration)
    {
        if (duration < TimeSpan.Zero)
        {
            duration = TimeSpan.Zero;
        }

        int totalHours = (int)duration.TotalHours;
        return totalHours > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{totalHours}:{duration.Minutes:D2}:{duration.Seconds:D2}")
            : string.Create(CultureInfo.InvariantCulture, $"{duration.Minutes}:{duration.Seconds:D2}");
    }

    private static string? SelectBestThumbnailUrl(IReadOnlyList<Thumbnail>? thumbnails)
    {
        if (thumbnails is null || thumbnails.Count == 0)
        {
            return null;
        }

        return thumbnails
            .Where(t => !string.IsNullOrWhiteSpace(t.Url))
            .OrderByDescending(t => t.Resolution.Area)
            .Select(t => t.Url)
            .FirstOrDefault();
    }
}
