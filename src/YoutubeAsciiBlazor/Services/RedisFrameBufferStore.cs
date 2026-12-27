using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace YoutubeAsciiBlazor.Services;

/// <summary>
/// Distributed Redis-backed FIFO frame buffer store that decouples burst FFmpeg frame decoding
/// from paced playback delivery, using compact little-endian binary framing and sliding key TTLs.
/// Falls back transparently to a bounded per-session in-memory queue during transient Redis outages.
/// </summary>
public sealed class RedisFrameBufferStore : IFrameBufferStore
{
    private const int FrameIndexOffset = 0;
    private const int ColumnsOffset = 8;
    private const int RowsOffset = 12;
    private const int TimestampTicksOffset = 16;
    private const int ByteLengthOffset = 24;
    private const int HeaderSize = 28;
    private const int DefaultMaxFallbackFrames = 1800;

    private readonly IConnectionMultiplexer _connectionMultiplexer;
    private readonly FrameBufferOptions _options;
    private readonly ILogger<RedisFrameBufferStore>? _logger;
    private readonly int _maxFallbackFrames;
    private readonly ConcurrentDictionary<string, BoundedFallbackQueue> _fallbackQueues = new(StringComparer.Ordinal);

    /// <summary>
    /// Initializes a new <see cref="RedisFrameBufferStore"/> backed by the given Redis connection multiplexer.
    /// </summary>
    /// <param name="connectionMultiplexer">StackExchange.Redis connection multiplexer registered by Aspire.</param>
    /// <param name="options">Optional frame buffer configuration specifying TTL and target buffer bounds.</param>
    /// <param name="logger">Optional logger for Redis fallback and payload diagnostics.</param>
    public RedisFrameBufferStore(
        IConnectionMultiplexer connectionMultiplexer,
        IOptions<FrameBufferOptions>? options = null,
        ILogger<RedisFrameBufferStore>? logger = null)
        : this(connectionMultiplexer, options, logger, DefaultMaxFallbackFrames)
    {
    }

    internal RedisFrameBufferStore(
        IConnectionMultiplexer connectionMultiplexer,
        IOptions<FrameBufferOptions>? options,
        ILogger<RedisFrameBufferStore>? logger,
        int maxFallbackFrames)
    {
        ArgumentNullException.ThrowIfNull(connectionMultiplexer);

        _connectionMultiplexer = connectionMultiplexer;
        _options = (options?.Value ?? new FrameBufferOptions()).Normalized();
        _logger = logger;
        _maxFallbackFrames = Math.Max(1, maxFallbackFrames);
    }

    /// <inheritdoc />
    public bool IsDistributed => true;

    /// <summary>
    /// Builds the Redis list key for a given playback session buffer identifier.
    /// </summary>
    /// <param name="bufferId">Unique playback buffer identifier.</param>
    /// <returns>The namespaced Redis key (<c>ascii:buf:{bufferId}</c>).</returns>
    public static RedisKey BuildKey(string bufferId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bufferId);
        return $"ascii:buf:{bufferId}";
    }

    /// <summary>
    /// Serializes a <see cref="BufferedRawFrame"/> into a compact little-endian binary payload:
    /// <c>FrameIndex (int64) | Columns (int32) | Rows (int32) | TimestampTicks (int64) | ByteLength (int32) | Rgb24Bytes</c>.
    /// </summary>
    /// <param name="frame">Frame to serialize.</param>
    /// <returns>Packed binary payload suitable for Redis storage.</returns>
    public static byte[] Serialize(BufferedRawFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(frame.Rgb24Bytes);

        int byteLength = frame.Rgb24Bytes.Length;
        byte[] payload = new byte[HeaderSize + byteLength];
        Span<byte> span = payload.AsSpan();

        BinaryPrimitives.WriteInt64LittleEndian(span.Slice(FrameIndexOffset, sizeof(long)), frame.FrameIndex);
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(ColumnsOffset, sizeof(int)), frame.Columns);
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(RowsOffset, sizeof(int)), frame.Rows);
        BinaryPrimitives.WriteInt64LittleEndian(span.Slice(TimestampTicksOffset, sizeof(long)), frame.Timestamp.Ticks);
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(ByteLengthOffset, sizeof(int)), byteLength);

        if (byteLength > 0)
        {
            frame.Rgb24Bytes.AsSpan().CopyTo(span.Slice(HeaderSize, byteLength));
        }

        return payload;
    }

    /// <summary>
    /// Attempts to deserialize a compact binary payload produced by <see cref="Serialize"/> into a <see cref="BufferedRawFrame"/>.
    /// </summary>
    /// <param name="payload">Raw binary bytes read from Redis.</param>
    /// <param name="frame">When this method returns <see langword="true"/>, contains the decoded frame.</param>
    /// <returns><see langword="true"/> if the payload was valid and decoded; otherwise <see langword="false"/>.</returns>
    public static bool TryDeserialize(ReadOnlySpan<byte> payload, [NotNullWhen(true)] out BufferedRawFrame? frame)
    {
        frame = null;
        if (payload.Length < HeaderSize)
        {
            return false;
        }

        long frameIndex = BinaryPrimitives.ReadInt64LittleEndian(payload.Slice(FrameIndexOffset, sizeof(long)));
        int columns = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(ColumnsOffset, sizeof(int)));
        int rows = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(RowsOffset, sizeof(int)));
        long timestampTicks = BinaryPrimitives.ReadInt64LittleEndian(payload.Slice(TimestampTicksOffset, sizeof(long)));
        int byteLength = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(ByteLengthOffset, sizeof(int)));

        if (frameIndex < 0 ||
            columns <= 0 ||
            rows <= 0 ||
            byteLength < 0 ||
            payload.Length - HeaderSize != byteLength)
        {
            return false;
        }

        byte[] rgbBytes = byteLength == 0
            ? []
            : payload.Slice(HeaderSize, byteLength).ToArray();

        frame = new BufferedRawFrame(
            frameIndex,
            columns,
            rows,
            TimeSpan.FromTicks(timestampTicks),
            rgbBytes);

        return true;
    }

    /// <inheritdoc />
    public async Task EnqueueAsync(string bufferId, BufferedRawFrame frame, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bufferId);
        ArgumentNullException.ThrowIfNull(frame);
        cancellationToken.ThrowIfCancellationRequested();

        byte[] payload = Serialize(frame);
        RedisKey key = BuildKey(bufferId);

        try
        {
            IDatabase db = _connectionMultiplexer.GetDatabase();
            await db.ListRightPushAsync(key, payload).ConfigureAwait(false);
            await db.KeyExpireAsync(key, _options.EntryTtl).ConfigureAwait(false);
        }
        catch (RedisException ex)
        {
            _logger?.LogWarning(ex, "Redis enqueue failed for buffer {BufferId}; storing frame in bounded in-memory fallback queue.", bufferId);
            EnqueueFallback(bufferId, frame);
        }
    }

    /// <inheritdoc />
    public async Task<BufferedRawFrame?> TryDequeueAsync(string bufferId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bufferId);
        cancellationToken.ThrowIfCancellationRequested();

        RedisKey key = BuildKey(bufferId);

        try
        {
            IDatabase db = _connectionMultiplexer.GetDatabase();
            while (true)
            {
                RedisValue value = await db.ListLeftPopAsync(key).ConfigureAwait(false);
                if (value.IsNull)
                {
                    break;
                }

                byte[]? bytes = value;
                if (bytes is not null && TryDeserialize(bytes, out BufferedRawFrame? frame))
                {
                    await db.KeyExpireAsync(key, _options.EntryTtl).ConfigureAwait(false);
                    return frame;
                }

                _logger?.LogWarning("Skipped malformed buffered frame entry in Redis buffer {BufferId}.", bufferId);
            }
        }
        catch (RedisException ex)
        {
            _logger?.LogWarning(ex, "Redis dequeue failed for buffer {BufferId}; reading from in-memory fallback queue.", bufferId);
        }

        return TryDequeueFallback(bufferId, out BufferedRawFrame? fallbackFrame)
            ? fallbackFrame
            : null;
    }

    /// <inheritdoc />
    public async Task<long> GetBufferedCountAsync(string bufferId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bufferId);
        cancellationToken.ThrowIfCancellationRequested();

        long fallbackCount = GetFallbackCount(bufferId);
        RedisKey key = BuildKey(bufferId);

        try
        {
            IDatabase db = _connectionMultiplexer.GetDatabase();
            long redisCount = await db.ListLengthAsync(key).ConfigureAwait(false);
            return redisCount + fallbackCount;
        }
        catch (RedisException ex)
        {
            _logger?.LogWarning(ex, "Redis count check failed for buffer {BufferId}; reporting in-memory fallback count.", bufferId);
            return fallbackCount;
        }
    }

    /// <inheritdoc />
    public async Task ClearAsync(string bufferId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bufferId);
        cancellationToken.ThrowIfCancellationRequested();

        _fallbackQueues.TryRemove(bufferId, out _);
        RedisKey key = BuildKey(bufferId);

        try
        {
            IDatabase db = _connectionMultiplexer.GetDatabase();
            await db.KeyDeleteAsync(key).ConfigureAwait(false);
        }
        catch (RedisException ex)
        {
            _logger?.LogWarning(ex, "Redis clear failed for buffer {BufferId}; local fallback queue cleared.", bufferId);
        }
    }

    private void EnqueueFallback(string bufferId, BufferedRawFrame frame)
    {
        BoundedFallbackQueue queue = _fallbackQueues.GetOrAdd(
            bufferId,
            static (_, maxCapacity) => new BoundedFallbackQueue(maxCapacity),
            _maxFallbackFrames);

        queue.Enqueue(frame);
    }

    private bool TryDequeueFallback(string bufferId, [NotNullWhen(true)] out BufferedRawFrame? frame)
    {
        if (_fallbackQueues.TryGetValue(bufferId, out BoundedFallbackQueue? queue))
        {
            return queue.TryDequeue(out frame);
        }

        frame = null;
        return false;
    }

    private long GetFallbackCount(string bufferId) =>
        _fallbackQueues.TryGetValue(bufferId, out BoundedFallbackQueue? queue)
            ? queue.Count
            : 0;

    private sealed class BoundedFallbackQueue(int maxCapacity)
    {
        private readonly Lock _gate = new();
        private readonly Queue<BufferedRawFrame> _queue = new();

        public long Count
        {
            get
            {
                lock (_gate)
                {
                    return _queue.Count;
                }
            }
        }

        public void Enqueue(BufferedRawFrame frame)
        {
            lock (_gate)
            {
                while (_queue.Count >= maxCapacity)
                {
                    _queue.Dequeue();
                }

                _queue.Enqueue(frame);
            }
        }

        public bool TryDequeue([NotNullWhen(true)] out BufferedRawFrame? frame)
        {
            lock (_gate)
            {
                if (_queue.Count > 0)
                {
                    frame = _queue.Dequeue();
                    return true;
                }

                frame = null;
                return false;
            }
        }
    }
}

/// <summary>
/// Thread-safe in-memory FIFO frame buffer store used when no distributed Redis cache connection is configured.
/// </summary>
public sealed class InMemoryFrameBufferStore : IFrameBufferStore
{
    private readonly ConcurrentDictionary<string, ConcurrentQueue<BufferedRawFrame>> _buffers = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public bool IsDistributed => false;

    /// <inheritdoc />
    public Task EnqueueAsync(string bufferId, BufferedRawFrame frame, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bufferId);
        ArgumentNullException.ThrowIfNull(frame);
        cancellationToken.ThrowIfCancellationRequested();

        ConcurrentQueue<BufferedRawFrame> queue = _buffers.GetOrAdd(
            bufferId,
            static _ => new ConcurrentQueue<BufferedRawFrame>());

        queue.Enqueue(frame);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<BufferedRawFrame?> TryDequeueAsync(string bufferId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bufferId);
        cancellationToken.ThrowIfCancellationRequested();

        if (_buffers.TryGetValue(bufferId, out ConcurrentQueue<BufferedRawFrame>? queue) &&
            queue.TryDequeue(out BufferedRawFrame? frame))
        {
            return Task.FromResult<BufferedRawFrame?>(frame);
        }

        return Task.FromResult<BufferedRawFrame?>(null);
    }

    /// <inheritdoc />
    public Task<long> GetBufferedCountAsync(string bufferId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bufferId);
        cancellationToken.ThrowIfCancellationRequested();

        if (_buffers.TryGetValue(bufferId, out ConcurrentQueue<BufferedRawFrame>? queue))
        {
            return Task.FromResult((long)queue.Count);
        }

        return Task.FromResult(0L);
    }

    /// <inheritdoc />
    public Task ClearAsync(string bufferId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bufferId);
        cancellationToken.ThrowIfCancellationRequested();

        _buffers.TryRemove(bufferId, out _);
        return Task.CompletedTask;
    }
}
