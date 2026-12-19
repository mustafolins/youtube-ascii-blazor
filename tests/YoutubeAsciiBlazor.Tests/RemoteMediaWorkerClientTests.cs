using System.Net;
using System.Text;
using Xunit;
using YoutubeAsciiBlazor.Models;
using YoutubeAsciiBlazor.Services;

namespace YoutubeAsciiBlazor.Tests;

public class RemoteMediaWorkerClientTests
{
    [Fact]
    public async Task IsFfmpegAvailableAsync_ReturnsTrueOnHealthyWorkerResponse()
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        var stream = new RemoteMediaFrameStream(new SingleClientFactory(handler));

        bool available = await stream.IsFfmpegAvailableAsync();

        Assert.True(available);
        Assert.Equal("/health", handler.LastRequest?.RequestUri?.AbsolutePath);
    }

    [Fact]
    public async Task IsFfmpegAvailableAsync_ReturnsFalseOnUnhealthyWorkerResponse()
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        var stream = new RemoteMediaFrameStream(new SingleClientFactory(handler));

        bool available = await stream.IsFfmpegAvailableAsync();

        Assert.False(available);
    }

    [Fact]
    public async Task StreamFramesAsync_ReadsExactRgb24FramesWithSequentialTimestamps()
    {
        const int cols = 4;
        const int rows = 2;
        const int frameBytes = cols * rows * 3;

        byte[] payload = new byte[frameBytes * 2];
        Array.Fill(payload, (byte)10, 0, frameBytes);
        Array.Fill(payload, (byte)200, frameBytes, frameBytes);

        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(payload)
        });

        var remote = new RemoteMediaFrameStream(new SingleClientFactory(handler));
        var video = new VideoInfo(
            SourceInput: "demo://testsrc",
            Title: "Test",
            Author: "UnitTest",
            Duration: null,
            SourceWidth: 640,
            SourceHeight: 360,
            StreamUrl: "testsrc2=size=640x360:rate=20",
            IsSyntheticDemo: true,
            ResolverUsed: "DemoLavfi");

        var frames = new List<(byte FirstByte, TimeSpan Timestamp)>();
        await foreach (RawVideoFrame frame in remote.StreamFramesAsync(video, cols, rows, targetFps: 20, TimeSpan.FromSeconds(5)))
        {
            using (frame)
            {
                Assert.Equal(frameBytes, frame.Length);
                Assert.Equal(cols, frame.Columns);
                Assert.Equal(rows, frame.Rows);
                frames.Add((frame.Span[0], frame.Timestamp));
            }
        }

        Assert.Equal(2, frames.Count);
        Assert.Equal(10, frames[0].FirstByte);
        Assert.Equal(TimeSpan.FromSeconds(5.0), frames[0].Timestamp);
        Assert.Equal(200, frames[1].FirstByte);
        Assert.Equal(TimeSpan.FromMilliseconds(5050), frames[1].Timestamp);
        Assert.Equal(HttpMethod.Post, handler.LastRequest?.Method);
        Assert.Equal("/frames", handler.LastRequest?.RequestUri?.AbsolutePath);
    }

    [Fact]
    public async Task RemoteAudioTranscoder_CopiesMp3BytesFromMediaWorker()
    {
        byte[] expectedMp3 = Encoding.ASCII.GetBytes("ID3-MOCK-MP3-STREAM-BYTES");
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(expectedMp3)
        });

        var transcoder = new RemoteAudioTranscoder(new SingleClientFactory(handler));
        var video = new VideoInfo(
            SourceInput: "https://example.com/video.mp4",
            Title: "Sample",
            Author: "UnitTest",
            Duration: TimeSpan.FromSeconds(30),
            SourceWidth: 640,
            SourceHeight: 360,
            StreamUrl: "https://example.com/video.mp4",
            IsSyntheticDemo: false,
            ResolverUsed: "DirectUrl",
            AudioStreamUrl: "https://example.com/audio.m4a");

        using var output = new MemoryStream();
        await transcoder.StreamMp3Async(video, TimeSpan.FromSeconds(4.2), output);

        Assert.Equal(expectedMp3, output.ToArray());
        Assert.Equal(HttpMethod.Post, handler.LastRequest?.Method);
        Assert.Equal("/audio", handler.LastRequest?.RequestUri?.AbsolutePath);
    }

    private sealed class SingleClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false)
        {
            BaseAddress = new Uri("http://mediaworker")
        };
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public HttpRequestMessage? LastRequest { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            return Task.FromResult(responder(request));
        }
    }
}
