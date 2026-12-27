namespace YoutubeAsciiBlazor.Services;

/// <summary>
/// Configuration controlling read-ahead frame buffering depth, pre-roll thresholds, and Redis entry TTL.
/// </summary>
public sealed record FrameBufferOptions
{
    /// <summary>Configuration section name (<c>FrameBuffer</c>).</summary>
    public const string SectionName = "FrameBuffer";

    /// <summary>
    /// Target read-ahead buffer duration in seconds for VOD streams (clamped to 2–30 seconds).
    /// Defaults to 15 seconds.
    /// </summary>
    public double TargetBufferSeconds { get; init; } = 15.0;

    /// <summary>
    /// Initial pre-roll buffer duration in seconds before starting playback (clamped to 0–5 seconds).
    /// Defaults to 0.75 seconds.
    /// </summary>
    public double PreRollSeconds { get; init; } = 0.75;

    /// <summary>
    /// Minimum buffer duration in seconds required to resume after an underrun re-buffer (clamped to 0–5 seconds).
    /// Defaults to 0.5 seconds.
    /// </summary>
    public double ResumeBufferSeconds { get; init; } = 0.5;

    /// <summary>
    /// Sliding expiration applied to per-session Redis buffer keys so orphaned buffers clean up automatically.
    /// Defaults to 2 minutes.
    /// </summary>
    public TimeSpan EntryTtl { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Returns a copy of these options with all numeric parameters clamped to supported ranges.
    /// </summary>
    public FrameBufferOptions Normalized()
    {
        double target = Math.Clamp(TargetBufferSeconds, 2.0, 30.0);
        double preRoll = Math.Clamp(PreRollSeconds, 0.0, Math.Min(5.0, target));
        double resume = Math.Clamp(ResumeBufferSeconds, 0.0, Math.Min(5.0, target));
        TimeSpan ttl = EntryTtl < TimeSpan.FromSeconds(15) ? TimeSpan.FromSeconds(15) : EntryTtl;

        return this with
        {
            TargetBufferSeconds = target,
            PreRollSeconds = preRoll,
            ResumeBufferSeconds = resume,
            EntryTtl = ttl
        };
    }
}

/// <summary>
/// A decoded raw RGB24 video frame stored in a read-ahead buffer prior to ASCII conversion and paced playback.
/// </summary>
/// <param name="FrameIndex">Zero-based monotonic frame index within the current stream segment.</param>
/// <param name="Columns">Frame width in pixels (ASCII columns).</param>
/// <param name="Rows">Frame height in pixels (ASCII rows).</param>
/// <param name="Timestamp">Media playback timestamp associated with this frame.</param>
/// <param name="Rgb24Bytes">Packed RGB24 pixel buffer (<c>Columns * Rows * 3</c> bytes).</param>
public sealed record BufferedRawFrame(
    long FrameIndex,
    int Columns,
    int Rows,
    TimeSpan Timestamp,
    byte[] Rgb24Bytes);

/// <summary>
/// FIFO read-ahead frame buffer store (backed by Aspire Redis or in-memory fallback)
/// decoupling FFmpeg decoding from paced client frame delivery.
/// </summary>
public interface IFrameBufferStore
{
    /// <summary>Gets a value indicating whether this store is backed by distributed Redis storage.</summary>
    bool IsDistributed { get; }

    /// <summary>Appends a decoded raw RGB24 frame to the tail of the specified session buffer.</summary>
    Task EnqueueAsync(string bufferId, BufferedRawFrame frame, CancellationToken cancellationToken = default);

    /// <summary>Removes and returns the oldest buffered frame from the head of the specified session buffer, or <see langword="null"/> if empty.</summary>
    Task<BufferedRawFrame?> TryDequeueAsync(string bufferId, CancellationToken cancellationToken = default);

    /// <summary>Returns the current number of frames queued in the specified session buffer.</summary>
    Task<long> GetBufferedCountAsync(string bufferId, CancellationToken cancellationToken = default);

    /// <summary>Removes all buffered frames for the specified session buffer.</summary>
    Task ClearAsync(string bufferId, CancellationToken cancellationToken = default);
}
