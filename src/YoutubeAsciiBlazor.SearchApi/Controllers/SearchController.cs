using System.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using YoutubeAsciiBlazor.SearchApi.Models;
using YoutubeAsciiBlazor.SearchApi.Services;

namespace YoutubeAsciiBlazor.SearchApi.Controllers;

/// <summary>
/// HTTP API controller exposing normalized YouTube search endpoints for the Aspire search sidecar.
/// </summary>
[ApiController]
public sealed class SearchController : ControllerBase
{
    private readonly ISearchService _searchService;
    private readonly ILogger<SearchController>? _logger;

    /// <summary>
    /// Initializes a new <see cref="SearchController"/> with its required search service.
    /// </summary>
    /// <param name="searchService">Service used to execute YouTube search queries.</param>
    /// <param name="logger">Optional logger for search diagnostics.</param>
    public SearchController(
        ISearchService searchService,
        ILogger<SearchController>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(searchService);

        _searchService = searchService;
        _logger = logger;
    }

    /// <summary>
    /// Executes a normalized YouTube search query and returns structured result items.
    /// </summary>
    /// <param name="query">Required search query string (1 to 200 trimmed characters).</param>
    /// <param name="limit">Optional maximum number of results to return (default 10, clamped to 1–25).</param>
    /// <param name="type">Optional result filter (<c>video</c>, <c>all</c>, <c>channel</c>, or <c>playlist</c>; default <c>video</c>).</param>
    /// <param name="excludeLive">When <see langword="true"/>, excludes live video streams from the returned results.</param>
    /// <param name="nextPage">Optional opaque pagination cursor token.</param>
    /// <param name="cancellationToken">Token triggered when the caller cancels or disconnects.</param>
    /// <returns>
    /// <c>200 OK</c> containing a <see cref="SearchResponse"/>, <c>400 Bad Request</c> on validation errors,
    /// <c>504 Gateway Timeout</c> when upstream YouTube search times out, or <c>502 Bad Gateway</c> on upstream failures.
    /// </returns>
    [HttpGet("/api/v1/search")]
    [ProducesResponseType(typeof(SearchResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status502BadGateway, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status504GatewayTimeout, "application/problem+json")]
    public async Task<IActionResult> SearchAsync(
        [FromQuery(Name = "q")] string? query,
        [FromQuery(Name = "limit")] int? limit = null,
        [FromQuery(Name = "type")] string? type = null,
        [FromQuery(Name = "excludeLive")] bool excludeLive = false,
        [FromQuery(Name = "nextPage")] string? nextPage = null,
        CancellationToken cancellationToken = default)
    {
        string trimmedQuery = query?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(trimmedQuery) || trimmedQuery.Length > YoutubeExplodeSearchService.MaxQueryLength)
        {
            return CreateProblemResult(
                StatusCodes.Status400BadRequest,
                "Invalid search query",
                $"Query parameter 'q' is required and must be between 1 and {YoutubeExplodeSearchService.MaxQueryLength} characters.",
                "INVALID_QUERY");
        }

        string? normalizedType = YoutubeExplodeSearchService.NormalizeType(type);
        if (normalizedType is null)
        {
            return CreateProblemResult(
                StatusCodes.Status400BadRequest,
                "Invalid search type",
                "Query parameter 'type' must be one of: video, all, channel, playlist.",
                "INVALID_TYPE");
        }

        int normalizedLimit = YoutubeExplodeSearchService.NormalizeLimit(limit);

        try
        {
            SearchResponse response = await _searchService.SearchAsync(
                trimmedQuery,
                normalizedLimit,
                normalizedType,
                excludeLive,
                nextPage,
                cancellationToken).ConfigureAwait(false);

            return Ok(response);
        }
        catch (TimeoutException ex)
        {
            _logger?.LogWarning(ex, "YouTube search timed out for query '{Query}'.", trimmedQuery);
            return CreateProblemResult(
                StatusCodes.Status504GatewayTimeout,
                "YouTube search timed out",
                ex.Message,
                "UPSTREAM_TIMEOUT");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new EmptyResult();
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "YouTube search failed for query '{Query}'.", trimmedQuery);
            return CreateProblemResult(
                StatusCodes.Status502BadGateway,
                "YouTube search upstream failed",
                "Failed to retrieve search results from YouTube.",
                "UPSTREAM_ERROR");
        }
    }

    private ObjectResult CreateProblemResult(int statusCode, string title, string detail, string code)
    {
        var problem = new ProblemDetails
        {
            Type = $"https://youtube-ascii-blazor.local/errors/{code.ToLowerInvariant().Replace('_', '-')}",
            Title = title,
            Status = statusCode,
            Detail = detail,
            Instance = HttpContext?.Request.Path.Value
        };
        problem.Extensions["code"] = code;

        string? traceId = Activity.Current?.Id ?? HttpContext?.TraceIdentifier;
        if (!string.IsNullOrWhiteSpace(traceId))
        {
            problem.Extensions["traceId"] = traceId;
        }

        var result = new ObjectResult(problem)
        {
            StatusCode = statusCode
        };
        result.ContentTypes.Add("application/problem+json");
        return result;
    }
}
