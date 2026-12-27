using System.Buffers.Binary;
using System.Net;
using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using Xunit;
using YoutubeAsciiBlazor.MediaWorker.Models;
using YoutubeAsciiBlazor.MediaWorker.Services;
using YoutubeAsciiBlazor.Models;
using YoutubeAsciiBlazor.Services;

namespace YoutubeAsciiBlazor.Tests.Services;

public sealed class RedisFrameBufferStoreTests
{
    [Fact]
    public void SerializeAndTryDeserialize_RoundTripsBufferedRawFrame()
    {
        byte[] rgb = [10, 20, 30, 40, 50, 60, 70, 80, 90, 100, 110, 120];
        var original = new BufferedRawFrame(
            FrameIndex: 42,
            Columns: 2,
            Rows: 2,
            Timestamp: TimeSpan.FromMilliseconds(1234.5),
            Rgb24Bytes: rgb);

        byte[] serialized = RedisFrameBufferStore.Serialize(original);
        bool ok = RedisFrameBufferStore.TryDeserialize(serialized, out BufferedRawFrame? decoded);

        Assert.True(ok);
        Assert.NotNull(decoded);
        Assert.Equal(28 + rgb.Length, serialized.Length);
        Assert.Equal(original.FrameIndex, decoded.FrameIndex);
        Assert.Equal(original.Columns, decoded.Columns);
        Assert.Equal(original.Rows, decoded.Rows);
        Assert.Equal(original.Timestamp, decoded.Timestamp);
        Assert.Equal(original.Rgb24Bytes, decoded.Rgb24Bytes);
    }

    [Fact]
    public void TryDeserialize_RejectsMalformedPayloads()
    {
        // Empty and too-short payloads
        Assert.False(RedisFrameBufferStore.TryDeserialize([], out BufferedRawFrame? decoded));
        Assert.Null(decoded);
        Assert.False(RedisFrameBufferStore.TryDeserialize(new byte[27], out decoded));
        Assert.Null(decoded);

        // Valid baseline frame to corrupt
        var valid = new BufferedRawFrame(1, 2, 1, TimeSpan.FromSeconds(1), [1, 2, 3, 4, 5, 6]);
        byte[] baseline = RedisFrameBufferStore.Serialize(valid);

        // Truncated payload (declared length > actual remaining bytes)
        Assert.False(RedisFrameBufferStore.TryDeserialize(baseline.AsSpan(0, baseline.Length - 1), out decoded));
        Assert.Null(decoded);

        // Trailing extra byte (declared length < actual remaining bytes)
        byte[] withExtra = [.. baseline, 0xFF];
        Assert.False(RedisFrameBufferStore.TryDeserialize(withExtra, out decoded));
        Assert.Null(decoded);

        // Negative frame index
        byte[] negativeIndex = (byte[])baseline.Clone();
        BinaryPrimitives.WriteInt64LittleEndian(negativeIndex.AsSpan(0, 8), -1);
        Assert.False(RedisFrameBufferStore.TryDeserialize(negativeIndex, out decoded));
        Assert.Null(decoded);

        // Zero columns
        byte[] zeroCols = (byte[])baseline.Clone();
        BinaryPrimitives.WriteInt32LittleEndian(zeroCols.AsSpan(8, 4), 0);
        Assert.False(RedisFrameBufferStore.TryDeserialize(zeroCols, out decoded));
        Assert.Null(decoded);

        // Negative rows
        byte[] negativeRows = (byte[])baseline.Clone();
        BinaryPrimitives.WriteInt32LittleEndian(negativeRows.AsSpan(12, 4), -4);
        Assert.False(RedisFrameBufferStore.TryDeserialize(negativeRows, out decoded));
        Assert.Null(decoded);

        // Negative byte length
        byte[] negativeLen = (byte[])baseline.Clone();
        BinaryPrimitives.WriteInt32LittleEndian(negativeLen.AsSpan(24, 4), -3);
        Assert.False(RedisFrameBufferStore.TryDeserialize(negativeLen, out decoded));
        Assert.Null(decoded);
    }

    [Fact]
    public async Task RedisFrameBufferStore_EnqueueDequeueCountClearAndTtl_WorkAgainstRedisDatabase()
    {
        var dbStub = new StubRedisDatabase();
        var ttl = TimeSpan.FromSeconds(90);
        var store = new RedisFrameBufferStore(
            dbStub.CreateMultiplexer(),
            Options.Create(new FrameBufferOptions { EntryTtl = ttl }));

        Assert.True(store.IsDistributed);
        Assert.Equal(0, await store.GetBufferedCountAsync("sess-1"));
        Assert.Null(await store.TryDequeueAsync("sess-1"));

        var frame0 = new BufferedRawFrame(0, 2, 1, TimeSpan.Zero, [1, 2, 3, 4, 5, 6]);
        var frame1 = new BufferedRawFrame(1, 2, 1, TimeSpan.FromMilliseconds(50), [7, 8, 9, 10, 11, 12]);

        await store.EnqueueAsync("sess-1", frame0);
        await store.EnqueueAsync("sess-1", frame1);

        Assert.Equal(2, await store.GetBufferedCountAsync("sess-1"));
        Assert.True(dbStub.Expirations.TryGetValue("ascii:buf:sess-1", out TimeSpan? recordedTtl));
        Assert.Equal(ttl, recordedTtl);

        BufferedRawFrame? popped0 = await store.TryDequeueAsync("sess-1");
        Assert.NotNull(popped0);
        Assert.Equal(0, popped0.FrameIndex);
        Assert.Equal(frame0.Rgb24Bytes, popped0.Rgb24Bytes);
        Assert.Equal(1, await store.GetBufferedCountAsync("sess-1"));

        // Clear removes remaining frames
        await store.ClearAsync("sess-1");
        Assert.Equal(0, await store.GetBufferedCountAsync("sess-1"));
        Assert.Null(await store.TryDequeueAsync("sess-1"));
    }

    [Fact]
    public async Task RedisFrameBufferStore_SkipsCorruptRedisEntriesGracefully()
    {
        var dbStub = new StubRedisDatabase();
        var store = new RedisFrameBufferStore(dbStub.CreateMultiplexer());

        dbStub.SeedRawEntry("ascii:buf:corrupt", [1, 2, 3]);
        var validFrame = new BufferedRawFrame(5, 1, 1, TimeSpan.FromSeconds(2), [255, 128, 0]);
        await store.EnqueueAsync("corrupt", validFrame);

        BufferedRawFrame? dequeued = await store.TryDequeueAsync("corrupt");

        Assert.NotNull(dequeued);
        Assert.Equal(5, dequeued.FrameIndex);
        Assert.Equal(validFrame.Rgb24Bytes, dequeued.Rgb24Bytes);
    }

    [Fact]
    public async Task RedisFrameBufferStore_TransientRedisException_UsesBoundedFallbackQueueWithoutCrashing()
    {
        var dbStub = new StubRedisDatabase { SimulateOutage = true };
        var store = new RedisFrameBufferStore(
            dbStub.CreateMultiplexer(),
            Options.Create(new FrameBufferOptions()),
            logger: null,
            maxFallbackFrames: 2);

        var frame0 = new BufferedRawFrame(0, 1, 1, TimeSpan.Zero, [1, 1, 1]);
        var frame1 = new BufferedRawFrame(1, 1, 1, TimeSpan.FromMilliseconds(50), [2, 2, 2]);
        var frame2 = new BufferedRawFrame(2, 1, 1, TimeSpan.FromMilliseconds(100), [3, 3, 3]);

        // Enqueue 3 frames while Redis is down; bounded capacity 2 drops oldest (frame0)
        await store.EnqueueAsync("sess-fallback", frame0);
        await store.EnqueueAsync("sess-fallback", frame1);
        await store.EnqueueAsync("sess-fallback", frame2);

        Assert.Equal(2, await store.GetBufferedCountAsync("sess-fallback"));

        // Dequeue while Redis is still down returns frame1
        BufferedRawFrame? first = await store.TryDequeueAsync("sess-fallback");
        Assert.NotNull(first);
        Assert.Equal(1, first.FrameIndex);
        Assert.Equal(1, await store.GetBufferedCountAsync("sess-fallback"));

        // Redis recovers; remaining fallback frame2 still drains cleanly when Redis list is empty
        dbStub.SimulateOutage = false;
        Assert.Equal(1, await store.GetBufferedCountAsync("sess-fallback"));

        BufferedRawFrame? second = await store.TryDequeueAsync("sess-fallback");
        Assert.NotNull(second);
        Assert.Equal(2, second.FrameIndex);
        Assert.Equal(0, await store.GetBufferedCountAsync("sess-fallback"));

        // Clear during Redis outage clears fallback without throwing
        dbStub.SimulateOutage = true;
        await store.EnqueueAsync("sess-fallback", frame0);
        Assert.Equal(1, await store.GetBufferedCountAsync("sess-fallback"));
        await store.ClearAsync("sess-fallback");
        Assert.Equal(0, await store.GetBufferedCountAsync("sess-fallback"));
    }

    [Fact]
    public async Task InMemoryFrameBufferStore_EnqueueDequeueCountAndClear_BehaveAsIsolatedFifoQueues()
    {
        var store = new InMemoryFrameBufferStore();

        Assert.False(store.IsDistributed);
        Assert.Equal(0, await store.GetBufferedCountAsync("a"));
        Assert.Null(await store.TryDequeueAsync("a"));

        var f0 = new BufferedRawFrame(0, 2, 2, TimeSpan.Zero, new byte[12]);
        var f1 = new BufferedRawFrame(1, 2, 2, TimeSpan.FromMilliseconds(50), new byte[12]);
        var other = new BufferedRawFrame(0, 2, 2, TimeSpan.FromSeconds(1), new byte[12]);

        await store.EnqueueAsync("a", f0);
        await store.EnqueueAsync("a", f1);
        await store.EnqueueAsync("b", other);

        Assert.Equal(2, await store.GetBufferedCountAsync("a"));
        Assert.Equal(1, await store.GetBufferedCountAsync("b"));

        Assert.Equal(0, (await store.TryDequeueAsync("a"))?.FrameIndex);
        Assert.Equal(1, await store.GetBufferedCountAsync("a"));

        await store.ClearAsync("a");
        Assert.Equal(0, await store.GetBufferedCountAsync("a"));
        Assert.Null(await store.TryDequeueAsync("a"));

        // Buffer "b" remains intact
        Assert.Equal(1, await store.GetBufferedCountAsync("b"));
        Assert.Equal(TimeSpan.FromSeconds(1), (await store.TryDequeueAsync("b"))?.Timestamp);
    }

    [Theory]
    [InlineData(0.5, -1.0, -2.0, 5, 2.0, 0.0, 0.0, 15)]
    [InlineData(60.0, 10.0, 9.0, 180, 30.0, 5.0, 5.0, 180)]
    [InlineData(3.0, 4.5, 4.0, 15, 3.0, 3.0, 3.0, 15)]
    [InlineData(15.0, 0.75, 0.5, 120, 15.0, 0.75, 0.5, 120)]
    public void FrameBufferOptions_Normalized_ClampsAllBounds(
        double targetIn,
        double preRollIn,
        double resumeIn,
        int ttlSecondsIn,
        double expectedTarget,
        double expectedPreRoll,
        double expectedResume,
        int expectedTtlSeconds)
    {
        var normalized = new FrameBufferOptions
        {
            TargetBufferSeconds = targetIn,
            PreRollSeconds = preRollIn,
            ResumeBufferSeconds = resumeIn,
            EntryTtl = TimeSpan.FromSeconds(ttlSecondsIn)
        }.Normalized();

        Assert.Equal(expectedTarget, normalized.TargetBufferSeconds);
        Assert.Equal(expectedPreRoll, normalized.PreRollSeconds);
        Assert.Equal(expectedResume, normalized.ResumeBufferSeconds);
        Assert.Equal(TimeSpan.FromSeconds(expectedTtlSeconds), normalized.EntryTtl);
    }

    [Fact]
    public void BuildFrameArguments_VodWithRealTimePacingFalse_OmitsRealTimeFlag()
    {
        var request = new FrameStreamRequest(
            StreamUrl: "https://example.com/vod.mp4",
            IsSyntheticDemo: false,
            Columns: 120,
            Rows: 36,
            TargetFps: 24,
            StartOffsetSeconds: 10,
            RealTimePacing: false);

        IReadOnlyList<string> args = FfmpegMediaService.BuildFrameArguments(request);

        Assert.DoesNotContain("-re", args);
        Assert.Contains("-i", args);
        Assert.Contains("https://example.com/vod.mp4", args);
    }

    [Fact]
    public void BuildFrameArguments_SyntheticDemoWithRealTimePacingFalse_StillIncludesRealTimeFlag()
    {
        var request = new FrameStreamRequest(
            StreamUrl: "testsrc2=size=640x360:rate=20",
            IsSyntheticDemo: true,
            Columns: 120,
            Rows: 36,
            TargetFps: 20,
            RealTimePacing: false);

        IReadOnlyList<string> args = FfmpegMediaService.BuildFrameArguments(request);

        Assert.Contains("-re", args);
    }

    [Theory]
    [InlineData(false, 120.0, false)]
    [InlineData(false, null, true)]
    [InlineData(true, null, true)]
    [InlineData(true, 60.0, true)]
    public async Task RemoteMediaFrameStream_SendsExpectedRealTimePacingFlag(
        bool isSyntheticDemo,
        double? durationSeconds,
        bool expectedRealTimePacing)
    {
        string? capturedBody = null;
        var handler = new CapturingHttpMessageHandler(async request =>
        {
            capturedBody = await request.Content!.ReadAsStringAsync();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([])
            };
        });

        var remote = new RemoteMediaFrameStream(new SingleClientFactory(handler));
        var video = new VideoInfo(
            SourceInput: isSyntheticDemo ? "demo://testsrc" : "https://example.com/v.mp4",
            Title: "Test",
            Author: "Author",
            Duration: durationSeconds is { } d ? TimeSpan.FromSeconds(d) : null,
            SourceWidth: 640,
            SourceHeight: 360,
            StreamUrl: isSyntheticDemo ? "testsrc2=size=640x360:rate=20" : "https://example.com/v.mp4",
            IsSyntheticDemo: isSyntheticDemo,
            ResolverUsed: isSyntheticDemo ? "DemoLavfi" : "DirectUrl");

        await foreach (RawVideoFrame frame in remote.StreamFramesAsync(video, columns: 4, rows: 2, targetFps: 20, TimeSpan.Zero))
        {
            frame.Dispose();
        }

        Assert.NotNull(capturedBody);
        using JsonDocument doc = JsonDocument.Parse(capturedBody);
        Assert.True(doc.RootElement.TryGetProperty("realTimePacing", out JsonElement pacingElement));
        Assert.Equal(expectedRealTimePacing, pacingElement.GetBoolean());
    }

    internal sealed class StubRedisDatabase
    {
        private readonly Dictionary<string, LinkedList<byte[]>> _lists = new(StringComparer.Ordinal);
        public Dictionary<string, TimeSpan?> Expirations { get; } = new(StringComparer.Ordinal);
        public bool SimulateOutage { get; set; }

        public void SeedRawEntry(string key, byte[] payload)
        {
            if (!_lists.TryGetValue(key, out LinkedList<byte[]>? list))
            {
                list = new LinkedList<byte[]>();
                _lists[key] = list;
            }

            list.AddLast(payload);
        }

        public IConnectionMultiplexer CreateMultiplexer()
        {
            var dbProxy = DispatchProxy.Create<IDatabase, DatabaseDispatchProxy>();
            ((DatabaseDispatchProxy)(object)dbProxy).Owner = this;

            var muxProxy = DispatchProxy.Create<IConnectionMultiplexer, MultiplexerDispatchProxy>();
            ((MultiplexerDispatchProxy)(object)muxProxy).Database = dbProxy;
            return muxProxy;
        }

        internal object? HandleDatabaseCall(MethodInfo targetMethod, object?[]? args)
        {
            if (SimulateOutage)
            {
                throw new RedisException("Simulated transient Redis connection failure.");
            }

            string key = ((RedisKey)args![0]!).ToString();

            switch (targetMethod.Name)
            {
                case nameof(IDatabase.ListRightPushAsync):
                {
                    byte[] payload = (byte[]?)(RedisValue)args[1]! ?? [];
                    if (!_lists.TryGetValue(key, out LinkedList<byte[]>? list))
                    {
                        list = new LinkedList<byte[]>();
                        _lists[key] = list;
                    }

                    list.AddLast(payload);
                    return Task.FromResult<long>(list.Count);
                }

                case nameof(IDatabase.ListLeftPopAsync):
                {
                    if (_lists.TryGetValue(key, out LinkedList<byte[]>? list) && list.First is not null)
                    {
                        byte[] payload = list.First.Value;
                        list.RemoveFirst();
                        return Task.FromResult<RedisValue>(payload);
                    }

                    return Task.FromResult(RedisValue.Null);
                }

                case nameof(IDatabase.ListLengthAsync):
                {
                    long count = _lists.TryGetValue(key, out LinkedList<byte[]>? list) ? list.Count : 0;
                    return Task.FromResult(count);
                }

                case nameof(IDatabase.KeyExpireAsync):
                {
                    TimeSpan? expiry = (TimeSpan?)args[1];
                    Expirations[key] = expiry;
                    return Task.FromResult(true);
                }

                case nameof(IDatabase.KeyDeleteAsync):
                {
                    bool removed = _lists.Remove(key);
                    Expirations.Remove(key);
                    return Task.FromResult(removed);
                }

                default:
                    throw new NotSupportedException($"Unexpected IDatabase call: {targetMethod.Name}");
            }
        }
    }

    public class MultiplexerDispatchProxy : DispatchProxy
    {
        internal IDatabase Database { get; set; } = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod?.Name == nameof(IConnectionMultiplexer.GetDatabase)
                ? Database
                : throw new NotSupportedException($"Unexpected IConnectionMultiplexer call: {targetMethod?.Name}");
    }

    public class DatabaseDispatchProxy : DispatchProxy
    {
        internal StubRedisDatabase Owner { get; set; } = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            Owner.HandleDatabaseCall(targetMethod!, args);
    }

    private sealed class SingleClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false)
        {
            BaseAddress = new Uri("http://mediaworker")
        };
    }

    private sealed class CapturingHttpMessageHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            responder(request);
    }
}
