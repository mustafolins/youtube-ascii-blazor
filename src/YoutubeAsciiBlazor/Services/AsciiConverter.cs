using System.Buffers;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using YoutubeAsciiBlazor.Models;

namespace YoutubeAsciiBlazor.Services;

/// <summary>
/// High-throughput, low-allocation RGB24-to-ASCII converter using Rec.709 luminance,
/// chroma-aware shadow lifting, precomputed fused perceptual lookup tables, and AVX2/FMA SIMD acceleration.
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
    private const double Rec709Weight = 1.0 - ChromaLiftWeight;

    // Fused [0, 255] luminance weights: (0.2126*R + 0.7152*G + 0.0722*B) * 0.88 + max(R, G, B) * 0.12.
    private const float WeightR = (float)(0.2126 * Rec709Weight);
    private const float WeightG = (float)(0.7152 * Rec709Weight);
    private const float WeightB = (float)(0.0722 * Rec709Weight);
    private const float WeightMax = (float)ChromaLiftWeight;

    // Only fan out across worker threads for very large grids where parallelism outweighs ThreadPool dispatch cost.
    private const int ParallelPixelThreshold = 65_536;
    private const int ParallelMinRows = 32;

    private const byte ZeroMask = 0x80;

    private static readonly double[] GammaLut = BuildGammaLut();
    // 10 precomputed fused char[256] lookup tables: 5 CharacterSetPreset values x 2 effectiveInvert states.
    private static readonly char[][] FusedCharLuts = BuildFusedCharLuts(GammaLut);

    // AVX2 vpshufb deinterleave masks for 8 packed RGB24 pixels (24 bytes):
    // Low 128-bit lane holds bytes [0..15] (pixels 0..3 at offsets 0..11).
    // High 128-bit lane holds bytes [8..23] (pixels 4..7 at relative offsets 4..15).
    private static Vector256<byte> ShuffleMaskR => Vector256.Create(
        Vector128.Create(
            (byte)0, ZeroMask, ZeroMask, ZeroMask,
            (byte)3, ZeroMask, ZeroMask, ZeroMask,
            (byte)6, ZeroMask, ZeroMask, ZeroMask,
            (byte)9, ZeroMask, ZeroMask, ZeroMask),
        Vector128.Create(
            (byte)4, ZeroMask, ZeroMask, ZeroMask,
            (byte)7, ZeroMask, ZeroMask, ZeroMask,
            (byte)10, ZeroMask, ZeroMask, ZeroMask,
            (byte)13, ZeroMask, ZeroMask, ZeroMask));

    private static Vector256<byte> ShuffleMaskG => Vector256.Create(
        Vector128.Create(
            (byte)1, ZeroMask, ZeroMask, ZeroMask,
            (byte)4, ZeroMask, ZeroMask, ZeroMask,
            (byte)7, ZeroMask, ZeroMask, ZeroMask,
            (byte)10, ZeroMask, ZeroMask, ZeroMask),
        Vector128.Create(
            (byte)5, ZeroMask, ZeroMask, ZeroMask,
            (byte)8, ZeroMask, ZeroMask, ZeroMask,
            (byte)11, ZeroMask, ZeroMask, ZeroMask,
            (byte)14, ZeroMask, ZeroMask, ZeroMask));

    private static Vector256<byte> ShuffleMaskB => Vector256.Create(
        Vector128.Create(
            (byte)2, ZeroMask, ZeroMask, ZeroMask,
            (byte)5, ZeroMask, ZeroMask, ZeroMask,
            (byte)8, ZeroMask, ZeroMask, ZeroMask,
            (byte)11, ZeroMask, ZeroMask, ZeroMask),
        Vector128.Create(
            (byte)6, ZeroMask, ZeroMask, ZeroMask,
            (byte)9, ZeroMask, ZeroMask, ZeroMask,
            (byte)12, ZeroMask, ZeroMask, ZeroMask,
            (byte)15, ZeroMask, ZeroMask, ZeroMask));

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

    private static char[][] BuildFusedCharLuts(double[] gammaLut)
    {
        ReadOnlySpan<string> ramps =
        [
            StandardRamp,
            DetailedRamp,
            BlocksRamp,
            MatrixRamp,
            MinimalRamp
        ];

        var luts = new char[ramps.Length * 2][];
        for (int presetIdx = 0; presetIdx < ramps.Length; presetIdx++)
        {
            string ramp = ramps[presetIdx];
            int maxIndex = ramp.Length - 1;
            var normal = new char[256];
            var inverted = new char[256];

            for (int i = 0; i < 256; i++)
            {
                double gamma = gammaLut[i];
                normal[i] = ramp[(int)Math.Round(gamma * maxIndex)];
                inverted[i] = ramp[(int)Math.Round((1.0 - gamma) * maxIndex)];
            }

            luts[presetIdx << 1] = normal;
            luts[(presetIdx << 1) | 1] = inverted;
        }

        return luts;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static char[] GetFusedCharLut(CharacterSetPreset preset, bool effectiveInvert)
    {
        int presetIdx = preset switch
        {
            CharacterSetPreset.Standard => 0,
            CharacterSetPreset.Detailed => 1,
            CharacterSetPreset.Blocks => 2,
            CharacterSetPreset.Matrix => 3,
            CharacterSetPreset.Minimal => 4,
            _ => 0
        };

        return FusedCharLuts[(presetIdx << 1) | (effectiveInvert ? 1 : 0)];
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

        double contrast = double.IsNaN(options.Contrast)
            ? 1.0
            : Math.Clamp(options.Contrast, 0.5, 2.5);
        // LightPaper renders dark ink on bright paper, so invert luminance automatically unless user toggles Invert.
        bool effectiveInvert = options.Invert ^ (options.Theme == ColorTheme.LightPaper);
        bool applyContrast = Math.Abs(contrast - 1.0) > 1e-6;
        char[] fusedLut = GetFusedCharLut(options.CharacterSet, effectiveInvert);

        float contrastF = (float)contrast;
        // Fold rounding (+0.5) into contrast bias: (luma255 - 127.5) * c + 127.5 + 0.5 = luma255 * c + (128.0 - 127.5 * c).
        float contrastBiasF = (float)(128.0 - 127.5 * contrast);

        byte[]? rgbBytes = null;
        if (options.TrueColor)
        {
            rgbBytes = new byte[expectedBytes];
            rgb24[..expectedBytes].CopyTo(rgbBytes);
        }

        int totalChars = pixelCount + (rows - 1);
        char[] charBuffer = ArrayPool<char>.Shared.Rent(totalChars);

        string text;
        try
        {
            if (pixelCount >= ParallelPixelThreshold && rows >= ParallelMinRows && Environment.ProcessorCount > 1)
            {
                ConvertRowsParallel(
                    rgb24,
                    rgbBytes,
                    expectedBytes,
                    charBuffer,
                    totalChars,
                    columns,
                    rows,
                    fusedLut,
                    applyContrast,
                    contrastF,
                    contrastBiasF);
            }
            else
            {
                ConvertRows(
                    rgb24[..expectedBytes],
                    charBuffer.AsSpan(0, totalChars),
                    columns,
                    startRow: 0,
                    endRow: rows,
                    totalRows: rows,
                    fusedLut,
                    applyContrast,
                    contrastF,
                    contrastBiasF);
            }

            text = new string(charBuffer.AsSpan(0, totalChars));
        }
        finally
        {
            ArrayPool<char>.Shared.Return(charBuffer);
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

    private static void ConvertRowsParallel(
        ReadOnlySpan<byte> rgb24,
        byte[]? existingRgbCopy,
        int expectedBytes,
        char[] charBuffer,
        int totalChars,
        int columns,
        int rows,
        char[] fusedLut,
        bool applyContrast,
        float contrastF,
        float contrastBiasF)
    {
        byte[]? rentedRgb = null;
        byte[] parallelRgb;
        if (existingRgbCopy is not null)
        {
            parallelRgb = existingRgbCopy;
        }
        else
        {
            rentedRgb = ArrayPool<byte>.Shared.Rent(expectedBytes);
            rgb24[..expectedBytes].CopyTo(rentedRgb);
            parallelRgb = rentedRgb;
        }

        try
        {
            int chunkCount = Math.Max(1, Math.Min(Environment.ProcessorCount, rows / 16));
            int rowsPerChunk = (rows + chunkCount - 1) / chunkCount;

            Parallel.For(0, chunkCount, chunkIdx =>
            {
                int startRow = chunkIdx * rowsPerChunk;
                if (startRow >= rows)
                {
                    return;
                }

                int endRow = Math.Min(startRow + rowsPerChunk, rows);
                ConvertRows(
                    parallelRgb.AsSpan(0, expectedBytes),
                    charBuffer.AsSpan(0, totalChars),
                    columns,
                    startRow,
                    endRow,
                    rows,
                    fusedLut,
                    applyContrast,
                    contrastF,
                    contrastBiasF);
            });
        }
        finally
        {
            if (rentedRgb is not null)
            {
                ArrayPool<byte>.Shared.Return(rentedRgb);
            }
        }
    }

    private static void ConvertRows(
        ReadOnlySpan<byte> rgb24,
        Span<char> output,
        int columns,
        int startRow,
        int endRow,
        int totalRows,
        char[] fusedLut,
        bool applyContrast,
        float contrastF,
        float contrastBiasF)
    {
        if (Avx2.IsSupported)
        {
            if (!applyContrast)
            {
                ConvertRowsAvx2NoContrast(rgb24, output, columns, startRow, endRow, totalRows, fusedLut);
            }
            else
            {
                ConvertRowsAvx2WithContrast(rgb24, output, columns, startRow, endRow, totalRows, fusedLut, contrastF, contrastBiasF);
            }
        }
        else
        {
            ConvertRowsScalar(rgb24, output, columns, startRow, endRow, totalRows, fusedLut, applyContrast, contrastF, contrastBiasF);
        }
    }

    private static void ConvertRowsAvx2NoContrast(
        ReadOnlySpan<byte> rgb24,
        Span<char> output,
        int columns,
        int startRow,
        int endRow,
        int totalRows,
        char[] fusedLut)
    {
        Vector256<byte> maskR = ShuffleMaskR;
        Vector256<byte> maskG = ShuffleMaskG;
        Vector256<byte> maskB = ShuffleMaskB;

        Vector256<float> vWeightR = Vector256.Create(WeightR);
        Vector256<float> vWeightG = Vector256.Create(WeightG);
        Vector256<float> vWeightB = Vector256.Create(WeightB);
        Vector256<float> vWeightMax = Vector256.Create(WeightMax);
        Vector256<float> vHalf = Vector256.Create(0.5f);
        Vector256<float> vMaxClamp = Vector256.Create(255.5f);

        ref byte srcRef = ref MemoryMarshal.GetReference(rgb24);
        ref char dstRef = ref MemoryMarshal.GetReference(output);
        ref char lutRef = ref MemoryMarshal.GetArrayDataReference(fusedLut);

        int rowByteStride = columns * 3;
        int rowCharStride = columns + 1;
        int simdEnd = columns - 8;

        for (int y = startRow; y < endRow; y++)
        {
            int srcOffset = y * rowByteStride;
            int dstOffset = y * rowCharStride;
            int x = 0;

            for (; x <= simdEnd; x += 8)
            {
                Vector128<byte> lo = Vector128.LoadUnsafe(in srcRef, (nuint)srcOffset);
                Vector128<byte> hi = Vector128.LoadUnsafe(in srcRef, (nuint)(srcOffset + 8));
                Vector256<byte> rgb = Vector256.Create(lo, hi);

                Vector256<float> rf = Avx.ConvertToVector256Single(Avx2.Shuffle(rgb, maskR).AsInt32());
                Vector256<float> gf = Avx.ConvertToVector256Single(Avx2.Shuffle(rgb, maskG).AsInt32());
                Vector256<float> bf = Avx.ConvertToVector256Single(Avx2.Shuffle(rgb, maskB).AsInt32());
                Vector256<float> maxF = Avx.Max(Avx.Max(rf, gf), bf);

                Vector256<float> luma255;
                if (Fma.IsSupported)
                {
                    luma255 = Fma.MultiplyAdd(rf, vWeightR, vHalf);
                    luma255 = Fma.MultiplyAdd(gf, vWeightG, luma255);
                    luma255 = Fma.MultiplyAdd(bf, vWeightB, luma255);
                    luma255 = Fma.MultiplyAdd(maxF, vWeightMax, luma255);
                }
                else
                {
                    luma255 = Avx.Add(
                        Avx.Add(Avx.Multiply(rf, vWeightR), Avx.Multiply(gf, vWeightG)),
                        Avx.Add(Avx.Multiply(bf, vWeightB), Avx.Add(Avx.Multiply(maxF, vWeightMax), vHalf)));
                }

                luma255 = Avx.Min(luma255, vMaxClamp);
                Vector256<int> idxVec = Avx.ConvertToVector256Int32WithTruncation(luma255);

                WriteEightChars(idxVec, ref lutRef, ref dstRef, dstOffset);
                srcOffset += 24;
                dstOffset += 8;
            }

            // Scalar folded-LUT tail for remaining pixels (columns % 8).
            for (; x < columns; x++)
            {
                byte r = Unsafe.Add(ref srcRef, srcOffset);
                byte g = Unsafe.Add(ref srcRef, srcOffset + 1);
                byte b = Unsafe.Add(ref srcRef, srcOffset + 2);
                srcOffset += 3;

                byte maxChannel = r >= g ? (r >= b ? r : b) : (g >= b ? g : b);
                float luma255 = WeightR * r + WeightG * g + WeightB * b + WeightMax * maxChannel + 0.5f;
                if (luma255 > 255.5f)
                {
                    luma255 = 255.5f;
                }

                Unsafe.Add(ref dstRef, dstOffset++) = Unsafe.Add(ref lutRef, (int)luma255);
            }

            if (y < totalRows - 1)
            {
                Unsafe.Add(ref dstRef, dstOffset) = '\n';
            }
        }
    }

    private static void ConvertRowsAvx2WithContrast(
        ReadOnlySpan<byte> rgb24,
        Span<char> output,
        int columns,
        int startRow,
        int endRow,
        int totalRows,
        char[] fusedLut,
        float contrastF,
        float contrastBiasF)
    {
        Vector256<byte> maskR = ShuffleMaskR;
        Vector256<byte> maskG = ShuffleMaskG;
        Vector256<byte> maskB = ShuffleMaskB;

        Vector256<float> vWeightR = Vector256.Create(WeightR);
        Vector256<float> vWeightG = Vector256.Create(WeightG);
        Vector256<float> vWeightB = Vector256.Create(WeightB);
        Vector256<float> vWeightMax = Vector256.Create(WeightMax);
        Vector256<float> vContrast = Vector256.Create(contrastF);
        Vector256<float> vContrastBias = Vector256.Create(contrastBiasF);
        Vector256<float> vMinClamp = Vector256.Create(0.5f);
        Vector256<float> vMaxClamp = Vector256.Create(255.5f);

        ref byte srcRef = ref MemoryMarshal.GetReference(rgb24);
        ref char dstRef = ref MemoryMarshal.GetReference(output);
        ref char lutRef = ref MemoryMarshal.GetArrayDataReference(fusedLut);

        int rowByteStride = columns * 3;
        int rowCharStride = columns + 1;
        int simdEnd = columns - 8;

        for (int y = startRow; y < endRow; y++)
        {
            int srcOffset = y * rowByteStride;
            int dstOffset = y * rowCharStride;
            int x = 0;

            for (; x <= simdEnd; x += 8)
            {
                Vector128<byte> lo = Vector128.LoadUnsafe(in srcRef, (nuint)srcOffset);
                Vector128<byte> hi = Vector128.LoadUnsafe(in srcRef, (nuint)(srcOffset + 8));
                Vector256<byte> rgb = Vector256.Create(lo, hi);

                Vector256<float> rf = Avx.ConvertToVector256Single(Avx2.Shuffle(rgb, maskR).AsInt32());
                Vector256<float> gf = Avx.ConvertToVector256Single(Avx2.Shuffle(rgb, maskG).AsInt32());
                Vector256<float> bf = Avx.ConvertToVector256Single(Avx2.Shuffle(rgb, maskB).AsInt32());
                Vector256<float> maxF = Avx.Max(Avx.Max(rf, gf), bf);

                Vector256<float> luma255;
                if (Fma.IsSupported)
                {
                    luma255 = Avx.Multiply(rf, vWeightR);
                    luma255 = Fma.MultiplyAdd(gf, vWeightG, luma255);
                    luma255 = Fma.MultiplyAdd(bf, vWeightB, luma255);
                    luma255 = Fma.MultiplyAdd(maxF, vWeightMax, luma255);
                    luma255 = Fma.MultiplyAdd(luma255, vContrast, vContrastBias);
                }
                else
                {
                    luma255 = Avx.Add(
                        Avx.Add(Avx.Multiply(rf, vWeightR), Avx.Multiply(gf, vWeightG)),
                        Avx.Add(Avx.Multiply(bf, vWeightB), Avx.Multiply(maxF, vWeightMax)));
                    luma255 = Avx.Add(Avx.Multiply(luma255, vContrast), vContrastBias);
                }

                luma255 = Avx.Min(Avx.Max(luma255, vMinClamp), vMaxClamp);
                Vector256<int> idxVec = Avx.ConvertToVector256Int32WithTruncation(luma255);

                WriteEightChars(idxVec, ref lutRef, ref dstRef, dstOffset);
                srcOffset += 24;
                dstOffset += 8;
            }

            // Scalar folded-LUT tail for remaining pixels (columns % 8).
            for (; x < columns; x++)
            {
                byte r = Unsafe.Add(ref srcRef, srcOffset);
                byte g = Unsafe.Add(ref srcRef, srcOffset + 1);
                byte b = Unsafe.Add(ref srcRef, srcOffset + 2);
                srcOffset += 3;

                byte maxChannel = r >= g ? (r >= b ? r : b) : (g >= b ? g : b);
                float luma255 = (WeightR * r + WeightG * g + WeightB * b + WeightMax * maxChannel) * contrastF + contrastBiasF;
                if (luma255 < 0.5f)
                {
                    luma255 = 0.5f;
                }
                else if (luma255 > 255.5f)
                {
                    luma255 = 255.5f;
                }

                Unsafe.Add(ref dstRef, dstOffset++) = Unsafe.Add(ref lutRef, (int)luma255);
            }

            if (y < totalRows - 1)
            {
                Unsafe.Add(ref dstRef, dstOffset) = '\n';
            }
        }
    }

    private static void ConvertRowsScalar(
        ReadOnlySpan<byte> rgb24,
        Span<char> output,
        int columns,
        int startRow,
        int endRow,
        int totalRows,
        char[] fusedLut,
        bool applyContrast,
        float contrastF,
        float contrastBiasF)
    {
        ref byte srcRef = ref MemoryMarshal.GetReference(rgb24);
        ref char dstRef = ref MemoryMarshal.GetReference(output);
        ref char lutRef = ref MemoryMarshal.GetArrayDataReference(fusedLut);

        int rowByteStride = columns * 3;
        int rowCharStride = columns + 1;

        for (int y = startRow; y < endRow; y++)
        {
            int srcOffset = y * rowByteStride;
            int dstOffset = y * rowCharStride;

            if (!applyContrast)
            {
                for (int x = 0; x < columns; x++)
                {
                    byte r = Unsafe.Add(ref srcRef, srcOffset);
                    byte g = Unsafe.Add(ref srcRef, srcOffset + 1);
                    byte b = Unsafe.Add(ref srcRef, srcOffset + 2);
                    srcOffset += 3;

                    byte maxChannel = r >= g ? (r >= b ? r : b) : (g >= b ? g : b);
                    float luma255 = WeightR * r + WeightG * g + WeightB * b + WeightMax * maxChannel + 0.5f;
                    if (luma255 > 255.5f)
                    {
                        luma255 = 255.5f;
                    }

                    Unsafe.Add(ref dstRef, dstOffset++) = Unsafe.Add(ref lutRef, (int)luma255);
                }
            }
            else
            {
                for (int x = 0; x < columns; x++)
                {
                    byte r = Unsafe.Add(ref srcRef, srcOffset);
                    byte g = Unsafe.Add(ref srcRef, srcOffset + 1);
                    byte b = Unsafe.Add(ref srcRef, srcOffset + 2);
                    srcOffset += 3;

                    byte maxChannel = r >= g ? (r >= b ? r : b) : (g >= b ? g : b);
                    float luma255 = (WeightR * r + WeightG * g + WeightB * b + WeightMax * maxChannel) * contrastF + contrastBiasF;
                    if (luma255 < 0.5f)
                    {
                        luma255 = 0.5f;
                    }
                    else if (luma255 > 255.5f)
                    {
                        luma255 = 255.5f;
                    }

                    Unsafe.Add(ref dstRef, dstOffset++) = Unsafe.Add(ref lutRef, (int)luma255);
                }
            }

            if (y < totalRows - 1)
            {
                Unsafe.Add(ref dstRef, dstOffset) = '\n';
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteEightChars(Vector256<int> idxVec, ref char lutRef, ref char dstRef, int dstOffset)
    {
        Vector128<ulong> lo = idxVec.GetLower().AsUInt64();
        Vector128<ulong> hi = idxVec.GetUpper().AsUInt64();

        ulong lo01 = lo.GetElement(0);
        ulong lo23 = lo.GetElement(1);
        ulong hi45 = hi.GetElement(0);
        ulong hi67 = hi.GetElement(1);

        ref char dst = ref Unsafe.Add(ref dstRef, dstOffset);
        dst = Unsafe.Add(ref lutRef, (nuint)(uint)lo01);
        Unsafe.Add(ref dst, 1) = Unsafe.Add(ref lutRef, (nuint)(lo01 >> 32));
        Unsafe.Add(ref dst, 2) = Unsafe.Add(ref lutRef, (nuint)(uint)lo23);
        Unsafe.Add(ref dst, 3) = Unsafe.Add(ref lutRef, (nuint)(lo23 >> 32));
        Unsafe.Add(ref dst, 4) = Unsafe.Add(ref lutRef, (nuint)(uint)hi45);
        Unsafe.Add(ref dst, 5) = Unsafe.Add(ref lutRef, (nuint)(hi45 >> 32));
        Unsafe.Add(ref dst, 6) = Unsafe.Add(ref lutRef, (nuint)(uint)hi67);
        Unsafe.Add(ref dst, 7) = Unsafe.Add(ref lutRef, (nuint)(hi67 >> 32));
    }
}
