using Xunit;
using YoutubeAsciiBlazor.Services;

namespace YoutubeAsciiBlazor.Tests;

public class VideoSourceResolverTests
{
    private readonly YouTubeVideoSourceResolver _resolver = new();

    [Theory]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ", "dQw4w9WgXcQ")]
    [InlineData("https://youtube.com/watch?v=aqz-KE-bpKQ&t=42s", "aqz-KE-bpKQ")]
    [InlineData("http://www.youtube.com/watch?feature=share&v=dQw4w9WgXcQ&list=PL123", "dQw4w9WgXcQ")]
    [InlineData("https://m.youtube.com/watch?v=dQw4w9WgXcQ", "dQw4w9WgXcQ")]
    [InlineData("https://youtu.be/dQw4w9WgXcQ", "dQw4w9WgXcQ")]
    [InlineData("https://youtu.be/aqz-KE-bpKQ?si=abc123&t=15", "aqz-KE-bpKQ")]
    [InlineData("https://www.youtube.com/shorts/dQw4w9WgXcQ", "dQw4w9WgXcQ")]
    [InlineData("https://youtube.com/shorts/aqz-KE-bpKQ?feature=share", "aqz-KE-bpKQ")]
    [InlineData("https://www.youtube.com/embed/dQw4w9WgXcQ", "dQw4w9WgXcQ")]
    [InlineData("https://www.youtube.com/embed/dQw4w9WgXcQ?autoplay=1", "dQw4w9WgXcQ")]
    [InlineData("https://www.youtube.com/live/dQw4w9WgXcQ", "dQw4w9WgXcQ")]
    [InlineData("https://www.youtube.com/live/aqz-KE-bpKQ?si=live123", "aqz-KE-bpKQ")]
    [InlineData("dQw4w9WgXcQ", "dQw4w9WgXcQ")]
    [InlineData("  aqz-KE-bpKQ  ", "aqz-KE-bpKQ")]
    [InlineData("abc_123-XYZ", "abc_123-XYZ")]
    public void TryExtractYouTubeVideoId_ValidInputs_ReturnsExpected11CharId(string input, string expectedId)
    {
        var extracted = _resolver.TryExtractYouTubeVideoId(input);

        Assert.Equal(expectedId, extracted);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-a-url")]
    [InlineData("short")]
    [InlineData("tooLongVideoId12345")]
    [InlineData("invalid!char")]
    [InlineData("https://example.com/video.mp4")]
    [InlineData("https://vimeo.com/123456789")]
    [InlineData("demo://testsrc")]
    [InlineData("https://www.youtube.com/watch?v=short")]
    [InlineData("https://www.youtube.com/watch?list=PL1234567890")]
    [InlineData("https://www.youtube.com/")]
    public void TryExtractYouTubeVideoId_InvalidInputs_ReturnsNull(string input)
    {
        var extracted = _resolver.TryExtractYouTubeVideoId(input);

        Assert.Null(extracted);
    }

    [Fact]
    public void DemoPresets_ContainsFourExpectedSyntheticSources()
    {
        var presets = _resolver.DemoPresets;

        Assert.Equal(4, presets.Count);
        var uris = presets.Select(p => p.Uri).ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.Contains("demo://testsrc", uris);
        Assert.Contains("demo://mandelbrot", uris);
        Assert.Contains("demo://life", uris);
        Assert.Contains("demo://waves", uris);

        Assert.All(presets, preset =>
        {
            Assert.False(string.IsNullOrWhiteSpace(preset.Id));
            Assert.False(string.IsNullOrWhiteSpace(preset.Name));
            Assert.False(string.IsNullOrWhiteSpace(preset.Description));
            Assert.StartsWith("demo://", preset.Uri, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Theory]
    [InlineData("demo://testsrc")]
    [InlineData("demo://mandelbrot")]
    [InlineData("demo://life")]
    [InlineData("demo://waves")]
    public async Task ResolveAsync_DemoPresets_ReturnSyntheticDemoVideoInfo(string demoUri)
    {
        var info = await _resolver.ResolveAsync(demoUri);

        Assert.True(info.IsSyntheticDemo);
        Assert.Equal("DemoLavfi", info.ResolverUsed);
        Assert.Equal(demoUri, info.SourceInput);
        Assert.False(string.IsNullOrWhiteSpace(info.Title));
        Assert.False(string.IsNullOrWhiteSpace(info.StreamUrl));
        Assert.False(info.HasAudio);
        Assert.Null(info.AudioStreamUrl);
        Assert.True(info.SourceWidth > 0);
        Assert.True(info.SourceHeight > 0);
    }

    [Theory]
    [InlineData("https://example.com/videos/sample.mp4")]
    [InlineData("http://localhost:8080/live/stream.m3u8")]
    public async Task ResolveAsync_DirectHttpUrls_ReturnDirectUrlVideoInfo(string directUrl)
    {
        var info = await _resolver.ResolveAsync(directUrl);

        Assert.False(info.IsSyntheticDemo);
        Assert.Equal("DirectUrl", info.ResolverUsed);
        Assert.Equal(directUrl, info.StreamUrl);
        Assert.Equal(directUrl, info.SourceInput);
        Assert.True(info.HasAudio);
        Assert.Equal(info.StreamUrl, info.AudioStreamUrl);
        Assert.False(string.IsNullOrWhiteSpace(info.Title));
        Assert.True(info.SourceWidth > 0);
        Assert.True(info.SourceHeight > 0);
    }
}
