using YoutubeAsciiBlazor.Models;

namespace YoutubeAsciiBlazor.Services;

public sealed class RawVideoFrame : IDisposable
{
    private Action<byte[]>? _returnAction;
    private byte[]? _buffer;

    public RawVideoFrame(byte[] buffer, int length, int columns, int rows, TimeSpan timestamp, Action<byte[]>? returnAction = null)
    {
        _buffer = buffer;
        Length = length;
        Columns = columns;
        Rows = rows;
        Timestamp = timestamp;
        _returnAction = returnAction;
    }

    public int Length { get; }
    public int Columns { get; }
    public int Rows { get; }
    public TimeSpan Timestamp { get; }

    public ReadOnlySpan<byte> Span => _buffer is not null
        ? _buffer.AsSpan(0, Length)
        : ReadOnlySpan<byte>.Empty;

    public void Dispose()
    {
        var buffer = Interlocked.Exchange(ref _buffer, null);
        var returnAction = Interlocked.Exchange(ref _returnAction, null);
        if (buffer is not null)
        {
            returnAction?.Invoke(buffer);
        }
    }
}

public interface IAsciiConverter
{
    string GetCharacterRamp(CharacterSetPreset preset);

    (int Columns, int Rows) CalculateGridSize(
        int targetColumns,
        int sourceWidth,
        int sourceHeight,
        double charAspectRatio = 0.48);

    AsciiFrame ConvertRgb24(
        ReadOnlySpan<byte> rgb24,
        int columns,
        int rows,
        AsciiRenderOptions options,
        long frameNumber,
        TimeSpan timestamp);
}

public interface IVideoSourceResolver
{
    IReadOnlyList<DemoPreset> DemoPresets { get; }

    string? TryExtractYouTubeVideoId(string input);

    Task<VideoInfo> ResolveAsync(string input, CancellationToken cancellationToken = default);
}

public interface IFfmpegFrameStream
{
    Task<bool> IsFfmpegAvailableAsync(CancellationToken cancellationToken = default);

    IAsyncEnumerable<RawVideoFrame> StreamFramesAsync(
        VideoInfo video,
        int columns,
        int rows,
        int targetFps,
        TimeSpan startOffset,
        CancellationToken cancellationToken = default);
}

public interface IAudioStreamRegistry
{
    void Register(string token, VideoInfo video);
    void Unregister(string token);
    bool TryGet(string token, out VideoInfo? video);
}

public interface IAsciiPlaybackSession : IAsyncDisposable
{
    string AudioToken { get; }
    AsciiRenderOptions Options { get; }
    StreamTelemetry Telemetry { get; }
    AsciiFrame? LatestFrame { get; }

    event Func<AsciiFrame, Task>? OnFrameAsync;
    event Func<StreamTelemetry, Task>? OnTelemetryChangedAsync;

    Task StartAsync(
        string sourceInput,
        AsciiRenderOptions? options = null,
        TimeSpan? startOffset = null,
        CancellationToken cancellationToken = default);

    Task PauseAsync();
    Task ResumeAsync();
    Task StopAsync();
    Task SeekAsync(TimeSpan position);
    Task UpdateOptionsAsync(AsciiRenderOptions newOptions);
}
