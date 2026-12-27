using System.Buffers;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using YoutubeAsciiBlazor.Models;
using YoutubeAsciiBlazor.Services;

namespace YoutubeAsciiBlazor.Tests.Services;

public sealed class AsciiPlaybackSessionTests
{
    private static VideoInfo CreateVideo(
        bool isDemo = false,
        bool hasAudio = true,
        TimeSpan? duration = null) =>
        new(
            SourceInput: isDemo ? "demo://testsrc" : "https://www.youtube.com/watch?v=dQw4w9WgXcQ",
            Title: "Test Video",
            Author: "Tester",
            Duration: duration ?? (isDemo ? null : TimeSpan.FromSeconds(120)),
            SourceWidth: 640,
            SourceHeight: 360,
            StreamUrl: isDemo ? "testsrc2" : "https://cdn.example.com/video.mp4",
            IsSyntheticDemo: isDemo,
            ResolverUsed: isDemo ? "DemoLavfi" : "YoutubeExplode",
            AudioStreamUrl: hasAudio ? "https://cdn.example.com/audio.m4a" : null);

    private static RawVideoFrame CreateRawFrame(int cols, int rows, TimeSpan timestamp, byte fill = 128)
    {
        int len = cols * rows * 3;
        byte[] buf = ArrayPool<byte>.Shared.Rent(len);
        Array.Fill(buf, fill, 0, len);
        return new RawVideoFrame(buf, len, cols, rows, timestamp);
    }

    [Fact]
    public async Task StartAsync_ResolvesStreamsFramesRegistersAudioAndTransitionsToEnded()
    {
        var registry = new AudioStreamRegistry();
        var resolver = new StubResolver((_, _) => Task.FromResult(CreateVideo(hasAudio: true)));
        var frames = new StubFrameStream((_, cols, rows, _, offset, _) =>
            YieldFramesAsync(
                [
                    CreateRawFrame(cols, rows, offset + TimeSpan.FromMilliseconds(50)),
                    CreateRawFrame(cols, rows, offset + TimeSpan.FromMilliseconds(100))
                ]));

        await using var session = new AsciiPlaybackSession(
            resolver,
            frames,
            new AsciiConverter(),
            NullLogger<AsciiPlaybackSession>.Instance,
            registry);

        var statuses = new List<PlaybackStatus>();
        var endedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var renderedFrames = new List<AsciiFrame>();

        session.OnTelemetryChangedAsync += t =>
        {
            lock (statuses)
            {
                statuses.Add(t.Status);
            }
            if (t.Status == PlaybackStatus.Ended)
            {
                endedTcs.TrySetResult();
            }
            return Task.CompletedTask;
        };
        session.OnFrameAsync += f =>
        {
            lock (renderedFrames)
            {
                renderedFrames.Add(f);
            }
            return Task.CompletedTask;
        };

        await session.StartAsync(
            "https://www.youtube.com/watch?v=dQw4w9WgXcQ",
            new AsciiRenderOptions { Columns = 40, TargetFps = 15 },
            TimeSpan.FromSeconds(5));

        await endedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(registry.TryGet(session.AudioToken, out VideoInfo? registered));
        Assert.Equal("Test Video", registered!.Title);
        Assert.Contains(PlaybackStatus.Resolving, statuses);
        Assert.Contains(PlaybackStatus.Streaming, statuses);
        Assert.Equal(PlaybackStatus.Ended, session.Telemetry.Status);
        Assert.NotNull(session.LatestFrame);
        Assert.True(session.Telemetry.FramesRendered >= 1);
        Assert.Equal(TimeSpan.FromSeconds(5), frames.LastStartOffset);
    }

    [Fact]
    public async Task StartAsync_VideoWithoutAudio_UnregistersAudioToken()
    {
        var registry = new AudioStreamRegistry();
        var resolver = new StubResolver((_, _) => Task.FromResult(CreateVideo(isDemo: true, hasAudio: false)));
        var endedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var frames = new StubFrameStream((_, cols, rows, _, _, _) =>
            YieldFramesAsync([CreateRawFrame(cols, rows, TimeSpan.Zero)]));

        await using var session = new AsciiPlaybackSession(
            resolver,
            frames,
            new AsciiConverter(),
            NullLogger<AsciiPlaybackSession>.Instance,
            registry);

        registry.Register(session.AudioToken, CreateVideo(hasAudio: true));
        session.OnTelemetryChangedAsync += t =>
        {
            if (t.Status == PlaybackStatus.Ended) endedTcs.TrySetResult();
            return Task.CompletedTask;
        };

        await session.StartAsync("demo://testsrc");
        await endedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(registry.TryGet(session.AudioToken, out _));
    }

    [Fact]
    public async Task StartAsync_ResolverThrowsAndCancels_TransitionsToErrorAndIdle()
    {
        var errorResolver = new StubResolver((_, _) => throw new InvalidOperationException("boom"));
        await using var errSession = new AsciiPlaybackSession(
            errorResolver,
            new StubFrameStream(),
            new AsciiConverter(),
            NullLogger<AsciiPlaybackSession>.Instance);

        await errSession.StartAsync("https://example.com/bad.mp4");
        Assert.Equal(PlaybackStatus.Error, errSession.Telemetry.Status);
        Assert.Equal("boom", errSession.Telemetry.ErrorMessage);

        var cancelResolver = new StubResolver((_, _) => throw new OperationCanceledException());
        await using var cancelSession = new AsciiPlaybackSession(
            cancelResolver,
            new StubFrameStream(),
            new AsciiConverter(),
            NullLogger<AsciiPlaybackSession>.Instance);

        await cancelSession.StartAsync("https://example.com/cancel.mp4");
        Assert.Equal(PlaybackStatus.Idle, cancelSession.Telemetry.Status);
    }

    [Fact]
    public async Task StartAsync_WithoutFrameSubscriberAndManyFrames_ComputesRollingAveragesAndFps()
    {
        var resolver = new StubResolver((_, _) => Task.FromResult(CreateVideo(isDemo: true, hasAudio: false)));
        var endedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var frames = new StubFrameStream((_, cols, rows, _, _, ct) =>
            YieldDelayedFramesAsync(cols, rows, count: 35, delayMs: 10, ct));

        await using var session = new AsciiPlaybackSession(
            resolver,
            frames,
            new AsciiConverter(),
            NullLogger<AsciiPlaybackSession>.Instance);

        bool sawPeriodicTelemetry = false;
        session.OnTelemetryChangedAsync += t =>
        {
            if (t.Status == PlaybackStatus.Streaming && t.FramesRendered > 1)
            {
                sawPeriodicTelemetry = true;
            }
            if (t.Status == PlaybackStatus.Ended)
            {
                endedTcs.TrySetResult();
            }
            return Task.CompletedTask;
        };

        await session.StartAsync("demo://testsrc", new AsciiRenderOptions { Columns = 40, TargetFps = 30 });
        await endedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(sawPeriodicTelemetry);
        Assert.Equal(35, session.Telemetry.FramesRendered);
        Assert.Equal(0, session.Telemetry.FramesDropped);
    }

    [Fact]
    public async Task StreamingLoop_SlowFrameSubscriber_DropsBackpressureFramesAndSwallowsSubscriberErrors()
    {
        var resolver = new StubResolver((_, _) => Task.FromResult(CreateVideo(isDemo: true, hasAudio: false)));
        var endedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var frames = new StubFrameStream((_, cols, rows, _, _, _) =>
            YieldFramesAsync(
                [
                    CreateRawFrame(cols, rows, TimeSpan.FromMilliseconds(33)),
                    CreateRawFrame(cols, rows, TimeSpan.FromMilliseconds(66)),
                    CreateRawFrame(cols, rows, TimeSpan.FromMilliseconds(99)),
                    CreateRawFrame(cols, rows, TimeSpan.FromMilliseconds(132))
                ]));

        await using var session = new AsciiPlaybackSession(
            resolver,
            frames,
            new AsciiConverter(),
            NullLogger<AsciiPlaybackSession>.Instance);

        int telemetryCalls = 0;
        session.OnTelemetryChangedAsync += t =>
        {
            telemetryCalls++;
            if (t.Status == PlaybackStatus.Ended)
            {
                endedTcs.TrySetResult();
                return Task.CompletedTask;
            }
            if (telemetryCalls == 1)
            {
                throw new OperationCanceledException();
            }
            if (telemetryCalls == 2)
            {
                throw new InvalidOperationException("telemetry subscriber error");
            }
            return Task.CompletedTask;
        };

        int frameCalls = 0;
        session.OnFrameAsync += async _ =>
        {
            int idx = Interlocked.Increment(ref frameCalls);
            if (idx == 1)
            {
                await gate.Task;
                throw new InvalidOperationException("frame subscriber error");
            }
        };

        await session.StartAsync("demo://testsrc", new AsciiRenderOptions { Columns = 40 });
        await endedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        gate.TrySetResult();

        Assert.True(session.Telemetry.FramesDropped >= 1);
    }

    [Fact]
    public async Task StreamingLoop_StreamThrowsException_TransitionsToError()
    {
        var resolver = new StubResolver((_, _) => Task.FromResult(CreateVideo(hasAudio: false)));
        var errTcs = new TaskCompletionSource<StreamTelemetry>(TaskCreationOptions.RunContinuationsAsynchronously);
        var frames = new StubFrameStream((_, _, _, _, _, _) => ThrowStreamAsync());

        await using var session = new AsciiPlaybackSession(
            resolver,
            frames,
            new AsciiConverter(),
            NullLogger<AsciiPlaybackSession>.Instance);

        session.OnTelemetryChangedAsync += t =>
        {
            if (t.Status == PlaybackStatus.Error) errTcs.TrySetResult(t);
            return Task.CompletedTask;
        };

        await session.StartAsync("https://example.com/err.mp4");
        StreamTelemetry err = await errTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(PlaybackStatus.Error, err.Status);
        Assert.Equal("ffmpeg pipe broke", err.ErrorMessage);
    }

    [Fact]
    public async Task PauseResumeSeekStopAndUpdateOptions_CoverFullLifecycle()
    {
        var registry = new AudioStreamRegistry();
        var resolver = new StubResolver((_, _) => Task.FromResult(CreateVideo(isDemo: false, hasAudio: true, duration: TimeSpan.FromSeconds(100))));
        var firstFrameRendered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var frames = new StubFrameStream((_, cols, rows, _, offset, ct) =>
            YieldUntilCancelledAsync(cols, rows, offset, ct));

        await using var session = new AsciiPlaybackSession(
            resolver,
            frames,
            new AsciiConverter(),
            NullLogger<AsciiPlaybackSession>.Instance,
            registry);

        // No-op operations when Idle
        await session.PauseAsync();
        await session.ResumeAsync();
        await session.SeekAsync(TimeSpan.FromSeconds(10));
        await Assert.ThrowsAsync<ArgumentNullException>(() => session.UpdateOptionsAsync(null!));

        // Update TargetFps while Idle updates telemetry TargetFps
        await session.UpdateOptionsAsync(new AsciiRenderOptions { Columns = 40, TargetFps = 25 });
        Assert.Equal(25, session.Telemetry.TargetFps);

        int rerenderCount = 0;
        session.OnFrameAsync += _ =>
        {
            Interlocked.Increment(ref rerenderCount);
            firstFrameRendered.TrySetResult();
            return Task.CompletedTask;
        };

        await session.StartAsync("https://www.youtube.com/watch?v=dQw4w9WgXcQ", new AsciiRenderOptions { Columns = 40, TargetFps = 20 });
        await firstFrameRendered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Pipeline restart on Columns change while Streaming
        int callsBeforeRestart = frames.StartCallCount;
        var postRestartFrame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.OnFrameAsync += _ =>
        {
            postRestartFrame.TrySetResult();
            return Task.CompletedTask;
        };
        await session.UpdateOptionsAsync(new AsciiRenderOptions { Columns = 60, TargetFps = 20 });
        await postRestartFrame.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(frames.StartCallCount > callsBeforeRestart);

        // Pause
        await session.PauseAsync();
        Assert.Equal(PlaybackStatus.Paused, session.Telemetry.Status);
        Assert.Equal(0, session.Telemetry.ActualFps);

        // Visual option change while Paused re-renders cached raw frame
        int beforeRerender = Volatile.Read(ref rerenderCount);
        await session.UpdateOptionsAsync(new AsciiRenderOptions
        {
            Columns = 60,
            TargetFps = 20,
            Invert = true,
            CharacterSet = CharacterSetPreset.Blocks
        });
        Assert.True(Volatile.Read(ref rerenderCount) > beforeRerender);

        // Seek while Paused clamps to [0, Duration] and updates Elapsed without restarting stream
        await session.SeekAsync(TimeSpan.FromSeconds(500));
        Assert.Equal(TimeSpan.FromSeconds(100), session.Telemetry.Elapsed);
        await session.SeekAsync(TimeSpan.FromSeconds(-10));
        Assert.Equal(TimeSpan.Zero, session.Telemetry.Elapsed);
        await session.SeekAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(TimeSpan.FromSeconds(30), session.Telemetry.Elapsed);

        // Resume from Paused restarts at saved offset (30s)
        Task<TimeSpan> resumeOffsetTask = frames.WaitNextStartOffsetAsync();
        await session.ResumeAsync();
        Assert.Equal(PlaybackStatus.Streaming, session.Telemetry.Status);
        Assert.Equal(TimeSpan.FromSeconds(30), await resumeOffsetTask.WaitAsync(TimeSpan.FromSeconds(5)));

        // Seek while Streaming restarts stream immediately at new offset
        Task<TimeSpan> seekOffsetTask = frames.WaitNextStartOffsetAsync();
        await session.SeekAsync(TimeSpan.FromSeconds(45));
        Assert.Equal(PlaybackStatus.Streaming, session.Telemetry.Status);
        Assert.Equal(TimeSpan.FromSeconds(45), await seekOffsetTask.WaitAsync(TimeSpan.FromSeconds(5)));

        // Stop resets state and unregisters audio
        await session.StopAsync();
        Assert.Equal(PlaybackStatus.Idle, session.Telemetry.Status);
        Assert.Null(session.LatestFrame);
        Assert.False(registry.TryGet(session.AudioToken, out _));
    }

    [Fact]
    public async Task ResumeFromEnded_StartsAtZero_AndDisposeBlocksFurtherCalls()
    {
        var resolver = new StubResolver((_, _) => Task.FromResult(CreateVideo(isDemo: false, hasAudio: false)));
        var endedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var frames = new StubFrameStream((_, cols, rows, _, offset, _) =>
            YieldFramesAsync([CreateRawFrame(cols, rows, offset + TimeSpan.FromSeconds(2))]));

        var session = new AsciiPlaybackSession(resolver, frames, new AsciiConverter());
        session.OnTelemetryChangedAsync += t =>
        {
            if (t.Status == PlaybackStatus.Ended) endedTcs.TrySetResult();
            return Task.CompletedTask;
        };

        await session.StartAsync("https://example.com/v.mp4", new AsciiRenderOptions { Columns = 40 });
        await endedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Task<TimeSpan> resumeOffsetTask = frames.WaitNextStartOffsetAsync();
        await session.ResumeAsync();
        Assert.Equal(TimeSpan.Zero, await resumeOffsetTask.WaitAsync(TimeSpan.FromSeconds(5)));

        await session.DisposeAsync();
        await session.DisposeAsync(); // idempotent

        await Assert.ThrowsAsync<ObjectDisposedException>(() => session.StartAsync("demo://testsrc"));
        await session.PauseAsync();
        await session.ResumeAsync();
        await session.StopAsync();
        await session.SeekAsync(TimeSpan.FromSeconds(1));
        await session.UpdateOptionsAsync(new AsciiRenderOptions());
    }

    private static async IAsyncEnumerable<RawVideoFrame> YieldFramesAsync(
        IReadOnlyList<RawVideoFrame> frames,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        foreach (RawVideoFrame frame in frames)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Yield();
            yield return frame;
        }
    }

    private static async IAsyncEnumerable<RawVideoFrame> YieldDelayedFramesAsync(
        int cols,
        int rows,
        int count,
        int delayMs,
        [EnumeratorCancellation] CancellationToken ct)
    {
        for (int i = 0; i < count; i++)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Delay(delayMs, ct);
            yield return CreateRawFrame(cols, rows, TimeSpan.FromMilliseconds((i + 1) * delayMs));
        }
    }

    private static async IAsyncEnumerable<RawVideoFrame> YieldUntilCancelledAsync(
        int cols,
        int rows,
        TimeSpan offset,
        [EnumeratorCancellation] CancellationToken ct)
    {
        yield return CreateRawFrame(cols, rows, offset + TimeSpan.FromMilliseconds(50));
        await Task.Delay(Timeout.InfiniteTimeSpan, ct);
    }

    private static async IAsyncEnumerable<RawVideoFrame> ThrowStreamAsync(
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        await Task.Yield();
        throw new InvalidOperationException("ffmpeg pipe broke");
#pragma warning disable CS0162
        yield break;
#pragma warning restore CS0162
    }

    private sealed class StubResolver(Func<string, CancellationToken, Task<VideoInfo>> resolve) : IVideoSourceResolver
    {
        public IReadOnlyList<DemoPreset> DemoPresets => [];
        public string? TryExtractYouTubeVideoId(string input) => null;
        public Task<VideoInfo> ResolveAsync(string input, CancellationToken cancellationToken = default) =>
            resolve(input, cancellationToken);
    }

    private sealed class StubFrameStream(
        Func<VideoInfo, int, int, int, TimeSpan, CancellationToken, IAsyncEnumerable<RawVideoFrame>>? stream = null)
        : IFfmpegFrameStream
    {
        private TaskCompletionSource<TimeSpan>? _nextStartTcs;
        public int StartCallCount { get; private set; }
        public TimeSpan LastStartOffset { get; private set; }

        public Task<TimeSpan> WaitNextStartOffsetAsync()
        {
            var tcs = new TaskCompletionSource<TimeSpan>(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref _nextStartTcs, tcs);
            return tcs.Task;
        }

        public Task<bool> IsFfmpegAvailableAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(true);

        public IAsyncEnumerable<RawVideoFrame> StreamFramesAsync(
            VideoInfo video,
            int columns,
            int rows,
            int targetFps,
            TimeSpan startOffset = default,
            CancellationToken cancellationToken = default)
        {
            StartCallCount++;
            LastStartOffset = startOffset;
            Interlocked.Exchange(ref _nextStartTcs, null)?.TrySetResult(startOffset);
            return stream is not null
                ? stream(video, columns, rows, targetFps, startOffset, cancellationToken)
                : EmptyAsync();
        }

        private static async IAsyncEnumerable<RawVideoFrame> EmptyAsync()
        {
            await Task.CompletedTask;
            yield break;
        }
    }
}
