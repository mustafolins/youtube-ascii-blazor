using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using YoutubeAsciiBlazor.Models;

namespace YoutubeAsciiBlazor.Services;

/// <summary>
/// HTTP client consuming the Aspire <c>searchapi</c> sidecar (<c>/api/v1/search</c> and <c>/health</c>)
/// and translating RFC 9457 ProblemDetails error payloads into typed <see cref="YouTubeSearchException"/> errors.
/// </summary>
public sealed class RemoteYouTubeSearchClient : IYouTubeSearchService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<RemoteYouTubeSearchClient>? _logger;

    /// <summary>
    /// Initializes a new <see cref="RemoteYouTubeSearchClient"/> backed by the named <c>searchapi</c> HTTP client.
    /// </summary>
    /// <param name="httpClientFactory">HTTP client factory configured with Aspire service discovery and resilience.</param>
    /// <param name="logger">Optional logger for search client diagnostics.</param>
    public RemoteYouTubeSearchClient(
        IHttpClientFactory httpClientFactory,
        ILogger<RemoteYouTubeSearchClient>? logger = null)
    {
        _httpClientFactory = httpClientFactory ?? throw new ArgumentNullException(nameof(httpClientFactory));
        _logger = logger;
    }

    /// <inheritdoc />
    public bool IsConfigured => true;

    /// <inheritdoc />
    public async Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));

        try
        {
            HttpClient client = _httpClientFactory.CreateClient(SearchApiDefaults.HttpClientName);
            using HttpResponseMessage response = await client
                .GetAsync("/health", timeoutCts.Token)
                .ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Remote searchapi health probe failed.");
            return false;
        }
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
        YouTubeSearchOptions normalized = (options ?? new YouTubeSearchOptions()).Normalized();
        string requestUri = BuildSearchRequestUri(trimmedQuery, normalized);

        try
        {
            HttpClient client = _httpClientFactory.CreateClient(SearchApiDefaults.HttpClientName);
            using HttpResponseMessage response = await client
                .GetAsync(requestUri, cancellationToken)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                throw await CreateProblemExceptionAsync(response, cancellationToken).ConfigureAwait(false);
            }

            YouTubeSearchResult? payload = await response.Content
                .ReadFromJsonAsync<YouTubeSearchResult>(JsonOptions, cancellationToken)
                .ConfigureAwait(false);

            if (payload is null)
            {
                throw new YouTubeSearchException(
                    "YouTube search service returned an empty response.",
                    errorCode: "UPSTREAM_ERROR",
                    statusCode: (int)response.StatusCode,
                    isUnavailable: true);
            }

            IReadOnlyList<YouTubeSearchItem> safeItems = payload.Items ?? Array.Empty<YouTubeSearchItem>();
            return payload with
            {
                Query = string.IsNullOrWhiteSpace(payload.Query) ? trimmedQuery : payload.Query,
                Items = safeItems
            };
        }
        catch (YouTubeSearchException)
        {
            throw;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (TaskCanceledException ex)
        {
            _logger?.LogWarning(ex, "Remote YouTube search timed out for query '{Query}'.", trimmedQuery);
            throw new YouTubeSearchException(
                "YouTube search timed out. Please try again or paste a YouTube URL directly.",
                errorCode: "UPSTREAM_TIMEOUT",
                statusCode: (int)HttpStatusCode.GatewayTimeout,
                isUnavailable: true,
                innerException: ex);
        }
        catch (HttpRequestException ex)
        {
            _logger?.LogWarning(ex, "Remote searchapi service unreachable for query '{Query}'.", trimmedQuery);
            throw new YouTubeSearchException(
                "YouTube search service is currently unreachable. Paste a YouTube URL/video ID or try a built-in Demo preset.",
                errorCode: "SERVICE_UNAVAILABLE",
                statusCode: ex.StatusCode.HasValue ? (int)ex.StatusCode.Value : null,
                isUnavailable: true,
                innerException: ex);
        }
        catch (JsonException ex)
        {
            _logger?.LogWarning(ex, "Invalid JSON received from searchapi for query '{Query}'.", trimmedQuery);
            throw new YouTubeSearchException(
                "YouTube search service returned an unexpected response format.",
                errorCode: "UPSTREAM_PARSE_ERROR",
                statusCode: (int)HttpStatusCode.BadGateway,
                isUnavailable: true,
                innerException: ex);
        }
    }

    internal static string BuildSearchRequestUri(string query, YouTubeSearchOptions options)
    {
        var sb = new StringBuilder("/api/v1/search?q=");
        sb.Append(Uri.EscapeDataString(query));
        sb.Append("&limit=");
        sb.Append(options.Limit);
        sb.Append("&type=");
        sb.Append(Uri.EscapeDataString(options.Type));
        sb.Append("&excludeLive=");
        sb.Append(options.ExcludeLive ? "true" : "false");

        if (!string.IsNullOrWhiteSpace(options.NextPage))
        {
            sb.Append("&nextPage=");
            sb.Append(Uri.EscapeDataString(options.NextPage));
        }

        return sb.ToString();
    }

    private async Task<YouTubeSearchException> CreateProblemExceptionAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        int statusCode = (int)response.StatusCode;
        string? title = null;
        string? detail = null;
        string? errorCode = null;

        try
        {
            string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(body))
            {
                using JsonDocument doc = JsonDocument.Parse(body);
                JsonElement root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    title = TryGetStringProperty(root, "title");
                    detail = TryGetStringProperty(root, "detail");
                    errorCode = TryGetStringProperty(root, "code");
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Failed to parse ProblemDetails payload from searchapi HTTP {StatusCode}.", statusCode);
        }

        bool isUnavailable = statusCode is >= 500 or 429;
        string message = !string.IsNullOrWhiteSpace(detail)
            ? detail
            : !string.IsNullOrWhiteSpace(title)
                ? title
                : statusCode switch
                {
                    400 => "Invalid YouTube search query.",
                    429 => "YouTube search is temporarily rate-limited. Please wait a moment and try again.",
                    504 => "YouTube search timed out. Please try again or paste a YouTube URL directly.",
                    >= 500 => "YouTube search service is temporarily unavailable. Paste a YouTube URL or try a Demo preset.",
                    _ => $"YouTube search failed with HTTP {statusCode}."
                };

        return new YouTubeSearchException(
            message: message,
            errorCode: errorCode,
            statusCode: statusCode,
            isUnavailable: isUnavailable);
    }

    private static string? TryGetStringProperty(JsonElement root, string name)
    {
        foreach (JsonProperty prop in root.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase) &&
                prop.Value.ValueKind == JsonValueKind.String)
            {
                return prop.Value.GetString();
            }
        }

        return null;
    }
}
