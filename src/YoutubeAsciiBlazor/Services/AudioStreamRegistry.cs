using System.Collections.Concurrent;
using YoutubeAsciiBlazor.Models;

namespace YoutubeAsciiBlazor.Services;

/// <summary>
/// Concurrent in-memory implementation of <see cref="IAudioStreamRegistry"/> backed by <see cref="ConcurrentDictionary{TKey, TValue}"/>.
/// </summary>
public sealed class AudioStreamRegistry : IAudioStreamRegistry
{
    private readonly ConcurrentDictionary<string, VideoInfo> _entries = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public void Register(string token, VideoInfo video)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return;
        }

        ArgumentNullException.ThrowIfNull(video);
        _entries[token] = video;
    }

    /// <inheritdoc />
    public void Unregister(string token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return;
        }

        _entries.TryRemove(token, out _);
    }

    /// <inheritdoc />
    public bool TryGet(string token, out VideoInfo? video)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            video = null;
            return false;
        }

        if (_entries.TryGetValue(token, out VideoInfo? existing))
        {
            video = existing;
            return true;
        }

        video = null;
        return false;
    }
}
