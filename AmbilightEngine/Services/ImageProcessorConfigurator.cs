using System;
using System.Diagnostics;
using AmbilightEngine.Core.Processing;
using AmbilightEngine.Core.SystemState;

namespace AmbilightEngine.Services
{
    /// <summary>
    /// Wydzielona usługa (SOLID - Single Responsibility) odpowiedzialna za budowanie mapy stref LED
    /// oraz konfigurowanie dynamiki, próbkowania i kalibracji kanałów w <see cref="ImageProcessor"/>.
    /// </summary>
    internal sealed class ImageProcessorConfigurator
    {
        public void ConfigureDynamics(ImageProcessor processor, AmbilightSettings settings)
        {
            processor.SetDynamics(
                (float)settings.MotionAttackSpeed,
                (float)settings.MotionDecaySpeed,
                (float)settings.ColorSensitivity,
                settings.MinimumBrightnessFloor);

            processor.SetQuality(settings.PixelSkipStep);

            processor.SetAdvancedSampling(
                (float)settings.ZonePeakWeight,
                (float)settings.ShadowBoostStrength,
                settings.NoiseFloor,
                settings.EdgeFeatherPixels,
                (float)settings.PhaseSmoothingStrength,
                (float)settings.ChannelGainR,
                (float)settings.ChannelGainG,
                (float)settings.ChannelGainB);

            processor.SetWs2812CurveCompensation(settings.UseWs2812CurveCompensation);

            processor.SetChannelCalibration(
                (float)settings.ChannelGainR, (float)settings.ChannelGammaR, (float)settings.ChannelOffsetR,
                (float)settings.ChannelGainG, (float)settings.ChannelGammaG, (float)settings.ChannelOffsetG,
                (float)settings.ChannelGainB, (float)settings.ChannelGammaB, (float)settings.ChannelOffsetB);

            processor.SetSixAxisCalibration(
                (float)settings.SixAxisRedHue, (float)settings.SixAxisRedSat,
                (float)settings.SixAxisYellowHue, (float)settings.SixAxisYellowSat,
                (float)settings.SixAxisGreenHue, (float)settings.SixAxisGreenSat,
                (float)settings.SixAxisCyanHue, (float)settings.SixAxisCyanSat,
                (float)settings.SixAxisBlueHue, (float)settings.SixAxisBlueSat,
                (float)settings.SixAxisMagentaHue, (float)settings.SixAxisMagentaSat);

            processor.SetColorMatrix(
                (float)settings.ColorMatrixRR, (float)settings.ColorMatrixRG, (float)settings.ColorMatrixRB,
                (float)settings.ColorMatrixGR, (float)settings.ColorMatrixGG, (float)settings.ColorMatrixGB,
                (float)settings.ColorMatrixBR, (float)settings.ColorMatrixBG, (float)settings.ColorMatrixBB);

            processor.SetSmoothingAlgorithm(settings.SmoothingAlgorithm == SmoothingAlgorithm.Linear);

            processor.SetBlackBehavior(
                settings.BlackBehavior == BlackBehavior.Glow,
                settings.BlackGlowColorR,
                settings.BlackGlowColorG,
                settings.BlackGlowColorB,
                settings.BlackGlowBrightnessPercent);

            processor.SetWallDistanceBlend((float)settings.WallDistanceBlend);
        }

        public CaptureZone[] BuildZones(
            AmbilightSettings settings,
            int width,
            int height,
            BlackBarInsets insets = default)
        {
            int effectiveWidth = width - insets.Left - insets.Right;
            int effectiveHeight = height - insets.Top - insets.Bottom;

            if (effectiveWidth <= 0 || effectiveHeight <= 0)
            {
                insets = BlackBarInsets.None;
                effectiveWidth = width;
                effectiveHeight = height;
            }

            int effectiveSamplingDepth = Math.Min(
                settings.SamplingDepth,
                Math.Min(effectiveWidth, effectiveHeight));

            effectiveSamplingDepth = Math.Max(1, effectiveSamplingDepth);

            Debug.WriteLine(
                $"[DIAG] BuildZones: ekran={width}x{height}, " +
                $"insets={insets}, obszar={effectiveWidth}x{effectiveHeight}, " +
                $"offsetX={insets.Left}, offsetY={insets.Top}");

            if (settings.UseCustomZoneLayout)
            {
                return ZoneMapGenerator.Generate(
                    effectiveWidth,
                    effectiveHeight,
                    settings.TopLedCount,
                    settings.BottomLedCount,
                    settings.LeftLedCount,
                    settings.RightLedCount,
                    effectiveSamplingDepth,
                    settings.ZoneStartCorner,
                    settings.ZoneStripDirection,
                    settings.ZoneShiftOffset,
                    settings.ExcludedLedIndices,
                    offsetX: insets.Left,
                    offsetY: insets.Top);
            }

            return ZoneMapGenerator.Generate(
                effectiveWidth,
                effectiveHeight,
                settings.LedCount,
                effectiveSamplingDepth,
                settings.ZoneStartCorner,
                settings.ZoneStripDirection,
                offsetX: insets.Left,
                offsetY: insets.Top);
        }
    }
}
