using System.Buffers;
using System.Diagnostics;
using YoutubeAsciiBlazor.Models;

namespace YoutubeAsciiBlazor.Services;

/// <summary>
/// High-throughput, low-allocation RGB24-to-ASCII converter using Rec.709 luminance,
/// chroma-aware shadow lifting, and a precomputed perceptual gamma lookup table.
/// </summary>
public sealed class AsciiConverter : IAsciiConverter
{
    private const string StandardRamp = " .:-=+*#%@";
    private const string DetailedRamp = " .'`^\",:;Il!i><~+_-?][}{1)(|\\/tfjrxnuvczXYUJCLQ0OZmwqpdbkhao*#MW&8%B@$";
    private const string BlocksRamp = " ░▒▓█";
    private const string MatrixRamp = " .:01";
    private const string MinimalRamp = " .+*#";

    // Perceptual gamma lift (gamma = 0.72) compensates for monospace glyph ink coverage (~35-48% max fill).
    private const double PerceptualGamma = 0.72;
    // Smooth chroma blend prevents saturated low-luma hues (e.g. pure blue) from collapsing to space while preserving B < R < G order.
    private const double ChromaLiftWeight = 0.12;
    private static readonly double[] GammaLut = BuildGammaLut();

    private static double[] BuildGammaLut()
    {
        var lut = new double[256];
        lut[0] = 0.0;
        for (int i = 1; i < 255; i++)
        {
            lut[i] = Math.Pow(i / 255.0, PerceptualGamma);
        }
        lut[255] = 1.0;
        return lut;
    }

    /// <inheritdoc />
    public string GetCharacterRamp(CharacterSetPreset preset) => preset switch
    {
        CharacterSetPreset.Standard => StandardRamp,
        CharacterSetPreset.Detailed => DetailedRamp,
        CharacterSetPreset.Blocks => BlocksRamp,
        CharacterSetPreset.Matrix => MatrixRamp,
        CharacterSetPreset.Minimal => MinimalRamp,
        _ => StandardRamp
    };

    /// <inheritdoc />
    public (int Columns, int Rows) CalculateGridSize(
        int targetColumns,
        int sourceWidth,
        int sourceHeight,
        double charAspectRatio = 0.48)
    {
        int safeWidth = sourceWidth > 0 ? sourceWidth : 1280;
        int safeHeight = sourceHeight > 0 ? sourceHeight : 720;
        double safeAspect = Math.Clamp(charAspectRatio, 0.30, 0.75);

        int cols = Math.Clamp(targetColumns, 40, 200);
        int rows = Math.Clamp(
            (int)Math.Round(cols * ((double)safeHeight / safeWidth) * safeAspect),
            16,
            80);

        return (cols, rows);
    }

    /// <inheritdoc />
    public AsciiFrame ConvertRgb24(
        ReadOnlySpan<byte> rgb24,
        int columns,
        int rows,
        AsciiRenderOptions options,
        long frameNumber,
        TimeSpan timestamp)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(columns);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rows);

        int pixelCount = columns * rows;
        int expectedBytes = pixelCount * 3;
        if (rgb24.Length < expectedBytes)
        {
            throw new ArgumentException(
                $"RGB24 buffer too small: expected at least {expectedBytes} bytes for {columns}x{rows}, got {rgb24.Length}.",
                nameof(rgb24));
        }

        long startTimestamp = Stopwatch.GetTimestamp();

        string ramp = GetCharacterRamp(options.CharacterSet);
        int maxIndex = ramp.Length - 1;
        double contrast = Math.Clamp(options.Contrast, 0.5, 2.5);
        // LightPaper renders dark ink on bright paper, so invert luminance automatically unless user toggles Invert.
        bool effectiveInvert = options.Invert ^ (options.Theme == ColorTheme.LightPaper);
        bool applyContrast = Math.Abs(contrast - 1.0) > 1e-6;

        int totalChars = pixelCount + (rows - 1);
        char[] charBuffer = ArrayPool<char>.Shared.Rent(totalChars);

        string text;
        try
        {
            Span<char> output = charBuffer.AsSpan(0, totalChars);
            double[] gammaLut = GammaLut;
            int srcIndex = 0;
            int dstIndex = 0;
            const double inv255 = 1.0 / 255.0;

            for (int y = 0; y < rows; y++)
            {
                for (int x = 0; x < columns; x++)
                {
                    byte r = rgb24[srcIndex];
                    byte g = rgb24[srcIndex + 1];
                    byte b = rgb24[srcIndex + 2];
                    srcIndex += 3;

                    double rec709 = (0.2126 * r + 0.7152 * g + 0.0722 * b) * inv255;
                    byte maxChannel = r >= g ? (r >= b ? r : b) : (g >= b ? g : b);
                    double maxCh = maxChannel * inv255;
                    double luma = rec709 + ChromaLiftWeight * (maxCh - rec709);

                    if (applyContrast)
                    {
                        luma = (luma - 0.5) * contrast + 0.5;
                    }

                    if (luma <= 0.0)
                    {
                        luma = 0.0;
                    }
                    else if (luma >= 1.0)
                    {
                        luma = 1.0;
                    }
                    else
                    {
                        luma = gammaLut[(int)(luma * 255.0 + 0.5)];
                    }

                    if (effectiveInvert)
                    {
                        luma = 1.0 - luma;
                    }

                    int charIdx = (int)Math.Round(luma * maxIndex);
                    output[dstIndex++] = ramp[charIdx];
                }

                if (y < rows - 1)
                {
                    output[dstIndex++] = '\n';
                }
            }

            text = new string(output);
        }
        finally
        {
            ArrayPool<char>.Shared.Return(charBuffer);
        }

        byte[]? rgbBytes = null;
        if (options.TrueColor)
        {
            rgbBytes = new byte[expectedBytes];
            rgb24[..expectedBytes].CopyTo(rgbBytes);
        }

        double conversionMs = Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;

        return new AsciiFrame(
            FrameNumber: frameNumber,
            Columns: columns,
            Rows: rows,
            Text: text,
            RgbBytes: rgbBytes,
            Timestamp: timestamp,
            ConversionMs: conversionMs);
    }
}
