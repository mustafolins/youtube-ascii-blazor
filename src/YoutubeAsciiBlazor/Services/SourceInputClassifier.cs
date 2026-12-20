using System.Text.RegularExpressions;
using YoutubeAsciiBlazor.Models;

namespace YoutubeAsciiBlazor.Services;

/// <summary>
/// Pure input classifier that disambiguates studio omnibox text between built-in demos,
/// YouTube video URLs, direct HTTP(S) URLs, raw 11-character video IDs, and YouTube search queries.
/// </summary>
public static partial class SourceInputClassifier
{
    private const string YtSearchPrefix = "ytsearch:";
    private const string SearchPrefix = "search:";
    private const string QuestionSearchPrefix = "? ";

    [GeneratedRegex("^[A-Za-z0-9_-]{11}$", RegexOptions.CultureInvariant)]
    private static partial Regex RawVideoIdRegex();

    [GeneratedRegex("^(?:[a-z]{11}|[A-Z]{11}|[A-Z][a-z]{10})$", RegexOptions.CultureInvariant)]
    private static partial Regex UniformCaseElevenLetterWordRegex();

    /// <summary>
    /// Checks whether the supplied string is a syntactically valid 11-character YouTube video ID.
    /// </summary>
    /// <param name="value">Candidate video identifier.</param>
    /// <returns><see langword="true"/> if <paramref name="value"/> matches <c>^[A-Za-z0-9_-]{11}$</c>; otherwise <see langword="false"/>.</returns>
    public static bool IsValidYouTubeVideoId(string? value)
    {
        return !string.IsNullOrWhiteSpace(value) && RawVideoIdRegex().IsMatch(value.Trim());
    }

    /// <summary>
    /// Classifies raw user input from the studio omnibox according to deterministic priority rules.
    /// </summary>
    /// <param name="input">Raw text entered by the user.</param>
    /// <returns>A <see cref="ClassifiedSourceInput"/> describing how the input should be routed.</returns>
    public static ClassifiedSourceInput Classify(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return new ClassifiedSourceInput(SourceInputKind.Empty, string.Empty, string.Empty);
        }

        string trimmed = input.Trim();

        // Priority 1/2: Explicit search prefixes (escape hatch to force search for any token or URL).
        if (TryExtractExplicitSearchQuery(trimmed, out string explicitQuery))
        {
            return string.IsNullOrEmpty(explicitQuery)
                ? new ClassifiedSourceInput(SourceInputKind.Empty, trimmed, string.Empty)
                : new ClassifiedSourceInput(SourceInputKind.ExplicitSearch, trimmed, explicitQuery);
        }

        // Priority 3: Built-in procedural FFmpeg demo URIs.
        if (trimmed.StartsWith("demo://", StringComparison.OrdinalIgnoreCase))
        {
            return new ClassifiedSourceInput(SourceInputKind.DemoUri, trimmed, trimmed);
        }

        // Priority 4: Concrete YouTube URL (excluding raw 11-char IDs).
        if (TryExtractYouTubeVideoIdFromUrl(trimmed) is not null)
        {
            return new ClassifiedSourceInput(SourceInputKind.YouTubeUrl, trimmed, trimmed);
        }

        // Priority 5: Any other absolute http(s):// URL (direct streams or non-video YouTube URLs).
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? directUri) &&
            directUri.Scheme is "http" or "https")
        {
            return new ClassifiedSourceInput(SourceInputKind.DirectHttpUrl, trimmed, trimmed);
        }

        // Priority 6 & 7: 11-character [A-Za-z0-9_-] tokens.
        if (RawVideoIdRegex().IsMatch(trimmed))
        {
            // Plain uniform-case 11-letter words (e.g. "programming", "synthesizer", "documentary",
            // "interstella", "Programming", "DOCUMENTARY") are vastly more likely to be search queries
            // than base64url YouTube IDs; route them straight to search to avoid slow resolver failures.
            if (UniformCaseElevenLetterWordRegex().IsMatch(trimmed))
            {
                return new ClassifiedSourceInput(SourceInputKind.SearchQuery, trimmed, trimmed);
            }

            return new ClassifiedSourceInput(SourceInputKind.RawYouTubeVideoId, trimmed, trimmed);
        }

        // Priority 8: All other text is a YouTube search query.
        return new ClassifiedSourceInput(SourceInputKind.SearchQuery, trimmed, trimmed);
    }

    private static bool TryExtractExplicitSearchQuery(string trimmed, out string query)
    {
        if (trimmed.StartsWith(YtSearchPrefix, StringComparison.OrdinalIgnoreCase))
        {
            query = trimmed[YtSearchPrefix.Length..].Trim();
            return true;
        }

        if (trimmed.StartsWith(SearchPrefix, StringComparison.OrdinalIgnoreCase))
        {
            query = trimmed[SearchPrefix.Length..].Trim();
            return true;
        }

        if (trimmed.Equals("?", StringComparison.Ordinal) ||
            trimmed.StartsWith(QuestionSearchPrefix, StringComparison.Ordinal))
        {
            query = trimmed.Length > 1 ? trimmed[QuestionSearchPrefix.Length..].Trim() : string.Empty;
            return true;
        }

        query = string.Empty;
        return false;
    }

    private static string? TryExtractYouTubeVideoIdFromUrl(string trimmed)
    {
        string candidate = trimmed;
        if (!candidate.Contains("://", StringComparison.Ordinal))
        {
            if (candidate.StartsWith("youtube.com/", StringComparison.OrdinalIgnoreCase) ||
                candidate.StartsWith("www.youtube.com/", StringComparison.OrdinalIgnoreCase) ||
                candidate.StartsWith("m.youtube.com/", StringComparison.OrdinalIgnoreCase) ||
                candidate.StartsWith("music.youtube.com/", StringComparison.OrdinalIgnoreCase) ||
                candidate.StartsWith("youtu.be/", StringComparison.OrdinalIgnoreCase))
            {
                candidate = "https://" + candidate;
            }
            else
            {
                return null;
            }
        }

        if (!Uri.TryCreate(candidate, UriKind.Absolute, out Uri? uri))
        {
            return null;
        }

        if (uri.Scheme is not ("http" or "https"))
        {
            return null;
        }

        string host = uri.Host.ToLowerInvariant();
        string[] segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);

        if (host is "youtu.be" or "www.youtu.be")
        {
            return segments.Length >= 1 && RawVideoIdRegex().IsMatch(segments[0])
                ? segments[0]
                : null;
        }

        bool isYouTubeHost = host is
            "youtube.com" or
            "www.youtube.com" or
            "m.youtube.com" or
            "music.youtube.com" or
            "youtube-nocookie.com" or
            "www.youtube-nocookie.com";

        if (!isYouTubeHost)
        {
            return null;
        }

        if (segments.Length == 0 || segments[0].Equals("watch", StringComparison.OrdinalIgnoreCase))
        {
            string? vParam = TryGetQueryParam(uri.Query, "v");
            if (vParam is not null && RawVideoIdRegex().IsMatch(vParam))
            {
                return vParam;
            }
        }

        if (segments.Length >= 2 &&
            (segments[0].Equals("shorts", StringComparison.OrdinalIgnoreCase) ||
             segments[0].Equals("embed", StringComparison.OrdinalIgnoreCase) ||
             segments[0].Equals("live", StringComparison.OrdinalIgnoreCase) ||
             segments[0].Equals("v", StringComparison.OrdinalIgnoreCase) ||
             segments[0].Equals("e", StringComparison.OrdinalIgnoreCase)))
        {
            if (RawVideoIdRegex().IsMatch(segments[1]))
            {
                return segments[1];
            }
        }

        return null;
    }

    private static string? TryGetQueryParam(string query, string key)
    {
        if (string.IsNullOrEmpty(query))
        {
            return null;
        }

        ReadOnlySpan<char> span = query.AsSpan();
        if (span[0] == '?')
        {
            span = span[1..];
        }

        while (!span.IsEmpty)
        {
            int ampIdx = span.IndexOf('&');
            ReadOnlySpan<char> pair = ampIdx >= 0 ? span[..ampIdx] : span;
            span = ampIdx >= 0 ? span[(ampIdx + 1)..] : ReadOnlySpan<char>.Empty;

            int eqIdx = pair.IndexOf('=');
            if (eqIdx <= 0)
            {
                continue;
            }

            ReadOnlySpan<char> name = pair[..eqIdx];
            if (name.Equals(key.AsSpan(), StringComparison.OrdinalIgnoreCase))
            {
                return Uri.UnescapeDataString(pair[(eqIdx + 1)..].ToString());
            }
        }

        return null;
    }
}
