using Xunit;
using YoutubeAsciiBlazor.Models;
using YoutubeAsciiBlazor.Services;

namespace YoutubeAsciiBlazor.Tests;

public class AudioStreamRegistryTests
{
    private static VideoInfo CreateVideo(string title, string? audioStreamUrl, string? audioContentType = null) => new(
        SourceInput: "https://example.com/video",
        Title: title,
        Author: "Test Author",
        Duration: TimeSpan.FromMinutes(2),
        SourceWidth: 1280,
        SourceHeight: 720,
        StreamUrl: "https://example.com/video.mp4",
        IsSyntheticDemo: false,
        ResolverUsed: "DirectUrl",
        HttpHeaders: null,
        AudioStreamUrl: audioStreamUrl,
        AudioContentType: audioContentType);

    [Fact]
    public void Register_ThenTryGet_ReturnsRegisteredVideoInfo()
    {
        var registry = new AudioStreamRegistry();
        var video = CreateVideo("Sample Video", "https://example.com/audio.m4a", "audio/mp4");

        registry.Register("token-1", video);

        var found = registry.TryGet("token-1", out var resolved);

        Assert.True(found);
        Assert.Same(video, resolved);
        Assert.True(resolved!.HasAudio);
    }

    [Fact]
    public void Register_ExistingToken_OverwritesPreviousVideoInfo()
    {
        var registry = new AudioStreamRegistry();
        var first = CreateVideo("First Video", "https://example.com/audio1.m4a", "audio/mp4");
        var second = CreateVideo("Second Video", "https://example.com/audio2.webm", "audio/webm");

        registry.Register("session-abc", first);
        registry.Register("session-abc", second);

        var found = registry.TryGet("session-abc", out var resolved);

        Assert.True(found);
        Assert.Same(second, resolved);
        Assert.Equal("Second Video", resolved!.Title);
        Assert.Equal("https://example.com/audio2.webm", resolved.AudioStreamUrl);
    }

    [Fact]
    public void Unregister_RemovesRegisteredToken()
    {
        var registry = new AudioStreamRegistry();
        var video = CreateVideo("Removable Video", "https://example.com/audio.m4a", "audio/mp4");

        registry.Register("token-remove", video);
        registry.Unregister("token-remove");

        var found = registry.TryGet("token-remove", out var resolved);

        Assert.False(found);
        Assert.Null(resolved);
    }

    [Fact]
    public void TryGet_MissingToken_ReturnsFalseAndNull()
    {
        var registry = new AudioStreamRegistry();

        var found = registry.TryGet("does-not-exist", out var resolved);

        Assert.False(found);
        Assert.Null(resolved);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\r\n")]
    public void BlankOrWhitespaceTokens_AreSafelyIgnored(string token)
    {
        var registry = new AudioStreamRegistry();
        var video = CreateVideo("Ignored Video", "https://example.com/audio.m4a", "audio/mp4");

        registry.Register(token, video);
        var found = registry.TryGet(token, out var resolved);
        registry.Unregister(token);

        Assert.False(found);
        Assert.Null(resolved);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("https://example.com/audio.m4a", true)]
    public void VideoInfo_HasAudio_ReflectsAudioStreamUrlPresence(string? audioStreamUrl, bool expectedHasAudio)
    {
        var video = CreateVideo("Audio Check", audioStreamUrl);

        Assert.Equal(expectedHasAudio, video.HasAudio);
    }
}
