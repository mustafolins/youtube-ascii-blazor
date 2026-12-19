using System.Text.RegularExpressions;

namespace YoutubeAsciiBlazor.Services;

/// <summary>
/// Represents a curated sample YouTube video entry.
/// </summary>
/// <param name="Label">Short display title shown in the UI.</param>
/// <param name="Url">Canonical YouTube watch URL.</param>
public sealed record YouTubeSample(string Label, string Url);

/// <summary>
/// Curated catalog of verified public YouTube videos optimized for live ASCII art playback.
/// </summary>
public static partial class YouTubeSampleCatalog
{
    /// <summary>Gets the featured sample buttons displayed directly in the source bar.</summary>
    public static IReadOnlyList<YouTubeSample> FeaturedSamples { get; } =
    [
        new("Big Buck Bunny", "https://www.youtube.com/watch?v=aqz-KE-bpKQ"),
        new("Bad Apple!!", "https://www.youtube.com/watch?v=FtutLA63Cp8"),
        new("Rick Astley", "https://www.youtube.com/watch?v=dQw4w9WgXcQ")
    ];

    /// <summary>Gets the full pool of verified public YouTube videos used by the Random button.</summary>
    public static IReadOnlyList<YouTubeSample> RandomPool { get; } =
    [
        new("Big Buck Bunny", "https://www.youtube.com/watch?v=aqz-KE-bpKQ"),
        new("Bad Apple!!", "https://www.youtube.com/watch?v=FtutLA63Cp8"),
        new("Rick Astley", "https://www.youtube.com/watch?v=dQw4w9WgXcQ"),
        new("Sintel", "https://www.youtube.com/watch?v=eRsGyueVLvQ"),
        new("Tears of Steel", "https://www.youtube.com/watch?v=R6MlUcmOul8"),
        new("Spring", "https://www.youtube.com/watch?v=WhWc3b3KhnY"),
        new("Charge", "https://www.youtube.com/watch?v=UXqq0ZvbOnk"),
        new("Sprite Fright", "https://www.youtube.com/watch?v=_cMxraX_5RE"),
        new("Agent 327", "https://www.youtube.com/watch?v=mN0zPOpADL4"),
        new("Wing It!", "https://www.youtube.com/watch?v=u9lj-c29dxI"),
        new("Caminandes 3: Llamigos", "https://www.youtube.com/watch?v=SkVqJ1SGeL0"),
        new("Costa Rica 4K", "https://www.youtube.com/watch?v=LXb3EKWsInQ"),
        new("NASA Tour of the Moon 4K", "https://www.youtube.com/watch?v=nr5Pj6GQL2o"),
        new("Keyboard Cat", "https://www.youtube.com/watch?v=J---aiyznGQ")
    ];

    [GeneratedRegex("^[A-Za-z0-9_-]{11}$", RegexOptions.CultureInvariant)]
    private static partial Regex VideoIdRegex();

    /// <summary>
    /// Picks a random YouTube sample from <see cref="RandomPool"/>, avoiding the currently playing video when possible.
    /// </summary>
    /// <param name="excludeUrlOrId">Optional URL or 11-character video ID to exclude from selection.</param>
    /// <param name="random">Optional <see cref="Random"/> instance for deterministic testing; defaults to <see cref="Random.Shared"/>.</param>
    /// <returns>A randomly selected <see cref="YouTubeSample"/>.</returns>
    public static YouTubeSample PickRandom(string? excludeUrlOrId = null, Random? random = null)
    {
        Random rng = random ?? Random.Shared;
        string? excludedId = TryExtractVideoId(excludeUrlOrId);

        if (excludedId is null)
        {
            return RandomPool[rng.Next(RandomPool.Count)];
        }

        List<YouTubeSample> candidates = new(RandomPool.Count);
        foreach (YouTubeSample sample in RandomPool)
        {
            string? sampleId = TryExtractVideoId(sample.Url);
            if (!string.Equals(sampleId, excludedId, StringComparison.Ordinal))
            {
                candidates.Add(sample);
            }
        }

        IReadOnlyList<YouTubeSample> pool = candidates.Count > 0 ? candidates : RandomPool;
        return pool[rng.Next(pool.Count)];
    }

    /// <summary>
    /// Attempts to extract an 11-character YouTube video ID from standard watch, short, embed, live, or raw ID inputs.
    /// </summary>
    /// <param name="input">Raw video ID or YouTube URL.</param>
    /// <returns>The extracted 11-character video ID, or <see langword="null"/> if not recognized.</returns>
    public static string? TryExtractVideoId(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return null;
        }

        string trimmed = input.Trim();

        if (VideoIdRegex().IsMatch(trimmed))
        {
            return trimmed;
        }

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
            if (segments.Length >= 1 && VideoIdRegex().IsMatch(segments[0]))
            {
                return segments[0];
            }

            return null;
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
            if (vParam is not null && VideoIdRegex().IsMatch(vParam))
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
            if (VideoIdRegex().IsMatch(segments[1]))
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
