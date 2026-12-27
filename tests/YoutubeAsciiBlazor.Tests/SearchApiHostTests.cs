using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using YoutubeAsciiBlazor.SearchApi.Controllers;
using YoutubeAsciiBlazor.SearchApi.Models;
using YoutubeAsciiBlazor.SearchApi.Services;
using YoutubeExplode.Common;
using YoutubeExplode.Search;
using YoutubeExplode.Videos;

namespace YoutubeAsciiBlazor.Tests;

public sealed class SearchApiHostTests
{
    [Fact]
    public async Task SearchApiHost_DevelopmentAndProduction_EndpointsWorkEndToEnd()
    {
        await using var devFactory = new WebApplicationFactory<SearchController>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<ISearchService>();
                    services.AddSingleton<ISearchService>(new StubSearchService());
                });
            });

        using HttpClient devClient = devFactory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await devClient.GetAsync("/health")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await devClient.GetAsync("/alive")).StatusCode);

        SearchResponse? payload = await devClient.GetFromJsonAsync<SearchResponse>("/api/v1/search?q=synthwave&limit=5");
        Assert.NotNull(payload);
        Assert.Equal("synthwave", payload!.Query);
        Assert.Single(payload.Items);

        // Production environment maps /health explicitly
        await using var prodFactory = new WebApplicationFactory<SearchController>()
            .WithWebHostBuilder(builder => builder.UseEnvironment("Production"));

        using HttpClient prodClient = prodFactory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await prodClient.GetAsync("/health")).StatusCode);
    }

    [Fact]
    public void YoutubeExplodeSearchService_PublicConstructorAndEdgeCases()
    {
        Assert.Throws<ArgumentNullException>(() => new YoutubeExplodeSearchService(null!));

        using var cache = new MemoryCache(new MemoryCacheOptions());
        using var service = new YoutubeExplodeSearchService(cache, NullLogger<YoutubeExplodeSearchService>.Instance);

        Assert.Null(YoutubeExplodeSearchService.MapResult(new UnknownSearchResult()));

        var videoNoThumbs = new VideoSearchResult(
            VideoId.Parse("dQw4w9WgXcQ"),
            "No Thumb",
            new Author(new YoutubeExplode.Channels.ChannelId("UCuAXFkgsw1L7xaCfnd5JJOw"), "Channel"),
            null,
            Array.Empty<Thumbnail>());
        SearchResultItem mapped = YoutubeExplodeSearchService.MapVideo(videoNoThumbs);
        Assert.Equal("https://i.ytimg.com/vi/dQw4w9WgXcQ/hqdefault.jpg", mapped.ThumbnailUrl);
        Assert.True(mapped.IsLive);
    }

    [Fact]
    public async Task YoutubeExplodeSearchService_InvalidTypeAndEmptyQuery_ThrowArgumentException()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        using var service = new YoutubeExplodeSearchService(
            cache,
            (_, _, _) => EmptyResultsAsync());

        await Assert.ThrowsAnyAsync<ArgumentException>(() => service.SearchAsync("   "));
        await Assert.ThrowsAsync<ArgumentException>(() => service.SearchAsync("cats", type: "invalid"));
    }

    private static async IAsyncEnumerable<ISearchResult> EmptyResultsAsync()
    {
        await Task.CompletedTask;
        yield break;
    }

    private sealed class UnknownSearchResult : ISearchResult
    {
        public string Url => "https://example.com";
        public string Title => "Unknown";
    }

    private sealed class StubSearchService : ISearchService
    {
        public Task<SearchResponse> SearchAsync(
            string query,
            int limit = 10,
            string type = "video",
            bool excludeLive = false,
            string? nextPage = null,
            CancellationToken cancellationToken = default)
        {
            var item = new SearchResultItem(
                Id: "dQw4w9WgXcQ",
                Url: "https://www.youtube.com/watch?v=dQw4w9WgXcQ",
                Title: "Synthwave Mix",
                ChannelTitle: "Retro",
                ChannelId: "UC123",
                ThumbnailUrl: "https://i.ytimg.com/vi/dQw4w9WgXcQ/hqdefault.jpg",
                DurationText: "3:00",
                DurationSeconds: 180,
                PublishedTime: null,
                ViewCountText: null,
                IsLive: false,
                Type: "video");

            return Task.FromResult(new SearchResponse(
                Query: query,
                Engine: YoutubeExplodeSearchService.EngineName,
                Type: type,
                Cached: false,
                Items: [item],
                NextPage: null));
        }
    }
}
