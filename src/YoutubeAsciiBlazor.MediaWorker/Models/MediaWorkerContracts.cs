namespace YoutubeAsciiBlazor.MediaWorker.Models;

/// <summary>
/// Request payload for streaming scaled raw RGB24 video frames from FFmpeg.
/// </summary>
/// <param name="StreamUrl">HTTP(S) stream URL or FFmpeg <c>lavfi</c> filter graph when <paramref name="IsSyntheticDemo"/> is <see langword="true"/>.</param>
/// <param name="IsSyntheticDemo"><see langword="true"/> when <paramref name="StreamUrl"/> is an FFmpeg <c>lavfi</c> procedural source.</param>
/// <param name="Columns">Target width in pixels (ASCII columns).</param>
/// <param name="Rows">Target height in pixels (ASCII rows).</param>
/// <param name="TargetFps">Target output frame rate.</param>
/// <param name="StartOffsetSeconds">Seek offset in seconds for non-synthetic streams.</param>
/// <param name="HttpHeaders">Optional HTTP request headers passed to FFmpeg.</param>
/// <param name="RealTimePacing">
/// When <see langword="true"/>, passes <c>-re</c> so FFmpeg paces decoding at native real-time speed.
/// When <see langword="false"/> for non-synthetic VOD streams, omits <c>-re</c> so FFmpeg burst-decodes frames into the read-ahead buffer.
/// </param>
public sealed record FrameStreamRequest(
    string StreamUrl,
    bool IsSyntheticDemo,
    int Columns,
    int Rows,
    int TargetFps,
    double StartOffsetSeconds = 0,
    Dictionary<string, string>? HttpHeaders = null,
    bool RealTimePacing = true
);

/// <summary>
/// Request payload for transcoding and streaming live MP3 audio from FFmpeg.
/// </summary>
/// <param name="AudioStreamUrl">Direct HTTP(S) audio or muxed video URL.</param>
/// <param name="StartOffsetSeconds">Seek offset in seconds.</param>
/// <param name="HttpHeaders">Optional HTTP request headers passed to FFmpeg.</param>
public sealed record AudioStreamRequest(
    string AudioStreamUrl,
    double StartOffsetSeconds = 0,
    Dictionary<string, string>? HttpHeaders = null
);

/// <summary>
/// Request payload for resolving a YouTube video via the containerized <c>yt-dlp</c> fallback.
/// </summary>
/// <param name="VideoId">Canonical 11-character YouTube video ID.</param>
public sealed record YtDlpResolveRequest(string VideoId);
