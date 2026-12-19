using Xunit;
using YoutubeAsciiBlazor.Services;

namespace YoutubeAsciiBlazor.Tests;

public class YouTubeSampleCatalogTests
{
    private readonly YouTubeVideoSourceResolver _resolver = new();

    [Fact]
    public void RandomPool_HasAtLeastTenUniqueValidYouTubeSamples()
    {
        var pool = YouTubeSampleCatalog.RandomPool;

        Assert.True(pool.Count >= 10, $"Expected at least 10 samples in RandomPool, got {pool.Count}.");

        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var sample in pool)
        {
            Assert.False(string.IsNullOrWhiteSpace(sample.Label));
            Assert.False(string.IsNullOrWhiteSpace(sample.Url));

            var videoId = _resolver.TryExtractYouTubeVideoId(sample.Url);
            Assert.NotNull(videoId);
            Assert.Equal(11, videoId!.Length);
            Assert.True(seenIds.Add(videoId), $"Duplicate YouTube video ID '{videoId}' found in RandomPool.");
        }
    }

    [Fact]
    public void FeaturedSamples_AreAllPresentInRandomPool()
    {
        var featured = YouTubeSampleCatalog.FeaturedSamples;
        var pool = YouTubeSampleCatalog.RandomPool;

        Assert.NotEmpty(featured);

        foreach (var sample in featured)
        {
            Assert.Contains(sample, pool);
        }
    }

    [Theory]
    [InlineData("https://www.youtube.com/watch?v=aqz-KE-bpKQ", "aqz-KE-bpKQ")]
    [InlineData("https://youtu.be/FtutLA63Cp8", "FtutLA63Cp8")]
    [InlineData("https://youtu.be/dQw4w9WgXcQ?si=test123&t=10", "dQw4w9WgXcQ")]
    [InlineData("dQw4w9WgXcQ", "dQw4w9WgXcQ")]
    [InlineData("  eRsGyueVLvQ  ", "eRsGyueVLvQ")]
    public void PickRandom_ExcludesActiveVideoAcrossFormats(string activeInput, string expectedExcludedId)
    {
        for (int i = 0; i < 50; i++)
        {
            var picked = YouTubeSampleCatalog.PickRandom(activeInput);
            var pickedId = _resolver.TryExtractYouTubeVideoId(picked.Url);

            Assert.NotNull(pickedId);
            Assert.NotEqual(expectedExcludedId, pickedId);
        }
    }

    [Fact]
    public void PickRandom_WithSeededRandom_IsDeterministic()
    {
        var firstRun = Enumerable.Range(0, 20)
            .Select(_ => YouTubeSampleCatalog.PickRandom("https://www.youtube.com/watch?v=aqz-KE-bpKQ", new Random(42)))
            .ToList();

        var rngA = new Random(1337);
        var rngB = new Random(1337);

        for (int i = 0; i < 20; i++)
        {
            var sampleA = YouTubeSampleCatalog.PickRandom("https://www.youtube.com/watch?v=dQw4w9WgXcQ", rngA);
            var sampleB = YouTubeSampleCatalog.PickRandom("https://www.youtube.com/watch?v=dQw4w9WgXcQ", rngB);
            Assert.Equal(sampleA, sampleB);
        }

        Assert.All(firstRun, sample => Assert.Equal(firstRun[0], sample));
    }

    [Fact]
    public void PickRandom_UnseededCalls_SelectMultipleDistinctVideos()
    {
        var pickedIds = new HashSet<string>(StringComparer.Ordinal);

        for (int i = 0; i < 50; i++)
        {
            var picked = YouTubeSampleCatalog.PickRandom();
            var id = _resolver.TryExtractYouTubeVideoId(picked.Url);
            Assert.NotNull(id);
            pickedIds.Add(id!);
        }

        Assert.True(pickedIds.Count >= 3, $"Expected multiple distinct videos across 50 picks, got {pickedIds.Count}.");
    }
}
