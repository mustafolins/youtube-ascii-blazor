using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Xunit;
using YoutubeAsciiBlazor.Models;
using YoutubeAsciiBlazor.Services;

namespace YoutubeAsciiBlazor.Tests.Services;

public sealed class StudioBrowserInteropTests
{
    private static readonly ViewportSurfaces SampleSurfaces = new(
        new ElementReference("container"),
        new ElementReference("screen"),
        new ElementReference("pre"),
        new ElementReference("underlay"),
        new ElementReference("canvas"));

    [Fact]
    public void Constructor_NullJsRuntime_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => new StudioBrowserInterop(null!));
    }

    [Fact]
    public async Task AllMethods_ForwardExpectedIdentifiersAndArguments()
    {
        var fakeJs = new RecordingJsRuntime();
        var interop = new StudioBrowserInterop(fakeJs);

        using var dotNetRef = DotNetObjectReference.Create(new object());
        await interop.RegisterShortcutsAsync(dotNetRef);
        await interop.UnregisterShortcutsAsync();
        await interop.RenderColorFrameAsync(SampleSurfaces, "AB", [1, 2, 3], 40, 20, BackgroundMode.CellTint, 65);
        await interop.RenderMonoFrameAsync(SampleSurfaces, "AB", 40, 20, ColorTheme.AmberCrt, " .#", BackgroundMode.Ambient, 50);
        await interop.ClearViewportAsync(SampleSurfaces);
        await interop.DownloadTextAsync("frame.txt", "ASCII");
        await interop.UnlockAudioAsync();
        await interop.PauseAudioAsync();
        await interop.StopAudioAsync();
        await interop.EnqueueColorFrameAsync(SampleSurfaces, "CD", [4, 5, 6], 60, 24, BackgroundMode.Backlight, 55, 1250.5, 24, 3);
        await interop.EnqueueMonoFrameAsync(SampleSurfaces, "EF", 80, 25, ColorTheme.PhosphorGreen, " .#", BackgroundMode.Terminal, 0, 2500.0, 20, 4);
        await interop.FlushFrameBufferAsync();

        fakeJs.NextResult = true;
        Assert.True(await interop.CopyTextAsync("hello"));
        Assert.True(await interop.ToggleFullscreenAsync(SampleSurfaces.ViewportContainer));

        var expectedAudio = new AudioPlayResult(Started: true, AutoplayBlocked: false);
        fakeJs.NextResult = expectedAudio;
        Assert.Equal(expectedAudio, await interop.PlayAudioAsync("/api/audio/tok", 0.8, false));
        Assert.Equal(expectedAudio, await interop.SetAudioVolumeAsync(0.5));
        Assert.Equal(expectedAudio, await interop.SetAudioMutedAsync(true));

        var expectedClock = new AudioClockSnapshot(CurrentTimeSeconds: 14.5, IsPlaying: true, IsBuffering: false, BufferedSeconds: 9.2);
        fakeJs.NextResult = expectedClock;
        Assert.Equal(expectedClock, await interop.GetAudioClockAsync());

        Assert.Contains(fakeJs.Calls, c => c.Identifier == "asciiRenderer.registerShortcuts");
        Assert.Contains(fakeJs.Calls, c => c.Identifier == "asciiRenderer.unregisterShortcuts");
        Assert.Contains(fakeJs.Calls, c => c.Identifier == "asciiRenderer.renderColor" && Equals(c.Args[6], "CellTint") && Equals(c.Args[7], 65));
        Assert.Contains(fakeJs.Calls, c => c.Identifier == "asciiRenderer.renderMono" && Equals(c.Args[6], "AmberCrt") && Equals(c.Args[8], "Ambient"));
        Assert.Contains(fakeJs.Calls, c => c.Identifier == "asciiRenderer.enqueueColor" && Equals(c.Args[6], "Backlight") && Equals(c.Args[7], 55) && Equals(c.Args[8], 1250.5) && Equals(c.Args[9], 24) && Equals(c.Args[10], 3));
        Assert.Contains(fakeJs.Calls, c => c.Identifier == "asciiRenderer.enqueueMono" && Equals(c.Args[6], "PhosphorGreen") && Equals(c.Args[8], "Terminal") && Equals(c.Args[10], 2500.0) && Equals(c.Args[11], 20) && Equals(c.Args[12], 4));
        Assert.Contains(fakeJs.Calls, c => c.Identifier == "asciiRenderer.flushBuffer");
        Assert.Contains(fakeJs.Calls, c => c.Identifier == "asciiRenderer.clear");
        Assert.Contains(fakeJs.Calls, c => c.Identifier == "asciiRenderer.downloadText" && Equals(c.Args[0], "frame.txt"));
        Assert.Contains(fakeJs.Calls, c => c.Identifier == "asciiRenderer.copyText" && Equals(c.Args[0], "hello"));
        Assert.Contains(fakeJs.Calls, c => c.Identifier == "asciiRenderer.toggleFullscreen");
        Assert.Contains(fakeJs.Calls, c => c.Identifier == "asciiAudio.unlock");
        Assert.Contains(fakeJs.Calls, c => c.Identifier == "asciiAudio.play" && Equals(c.Args[0], "/api/audio/tok"));
        Assert.Contains(fakeJs.Calls, c => c.Identifier == "asciiAudio.pause");
        Assert.Contains(fakeJs.Calls, c => c.Identifier == "asciiAudio.stop");
        Assert.Contains(fakeJs.Calls, c => c.Identifier == "asciiAudio.setVolume" && Equals(c.Args[0], 0.5));
        Assert.Contains(fakeJs.Calls, c => c.Identifier == "asciiAudio.setMuted" && Equals(c.Args[0], true));
        Assert.Contains(fakeJs.Calls, c => c.Identifier == "asciiAudio.getClock");
    }

    [Theory]
    [InlineData(typeof(JSDisconnectedException))]
    [InlineData(typeof(TaskCanceledException))]
    [InlineData(typeof(ObjectDisposedException))]
    [InlineData(typeof(InvalidOperationException))]
    public async Task TeardownExceptions_AreSwallowedAndReturnFallbacks(Type exceptionType)
    {
        Exception ex = exceptionType == typeof(JSDisconnectedException)
            ? new JSDisconnectedException("disconnected")
            : exceptionType == typeof(ObjectDisposedException)
                ? new ObjectDisposedException("runtime")
                : (Exception)Activator.CreateInstance(exceptionType)!;

        var fakeJs = new RecordingJsRuntime { ExceptionToThrow = ex };
        var interop = new StudioBrowserInterop(fakeJs);

        await interop.UnregisterShortcutsAsync();
        await interop.StopAudioAsync();
        await interop.FlushFrameBufferAsync();
        await interop.EnqueueMonoFrameAsync(SampleSurfaces, "A", 1, 1, ColorTheme.PhosphorGreen, " #", BackgroundMode.Terminal, 0, 0, 20, 1);
        await interop.EnqueueColorFrameAsync(SampleSurfaces, "A", [1, 2, 3], 1, 1, BackgroundMode.Terminal, 0, 0, 20, 1);
        Assert.False(await interop.CopyTextAsync("text"));
        Assert.False(await interop.ToggleFullscreenAsync(SampleSurfaces.ViewportContainer));
        Assert.Null(await interop.PlayAudioAsync("/api/audio/t", 0.5, false));
        Assert.Null(await interop.SetAudioVolumeAsync(0.5));
        Assert.Null(await interop.SetAudioMutedAsync(true));
        Assert.Null(await interop.GetAudioClockAsync());
    }

    [Fact]
    public async Task NonTeardownExceptions_Propagate()
    {
        var fakeJs = new RecordingJsRuntime { ExceptionToThrow = new ArgumentException("unexpected") };
        var interop = new StudioBrowserInterop(fakeJs);

        await Assert.ThrowsAsync<ArgumentException>(() => interop.StopAudioAsync());
        await Assert.ThrowsAsync<ArgumentException>(() => interop.CopyTextAsync("text"));
    }

    private sealed class RecordingJsRuntime : IJSRuntime
    {
        public List<(string Identifier, object?[] Args)> Calls { get; } = [];
        public object? NextResult { get; set; }
        public Exception? ExceptionToThrow { get; set; }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
            InvokeAsync<TValue>(identifier, CancellationToken.None, args);

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
        {
            Calls.Add((identifier, args ?? []));
            if (ExceptionToThrow is not null)
            {
                return ValueTask.FromException<TValue>(ExceptionToThrow);
            }

            if (NextResult is TValue typed)
            {
                return ValueTask.FromResult(typed);
            }

            return ValueTask.FromResult(default(TValue)!);
        }
    }
}
