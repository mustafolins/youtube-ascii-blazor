using Xunit;
using YoutubeAsciiBlazor.Models;
using YoutubeAsciiBlazor.Services;

namespace YoutubeAsciiBlazor.Tests;

public class AsciiConverterTests
{
    private readonly AsciiConverter _converter = new();

    [Theory]
    [InlineData(CharacterSetPreset.Standard, " .:-=+*#%@")]
    [InlineData(CharacterSetPreset.Blocks, " ░▒▓█")]
    [InlineData(CharacterSetPreset.Matrix, " .:01")]
    [InlineData(CharacterSetPreset.Minimal, " .+*#")]
    public void GetCharacterRamp_ReturnsExpectedRampForStandardPresets(CharacterSetPreset preset, string expected)
    {
        var ramp = _converter.GetCharacterRamp(preset);

        Assert.Equal(expected, ramp);
    }

    [Fact]
    public void GetCharacterRamp_Detailed_HasAtLeastSixtyFiveCharsStartingWithSpace()
    {
        var ramp = _converter.GetCharacterRamp(CharacterSetPreset.Detailed);

        Assert.True(ramp.Length >= 65, $"Expected detailed ramp length >= 65, got {ramp.Length}");
        Assert.Equal(' ', ramp[0]);
        Assert.False(char.IsWhiteSpace(ramp[^1]));
    }

    [Fact]
    public void GetCharacterRamp_AllFivePresetsAreValidAndNonEmpty()
    {
        var presets = Enum.GetValues<CharacterSetPreset>();
        Assert.Equal(5, presets.Length);

        foreach (var preset in presets)
        {
            var ramp = _converter.GetCharacterRamp(preset);
            Assert.False(string.IsNullOrEmpty(ramp));
            Assert.True(ramp.Length >= 4, $"Preset {preset} ramp is unexpectedly short: '{ramp}'");
            Assert.Equal(' ', ramp[0]);
            Assert.NotEqual(ramp[0], ramp[^1]);
        }
    }

    [Theory]
    [InlineData(CharacterSetPreset.Standard)]
    [InlineData(CharacterSetPreset.Detailed)]
    [InlineData(CharacterSetPreset.Blocks)]
    [InlineData(CharacterSetPreset.Matrix)]
    [InlineData(CharacterSetPreset.Minimal)]
    public void ConvertRgb24_MapsPureBlackAndPureWhiteToRampExtremes(CharacterSetPreset preset)
    {
        var ramp = _converter.GetCharacterRamp(preset);
        var options = new AsciiRenderOptions
        {
            CharacterSet = preset,
            Contrast = 1.0,
            Invert = false,
            Theme = ColorTheme.PhosphorGreen
        };

        // 2x1 frame: pixel 0 is pure black, pixel 1 is pure white.
        byte[] rgb = [0, 0, 0, 255, 255, 255];

        var frame = _converter.ConvertRgb24(rgb, columns: 2, rows: 1, options, frameNumber: 1, timestamp: TimeSpan.FromMilliseconds(50));

        Assert.Equal(2, frame.Text.Length);
        Assert.Equal(ramp[0], frame.Text[0]);
        Assert.Equal(ramp[^1], frame.Text[1]);
    }

    [Fact]
    public void ConvertRgb24_Rec709LuminanceOrdersGreenBrighterThanRedBrighterThanBlue()
    {
        var ramp = _converter.GetCharacterRamp(CharacterSetPreset.Detailed);
        var options = new AsciiRenderOptions
        {
            CharacterSet = CharacterSetPreset.Detailed,
            Contrast = 1.0,
            Invert = false
        };

        // 3x1 frame: Pure Blue (0.0722), Pure Red (0.2126), Pure Green (0.7152)
        byte[] rgb =
        [
            0, 0, 255,
            255, 0, 0,
            0, 255, 0
        ];

        var frame = _converter.ConvertRgb24(rgb, columns: 3, rows: 1, options, frameNumber: 2, timestamp: TimeSpan.Zero);

        int blueIndex = ramp.IndexOf(frame.Text[0]);
        int redIndex = ramp.IndexOf(frame.Text[1]);
        int greenIndex = ramp.IndexOf(frame.Text[2]);

        Assert.True(blueIndex >= 0 && redIndex >= 0 && greenIndex >= 0);
        Assert.True(blueIndex < redIndex, $"Expected blue ({blueIndex}) < red ({redIndex})");
        Assert.True(redIndex < greenIndex, $"Expected red ({redIndex}) < green ({greenIndex})");
    }

    [Fact]
    public void ConvertRgb24_InvertFlagReversesBlackAndWhiteMapping()
    {
        var ramp = _converter.GetCharacterRamp(CharacterSetPreset.Standard);
        var options = new AsciiRenderOptions
        {
            CharacterSet = CharacterSetPreset.Standard,
            Contrast = 1.0,
            Invert = true
        };

        byte[] rgb = [0, 0, 0, 255, 255, 255];

        var frame = _converter.ConvertRgb24(rgb, columns: 2, rows: 1, options, frameNumber: 3, timestamp: TimeSpan.Zero);

        Assert.Equal(ramp[^1], frame.Text[0]);
        Assert.Equal(ramp[0], frame.Text[1]);
    }

    [Fact]
    public void ConvertRgb24_ContrastAdjustmentExpandsAroundMidpoint()
    {
        var ramp = _converter.GetCharacterRamp(CharacterSetPreset.Detailed);

        // Pixel 0: mid-dark (90 -> ~0.353 < 0.5), Pixel 1: mid-bright (165 -> ~0.647 > 0.5)
        byte[] rgb = [90, 90, 90, 165, 165, 165];

        var lowContrastFrame = _converter.ConvertRgb24(
            rgb,
            columns: 2,
            rows: 1,
            new AsciiRenderOptions { CharacterSet = CharacterSetPreset.Detailed, Contrast = 0.5 },
            frameNumber: 1,
            timestamp: TimeSpan.Zero);

        var highContrastFrame = _converter.ConvertRgb24(
            rgb,
            columns: 2,
            rows: 1,
            new AsciiRenderOptions { CharacterSet = CharacterSetPreset.Detailed, Contrast = 2.0 },
            frameNumber: 2,
            timestamp: TimeSpan.Zero);

        int lowDarkIdx = ramp.IndexOf(lowContrastFrame.Text[0]);
        int highDarkIdx = ramp.IndexOf(highContrastFrame.Text[0]);
        int lowBrightIdx = ramp.IndexOf(lowContrastFrame.Text[1]);
        int highBrightIdx = ramp.IndexOf(highContrastFrame.Text[1]);

        Assert.True(highDarkIdx < lowDarkIdx, $"Expected high contrast dark ({highDarkIdx}) < low contrast dark ({lowDarkIdx})");
        Assert.True(highBrightIdx > lowBrightIdx, $"Expected high contrast bright ({highBrightIdx}) > low contrast bright ({lowBrightIdx})");
    }

    [Theory]
    [InlineData(120, 1920, 1080, 0.48, 120, 32)]
    [InlineData(20, 1920, 1080, 0.48, 40, 16)]   // Columns clamped up to 40, rows clamped up to 16
    [InlineData(350, 1920, 1080, 0.48, 200, 54)] // Columns clamped down to 200
    [InlineData(120, 4000, 100, 0.48, 120, 16)]  // Ultra-wide clamped to min 16 rows
    [InlineData(120, 100, 4000, 0.48, 120, 80)]  // Ultra-tall clamped to max 80 rows
    [InlineData(100, 1000, 1000, 0.50, 100, 50)] // Square video
    public void CalculateGridSize_AppliesAspectRatioAndClampsBounds(
        int targetColumns,
        int sourceWidth,
        int sourceHeight,
        double charAspectRatio,
        int expectedCols,
        int expectedRows)
    {
        var (cols, rows) = _converter.CalculateGridSize(targetColumns, sourceWidth, sourceHeight, charAspectRatio);

        Assert.Equal(expectedCols, cols);
        Assert.Equal(expectedRows, rows);
    }

    [Fact]
    public void CalculateGridSize_HandlesZeroOrNegativeSourceDimensionsGracefully()
    {
        var (cols, rows) = _converter.CalculateGridSize(120, 0, 0);

        Assert.InRange(cols, 40, 200);
        Assert.InRange(rows, 16, 80);
    }

    [Fact]
    public void ConvertRgb24_ProducesExactLineCountsDimensionsAndMetadata()
    {
        const int cols = 48;
        const int rows = 20;
        var rgb = new byte[cols * rows * 3];
        for (int i = 0; i < rgb.Length; i++)
        {
            rgb[i] = (byte)(i % 256);
        }

        var timestamp = TimeSpan.FromSeconds(1.25);
        var frame = _converter.ConvertRgb24(rgb, cols, rows, new AsciiRenderOptions(), frameNumber: 42, timestamp);

        Assert.Equal(42, frame.FrameNumber);
        Assert.Equal(cols, frame.Columns);
        Assert.Equal(rows, frame.Rows);
        Assert.Equal(timestamp, frame.Timestamp);
        Assert.True(frame.ConversionMs >= 0);
        Assert.False(frame.Text.EndsWith('\n'));

        var lines = frame.Text.Split('\n');
        Assert.Equal(rows, lines.Length);
        Assert.All(lines, line => Assert.Equal(cols, line.Length));
        Assert.Equal(rows * cols + (rows - 1), frame.Text.Length);
    }

    [Theory]
    [InlineData(ColorTheme.PhosphorGreen)]
    [InlineData(ColorTheme.AmberCrt)]
    [InlineData(ColorTheme.ClassicWhite)]
    [InlineData(ColorTheme.LightPaper)]
    public void ConvertRgb24_MonoThemesLeaveRgbBytesNull(ColorTheme theme)
    {
        const int cols = 8;
        const int rows = 4;
        var rgb = new byte[cols * rows * 3];
        Array.Fill(rgb, (byte)128);

        var options = new AsciiRenderOptions { Theme = theme };
        var frame = _converter.ConvertRgb24(rgb, cols, rows, options, frameNumber: 1, timestamp: TimeSpan.Zero);

        Assert.False(options.TrueColor);
        Assert.Null(frame.RgbBytes);
    }

    [Fact]
    public void ConvertRgb24_TrueColorThemeCopiesExactRgbBytes()
    {
        const int cols = 6;
        const int rows = 3;
        var rgb = new byte[cols * rows * 3];
        for (int i = 0; i < rgb.Length; i++)
        {
            rgb[i] = (byte)((i * 17) % 256);
        }

        var expectedCopy = rgb.ToArray();
        var options = new AsciiRenderOptions { Theme = ColorTheme.TrueColorRgb };

        var frame = _converter.ConvertRgb24(rgb, cols, rows, options, frameNumber: 7, timestamp: TimeSpan.Zero);

        // Mutate input buffer afterwards to verify AsciiFrame owns an independent copy.
        Array.Clear(rgb);

        Assert.True(options.TrueColor);
        Assert.NotNull(frame.RgbBytes);
        Assert.Equal(cols * rows * 3, frame.RgbBytes!.Length);
        Assert.Equal(expectedCopy, frame.RgbBytes);
    }

    [Fact]
    public void ConvertRgb24_PureBlueRemainsVisibleOnStandardRamp()
    {
        var ramp = _converter.GetCharacterRamp(CharacterSetPreset.Standard);
        byte[] rgb = [0, 0, 255];
        var options = new AsciiRenderOptions { CharacterSet = CharacterSetPreset.Standard };

        var frame = _converter.ConvertRgb24(rgb, columns: 1, rows: 1, options, frameNumber: 1, timestamp: TimeSpan.Zero);

        Assert.NotEqual(' ', frame.Text[0]);
        Assert.True(ramp.IndexOf(frame.Text[0]) >= 2, $"Expected pure blue to map above space/dot, got '{frame.Text[0]}'");
    }

    [Fact]
    public void ConvertRgb24_LightPaperAutoInvertsLuminanceForDarkInkOnPaper()
    {
        var ramp = _converter.GetCharacterRamp(CharacterSetPreset.Standard);
        byte[] rgb = [0, 0, 0, 255, 255, 255];

        var paperFrame = _converter.ConvertRgb24(
            rgb,
            columns: 2,
            rows: 1,
            new AsciiRenderOptions { Theme = ColorTheme.LightPaper, Invert = false },
            frameNumber: 1,
            timestamp: TimeSpan.Zero);

        // Dark shadow -> dense ink, bright white -> clean paper space.
        Assert.Equal(ramp[^1], paperFrame.Text[0]);
        Assert.Equal(ramp[0], paperFrame.Text[1]);

        var invertedPaperFrame = _converter.ConvertRgb24(
            rgb,
            columns: 2,
            rows: 1,
            new AsciiRenderOptions { Theme = ColorTheme.LightPaper, Invert = true },
            frameNumber: 2,
            timestamp: TimeSpan.Zero);

        Assert.Equal(ramp[0], invertedPaperFrame.Text[0]);
        Assert.Equal(ramp[^1], invertedPaperFrame.Text[1]);
    }

    [Fact]
    public void AsciiRenderOptions_DefaultsToBacklightModeAndClampsStrength()
    {
        var defaults = new AsciiRenderOptions();
        Assert.Equal(BackgroundMode.Backlight, defaults.BackgroundMode);
        Assert.Equal(45, defaults.BacklightStrength);
        Assert.Equal(1.0, defaults.Contrast);
        Assert.False(defaults.EnableScanlines);

        Assert.Equal(0, (defaults with { BacklightStrength = -25 }).Normalized().BacklightStrength);
        Assert.Equal(100, (defaults with { BacklightStrength = 250 }).Normalized().BacklightStrength);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(40)]
    [InlineData(120)]
    [InlineData(200)]
    public void ConvertRgb24_SimdBoundaryWidths_ExactParityOnGrayscaleAndPrimaries(int columns)
    {
        const int rows = 5;
        byte[] rgb = CreateGrayscaleAndPrimariesBuffer(columns, rows);
        var options = new AsciiRenderOptions
        {
            CharacterSet = CharacterSetPreset.Detailed,
            Contrast = 1.0,
            Invert = false,
            Theme = ColorTheme.PhosphorGreen
        };

        var frame = _converter.ConvertRgb24(rgb, columns, rows, options, frameNumber: columns, timestamp: TimeSpan.Zero);
        string expected = ConvertRgb24ReferenceFp64(rgb, columns, rows, options);
        string ramp = _converter.GetCharacterRamp(options.CharacterSet);

        AssertParityWithinTolerance(expected, frame.Text, ramp, columns, rows, maxMismatchRatio: 0.0);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(40)]
    [InlineData(120)]
    [InlineData(200)]
    public void ConvertRgb24_SimdBoundaryWidths_ParityOnPseudoRandomRgb24(int columns)
    {
        // Use enough rows so every width samples at least 10,000 pixels across SIMD and tail paths.
        int rows = Math.Max(16, (10_000 + columns - 1) / columns);
        byte[] rgb = CreatePseudoRandomRgb24(columns, rows, seed: 1000 + columns);
        var options = new AsciiRenderOptions
        {
            CharacterSet = CharacterSetPreset.Detailed,
            Contrast = 1.0,
            Invert = false,
            Theme = ColorTheme.PhosphorGreen
        };

        var frame = _converter.ConvertRgb24(rgb, columns, rows, options, frameNumber: columns, timestamp: TimeSpan.Zero);
        string expected = ConvertRgb24ReferenceFp64(rgb, columns, rows, options);
        string ramp = _converter.GetCharacterRamp(options.CharacterSet);

        AssertParityWithinTolerance(expected, frame.Text, ramp, columns, rows, maxMismatchRatio: 0.0001);
    }

    [Theory]
    [InlineData(CharacterSetPreset.Standard)]
    [InlineData(CharacterSetPreset.Detailed)]
    [InlineData(CharacterSetPreset.Blocks)]
    [InlineData(CharacterSetPreset.Matrix)]
    [InlineData(CharacterSetPreset.Minimal)]
    public void ConvertRgb24_AllPresets_ContrastInvertAndLightPaper_MatchReference(CharacterSetPreset preset)
    {
        // Width 37 exercises 4 AVX2 8-pixel iterations + 5 scalar tail pixels per row.
        const int columns = 37;
        const int rows = 300;
        byte[] rgb = CreatePseudoRandomRgb24(columns, rows, seed: 2025 + (int)preset);
        string ramp = _converter.GetCharacterRamp(preset);

        double[] contrasts = [0.65, 1.0, 1.55, 2.35];
        ColorTheme[] themes = [ColorTheme.PhosphorGreen, ColorTheme.LightPaper];
        bool[] inverts = [false, true];

        foreach (double contrast in contrasts)
        {
            foreach (ColorTheme theme in themes)
            {
                foreach (bool invert in inverts)
                {
                    var options = new AsciiRenderOptions
                    {
                        CharacterSet = preset,
                        Contrast = contrast,
                        Theme = theme,
                        Invert = invert
                    };

                    var frame = _converter.ConvertRgb24(rgb, columns, rows, options, frameNumber: 1, timestamp: TimeSpan.Zero);
                    string expected = ConvertRgb24ReferenceFp64(rgb, columns, rows, options);

                    AssertParityWithinTolerance(expected, frame.Text, ramp, columns, rows, maxMismatchRatio: 0.0001);
                }
            }
        }
    }

    [Fact]
    public void ConvertRgb24_BlocksPreset_ProducesAllUnicodeShadeGlyphsAcrossGradient()
    {
        const int columns = 256;
        const int rows = 1;
        var rgb = new byte[columns * rows * 3];
        for (int i = 0; i < 256; i++)
        {
            rgb[i * 3] = (byte)i;
            rgb[i * 3 + 1] = (byte)i;
            rgb[i * 3 + 2] = (byte)i;
        }

        var options = new AsciiRenderOptions
        {
            CharacterSet = CharacterSetPreset.Blocks,
            Contrast = 1.0,
            Invert = false,
            Theme = ColorTheme.PhosphorGreen
        };

        var frame = _converter.ConvertRgb24(rgb, columns, rows, options, frameNumber: 1, timestamp: TimeSpan.Zero);
        string expected = ConvertRgb24ReferenceFp64(rgb, columns, rows, options);

        Assert.Equal(expected, frame.Text);
        foreach (char glyph in " ░▒▓█")
        {
            Assert.Contains(glyph, frame.Text);
        }
    }

    [Fact]
    public void ConvertRgb24_LargeGrid_400x160_MatchesReferenceWithDefaultAndAdjustedContrast()
    {
        const int columns = 400;
        const int rows = 160;
        byte[] rgb = CreatePseudoRandomRgb24(columns, rows, seed: 400160);

        AsciiRenderOptions[] configs =
        [
            new AsciiRenderOptions { CharacterSet = CharacterSetPreset.Detailed, Contrast = 1.0, Invert = false, Theme = ColorTheme.PhosphorGreen },
            new AsciiRenderOptions { CharacterSet = CharacterSetPreset.Standard, Contrast = 1.6, Invert = true, Theme = ColorTheme.LightPaper },
            new AsciiRenderOptions { CharacterSet = CharacterSetPreset.Blocks, Contrast = 0.7, Invert = false, Theme = ColorTheme.TrueColorRgb }
        ];

        foreach (var options in configs)
        {
            var frame = _converter.ConvertRgb24(rgb, columns, rows, options, frameNumber: 99, timestamp: TimeSpan.FromSeconds(4));
            string expected = ConvertRgb24ReferenceFp64(rgb, columns, rows, options);
            string ramp = _converter.GetCharacterRamp(options.CharacterSet);

            Assert.Equal(columns, frame.Columns);
            Assert.Equal(rows, frame.Rows);
            AssertParityWithinTolerance(expected, frame.Text, ramp, columns, rows, maxMismatchRatio: 0.0001);

            if (options.TrueColor)
            {
                Assert.NotNull(frame.RgbBytes);
                Assert.Equal(rgb, frame.RgbBytes);
            }
            else
            {
                Assert.Null(frame.RgbBytes);
            }
        }
    }

    [Theory]
    [InlineData(512, 160, ColorTheme.PhosphorGreen, 1.0)]
    [InlineData(512, 160, ColorTheme.TrueColorRgb, 1.45)]
    [InlineData(411, 171, ColorTheme.LightPaper, 0.8)]
    public void ConvertRgb24_VeryLargeParallelGrid_MatchesReferenceAcrossAllChunks(
        int columns,
        int rows,
        ColorTheme theme,
        double contrast)
    {
        // All cases exceed the 65,536-pixel parallel threshold and include odd width/row tail boundaries.
        byte[] rgb = CreatePseudoRandomRgb24(columns, rows, seed: columns * 1000 + rows);
        var options = new AsciiRenderOptions
        {
            CharacterSet = CharacterSetPreset.Detailed,
            Contrast = contrast,
            Theme = theme,
            Invert = false
        };

        var frame = _converter.ConvertRgb24(rgb, columns, rows, options, frameNumber: 123, timestamp: TimeSpan.Zero);
        string expected = ConvertRgb24ReferenceFp64(rgb, columns, rows, options);
        string ramp = _converter.GetCharacterRamp(options.CharacterSet);

        AssertParityWithinTolerance(expected, frame.Text, ramp, columns, rows, maxMismatchRatio: 0.0001);
        if (options.TrueColor)
        {
            Assert.NotNull(frame.RgbBytes);
            Assert.Equal(rgb, frame.RgbBytes);
        }
        else
        {
            Assert.Null(frame.RgbBytes);
        }
    }

    [Fact]
    public void ConvertRgb24_OversizedBufferAndNaNContrast_HandledSafely()
    {
        const int columns = 25;
        const int rows = 4;
        int expectedBytes = columns * rows * 3;
        var oversized = new byte[expectedBytes + 128];
        byte[] validPixels = CreateGrayscaleAndPrimariesBuffer(columns, rows);
        validPixels.CopyTo(oversized, 0);
        // Fill trailing slack bytes with non-zero sentinels to verify they are never read or copied.
        Array.Fill(oversized, (byte)0xA5, expectedBytes, 128);

        var options = new AsciiRenderOptions
        {
            CharacterSet = CharacterSetPreset.Standard,
            Contrast = double.NaN,
            Theme = ColorTheme.TrueColorRgb
        };

        var frame = _converter.ConvertRgb24(oversized, columns, rows, options, frameNumber: 5, timestamp: TimeSpan.Zero);
        string expected = ConvertRgb24ReferenceFp64(validPixels, columns, rows, options with { Contrast = 1.0 });
        string ramp = _converter.GetCharacterRamp(options.CharacterSet);

        Assert.NotNull(frame.RgbBytes);
        Assert.Equal(expectedBytes, frame.RgbBytes!.Length);
        Assert.Equal(validPixels, frame.RgbBytes);
        AssertParityWithinTolerance(expected, frame.Text, ramp, columns, rows, maxMismatchRatio: 0.0);
    }

    private static byte[] CreateGrayscaleAndPrimariesBuffer(int columns, int rows)
    {
        (byte R, byte G, byte B)[] palette =
        [
            (0, 0, 0),
            (255, 255, 255),
            (255, 0, 0),
            (0, 255, 0),
            (0, 0, 255),
            (255, 255, 0),
            (0, 255, 255),
            (255, 0, 255)
        ];

        var rgb = new byte[columns * rows * 3];
        int pixelIdx = 0;
        for (int y = 0; y < rows; y++)
        {
            for (int x = 0; x < columns; x++)
            {
                int offset = pixelIdx * 3;
                if (y == 0)
                {
                    var color = palette[x % palette.Length];
                    rgb[offset] = color.R;
                    rgb[offset + 1] = color.G;
                    rgb[offset + 2] = color.B;
                }
                else
                {
                    byte gray = (byte)((pixelIdx * 7) % 256);
                    rgb[offset] = gray;
                    rgb[offset + 1] = gray;
                    rgb[offset + 2] = gray;
                }

                pixelIdx++;
            }
        }

        return rgb;
    }

    private static byte[] CreatePseudoRandomRgb24(int columns, int rows, int seed)
    {
        var rgb = new byte[columns * rows * 3];
        new Random(seed).NextBytes(rgb);
        return rgb;
    }

    private string ConvertRgb24ReferenceFp64(byte[] rgb24, int columns, int rows, AsciiRenderOptions options)
    {
        string ramp = _converter.GetCharacterRamp(options.CharacterSet);
        int maxIndex = ramp.Length - 1;
        double contrast = double.IsNaN(options.Contrast) ? 1.0 : Math.Clamp(options.Contrast, 0.5, 2.5);
        bool effectiveInvert = options.Invert ^ (options.Theme == ColorTheme.LightPaper);
        bool applyContrast = Math.Abs(contrast - 1.0) > 1e-6;

        var gammaLut = new double[256];
        gammaLut[0] = 0.0;
        for (int i = 1; i < 255; i++)
        {
            gammaLut[i] = Math.Pow(i / 255.0, 0.72);
        }
        gammaLut[255] = 1.0;

        var output = new char[columns * rows + (rows - 1)];
        int src = 0;
        int dst = 0;
        const double inv255 = 1.0 / 255.0;

        for (int y = 0; y < rows; y++)
        {
            for (int x = 0; x < columns; x++)
            {
                byte r = rgb24[src++];
                byte g = rgb24[src++];
                byte b = rgb24[src++];

                double rec709 = (0.2126 * r + 0.7152 * g + 0.0722 * b) * inv255;
                byte maxChannel = r >= g ? (r >= b ? r : b) : (g >= b ? g : b);
                double maxCh = maxChannel * inv255;
                double luma = rec709 + 0.12 * (maxCh - rec709);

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
                output[dst++] = ramp[charIdx];
            }

            if (y < rows - 1)
            {
                output[dst++] = '\n';
            }
        }

        return new string(output);
    }

    private static void AssertParityWithinTolerance(
        string expected,
        string actual,
        string ramp,
        int columns,
        int rows,
        double maxMismatchRatio)
    {
        int expectedLength = columns * rows + (rows - 1);
        Assert.Equal(expectedLength, expected.Length);
        Assert.Equal(expectedLength, actual.Length);
        Assert.False(actual.EndsWith('\n'));

        int mismatches = 0;
        for (int i = 0; i < expectedLength; i++)
        {
            bool isNewlinePos = ((i + 1) % (columns + 1)) == 0;
            if (isNewlinePos)
            {
                Assert.Equal('\n', expected[i]);
                Assert.Equal('\n', actual[i]);
                continue;
            }

            Assert.NotEqual('\n', actual[i]);
            if (expected[i] != actual[i])
            {
                int expIdx = ramp.IndexOf(expected[i]);
                int actIdx = ramp.IndexOf(actual[i]);
                Assert.True(expIdx >= 0 && actIdx >= 0, $"Unexpected character outside ramp at index {i}: expected '{expected[i]}', actual '{actual[i]}'");
                Assert.True(
                    Math.Abs(expIdx - actIdx) <= 1,
                    $"Character delta > 1 at index {i}: expected '{expected[i]}' ({expIdx}), actual '{actual[i]}' ({actIdx})");
                mismatches++;
            }
        }

        double ratio = (double)mismatches / (columns * rows);
        Assert.True(
            ratio <= maxMismatchRatio,
            $"Mismatch ratio {ratio:P4} ({mismatches}/{columns * rows}) exceeded tolerance {maxMismatchRatio:P4} for {columns}x{rows}.");
    }
}
