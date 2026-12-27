using System.Buffers;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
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
            registry,
            bufferOptions: Options.Create(new FrameBufferOptions
            {
                PreRollSeconds = 0,
                ResumeBufferSeconds = 0
            }));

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

    [Fact]
    public async Task VodReadAheadBuffer_PreRollsReportsTelemetryEnforcesBackpressureAndClearsOnSeekStopAndDispose()
    {
        var fakeStore = new FakeFrameBufferStore();
        var resolver = new StubResolver((_, _) => Task.FromResult(CreateVideo(isDemo: false, hasAudio: true, duration: TimeSpan.FromSeconds(60))));

        int returnedBuffers = 0;
        int producedFrames = 0;
        Channel<RawVideoFrame>? activeChannel = null;
        var channelLock = new object();

        var frames = new StubFrameStream((_, _, _, _, _, ct) =>
        {
            var channel = Channel.CreateUnbounded<RawVideoFrame>();
            lock (channelLock)
            {
                activeChannel = channel;
            }

            return ReadChannelAsync(channel, ct);
        });

        // TargetBufferSeconds = 2.0, TargetFps = 5 => maxBufferedFrames = 10; PreRollSeconds = 0.6 => preRollFrames = 3
        var bufferOptions = Options.Create(new FrameBufferOptions
        {
            TargetBufferSeconds = 2.0,
            PreRollSeconds = 0.6,
            ResumeBufferSeconds = 0.4
        });

        await using var session = new AsciiPlaybackSession(
            resolver,
            frames,
            new AsciiConverter(),
            NullLogger<AsciiPlaybackSession>.Instance,
            frameBufferStore: fakeStore,
            bufferOptions: bufferOptions);

        var statuses = new List<PlaybackStatus>();
        var telemetrySnapshots = new List<StreamTelemetry>();
        var streamingTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstFrameTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        session.OnTelemetryChangedAsync += t =>
        {
            lock (statuses)
            {
                statuses.Add(t.Status);
                telemetrySnapshots.Add(t);
            }

            if (t.Status == PlaybackStatus.Streaming)
            {
                streamingTcs.TrySetResult();
            }

            return Task.CompletedTask;
        };

        session.OnFrameAsync += _ =>
        {
            firstFrameTcs.TrySetResult();
            return Task.CompletedTask;
        };

        await session.StartAsync("https://www.youtube.com/watch?v=dQw4w9WgXcQ", new AsciiRenderOptions { Columns = 40, TargetFps = 5 });

        Assert.Equal(PlaybackStatus.Buffering, session.Telemetry.Status);
        Assert.Equal(2.0, session.Telemetry.TargetBufferSeconds);

        // Push 2 frames (< preRollFrames = 3): must remain in Buffering and not emit any frame yet
        Channel<RawVideoFrame> ch1 = await WaitForChannelAsync(() =>
        {
            lock (channelLock) { return activeChannel; }
        });

        for (int i = 0; i < 2; i++)
        {
            int len = 40 * 11 * 3;
            byte[] buf = ArrayPool<byte>.Shared.Rent(len);
            Array.Fill(buf, (byte)120, 0, len);
            ch1.Writer.TryWrite(new RawVideoFrame(buf, len, 40, 11, TimeSpan.FromMilliseconds((i + 1) * 200), b =>
            {
                ArrayPool<byte>.Shared.Return(b);
                Interlocked.Increment(ref returnedBuffers);
            }));
            Interlocked.Increment(ref producedFrames);
        }

        await fakeStore.WaitForEnqueueCountAsync(2, TimeSpan.FromSeconds(5));
        await Task.Delay(50);
        Assert.Equal(PlaybackStatus.Buffering, session.Telemetry.Status);
        Assert.False(firstFrameTcs.Task.IsCompleted);
        Assert.Equal(2, Volatile.Read(ref returnedBuffers)); // RawVideoFrame returned promptly on copy

        // Push 20 more frames rapidly (total 22 > maxBufferedFrames = 10) to trigger pre-roll completion AND backpressure
        for (int i = 2; i < 22; i++)
        {
            int len = 40 * 11 * 3;
            byte[] buf = ArrayPool<byte>.Shared.Rent(len);
            Array.Fill(buf, (byte)120, 0, len);
            ch1.Writer.TryWrite(new RawVideoFrame(buf, len, 40, 11, TimeSpan.FromMilliseconds((i + 1) * 200), b =>
            {
                ArrayPool<byte>.Shared.Return(b);
                Interlocked.Increment(ref returnedBuffers);
            }));
            Interlocked.Increment(ref producedFrames);
        }

        await streamingTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await firstFrameTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Give producer a moment to fill to backpressure limit
        await Task.Delay(120);

        Assert.True(fakeStore.PeakBufferedCount <= 10, $"Expected peak buffered frames <= 10 (maxBufferedFrames), got {fakeStore.PeakBufferedCount}");
        Assert.True(fakeStore.PeakBufferedCount >= 3, $"Expected buffer to accumulate ahead of consumer, got {fakeStore.PeakBufferedCount}");

        lock (statuses)
        {
            int bufferingIdx = statuses.IndexOf(PlaybackStatus.Buffering);
            int streamingIdx = statuses.IndexOf(PlaybackStatus.Streaming);
            Assert.True(bufferingIdx >= 0 && streamingIdx > bufferingIdx);
            Assert.Contains(telemetrySnapshots, s => s.BufferedFrames > 0 && s.BufferedSeconds > 0 && s.TargetBufferSeconds == 2.0);
        }

        // Seek must clear previous buffer
        int clearsBeforeSeek = fakeStore.ClearedBufferIds.Count;
        await session.SeekAsync(TimeSpan.FromSeconds(10));
        Assert.True(fakeStore.ClearedBufferIds.Count > clearsBeforeSeek);

        // Stop must clear active buffer
        int clearsBeforeStop = fakeStore.ClearedBufferIds.Count;
        await session.StopAsync();
        Assert.True(fakeStore.ClearedBufferIds.Count > clearsBeforeStop);
        Assert.Equal(0, fakeStore.CurrentTotalFrames);

        // Start again and DisposeAsync directly to verify dispose clears buffer
        await session.StartAsync("https://www.youtube.com/watch?v=dQw4w9WgXcQ", new AsciiRenderOptions { Columns = 40, TargetFps = 5 });
        int clearsBeforeDispose = fakeStore.ClearedBufferIds.Count;
        await session.DisposeAsync();
        Assert.True(fakeStore.ClearedBufferIds.Count > clearsBeforeDispose);
        Assert.Equal(0, fakeStore.CurrentTotalFrames);
    }

    [Fact]
    public async Task VodReadAheadBuffer_MidStreamUnderrun_TransitionsStreamingToBufferingAndBackToStreaming()
    {
        var fakeStore = new FakeFrameBufferStore();
        var resolver = new StubResolver((_, _) => Task.FromResult(CreateVideo(isDemo: false, hasAudio: true, duration: TimeSpan.FromSeconds(60))));
        var channel = Channel.CreateUnbounded<RawVideoFrame>();

        var frames = new StubFrameStream((_, _, _, _, _, ct) => ReadChannelAsync(channel, ct));

        // TargetFps = 30 (~33ms/frame), PreRoll = 0.1s (3 frames), Resume = 0.1s (3 frames)
        var bufferOptions = Options.Create(new FrameBufferOptions
        {
            TargetBufferSeconds = 2.0,
            PreRollSeconds = 0.1,
            ResumeBufferSeconds = 0.1
        });

        await using var session = new AsciiPlaybackSession(
            resolver,
            frames,
            new AsciiConverter(),
            NullLogger<AsciiPlaybackSession>.Instance,
            frameBufferStore: fakeStore,
            bufferOptions: bufferOptions);

        var statusSequence = new List<PlaybackStatus>();
        var sawFirstStreaming = false;
        var rebufferingTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resumedStreamingTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var endedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        session.OnTelemetryChangedAsync += t =>
        {
            lock (statusSequence)
            {
                if (statusSequence.Count == 0 || statusSequence[^1] != t.Status)
                {
                    statusSequence.Add(t.Status);
                }
            }

            if (t.Status == PlaybackStatus.Streaming)
            {
                if (!sawFirstStreaming)
                {
                    sawFirstStreaming = true;
                }
                else if (rebufferingTcs.Task.IsCompleted)
                {
                    resumedStreamingTcs.TrySetResult();
                }
            }
            else if (t.Status == PlaybackStatus.Buffering && sawFirstStreaming)
            {
                rebufferingTcs.TrySetResult();
            }
            else if (t.Status == PlaybackStatus.Ended)
            {
                endedTcs.TrySetResult();
            }

            return Task.CompletedTask;
        };

        await session.StartAsync("https://www.youtube.com/watch?v=dQw4w9WgXcQ", new AsciiRenderOptions { Columns = 40, TargetFps = 30 });

        // Enqueue initial 3 frames so pre-roll completes, then starve the channel to trigger underrun
        for (int i = 0; i < 3; i++)
        {
            channel.Writer.TryWrite(CreateRawFrame(40, 11, TimeSpan.FromMilliseconds((i + 1) * 33)));
        }

        // Wait for consumer to drain the 3 frames and enter mid-stream Buffering
        await rebufferingTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PlaybackStatus.Buffering, session.Telemetry.Status);

        // Replenish 3 more frames and complete the stream
        for (int i = 3; i < 6; i++)
        {
            channel.Writer.TryWrite(CreateRawFrame(40, 11, TimeSpan.FromMilliseconds((i + 1) * 33)));
        }
        channel.Writer.TryComplete();

        await resumedStreamingTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await endedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

        lock (statusSequence)
        {
            // Expected transitions: Resolving -> Buffering -> Streaming -> Buffering -> Streaming -> Ended
            int firstStreaming = statusSequence.IndexOf(PlaybackStatus.Streaming);
            int rebuffer = statusSequence.IndexOf(PlaybackStatus.Buffering, firstStreaming + 1);
            int secondStreaming = statusSequence.IndexOf(PlaybackStatus.Streaming, rebuffer + 1);
            int ended = statusSequence.IndexOf(PlaybackStatus.Ended, secondStreaming + 1);

            Assert.True(firstStreaming > 0, $"Unexpected status sequence: {string.Join(" -> ", statusSequence)}");
            Assert.True(rebuffer > firstStreaming, $"Expected mid-stream Buffering after Streaming: {string.Join(" -> ", statusSequence)}");
            Assert.True(secondStreaming > rebuffer, $"Expected Streaming resume after Buffering: {string.Join(" -> ", statusSequence)}");
            Assert.True(ended > secondStreaming, $"Expected Ended after resumed Streaming: {string.Join(" -> ", statusSequence)}");
        }
    }

    [Fact]
    public async Task PauseAsync_WhileBuffering_TransitionsToPausedAndClearsBuffer()
    {
        var fakeStore = new FakeFrameBufferStore();
        var resolver = new StubResolver((_, _) => Task.FromResult(CreateVideo(isDemo: false, hasAudio: true, duration: TimeSpan.FromSeconds(60))));
        var channel = Channel.CreateUnbounded<RawVideoFrame>();

        var frames = new StubFrameStream((_, _, _, _, _, ct) => ReadChannelAsync(channel, ct));

        var bufferOptions = Options.Create(new FrameBufferOptions
        {
            TargetBufferSeconds = 5.0,
            PreRollSeconds = 1.0, // 20 frames at 20 fps
            ResumeBufferSeconds = 0.5
        });

        await using var session = new AsciiPlaybackSession(
            resolver,
            frames,
            new AsciiConverter(),
            NullLogger<AsciiPlaybackSession>.Instance,
            frameBufferStore: fakeStore,
            bufferOptions: bufferOptions);

        await session.StartAsync("https://www.youtube.com/watch?v=dQw4w9WgXcQ", new AsciiRenderOptions { Columns = 40, TargetFps = 20 });

        // Enqueue only 2 frames so session stays in Buffering
        channel.Writer.TryWrite(CreateRawFrame(40, 11, TimeSpan.FromMilliseconds(50)));
        channel.Writer.TryWrite(CreateRawFrame(40, 11, TimeSpan.FromMilliseconds(100)));
        await fakeStore.WaitForEnqueueCountAsync(2, TimeSpan.FromSeconds(5));

        Assert.Equal(PlaybackStatus.Buffering, session.Telemetry.Status);

        await session.PauseAsync();

        Assert.Equal(PlaybackStatus.Paused, session.Telemetry.Status);
        Assert.Equal(0, session.Telemetry.BufferedFrames);
        Assert.Equal(0, session.Telemetry.BufferedSeconds);
        Assert.Equal(0, fakeStore.CurrentTotalFrames);
        Assert.NotEmpty(fakeStore.ClearedBufferIds);
    }

    [Fact]
    public async Task AudioClockSync_VideoBehindAudio_FastForwardsStaleFramesAndReportsNegativeDrift()
    {
        var fakeStore = new FakeFrameBufferStore();
        var resolver = new StubResolver((_, _) => Task.FromResult(CreateVideo(isDemo: false, hasAudio: true, duration: TimeSpan.FromSeconds(60))));

        // 12 frames at 20 fps (50ms apart): 0.05s .. 0.60s
        var frames = new StubFrameStream((_, cols, rows, _, _, _) =>
            YieldFramesAsync(
                Enumerable.Range(1, 12)
                    .Select(i => CreateRawFrame(cols, rows, TimeSpan.FromMilliseconds(i * 50)))
                    .ToArray()));

        var bufferOptions = Options.Create(new FrameBufferOptions
        {
            TargetBufferSeconds = 2.0,
            PreRollSeconds = 0.5, // 10 frames buffered before streaming begins
            ResumeBufferSeconds = 0.25
        });

        await using var session = new AsciiPlaybackSession(
            resolver,
            frames,
            new AsciiConverter(),
            NullLogger<AsciiPlaybackSession>.Instance,
            frameBufferStore: fakeStore,
            bufferOptions: bufferOptions);

        var renderedTimestamps = new List<TimeSpan>();
        var observedDrifts = new List<double>();
        var endedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool reportedAudio = false;

        session.OnTelemetryChangedAsync += t =>
        {
            lock (observedDrifts)
            {
                observedDrifts.Add(t.AudioSyncDriftMs);
            }

            if (t.Status == PlaybackStatus.Streaming && !reportedAudio)
            {
                reportedAudio = true;
                // Audio is at 0.45s while next video frame is 0.05s => ~-400ms behind!
                session.ReportAudioClock(0.45, isPlaying: true);
            }

            if (t.Status == PlaybackStatus.Ended)
            {
                endedTcs.TrySetResult();
            }

            return Task.CompletedTask;
        };

        session.OnFrameAsync += f =>
        {
            lock (renderedTimestamps)
            {
                renderedTimestamps.Add(f.Timestamp);
            }

            return Task.CompletedTask;
        };

        await session.StartAsync("https://www.youtube.com/watch?v=dQw4w9WgXcQ", new AsciiRenderOptions { Columns = 40, TargetFps = 20 });
        await endedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(session.Telemetry.FramesDropped >= 3, $"Expected stale frames skipped during fast-forward catchup, dropped={session.Telemetry.FramesDropped}");
        lock (renderedTimestamps)
        {
            // Should have jumped past the earliest stale frames rather than rendering all 12 sequentially
            Assert.True(renderedTimestamps.Count < 10, $"Expected fast-forward to skip frames, rendered={renderedTimestamps.Count}");
            Assert.True(renderedTimestamps[0] >= TimeSpan.FromMilliseconds(250), $"Expected first rendered frame to jump ahead, got {renderedTimestamps[0]}");
        }

        lock (observedDrifts)
        {
            Assert.Contains(observedDrifts, d => d < 0);
        }
    }

    [Fact]
    public async Task AudioClockSync_VideoAheadOfAudio_AppliesCorrectiveWaitAndReportsPositiveDrift()
    {
        var fakeStore = new FakeFrameBufferStore();
        var resolver = new StubResolver((_, _) => Task.FromResult(CreateVideo(isDemo: false, hasAudio: true, duration: TimeSpan.FromSeconds(60))));

        // 4 frames at 20 fps (50ms interval): 5.00s, 5.05s, 5.10s, 5.15s
        var frames = new StubFrameStream((_, cols, rows, _, offset, _) =>
            YieldFramesAsync(
                Enumerable.Range(0, 4)
                    .Select(i => CreateRawFrame(cols, rows, offset + TimeSpan.FromMilliseconds(i * 50)))
                    .ToArray()));

        var bufferOptions = Options.Create(new FrameBufferOptions
        {
            TargetBufferSeconds = 2.0,
            PreRollSeconds = 0.2, // 4 frames
            ResumeBufferSeconds = 0.1
        });

        await using var session = new AsciiPlaybackSession(
            resolver,
            frames,
            new AsciiConverter(),
            NullLogger<AsciiPlaybackSession>.Instance,
            frameBufferStore: fakeStore,
            bufferOptions: bufferOptions);

        var observedDrifts = new List<double>();
        var endedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool reportedAudio = false;

        session.OnTelemetryChangedAsync += t =>
        {
            lock (observedDrifts)
            {
                observedDrifts.Add(t.AudioSyncDriftMs);
            }

            if (t.Status == PlaybackStatus.Streaming && !reportedAudio)
            {
                reportedAudio = true;
                // Audio is at 4.20s while video frames are at 5.00s+ => ~+800ms ahead!
                // Should add corrective wait up to frameIntervalMs * 1.5 (75ms) per frame.
                session.ReportAudioClock(4.20, isPlaying: true);
            }

            if (t.Status == PlaybackStatus.Ended)
            {
                endedTcs.TrySetResult();
            }

            return Task.CompletedTask;
        };

        var sw = Stopwatch.StartNew();
        await session.StartAsync(
            "https://www.youtube.com/watch?v=dQw4w9WgXcQ",
            new AsciiRenderOptions { Columns = 40, TargetFps = 20 },
            startOffset: TimeSpan.FromSeconds(5));
        await endedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        sw.Stop();

        // Without corrective wait, 4 frames at 50ms take ~150ms. With +75ms wait per frame, takes >= ~350ms.
        Assert.True(sw.ElapsedMilliseconds >= 260, $"Expected corrective wait to slow playback, elapsed={sw.ElapsedMilliseconds}ms");
        Assert.Equal(0, session.Telemetry.FramesDropped);
        Assert.Equal(4, session.Telemetry.FramesRendered);
        lock (observedDrifts)
        {
            Assert.Contains(observedDrifts, d => d > 80.0);
        }

        // Also verify invalid/paused audio clock inputs are handled safely
        session.ReportAudioClock(double.NaN, true);
        session.ReportAudioClock(double.PositiveInfinity, true);
        session.ReportAudioClock(-5.0, false);
    }

    private static async IAsyncEnumerable<RawVideoFrame> ReadChannelAsync(
        Channel<RawVideoFrame> channel,
        [EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (RawVideoFrame frame in channel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            yield return frame;
        }
    }

    private static async Task<Channel<RawVideoFrame>> WaitForChannelAsync(Func<Channel<RawVideoFrame>?> getter)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < TimeSpan.FromSeconds(5))
        {
            Channel<RawVideoFrame>? ch = getter();
            if (ch is not null)
            {
                return ch;
            }

            await Task.Delay(5);
        }

        throw new TimeoutException("Timed out waiting for stream channel creation.");
    }

    private sealed class FakeFrameBufferStore : IFrameBufferStore
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, Queue<BufferedRawFrame>> _buffers = new(StringComparer.Ordinal);
        private readonly List<string> _clearedBufferIds = [];
        private int _totalEnqueued;
        private int _peakBufferedCount;
        private readonly List<(int Target, TaskCompletionSource Tcs)> _enqueueWaiters = [];

        public bool IsDistributed => true;

        public int PeakBufferedCount
        {
            get { lock (_gate) { return _peakBufferedCount; } }
        }

        public int CurrentTotalFrames
        {
            get { lock (_gate) { return _buffers.Values.Sum(q => q.Count); } }
        }

        public IReadOnlyList<string> ClearedBufferIds
        {
            get { lock (_gate) { return _clearedBufferIds.ToArray(); } }
        }

        public Task WaitForEnqueueCountAsync(int count, TimeSpan timeout)
        {
            TaskCompletionSource tcs;
            lock (_gate)
            {
                if (_totalEnqueued >= count)
                {
                    return Task.CompletedTask;
                }

                tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _enqueueWaiters.Add((count, tcs));
            }

            return tcs.Task.WaitAsync(timeout);
        }

        public Task EnqueueAsync(string bufferId, BufferedRawFrame frame, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (!_buffers.TryGetValue(bufferId, out Queue<BufferedRawFrame>? q))
                {
                    q = new Queue<BufferedRawFrame>();
                    _buffers[bufferId] = q;
                }

                q.Enqueue(frame);
                _totalEnqueued++;
                if (q.Count > _peakBufferedCount)
                {
                    _peakBufferedCount = q.Count;
                }

                for (int i = _enqueueWaiters.Count - 1; i >= 0; i--)
                {
                    if (_totalEnqueued >= _enqueueWaiters[i].Target)
                    {
                        _enqueueWaiters[i].Tcs.TrySetResult();
                        _enqueueWaiters.RemoveAt(i);
                    }
                }
            }

            return Task.CompletedTask;
        }

        public Task<BufferedRawFrame?> TryDequeueAsync(string bufferId, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (_buffers.TryGetValue(bufferId, out Queue<BufferedRawFrame>? q) && q.Count > 0)
                {
                    return Task.FromResult<BufferedRawFrame?>(q.Dequeue());
                }
            }

            return Task.FromResult<BufferedRawFrame?>(null);
        }

        public Task<long> GetBufferedCountAsync(string bufferId, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_gate)
            {
                return Task.FromResult(_buffers.TryGetValue(bufferId, out Queue<BufferedRawFrame>? q) ? (long)q.Count : 0L);
            }
        }

        public Task ClearAsync(string bufferId, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                _buffers.Remove(bufferId);
                _clearedBufferIds.Add(bufferId);
            }

            return Task.CompletedTask;
        }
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
