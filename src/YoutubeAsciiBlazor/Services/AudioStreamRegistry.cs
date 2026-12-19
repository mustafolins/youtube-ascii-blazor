using System.Collections.Concurrent;
using YoutubeAsciiBlazor.Models;

namespace YoutubeAsciiBlazor.Services;

public sealed class AudioStreamRegistry : IAudioStreamRegistry
{
    private readonly ConcurrentDictionary<string, VideoInfo> _entries = new(StringComparer.Ordinal);

    public void Register(string token, VideoInfo video)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return;
        }

        ArgumentNullException.ThrowIfNull(video);
        _entries[token] = video;
    }

    public void Unregister(string token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return;
        }

        _entries.TryRemove(token, out _);
    }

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
