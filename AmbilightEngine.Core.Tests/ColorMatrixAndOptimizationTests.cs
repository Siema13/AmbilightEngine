using AmbilightEngine.Core.Capture;
using AmbilightEngine.Core.Processing;
using AmbilightEngine.Core.SystemState;

namespace AmbilightEngine.Core.Tests;

public sealed class ColorMatrixAndOptimizationTests
{
    [Theory]
    [InlineData(GpuDownscaleQuality.Off, false, 0, 0)]
    [InlineData(GpuDownscaleQuality.UltraLight320x180, true, 320, 180)]
    [InlineData(GpuDownscaleQuality.Balanced640x360, true, 640, 360)]
    [InlineData(GpuDownscaleQuality.High960x540, true, 960, 540)]
    public void GetDownscaleBounds_MapsAllQualityPresets(
        GpuDownscaleQuality quality,
        bool expectedEnabled,
        int expectedW,
        int expectedH)
    {
        (bool enabled, int w, int h) = WgcCaptureEngine.GetDownscaleBounds(quality);
        Assert.Equal(expectedEnabled, enabled);
        Assert.Equal(expectedW, w);
        Assert.Equal(expectedH, h);
    }

    [Fact]
    public void ImageProcessor_ColorMatrix3x3_CrossMixesChannelsAccurately()
    {
        var zones = new[] { new CaptureZone(0, 0, 16, 16) };
        var processor = new ImageProcessor(zones);
        processor.SetDynamics(5.0f, 5.0f, 1.0f, 0);
        processor.ApplyColorCalibration(100, 1.0, 0, 6500, 1.0);
        // Dodajemy 40% domieszki zielonego do kanału czerwonego (np. ocieplenie zielonkawej taśmy LED)
        processor.SetColorMatrix(
            1.0f, 0.4f, 0.0f,
            0.0f, 1.0f, 0.0f,
            0.0f, 0.0f, 1.0f);

        // Czysta zieleń (BGRA: B=0, G=200, R=0)
        byte[] frame = new byte[16 * 16 * 4];
        for (int i = 0; i < frame.Length; i += 4)
        {
            frame[i] = 0;
            frame[i + 1] = 200;
            frame[i + 2] = 0;
            frame[i + 3] = 255;
        }

        ReadOnlySpan<RgbColor> result = default;
        for (int i = 0; i < 6; i++)
        {
            result = processor.ProcessFrame(frame, 16 * 4, 16, 16);
        }

        Assert.True(result[0].G > 150, $"Kanał G powinien pozostać wysoki, G={result[0].G}");
        Assert.True(result[0].R > 50, $"Macierz 3x3 powinna dodać domieszkę R z G, R={result[0].R}");
        Assert.Equal(0, result[0].B);
    }

    [Fact]
    public void ImageProcessor_GammaLut_DarkensMidtonesComparedToGamma1()
    {
        var zones = new[] { new CaptureZone(0, 0, 8, 8) };
        byte[] frame = new byte[8 * 8 * 4];
        for (int i = 0; i < frame.Length; i += 4)
        {
            frame[i] = 128;
            frame[i + 1] = 128;
            frame[i + 2] = 128;
            frame[i + 3] = 255;
        }

        var procLinear = new ImageProcessor(zones);
        procLinear.SetDynamics(5.0f, 5.0f, 1.0f, 0);
        procLinear.ApplyColorCalibration(100, 1.0, 0, 6500, 1.0);

        var procGamma22 = new ImageProcessor(zones);
        procGamma22.SetDynamics(5.0f, 5.0f, 1.0f, 0);
        procGamma22.ApplyColorCalibration(100, 1.0, 0, 6500, 2.2);

        RgbColor c1 = default, c22 = default;
        for (int i = 0; i < 6; i++)
        {
            c1 = procLinear.ProcessFrame(frame, 8 * 4, 8, 8)[0];
            c22 = procGamma22.ProcessFrame(frame, 8 * 4, 8, 8)[0];
        }

        Assert.True(c22.R < c1.R, $"Gamma 2.2 ({c22.R}) powinna przyciemnić półtony względem Gamma 1.0 ({c1.R})");
    }
}
