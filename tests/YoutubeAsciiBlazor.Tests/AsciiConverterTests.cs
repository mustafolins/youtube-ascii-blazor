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
}
