using Xunit;
using YoutubeAsciiBlazor.Models;
using YoutubeAsciiBlazor.Services;

namespace YoutubeAsciiBlazor.Tests;

public class SourceInputClassifierTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("ytsearch:")]
    [InlineData("ytsearch:   ")]
    [InlineData("search:   ")]
    [InlineData("?   ")]
    public void Classify_EmptyOrBlankInputs_ReturnsEmpty(string? input)
    {
        ClassifiedSourceInput result = SourceInputClassifier.Classify(input);

        Assert.Equal(SourceInputKind.Empty, result.Kind);
        Assert.False(result.IsSearch);
        Assert.Equal(string.Empty, result.NormalizedValue);
    }

    [Theory]
    [InlineData("demo://testsrc")]
    [InlineData("  demo://waves  ")]
    [InlineData("DEMO://mandelbrot")]
    [InlineData("demo://unknown-preset")]
    public void Classify_DemoUris_AlwaysReturnsDemoUri(string input)
    {
        ClassifiedSourceInput result = SourceInputClassifier.Classify(input);

        Assert.Equal(SourceInputKind.DemoUri, result.Kind);
        Assert.False(result.IsSearch);
        Assert.Equal(input.Trim(), result.NormalizedValue);
    }

    [Theory]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://youtube.com/watch?v=aqz-KE-bpKQ&t=42s")]
    [InlineData("http://m.youtube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://music.youtube.com/watch?v=FtutLA63Cp8")]
    [InlineData("https://youtu.be/dQw4w9WgXcQ")]
    [InlineData("https://www.youtube.com/shorts/dQw4w9WgXcQ")]
    [InlineData("https://www.youtube.com/embed/dQw4w9WgXcQ")]
    [InlineData("https://www.youtube.com/live/aqz-KE-bpKQ")]
    [InlineData("youtube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("youtu.be/FtutLA63Cp8")]
    public void Classify_YouTubeUrls_ReturnsYouTubeUrl(string input)
    {
        ClassifiedSourceInput result = SourceInputClassifier.Classify(input);

        Assert.Equal(SourceInputKind.YouTubeUrl, result.Kind);
        Assert.False(result.IsSearch);
        Assert.Equal(input.Trim(), result.NormalizedValue);
    }

    [Theory]
    [InlineData("https://example.com/videos/sample.mp4")]
    [InlineData("http://localhost:8080/live/stream.m3u8")]
    [InlineData("https://www.youtube.com/")]
    [InlineData("https://www.youtube.com/watch?list=PL1234567890")]
    [InlineData("https://vimeo.com/123456789")]
    public void Classify_DirectOrNonVideoHttpUrls_ReturnsDirectHttpUrlAndNeverSearches(string input)
    {
        ClassifiedSourceInput result = SourceInputClassifier.Classify(input);

        Assert.Equal(SourceInputKind.DirectHttpUrl, result.Kind);
        Assert.False(result.IsSearch);
        Assert.Equal(input.Trim(), result.NormalizedValue);
    }

    [Theory]
    [InlineData("programming")]
    [InlineData("synthesizer")]
    [InlineData("documentary")]
    [InlineData("interstella")]
    [InlineData("Programming")]
    [InlineData("Synthesizer")]
    [InlineData("DOCUMENTARY")]
    public void Classify_UniformCaseElevenLetterWords_RoutesDirectlyToSearchQuery(string input)
    {
        ClassifiedSourceInput result = SourceInputClassifier.Classify(input);

        Assert.Equal(SourceInputKind.SearchQuery, result.Kind);
        Assert.True(result.IsSearch);
        Assert.Equal(input.Trim(), result.NormalizedValue);
    }

    [Theory]
    [InlineData("dQw4w9WgXcQ")]
    [InlineData("  aqz-KE-bpKQ  ")]
    [InlineData("FtutLA63Cp8")]
    [InlineData("abc_123-XYZ")]
    [InlineData("J---aiyznGQ")]
    [InlineData("lofi-hiphop")]
    public void Classify_MixedCaseOrSymbolElevenCharTokens_ReturnsRawYouTubeVideoId(string input)
    {
        ClassifiedSourceInput result = SourceInputClassifier.Classify(input);

        Assert.Equal(SourceInputKind.RawYouTubeVideoId, result.Kind);
        Assert.False(result.IsSearch);
        Assert.Equal(input.Trim(), result.NormalizedValue);
    }

    [Theory]
    [InlineData("ytsearch:dQw4w9WgXcQ", "dQw4w9WgXcQ")]
    [InlineData("YTSEARCH:  bad apple  ", "bad apple")]
    [InlineData("search:https://youtu.be/dQw4w9WgXcQ", "https://youtu.be/dQw4w9WgXcQ")]
    [InlineData("SEARCH:demo://testsrc", "demo://testsrc")]
    [InlineData("? programming", "programming")]
    [InlineData("? dQw4w9WgXcQ", "dQw4w9WgXcQ")]
    public void Classify_ExplicitSearchPrefixes_ForcesExplicitSearchAndStripsPrefix(
        string input,
        string expectedQuery)
    {
        ClassifiedSourceInput result = SourceInputClassifier.Classify(input);

        Assert.Equal(SourceInputKind.ExplicitSearch, result.Kind);
        Assert.True(result.IsSearch);
        Assert.Equal(expectedQuery, result.NormalizedValue);
    }

    [Theory]
    [InlineData("bad apple")]
    [InlineData("lofi")]
    [InlineData("cats")]
    [InlineData("synthwave 1984")]
    [InlineData("C# Blazor tutorial")]
    public void Classify_FreeTextQueries_ReturnsSearchQuery(string input)
    {
        ClassifiedSourceInput result = SourceInputClassifier.Classify(input);

        Assert.Equal(SourceInputKind.SearchQuery, result.Kind);
        Assert.True(result.IsSearch);
        Assert.Equal(input.Trim(), result.NormalizedValue);
    }

    [Theory]
    [InlineData("dQw4w9WgXcQ", true)]
    [InlineData("aqz-KE-bpKQ", true)]
    [InlineData("short", false)]
    [InlineData("tooLongVideoId123", false)]
    [InlineData("invalid!chr", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsValidYouTubeVideoId_ValidatesStrictElevenCharPattern(string? candidate, bool expected)
    {
        Assert.Equal(expected, SourceInputClassifier.IsValidYouTubeVideoId(candidate));
    }
}
