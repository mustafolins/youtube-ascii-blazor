using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Xunit;
using YoutubeAsciiBlazor.SearchApi.Controllers;
using YoutubeAsciiBlazor.SearchApi.Models;
using YoutubeAsciiBlazor.SearchApi.Services;
using YoutubeExplode.Channels;
using YoutubeExplode.Common;
using YoutubeExplode.Playlists;
using YoutubeExplode.Search;
using YoutubeExplode.Videos;

namespace YoutubeAsciiBlazor.Tests;

public class SearchApiTests
{
    private static readonly Author SampleAuthor =
        new(ChannelId.Parse("UCuAXFkgsw1L7xaCfnd5JJOw"), "Rick Astley");

    [Theory]
    [InlineData(-5, "0:00")]
    [InlineData(0, "0:00")]
    [InlineData(5, "0:05")]
    [InlineData(65, "1:05")]
    [InlineData(213, "3:33")]
    [InlineData(3600, "1:00:00")]
    [InlineData(3725, "1:02:05")]
    [InlineData(90061, "25:01:01")]
    public void FormatDuration_FormatsSecondsMinutesAndMultiDayHours(int totalSeconds, string expected)
    {
        string actual = YoutubeExplodeSearchService.FormatDuration(TimeSpan.FromSeconds(totalSeconds));

        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(null, 10)]
    [InlineData(-10, 1)]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(15, 15)]
    [InlineData(25, 25)]
    [InlineData(100, 25)]
    public void NormalizeLimit_ClampsToSupportedRange(int? input, int expected)
    {
        Assert.Equal(expected, YoutubeExplodeSearchService.NormalizeLimit(input));
    }

    [Theory]
    [InlineData(null, "video")]
    [InlineData("", "video")]
    [InlineData("   ", "video")]
    [InlineData("video", "video")]
    [InlineData("VIDEO", "video")]
    [InlineData("  All ", "all")]
    [InlineData("Channel", "channel")]
    [InlineData("PLAYLIST", "playlist")]
    [InlineData("short", null)]
    [InlineData("invalid", null)]
    public void NormalizeType_ValidatesAndNormalizesKnownValues(string? input, string? expected)
    {
        Assert.Equal(expected, YoutubeExplodeSearchService.NormalizeType(input));
    }

    [Fact]
    public void MapVideo_VodWithMultipleThumbnails_SelectsHighestResolutionAndFormatsDuration()
    {
        var video = new VideoSearchResult(
            VideoId.Parse("dQw4w9WgXcQ"),
            "Rick Astley - Never Gonna Give You Up",
            SampleAuthor,
            TimeSpan.FromSeconds(213),
            [
                new Thumbnail("https://i.ytimg.com/vi/dQw4w9WgXcQ/default.jpg", new Resolution(120, 90)),
                new Thumbnail("https://i.ytimg.com/vi/dQw4w9WgXcQ/maxresdefault.jpg", new Resolution(1280, 720)),
                new Thumbnail("https://i.ytimg.com/vi/dQw4w9WgXcQ/hqdefault.jpg", new Resolution(480, 360))
            ]);

        SearchResultItem item = YoutubeExplodeSearchService.MapVideo(video);

        Assert.Equal("dQw4w9WgXcQ", item.Id);
        Assert.Equal("https://www.youtube.com/watch?v=dQw4w9WgXcQ", item.Url);
        Assert.Equal("Rick Astley - Never Gonna Give You Up", item.Title);
        Assert.Equal("Rick Astley", item.ChannelTitle);
        Assert.Equal("UCuAXFkgsw1L7xaCfnd5JJOw", item.ChannelId);
        Assert.Equal("https://i.ytimg.com/vi/dQw4w9WgXcQ/maxresdefault.jpg", item.ThumbnailUrl);
        Assert.Equal("3:33", item.DurationText);
        Assert.Equal(213, item.DurationSeconds);
        Assert.Null(item.PublishedTime);
        Assert.Null(item.ViewCountText);
        Assert.False(item.IsLive);
        Assert.Equal("video", item.Type);
    }

    [Fact]
    public void MapVideo_LiveStreamWithoutThumbnails_MarksLiveAndUsesFallbackThumbnail()
    {
        var liveVideo = new VideoSearchResult(
            VideoId.Parse("aqz-KE-bpKQ"),
            "24/7 Lofi Beats Live",
            SampleAuthor,
            duration: null,
            thumbnails: []);

        SearchResultItem item = YoutubeExplodeSearchService.MapVideo(liveVideo);

        Assert.Equal("aqz-KE-bpKQ", item.Id);
        Assert.True(item.IsLive);
        Assert.Equal("LIVE", item.DurationText);
        Assert.Null(item.DurationSeconds);
        Assert.Equal("https://i.ytimg.com/vi/aqz-KE-bpKQ/hqdefault.jpg", item.ThumbnailUrl);
        Assert.Equal("video", item.Type);
    }

    [Fact]
    public void MapChannelAndPlaylist_MapsFieldsAndHandlesNullPlaylistAuthor()
    {
        var channel = new ChannelSearchResult(
            ChannelId.Parse("UCuAXFkgsw1L7xaCfnd5JJOw"),
            "Rick Astley",
            [new Thumbnail("https://yt3.ggpht.com/avatar.jpg", new Resolution(240, 240))]);

        var playlist = new PlaylistSearchResult(
            PlaylistId.Parse("PLMC9KNkIncKtPzgY-5rmhvj7fax8fdxoj"),
            "Synthwave Classics",
            SampleAuthor,
            [new Thumbnail("https://i.ytimg.com/vi/dQw4w9WgXcQ/hqdefault.jpg", new Resolution(480, 360))]);

        var authorlessPlaylist = new PlaylistSearchResult(
            PlaylistId.Parse("PLMC9KNkIncKtPzgY-5rmhvj7fax8fdxoj"),
            "Auto Mix",
            null!,
            []);

        SearchResultItem mappedChannel = YoutubeExplodeSearchService.MapChannel(channel);
        SearchResultItem mappedPlaylist = YoutubeExplodeSearchService.MapPlaylist(playlist);
        SearchResultItem mappedAuthorless = YoutubeExplodeSearchService.MapPlaylist(authorlessPlaylist);

        Assert.Equal("channel", mappedChannel.Type);
        Assert.Equal("UCuAXFkgsw1L7xaCfnd5JJOw", mappedChannel.Id);
        Assert.Equal("UCuAXFkgsw1L7xaCfnd5JJOw", mappedChannel.ChannelId);
        Assert.Equal("Rick Astley", mappedChannel.ChannelTitle);
        Assert.Equal("https://yt3.ggpht.com/avatar.jpg", mappedChannel.ThumbnailUrl);
        Assert.Null(mappedChannel.DurationText);
        Assert.Null(mappedChannel.DurationSeconds);
        Assert.False(mappedChannel.IsLive);

        Assert.Equal("playlist", mappedPlaylist.Type);
        Assert.Equal("PLMC9KNkIncKtPzgY-5rmhvj7fax8fdxoj", mappedPlaylist.Id);
        Assert.Equal("Synthwave Classics", mappedPlaylist.Title);
        Assert.Equal("Rick Astley", mappedPlaylist.ChannelTitle);
        Assert.Equal("UCuAXFkgsw1L7xaCfnd5JJOw", mappedPlaylist.ChannelId);
        Assert.False(mappedPlaylist.IsLive);

        Assert.Equal("playlist", mappedAuthorless.Type);
        Assert.Equal(string.Empty, mappedAuthorless.ChannelTitle);
        Assert.Null(mappedAuthorless.ChannelId);
        Assert.Null(mappedAuthorless.ThumbnailUrl);
    }

    [Fact]
    public async Task SearchAsync_CachesResponsesWithCaseInsensitiveKeyAndSetsCachedFlag()
    {
        int fetchCount = 0;
        using var cache = new MemoryCache(new MemoryCacheOptions());
        using var service = new YoutubeExplodeSearchService(
            cache,
            (_, _, ct) =>
            {
                fetchCount++;
                return ToAsyncEnumerable(
                    [
                        new VideoSearchResult(
                            VideoId.Parse("dQw4w9WgXcQ"),
                            "Synthwave Mix",
                            SampleAuthor,
                            TimeSpan.FromSeconds(180),
                            [])
                    ],
                    ct);
            });

        SearchResponse first = await service.SearchAsync("  synthwave mix  ", limit: 5, type: "video");
        SearchResponse second = await service.SearchAsync("Synthwave Mix", limit: 5, type: "video");

        Assert.Equal(1, fetchCount);
        Assert.False(first.Cached);
        Assert.Equal("synthwave mix", first.Query);
        Assert.Equal(YoutubeExplodeSearchService.EngineName, first.Engine);
        Assert.Equal("video", first.Type);
        Assert.Null(first.NextPage);
        Assert.Single(first.Items);

        Assert.True(second.Cached);
        Assert.Equal("Synthwave Mix", second.Query);
        Assert.Single(second.Items);
        Assert.Equal("dQw4w9WgXcQ", second.Items[0].Id);
    }

    [Fact]
    public async Task SearchAsync_ExcludeLive_SkipsLiveVideosBeforeTakingLimitAndRespectsScanCap()
    {
        int yielded = 0;
        using var cache = new MemoryCache(new MemoryCacheOptions());
        using var service = new YoutubeExplodeSearchService(
            cache,
            (_, _, ct) => YieldResultsAsync(ct));

        async IAsyncEnumerable<ISearchResult> YieldResultsAsync([EnumeratorCancellation] CancellationToken ct)
        {
            ISearchResult[] raw =
            [
                new VideoSearchResult(VideoId.Parse("11111111111"), "Live 1", SampleAuthor, null, []),
                new VideoSearchResult(VideoId.Parse("22222222222"), "VOD 1", SampleAuthor, TimeSpan.FromSeconds(120), []),
                new VideoSearchResult(VideoId.Parse("33333333333"), "Live 2", SampleAuthor, null, []),
                new VideoSearchResult(VideoId.Parse("44444444444"), "VOD 2", SampleAuthor, TimeSpan.FromSeconds(240), []),
                new VideoSearchResult(VideoId.Parse("55555555555"), "VOD 3", SampleAuthor, TimeSpan.FromSeconds(360), [])
            ];

            foreach (ISearchResult entry in raw)
            {
                ct.ThrowIfCancellationRequested();
                yielded++;
                yield return entry;
                await Task.Yield();
            }
        }

        SearchResponse response = await service.SearchAsync("lofi", limit: 2, type: "video", excludeLive: true);

        Assert.Equal(2, response.Items.Count);
        Assert.All(response.Items, item => Assert.False(item.IsLive));
        Assert.Equal(new[] { "22222222222", "44444444444" }, response.Items.Select(i => i.Id).ToArray());
        Assert.Equal(4, yielded);
    }

    [Fact]
    public async Task SearchAsync_AllLiveWithExcludeLive_StopsAtScanCap()
    {
        int yielded = 0;
        using var cache = new MemoryCache(new MemoryCacheOptions());
        using var service = new YoutubeExplodeSearchService(
            cache,
            (_, _, ct) => YieldInfiniteLiveAsync(ct));

        async IAsyncEnumerable<ISearchResult> YieldInfiniteLiveAsync([EnumeratorCancellation] CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                yielded++;
                yield return new VideoSearchResult(VideoId.Parse("11111111111"), $"Live {yielded}", SampleAuthor, null, []);
                await Task.Yield();
            }
        }

        SearchResponse response = await service.SearchAsync("live radio", limit: 5, type: "video", excludeLive: true);

        Assert.Empty(response.Items);
        Assert.Equal(30, yielded);
    }

    [Fact]
    public async Task SearchAsync_TypeAll_MapsVideosChannelsAndPlaylists()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        using var service = new YoutubeExplodeSearchService(
            cache,
            (_, _, ct) => ToAsyncEnumerable(
                [
                    new VideoSearchResult(VideoId.Parse("dQw4w9WgXcQ"), "Video 1", SampleAuthor, TimeSpan.FromSeconds(90), []),
                    new ChannelSearchResult(ChannelId.Parse("UCuAXFkgsw1L7xaCfnd5JJOw"), "Channel 1", []),
                    new PlaylistSearchResult(PlaylistId.Parse("PLMC9KNkIncKtPzgY-5rmhvj7fax8fdxoj"), "Playlist 1", SampleAuthor, [])
                ],
                ct));

        SearchResponse response = await service.SearchAsync("music", limit: 10, type: "all");

        Assert.Equal("all", response.Type);
        Assert.Equal(new[] { "video", "channel", "playlist" }, response.Items.Select(i => i.Type).ToArray());
    }

    [Fact]
    public async Task SearchAsync_UpstreamTimeout_ThrowsTimeoutException()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        using var service = new YoutubeExplodeSearchService(
            cache,
            (_, _, ct) => SlowFetchAsync(ct),
            upstreamTimeout: TimeSpan.FromMilliseconds(40));

        static async IAsyncEnumerable<ISearchResult> SlowFetchAsync([EnumeratorCancellation] CancellationToken ct)
        {
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
            yield break;
        }

        await Assert.ThrowsAsync<TimeoutException>(() => service.SearchAsync("slow query"));
    }

    [Fact]
    public async Task SearchAsync_CallerCancellation_ThrowsOperationCanceledException()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        using var service = new YoutubeExplodeSearchService(
            cache,
            (_, _, ct) => SlowFetchAsync(ct),
            upstreamTimeout: TimeSpan.FromSeconds(10));

        static async IAsyncEnumerable<ISearchResult> SlowFetchAsync([EnumeratorCancellation] CancellationToken ct)
        {
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
            yield break;
        }

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(30));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.SearchAsync("cancel me", cancellationToken: cts.Token));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task SearchController_MissingOrBlankQuery_Returns400ProblemDetailsWithInvalidQueryCode(string? query)
    {
        SearchController controller = CreateController();

        IActionResult result = await controller.SearchAsync(query);

        ProblemDetails problem = AssertProblemResult(result, StatusCodes.Status400BadRequest, "INVALID_QUERY");
        Assert.Equal("/api/v1/search", problem.Instance);
    }

    [Fact]
    public async Task SearchController_QueryExceedingMaxLength_Returns400InvalidQuery()
    {
        SearchController controller = CreateController();
        string tooLong = new('a', YoutubeExplodeSearchService.MaxQueryLength + 1);

        IActionResult result = await controller.SearchAsync(tooLong);

        AssertProblemResult(result, StatusCodes.Status400BadRequest, "INVALID_QUERY");
    }

    [Fact]
    public async Task SearchController_InvalidType_Returns400InvalidType()
    {
        SearchController controller = CreateController();

        IActionResult result = await controller.SearchAsync("synthwave", type: "shorts");

        AssertProblemResult(result, StatusCodes.Status400BadRequest, "INVALID_TYPE");
    }

    [Theory]
    [InlineData(null, 10)]
    [InlineData(0, 1)]
    [InlineData(-3, 1)]
    [InlineData(99, 25)]
    public async Task SearchController_ValidRequest_NormalizesArgumentsAndReturns200Ok(int? requestedLimit, int expectedLimit)
    {
        var stub = new StubSearchService((q, lim, t, excl, next, _) => Task.FromResult(
            new SearchResponse(q, YoutubeExplodeSearchService.EngineName, t, Cached: false, Items: [], NextPage: next)));
        SearchController controller = CreateController(stub);

        IActionResult result = await controller.SearchAsync(
            query: "  bad apple  ",
            limit: requestedLimit,
            type: " VIDEO ",
            excludeLive: true,
            nextPage: "cursor-1");

        var ok = Assert.IsType<OkObjectResult>(result);
        var payload = Assert.IsType<SearchResponse>(ok.Value);
        Assert.Equal("bad apple", stub.LastQuery);
        Assert.Equal(expectedLimit, stub.LastLimit);
        Assert.Equal("video", stub.LastType);
        Assert.True(stub.LastExcludeLive);
        Assert.Equal("cursor-1", stub.LastNextPage);
        Assert.Equal("bad apple", payload.Query);
    }

    [Fact]
    public async Task SearchController_ServiceTimeout_Returns504ProblemDetailsWithUpstreamTimeoutCode()
    {
        var stub = new StubSearchService((_, _, _, _, _, _) => throw new TimeoutException("Timed out after 10000ms."));
        SearchController controller = CreateController(stub);

        IActionResult result = await controller.SearchAsync("lofi");

        AssertProblemResult(result, StatusCodes.Status504GatewayTimeout, "UPSTREAM_TIMEOUT");
    }

    [Fact]
    public async Task SearchController_UpstreamFailure_Returns502ProblemDetailsWithUpstreamErrorCode()
    {
        var stub = new StubSearchService((_, _, _, _, _, _) => throw new HttpRequestException("YouTube 503"));
        SearchController controller = CreateController(stub);

        IActionResult result = await controller.SearchAsync("lofi");

        AssertProblemResult(result, StatusCodes.Status502BadGateway, "UPSTREAM_ERROR");
    }

    [Fact]
    public async Task SearchController_CallerCancellation_ReturnsEmptyResult()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var stub = new StubSearchService((_, _, _, _, _, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(new SearchResponse("lofi", YoutubeExplodeSearchService.EngineName, "video", false, []));
        });
        SearchController controller = CreateController(stub);

        IActionResult result = await controller.SearchAsync("lofi", cancellationToken: cts.Token);

        Assert.IsType<EmptyResult>(result);
    }

    private static SearchController CreateController(ISearchService? service = null)
    {
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Path = "/api/v1/search";

        return new SearchController(
            service ?? new StubSearchService((q, _, t, _, _, _) =>
                Task.FromResult(new SearchResponse(q, YoutubeExplodeSearchService.EngineName, t, false, []))))
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext }
        };
    }

    private static ProblemDetails AssertProblemResult(IActionResult actionResult, int expectedStatus, string expectedCode)
    {
        var obj = Assert.IsType<ObjectResult>(actionResult);
        Assert.Equal(expectedStatus, obj.StatusCode);
        Assert.Contains("application/problem+json", obj.ContentTypes);

        var problem = Assert.IsType<ProblemDetails>(obj.Value);
        Assert.Equal(expectedStatus, problem.Status);
        Assert.True(problem.Extensions.TryGetValue("code", out object? codeValue));
        Assert.Equal(expectedCode, codeValue);
        return problem;
    }

    private static async IAsyncEnumerable<ISearchResult> ToAsyncEnumerable(
        IEnumerable<ISearchResult> items,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        foreach (ISearchResult item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return item;
            await Task.Yield();
        }
    }

    private sealed class StubSearchService(
        Func<string, int, string, bool, string?, CancellationToken, Task<SearchResponse>> handler) : ISearchService
    {
        public string? LastQuery { get; private set; }
        public int LastLimit { get; private set; }
        public string? LastType { get; private set; }
        public bool LastExcludeLive { get; private set; }
        public string? LastNextPage { get; private set; }

        public Task<SearchResponse> SearchAsync(
            string query,
            int limit = 10,
            string type = "video",
            bool excludeLive = false,
            string? nextPage = null,
            CancellationToken cancellationToken = default)
        {
            LastQuery = query;
            LastLimit = limit;
            LastType = type;
            LastExcludeLive = excludeLive;
            LastNextPage = nextPage;
            return handler(query, limit, type, excludeLive, nextPage, cancellationToken);
        }
    }
}
