using System.Net;
using System.Text;
using Xunit;
using YoutubeAsciiBlazor.Models;
using YoutubeAsciiBlazor.Services;

namespace YoutubeAsciiBlazor.Tests;

public class RemoteYouTubeSearchClientTests
{
    [Fact]
    public async Task IsAvailableAsync_ReturnsTrueOnHealthySidecarResponse()
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        var client = new RemoteYouTubeSearchClient(new SingleClientFactory(handler));

        bool available = await client.IsAvailableAsync();

        Assert.True(available);
        Assert.Equal("/health", handler.LastRequest?.RequestUri?.AbsolutePath);
    }

    [Fact]
    public async Task IsAvailableAsync_ReturnsFalseOnUnhealthyOrFailingSidecar()
    {
        var unhealthyHandler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        var unhealthyClient = new RemoteYouTubeSearchClient(new SingleClientFactory(unhealthyHandler));
        Assert.False(await unhealthyClient.IsAvailableAsync());

        var throwingHandler = new StubHttpMessageHandler(_ => throw new HttpRequestException("Connection refused"));
        var failingClient = new RemoteYouTubeSearchClient(new SingleClientFactory(throwingHandler));
        Assert.False(await failingClient.IsAvailableAsync());
    }

    [Fact]
    public async Task SearchAsync_SendsNormalizedQueryParamsAndDeserializesContract()
    {
        const string json = """
        {
          "query": "synthwave mix",
          "engine": "youtubeexplode",
          "type": "video",
          "cached": true,
          "items": [
            {
              "id": "dQw4w9WgXcQ",
              "url": "https://www.youtube.com/watch?v=dQw4w9WgXcQ",
              "title": "Synthwave Classics",
              "channelTitle": "Retro FM",
              "channelId": "UCuAXFkgsw1L7xaCfnd5JJOw",
              "thumbnailUrl": "https://i.ytimg.com/vi/dQw4w9WgXcQ/hqdefault.jpg",
              "durationText": "3:33",
              "durationSeconds": 213,
              "publishedTime": null,
              "viewCountText": null,
              "isLive": false,
              "type": "video"
            },
            {
              "id": "aqz-KE-bpKQ",
              "url": "https://www.youtube.com/watch?v=aqz-KE-bpKQ",
              "title": "24/7 Synth Radio",
              "channelTitle": "Live Station",
              "channelId": "UC123",
              "thumbnailUrl": null,
              "durationText": "LIVE",
              "durationSeconds": null,
              "publishedTime": null,
              "viewCountText": null,
              "isLive": true,
              "type": "video"
            }
          ],
          "nextPage": "cursor-2"
        }
        """;

        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        });

        var client = new RemoteYouTubeSearchClient(new SingleClientFactory(handler));
        YouTubeSearchResult result = await client.SearchAsync(
            "  synthwave mix  ",
            new YouTubeSearchOptions(Limit: 99, Type: "video", ExcludeLive: true, NextPage: "cursor-1"));

        Assert.Equal(HttpMethod.Get, handler.LastRequest?.Method);
        Assert.Equal("/api/v1/search", handler.LastRequest?.RequestUri?.AbsolutePath);
        string query = handler.LastRequest?.RequestUri?.Query ?? string.Empty;
        Assert.Contains("q=synthwave%20mix", query);
        Assert.Contains("limit=25", query);
        Assert.Contains("type=video", query);
        Assert.Contains("excludeLive=true", query);
        Assert.Contains("nextPage=cursor-1", query);

        Assert.Equal("synthwave mix", result.Query);
        Assert.Equal("youtubeexplode", result.Engine);
        Assert.True(result.Cached);
        Assert.Equal("cursor-2", result.NextPage);
        Assert.Equal(2, result.Items.Count);

        YouTubeSearchItem first = result.Items[0];
        Assert.Equal("dQw4w9WgXcQ", first.Id);
        Assert.Equal("Synthwave Classics", first.Title);
        Assert.Equal("Retro FM", first.ChannelTitle);
        Assert.Equal(TimeSpan.FromSeconds(213), first.Duration);
        Assert.False(first.IsLive);
        Assert.True(first.IsPlayableVideo);

        YouTubeSearchItem second = result.Items[1];
        Assert.True(second.IsLive);
        Assert.Null(second.Duration);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, "INVALID_QUERY", "Query must be between 1 and 200 characters.", false)]
    [InlineData(HttpStatusCode.TooManyRequests, "RATE_LIMITED", "Too many search requests.", true)]
    [InlineData(HttpStatusCode.BadGateway, "UPSTREAM_ERROR", "YouTube search upstream failed.", true)]
    [InlineData(HttpStatusCode.GatewayTimeout, "UPSTREAM_TIMEOUT", "YouTube search timed out.", true)]
    public async Task SearchAsync_ProblemDetailsError_ThrowsTypedYouTubeSearchException(
        HttpStatusCode statusCode,
        string code,
        string detail,
        bool expectedUnavailable)
    {
        string problemJson = $$"""
        {
          "title": "Search error",
          "status": {{(int)statusCode}},
          "detail": "{{detail}}",
          "code": "{{code}}"
        }
        """;

        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(statusCode)
        {
            Content = new StringContent(problemJson, Encoding.UTF8, "application/problem+json")
        });

        var client = new RemoteYouTubeSearchClient(new SingleClientFactory(handler));

        var ex = await Assert.ThrowsAsync<YouTubeSearchException>(() => client.SearchAsync("bad apple"));

        Assert.Equal(detail, ex.Message);
        Assert.Equal(code, ex.ErrorCode);
        Assert.Equal((int)statusCode, ex.StatusCode);
        Assert.Equal(expectedUnavailable, ex.IsUnavailable);
    }

    [Fact]
    public async Task SearchAsync_BlankQuery_ThrowsInvalidQueryWithoutHttpCall()
    {
        int callCount = 0;
        var handler = new StubHttpMessageHandler(_ =>
        {
            callCount++;
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        var client = new RemoteYouTubeSearchClient(new SingleClientFactory(handler));

        var ex = await Assert.ThrowsAsync<YouTubeSearchException>(() => client.SearchAsync("   "));

        Assert.Equal("INVALID_QUERY", ex.ErrorCode);
        Assert.Equal(400, ex.StatusCode);
        Assert.Equal(0, callCount);
    }

    [Fact]
    public async Task SearchAsync_NetworkError_ThrowsUnavailableYouTubeSearchException()
    {
        var handler = new StubHttpMessageHandler(_ => throw new HttpRequestException("Host unreachable"));
        var client = new RemoteYouTubeSearchClient(new SingleClientFactory(handler));

        var ex = await Assert.ThrowsAsync<YouTubeSearchException>(() => client.SearchAsync("cats"));

        Assert.True(ex.IsUnavailable);
        Assert.Equal("SERVICE_UNAVAILABLE", ex.ErrorCode);
    }

    [Fact]
    public async Task SearchAsync_CallerCancellation_PropagatesOperationCanceledException()
    {
        using var cts = new CancellationTokenSource();
        var handler = new StubHttpMessageHandler((_, ct) =>
        {
            cts.Cancel();
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });

        var client = new RemoteYouTubeSearchClient(new SingleClientFactory(handler));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.SearchAsync("cats", cancellationToken: cts.Token));
    }

    private sealed class SingleClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false)
        {
            BaseAddress = new Uri("http://searchapi")
        };
    }

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _responder;

        public StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
            : this((req, _) => Task.FromResult(responder(req)))
        {
        }

        public StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
        {
            _responder = responder;
        }

        public HttpRequestMessage? LastRequest { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            return _responder(request, cancellationToken);
        }
    }
}
