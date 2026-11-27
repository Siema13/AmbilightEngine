using AmbilightEngine.Core.Processing;

namespace AmbilightEngine.Core.Tests;

public sealed class BlackBarDetectionTests
{
    private static byte[] CreateLetterboxFrame(int width, int height, int topBar, int bottomBar)
    {
        int stride = width * 4;
        byte[] pixels = new byte[stride * height];

        for (int y = 0; y < height; y++)
        {
            bool isBar = y < topBar || y >= height - bottomBar;
            for (int x = 0; x < width; x++)
            {
                int idx = y * stride + x * 4;
                if (isBar)
                {
                    pixels[idx] = 4;
                    pixels[idx + 1] = 4;
                    pixels[idx + 2] = 4;
                    pixels[idx + 3] = 255;
                }
                else
                {
                    // Jasny obraz (czerwony)
                    pixels[idx] = 20;
                    pixels[idx + 1] = 40;
                    pixels[idx + 2] = 220;
                    pixels[idx + 3] = 255;
                }
            }
        }

        return pixels;
    }

    [Fact]
    public void Detect_ConfirmsCinemaBarsWithCompressionJitterOnDownscaledFrame()
    {
        var detector = new BlackBarDetectionService
        {
            RequiredConfirmationFrames = 6
        };

        const int w = 320;
        const int h = 180;
        BlackBarInsets result = BlackBarInsets.None;

        // Symulujemy 1-2 px drgania krawędzi pasa z kompresji wideo
        int[] jitteredBars = { 23, 24, 23, 22, 23, 24 };
        foreach (int bar in jitteredBars)
        {
            byte[] frame = CreateLetterboxFrame(w, h, bar, bar);
            result = detector.Detect(frame, w, h, w * 4);
        }

        Assert.True(result.HasAnyBar);
        Assert.InRange(result.Top, 22, 24);
        Assert.InRange(result.Bottom, 22, 24);
        Assert.Equal(0, result.Left);
        Assert.Equal(0, result.Right);
    }

    [Fact]
    public void Detect_RejectsAsymmetricDarkRegionOnDownscaledFrame()
    {
        var detector = new BlackBarDetectionService
        {
            RequiredConfirmationFrames = 3
        };

        const int w = 320;
        const int h = 180;
        // Asymetria 32 px góra vs 10 px dół (na 180 px to duża różnica - nie jest to film 21:9)
        byte[] frame = CreateLetterboxFrame(w, h, topBar: 32, bottomBar: 10);

        BlackBarInsets result = BlackBarInsets.None;
        for (int i = 0; i < 5; i++)
        {
            result = detector.Detect(frame, w, h, w * 4);
        }

        Assert.False(result.HasAnyBar);
    }

    [Theory]
    [InlineData(1920, 1080)]
    [InlineData(320, 180)]
    public void ImageProcessor_WithBlackBarInsetsAndSourceDimensions_SamplesActiveMovieAreaNotBlackBar(int frameW, int frameH)
    {
        // Strefy wygenerowane dla 1920x1080 z odciętymi czarnymi pasami Top=140, Bottom=140
        var zones = new[]
        {
            new CaptureZone(0, 140, 1920, 80),     // górna krawędź filmu (tuż pod górnym pasem)
            new CaptureZone(0, 860, 1920, 80)      // dolna krawędź filmu (tuż nad dolnym pasem)
        };

        var processor = new ImageProcessor(zones);
        processor.SetSourceDimensions(1920, 1080);
        processor.SetDynamics(5.0f, 5.0f, 1.0f, 0);

        int barPx = (int)Math.Round(140.0 * frameH / 1080.0);
        byte[] frame = CreateLetterboxFrame(frameW, frameH, barPx, barPx);

        ReadOnlySpan<RgbColor> colors = default;
        for (int i = 0; i < 6; i++)
        {
            colors = processor.ProcessFrame(frame, frameW * 4, frameW, frameH);
        }

        Assert.Equal(2, colors.Length);
        Assert.True(colors[0].R > 120, $"Górna strefa powinna trafiać w czerwony film, R={colors[0].R}");
        Assert.True(colors[1].R > 120, $"Dolna strefa powinna trafiać w czerwony film (nie czarny pas), R={colors[1].R}");
    }
}
