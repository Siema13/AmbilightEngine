using AmbilightEngine.Core.Capture;
using AmbilightEngine.Core.Processing;

namespace AmbilightEngine.Core.Tests;

public sealed class GpuDownscalingAndImageProcessorTests
{
    [Theory]
    [InlineData(3840, 2160, 320, 180, 320, 180)]
    [InlineData(2560, 1440, 320, 180, 320, 180)]
    [InlineData(3440, 1440, 320, 180, 320, 134)]
    [InlineData(1920, 1080, 320, 180, 320, 180)]
    [InlineData(160, 90, 320, 180, 160, 90)]
    public void CalculateDownscaledSize_PreservesAspectAndEvenDimensions(
        int srcW, int srcH, int maxW, int maxH, int expectedW, int expectedH)
    {
        (int w, int h) = WgcCaptureEngine.CalculateDownscaledSize(srcW, srcH, maxW, maxH, enabled: true);
        Assert.Equal(expectedW, w);
        Assert.Equal(expectedH, h);
    }

    [Fact]
    public void CalculateDownscaledSize_DisabledReturnsOriginalSize()
    {
        (int w, int h) = WgcCaptureEngine.CalculateDownscaledSize(3840, 2160, 320, 180, enabled: false);
        Assert.Equal(3840, w);
        Assert.Equal(2160, h);
    }

    [Fact]
    public void ImageProcessor_ProcessFrame_ScalesZonesProportionallyForDownscaledBuffer()
    {
        // Strefy wygenerowane dla 1920x1080: lewa połowa czerwona, prawa połowa niebieska.
        var zones = new[]
        {
            new CaptureZone(0, 0, 960, 1080),
            new CaptureZone(960, 0, 960, 1080)
        };

        var processor = new ImageProcessor(zones);
        processor.SetDynamics(5.0f, 5.0f, 1.0f, 0);

        // Klatka przeskalowana na GPU do 320x180 (BGRA)
        const int w = 320;
        const int h = 180;
        int stride = w * 4;
        byte[] buffer = new byte[stride * h];

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int idx = y * stride + x * 4;
                if (x < w / 2)
                {
                    // Czerwony (BGRA: B=0, G=0, R=255)
                    buffer[idx] = 0;
                    buffer[idx + 1] = 0;
                    buffer[idx + 2] = 255;
                    buffer[idx + 3] = 255;
                }
                else
                {
                    // Niebieski (BGRA: B=255, G=0, R=0)
                    buffer[idx] = 255;
                    buffer[idx + 1] = 0;
                    buffer[idx + 2] = 0;
                    buffer[idx + 3] = 255;
                }
            }
        }

        // Kilka iteracji, żeby wygładzanie EMA osiągnęło stabilny stan
        ReadOnlySpan<RgbColor> result = default;
        for (int i = 0; i < 6; i++)
        {
            result = processor.ProcessFrame(buffer, stride, w, h);
        }

        Assert.Equal(2, result.Length);
        Assert.True(result[0].R > 150 && result[0].B < 30, $"Lewa strefa powinna być czerwona, była RGB({result[0].R},{result[0].G},{result[0].B})");
        Assert.True(result[1].B > 150 && result[1].R < 30, $"Prawa strefa powinna być niebieska, była RGB({result[1].R},{result[1].G},{result[1].B})");
    }
}
