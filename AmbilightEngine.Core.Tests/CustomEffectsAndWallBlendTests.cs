using AmbilightEngine.Core.Effects;
using AmbilightEngine.Core.Processing;
using AmbilightEngine.Core.SystemState;

namespace AmbilightEngine.Core.Tests;

public sealed class CustomEffectsAndWallBlendTests
{
    [Theory]
    [InlineData(CustomAmbientEffect.Fireplace)]
    [InlineData(CustomAmbientEffect.Aurora)]
    [InlineData(CustomAmbientEffect.Wave)]
    [InlineData(CustomAmbientEffect.CpuThermal)]
    [InlineData(CustomAmbientEffect.Pulse)]
    [InlineData(CustomAmbientEffect.RainbowFlow)]
    public void CustomAmbientEffectGenerator_ProducesNonEmptyValidFrames(CustomAmbientEffect effect)
    {
        var generator = new CustomAmbientEffectGenerator(ledCount: 30);
        var primary = new RgbColor(255, 100, 20);
        var secondary = new RgbColor(30, 180, 255);

        RgbColor[] frame1 = generator.GenerateFrame(effect, 0.016, 60, 80, primary, secondary, spreadPercent: 60, reverseDirection: false);
        RgbColor[] frame2 = generator.GenerateFrame(effect, 0.200, 60, 80, primary, secondary, spreadPercent: 60, reverseDirection: true);

        Assert.Equal(30, frame1.Length);
        Assert.Equal(30, frame2.Length);
        Assert.Contains(frame2, c => c.R > 0 || c.G > 0 || c.B > 0);
    }

    [Fact]
    public void WallDistanceBlend_BlendsAdjacentZonesAndRespectsDeadZones()
    {
        // 4 strefy: 0=czerwony, 1=czarny, 2=martwa strefa, 3=niebieski
        var zones = new[]
        {
            new CaptureZone(0, 0, 8, 8),
            new CaptureZone(8, 0, 8, 8),
            CaptureZone.CreateDeadZone(16, 0),
            new CaptureZone(24, 0, 8, 8)
        };

        byte[] buf = new byte[32 * 8 * 4];
        for (int y = 0; y < 8; y++)
        {
            for (int x = 0; x < 32; x++)
            {
                int idx = (y * 32 + x) * 4;
                if (x < 8)
                {
                    buf[idx + 2] = 255; // R
                }
                else if (x >= 24)
                {
                    buf[idx] = 255; // B
                }
                buf[idx + 3] = 255;
            }
        }

        var procOff = new ImageProcessor(zones);
        procOff.SetDynamics(1.0f, 1.0f, 1.0f, 0);
        procOff.ApplyColorCalibration(100, 1.0, 0, 6500, 1.0);
        procOff.SetWallDistanceBlend(0.0f);

        var procBlend = new ImageProcessor(zones);
        procBlend.SetDynamics(1.0f, 1.0f, 1.0f, 0);
        procBlend.ApplyColorCalibration(100, 1.0, 0, 6500, 1.0);
        procBlend.SetWallDistanceBlend(0.8f);

        RgbColor[] offColors = procOff.ProcessFrame(buf, 32 * 4, 32, 8).ToArray();
        RgbColor[] blendColors = procBlend.ProcessFrame(buf, 32 * 4, 32, 8).ToArray();

        // Bez blendingu strefa 1 (czarna) ma R=0, a z blendingiem przejmuje poświatę od strefy 0 (czerwonej).
        Assert.Equal(0, offColors[1].R);
        Assert.True(blendColors[1].R > 25, $"Strefa 1 powinna przejąć poświatę od strefy 0, R={blendColors[1].R}");
        // Martwa strefa 2 pozostaje wyłączona (0,0,0).
        Assert.Equal(0, blendColors[2].R);
        Assert.Equal(0, blendColors[2].G);
        Assert.Equal(0, blendColors[2].B);
    }

    [Fact]
    public void CustomDiyEffectRenderer_KeyframeSequence_MorphsBetweenFrames()
    {
        var cfg = new CustomDiyEffectConfig
        {
            MotionMode = DiyMotionMode.KeyframeSequence,
            Speed = 50,
            Intensity = 100
        };

        var f1 = new DiyAnimationFrame { DurationMs = 1000, TransitionMs = 1000 };
        var f2 = new DiyAnimationFrame { DurationMs = 1000, TransitionMs = 1000 };
        for (int i = 0; i < 10; i++)
        {
            f1.LedColors.Add(CustomDiyEffectConfig.PackRgb(255, 0, 0));
            f2.LedColors.Add(CustomDiyEffectConfig.PackRgb(0, 0, 255));
        }
        cfg.Frames.Add(f1);
        cfg.Frames.Add(f2);

        var renderer = new CustomDiyEffectRenderer(10);
        // Pierwsza klatka tuż po starcie: blisko czerwieni
        RgbColor[] start = renderer.RenderFrame(cfg, 0.05);
        Assert.True(start[0].R > 220 && start[0].B < 30);

        // W połowie 1000ms przejścia: fiolet (R i B zbliżone)
        RgbColor[] mid = renderer.RenderFrame(cfg, 0.25);
        mid = renderer.RenderFrame(cfg, 0.25);
        Assert.True(mid[0].R > 80 && mid[0].B > 80, $"W połowie przejścia powinien być fiolet, R={mid[0].R}, B={mid[0].B}");
    }

    [Theory]
    [InlineData(DiyMotionMode.Static)]
    [InlineData(DiyMotionMode.Marquee)]
    [InlineData(DiyMotionMode.Twinkle)]
    [InlineData(DiyMotionMode.Breathing)]
    [InlineData(DiyMotionMode.Bounce)]
    [InlineData(DiyMotionMode.SmoothWave)]
    [InlineData(DiyMotionMode.Meteor)]
    [InlineData(DiyMotionMode.TheaterChase)]
    [InlineData(DiyMotionMode.StrobePulse)]
    [InlineData(DiyMotionMode.ScannerLarson)]
    [InlineData(DiyMotionMode.ColorCycle)]
    [InlineData(DiyMotionMode.Fireflies)]
    [InlineData(DiyMotionMode.Plasma)]
    [InlineData(DiyMotionMode.BreatheWave)]
    [InlineData(DiyMotionMode.RainDrops)]
    [InlineData(DiyMotionMode.CenterBurst)]
    [InlineData(DiyMotionMode.Heartbeat)]
    [InlineData(DiyMotionMode.Glitter)]
    [InlineData(DiyMotionMode.ColorWipe)]
    [InlineData(DiyMotionMode.DualMeteor)]
    [InlineData(DiyMotionMode.SplitBounce)]
    [InlineData(DiyMotionMode.CandleFlicker)]
    [InlineData(DiyMotionMode.AuroraDrift)]
    [InlineData(DiyMotionMode.LightningStorm)]
    [InlineData(DiyMotionMode.OrbitingDots)]
    [InlineData(DiyMotionMode.NewtonCradle)]
    [InlineData(DiyMotionMode.Kaleidoscope)]
    [InlineData(DiyMotionMode.DnaHelix)]
    [InlineData(DiyMotionMode.Shockwave)]
    [InlineData(DiyMotionMode.MatrixRain)]
    [InlineData(DiyMotionMode.NeonFlicker)]
    [InlineData(DiyMotionMode.Sinelon)]
    [InlineData(DiyMotionMode.Juggle)]
    [InlineData(DiyMotionMode.Confetti)]
    [InlineData(DiyMotionMode.BpmPulse)]
    [InlineData(DiyMotionMode.LavaLamp)]
    [InlineData(DiyMotionMode.SawtoothSweep)]
    [InlineData(DiyMotionMode.CurtainOpen)]
    [InlineData(DiyMotionMode.ZigZag)]
    [InlineData(DiyMotionMode.CometShower)]
    [InlineData(DiyMotionMode.ShimmerGrid)]
    [InlineData(DiyMotionMode.WarpSpeed)]
    [InlineData(DiyMotionMode.ThermalGlow)]
    public void CustomDiyEffectRenderer_AllMotionModesProduceValidOutput(DiyMotionMode mode)
    {
        CustomDiyEffectConfig cfg = CustomDiyEffectConfig.CreateDefault(24);
        cfg.Layers[0].MotionMode = mode;
        cfg.Layers[0].RepeatCount = 2;
        cfg.Layers[0].Smoothness = 35;

        var renderer = new CustomDiyEffectRenderer(24);
        bool anyLit = false;
        for (int f = 0; f < 15; f++)
        {
            RgbColor[] frame = renderer.RenderFrame(cfg, 0.05);
            Assert.Equal(24, frame.Length);
            if (frame.Any(c => c.R > 0 || c.G > 0 || c.B > 0))
            {
                anyLit = true;
            }
        }
        Assert.True(anyLit);
    }

    [Fact]
    public void CustomDiyEffectRenderer_MultiLayerAddBlend_CombinesColorsWithoutClippingBase()
    {
        var cfg = new CustomDiyEffectConfig();
        var baseLayer = new DiyEffectLayer { Name = "Base", BlendMode = DiyBlendMode.Normal, MotionMode = DiyMotionMode.Static, Intensity = 100 };
        var topLayer = new DiyEffectLayer { Name = "Top", BlendMode = DiyBlendMode.Add, MotionMode = DiyMotionMode.Static, Intensity = 100 };

        var f1 = new DiyAnimationFrame();
        var f2 = new DiyAnimationFrame();
        for (int i = 0; i < 8; i++)
        {
            f1.LedColors.Add(CustomDiyEffectConfig.PackRgb(0, 0, 150)); // niebieskie tło
            f2.LedColors.Add(CustomDiyEffectConfig.PackRgb(140, 0, 0)); // czerwony blask Add
        }
        baseLayer.Frames.Add(f1);
        topLayer.Frames.Add(f2);
        cfg.Layers.Add(baseLayer);
        cfg.Layers.Add(topLayer);

        var renderer = new CustomDiyEffectRenderer(8);
        RgbColor[] result = renderer.RenderFrame(cfg, 0.016);

        Assert.True(result[0].R > 120 && result[0].B > 130, $"Warstwa Add powinna połączyć R i B, uzyskano RGB({result[0].R},{result[0].G},{result[0].B})");
    }

    [Theory]
    [InlineData(DiyGradientMotionMode.Flow, DiyGradientDirection.Clockwise)]
    [InlineData(DiyGradientMotionMode.Flow, DiyGradientDirection.CounterClockwise)]
    [InlineData(DiyGradientMotionMode.PingPong, DiyGradientDirection.LeftToRight)]
    [InlineData(DiyGradientMotionMode.PingPong, DiyGradientDirection.RightToLeft)]
    [InlineData(DiyGradientMotionMode.SymmetricalMirror, DiyGradientDirection.CenterOut)]
    [InlineData(DiyGradientMotionMode.SymmetricalMirror, DiyGradientDirection.EdgesIn)]
    [InlineData(DiyGradientMotionMode.PulseExpand, DiyGradientDirection.TopToBottom)]
    [InlineData(DiyGradientMotionMode.WaveDistort, DiyGradientDirection.BottomToTop)]
    [InlineData(DiyGradientMotionMode.ColorCycle, DiyGradientDirection.Diagonal)]
    [InlineData(DiyGradientMotionMode.BreathFade, DiyGradientDirection.RadialCorners)]
    public void CustomDiyEffectRenderer_AllGradientMotionsAndDirectionsProduceDynamicOutput(
        DiyGradientMotionMode gradMotion,
        DiyGradientDirection gradDirection)
    {
        CustomDiyEffectConfig cfg = CustomDiyEffectConfig.CreateDefault(32);
        cfg.Layers[0].MotionMode = DiyMotionMode.Static;
        cfg.Layers[0].GradientMotion = gradMotion;
        cfg.Layers[0].GradientDirection = gradDirection;
        cfg.Layers[0].GradientSpeed = 75;
        cfg.Layers[0].GradientScale = 150;

        var renderer = new CustomDiyEffectRenderer(32);
        RgbColor[] first = renderer.RenderFrame(cfg, 0.05).ToArray();
        bool changed = false;
        for (int f = 0; f < 20; f++)
        {
            RgbColor[] next = renderer.RenderFrame(cfg, 0.08);
            Assert.Equal(32, next.Length);
            if (!first.SequenceEqual(next))
            {
                changed = true;
            }
        }

        Assert.True(changed, $"Tryb gradientu {gradMotion}/{gradDirection} powinien animować się w czasie.");
    }

    [Fact]
    public void CustomDiyEffectRenderer_GradientDirectionOppositeFlowsDiffer()
    {
        CustomDiyEffectConfig cfgLeft = CustomDiyEffectConfig.CreateDefault(24);
        cfgLeft.Layers[0].MotionMode = DiyMotionMode.Static;
        cfgLeft.Layers[0].GradientMotion = DiyGradientMotionMode.Flow;
        cfgLeft.Layers[0].GradientDirection = DiyGradientDirection.LeftToRight;

        CustomDiyEffectConfig cfgRight = CustomDiyEffectConfig.CreateDefault(24);
        cfgRight.Layers[0].MotionMode = DiyMotionMode.Static;
        cfgRight.Layers[0].GradientMotion = DiyGradientMotionMode.Flow;
        cfgRight.Layers[0].GradientDirection = DiyGradientDirection.RightToLeft;

        var r1 = new CustomDiyEffectRenderer(24);
        var r2 = new CustomDiyEffectRenderer(24);

        RgbColor[] f1 = r1.RenderFrame(cfgLeft, 0.1);
        RgbColor[] f2 = r2.RenderFrame(cfgRight, 0.1);

        Assert.False(f1.SequenceEqual(f2));
    }
}
