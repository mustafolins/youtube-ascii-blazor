using System.Buffers;
using System.Diagnostics;
using YoutubeAsciiBlazor.Models;

namespace YoutubeAsciiBlazor.Services;

public sealed class AsciiConverter : IAsciiConverter
{
    private const string StandardRamp = " .:-=+*#%@";
    private const string DetailedRamp = " .'`^\",:;Il!i><~+_-?][}{1)(|\\/tfjrxnuvczXYUJCLQ0OZmwqpdbkhao*#MW&8%B@$";
    private const string BlocksRamp = " ░▒▓█";
    private const string MatrixRamp = " .:01";
    private const string MinimalRamp = " .+*#";

    public string GetCharacterRamp(CharacterSetPreset preset) => preset switch
    {
        CharacterSetPreset.Standard => StandardRamp,
        CharacterSetPreset.Detailed => DetailedRamp,
        CharacterSetPreset.Blocks => BlocksRamp,
        CharacterSetPreset.Matrix => MatrixRamp,
        CharacterSetPreset.Minimal => MinimalRamp,
        _ => StandardRamp
    };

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
        bool invert = options.Invert;
        bool applyContrast = Math.Abs(contrast - 1.0) > 1e-6;

        int totalChars = pixelCount + (rows - 1);
        char[] charBuffer = ArrayPool<char>.Shared.Rent(totalChars);

        string text;
        try
        {
            Span<char> output = charBuffer.AsSpan(0, totalChars);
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

                    double luma = (0.2126 * r + 0.7152 * g + 0.0722 * b) * inv255;

                    if (applyContrast)
                    {
                        luma = (luma - 0.5) * contrast + 0.5;
                    }

                    if (luma < 0.0)
                    {
                        luma = 0.0;
                    }
                    else if (luma > 1.0)
                    {
                        luma = 1.0;
                    }

                    if (invert)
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
