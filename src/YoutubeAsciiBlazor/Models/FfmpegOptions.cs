namespace YoutubeAsciiBlazor.Models;

/// <summary>
/// Hardware-accelerated video decoding mode for FFmpeg frame extraction.
/// </summary>
public enum FfmpegHardwareAcceleration
{
    /// <summary>Always decode video frames on the CPU without hardware acceleration flags.</summary>
    None,

    /// <summary>Probe local FFmpeg and GPU device availability once and select CUDA or VAAPI when supported.</summary>
    Auto,

    /// <summary>Use NVIDIA NVDEC hardware decoding via <c>-hwaccel cuda</c> for non-synthetic streams.</summary>
    Cuda,

    /// <summary>Use Video Acceleration API hardware decoding via <c>-hwaccel vaapi</c> for non-synthetic streams.</summary>
    Vaapi
}

/// <summary>
/// Configuration options for local FFmpeg video decoding.
/// </summary>
public sealed class FfmpegOptions
{
    /// <summary>Configuration section name (<c>Ffmpeg</c>) bound from application settings.</summary>
    public const string SectionName = "Ffmpeg";

    /// <summary>
    /// Hardware-accelerated decoding mode. Defaults to <see cref="FfmpegHardwareAcceleration.None"/>.
    /// </summary>
    public FfmpegHardwareAcceleration HardwareAcceleration { get; set; } = FfmpegHardwareAcceleration.None;
}
