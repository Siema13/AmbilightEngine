using System;
using System.Collections.Generic;
using AmbilightEngine.Core.Capture;
using AmbilightEngine.Core.Models;
using AmbilightEngine.Core.Processing;
using AmbilightEngine.Core.SystemState;
using Xunit;

namespace AmbilightEngine.Core.Tests
{
    public sealed class RoomCanvasTests
    {
        [Fact]
        public void GeneratePoints_RectangleLinePolylineCirclePoint_ProducesExactLedCounts()
        {
            var rect = new LedShapeItem
            {
                ControllerId = "c1",
                ShapeType = LedShapeType.Rectangle,
                LedCount = 20,
                X = 0.2, Y = 0.2, Width = 0.6, Height = 0.5
            };
            var line = new LedShapeItem
            {
                ControllerId = "c1",
                ShapeType = LedShapeType.Line,
                LedCount = 10,
                Points = new List<CanvasPoint2D> { new(0.1, 0.1), new(0.1, 0.9) }
            };
            var poly = new LedShapeItem
            {
                ControllerId = "c1",
                ShapeType = LedShapeType.Polyline,
                LedCount = 15,
                Points = new List<CanvasPoint2D> { new(0.1, 0.8), new(0.5, 0.9), new(0.9, 0.8) }
            };
            var circle = new LedShapeItem
            {
                ControllerId = "c1",
                ShapeType = LedShapeType.Circle,
                LedCount = 12,
                X = 0.4, Y = 0.1, Width = 0.2, Height = 0.2
            };
            var point = new LedShapeItem
            {
                ControllerId = "c1",
                ShapeType = LedShapeType.Point,
                LedCount = 3,
                X = 0.8, Y = 0.5, Width = 0.04, Height = 0.04
            };

            Assert.Equal(20, RoomLedLayoutGenerator.GeneratePointsForShape(rect).Count);
            Assert.Equal(10, RoomLedLayoutGenerator.GeneratePointsForShape(line).Count);
            Assert.Equal(15, RoomLedLayoutGenerator.GeneratePointsForShape(poly).Count);
            Assert.Equal(12, RoomLedLayoutGenerator.GeneratePointsForShape(circle).Count);
            Assert.Equal(3, RoomLedLayoutGenerator.GeneratePointsForShape(point).Count);
        }

        [Fact]
        public void GeneratePoints_ReverseDirection_ReversesOrder()
        {
            var shape = new LedShapeItem
            {
                ControllerId = "c1",
                ShapeType = LedShapeType.Line,
                LedCount = 5,
                Points = new List<CanvasPoint2D> { new(0.0, 0.5), new(1.0, 0.5) },
                ReverseDirection = false
            };

            var forward = RoomLedLayoutGenerator.GeneratePointsForShape(shape);
            shape.ReverseDirection = true;
            var reversed = RoomLedLayoutGenerator.GeneratePointsForShape(shape);

            Assert.True(forward[0].X < forward[^1].X);
            Assert.True(reversed[0].X > reversed[^1].X);
        }

        [Fact]
        public void MapVideoSyncFrames_MultiMonitor_SamplesNearestOrPinnedMonitor()
        {
            var leftMon = new RoomMonitorItem { Id = "mLeft", X = 0.05, Y = 0.2, Width = 0.4, Height = 0.5, IsEnabled = true };
            var rightMon = new RoomMonitorItem { Id = "mRight", X = 0.55, Y = 0.2, Width = 0.4, Height = 0.5, IsEnabled = true };
            var ctrl = new WledControllerItem { Id = "c1", LedCount = 3, IsEnabled = true };

            var cfg = new RoomCanvasConfig
            {
                Enabled = true,
                Monitors = new List<RoomMonitorItem> { leftMon, rightMon },
                Controllers = new List<WledControllerItem> { ctrl }
            };

            var leftGrid = new MonitorFrameGrid(4, 4);
            Array.Fill(leftGrid.Cells, new RgbColor(255, 0, 0));

            var rightGrid = new MonitorFrameGrid(4, 4);
            Array.Fill(rightGrid.Cells, new RgbColor(0, 0, 255));

            var grids = new Dictionary<string, MonitorFrameGrid>
            {
                ["mLeft"] = leftGrid,
                ["mRight"] = rightGrid
            };

            var points = new List<ResolvedLedPoint>
            {
                // Punkt 0 po lewej (Auto -> mLeft -> czerwony)
                new("c1", "s1", 0, 0.02, 0.5, string.Empty, 0.1),
                // Punkt 1 po prawej (Auto -> mRight -> niebieski)
                new("c1", "s1", 1, 0.98, 0.5, string.Empty, 0.1),
                // Punkt 2 po lewej, ale przypięty do mRight -> niebieski
                new("c1", "s1", 2, 0.02, 0.5, "mRight", 0.1)
            };

            var mapped = RoomColorMapper.MapVideoSyncFrames(cfg, points, grids, 1.0, 100);
            RgbColor[] frame = mapped["c1"];

            Assert.True(frame[0].R > 240 && frame[0].B < 10);
            Assert.True(frame[1].B > 240 && frame[1].R < 10);
            Assert.True(frame[2].B > 240 && frame[2].R < 10);
        }

        [Fact]
        public void MapSpatial2DEffectColors_SpansAcrossRoomXAxis()
        {
            var ctrl = new WledControllerItem { Id = "c1", LedCount = 2, IsEnabled = true };
            var cfg = new RoomCanvasConfig
            {
                Enabled = true,
                Controllers = new List<WledControllerItem> { ctrl }
            };

            var points = new List<ResolvedLedPoint>
            {
                new("c1", "s1", 0, 0.0, 0.5, string.Empty, 0.0),
                new("c1", "s1", 1, 1.0, 0.5, string.Empty, 0.0)
            };

            RgbColor[] strip = { new(255, 0, 0), new(0, 255, 0) };
            var mapped = RoomColorMapper.MapSpatial2DEffectColors(cfg, points, strip);

            Assert.Equal((byte)255, mapped["c1"][0].R);
            Assert.Equal((byte)255, mapped["c1"][1].G);
        }

        [Fact]
        public void CreateDefaultFromLegacySettings_ImportsPrimaryControllerAndSides()
        {
            var settings = new AmbilightSettings
            {
                EspIpAddress = "192.168.1.99",
                LedCount = 98,
                UseCustomZoneLayout = true,
                TopLedCount = 31,
                BottomLedCount = 31,
                LeftLedCount = 18,
                RightLedCount = 18
            };

            var cfg = RoomLedLayoutGenerator.CreateDefaultFromLegacySettings(settings, Array.Empty<MonitorDescriptor>());

            Assert.Single(cfg.Controllers);
            Assert.Equal("192.168.1.99", cfg.Controllers[0].IpAddress);
            Assert.Single(cfg.Shapes);
            Assert.Equal(98, cfg.Shapes[0].LedCount);
            Assert.Equal(98, RoomLedLayoutGenerator.GeneratePoints(cfg).Count);
        }

        [Fact]
        public void LedStripColorConverter_Ws2814WarmWhite_ExtractsWhiteAndCompensatesWarmTint()
        {
            Assert.True(LedStripColorConverter.ShouldSendNativeRgbw(LedChipType.Ws2814RgbwWarm, RgbwProtocolMode.AutoFromChip));
            Assert.False(LedStripColorConverter.ShouldSendNativeRgbw(LedChipType.Ws2812bRgb, RgbwProtocolMode.AutoFromChip));

            // Czysta biel na WS2814 Warm White 3000K: wyjmuje W, zostawiając więcej B do zbalansowania ciepłej diody W
            RgbwColor white = LedStripColorConverter.ConvertToRgbw(
                new RgbColor(255, 255, 255),
                LedChipType.Ws2814RgbwWarm,
                brightnessScale: 1.0,
                gammaCorrection: 1.0,
                whiteStrengthPercent: 100,
                colorOrder: LedColorOrderOverride.WledDefault);

            Assert.True(white.W > 200);
            Assert.True(white.B > white.R); // kompensacja ciepłej diody W niebieskim kanałem

            // Czysta czerwień nie powinna aktywować kanału W
            RgbwColor pureRed = LedStripColorConverter.ConvertToRgbw(
                new RgbColor(255, 0, 0),
                LedChipType.Ws2814RgbwWarm,
                brightnessScale: 1.0,
                gammaCorrection: 1.0,
                whiteStrengthPercent: 100,
                colorOrder: LedColorOrderOverride.WledDefault);

            Assert.Equal((byte)255, pureRed.R);
            Assert.Equal((byte)0, pureRed.W);
        }

        [Fact]
        public void LedStripColorConverter_ColorOrderAndGamma_AppliesCorrectly()
        {
            RgbColor brg = LedStripColorConverter.ConvertToRgb(
                new RgbColor(200, 100, 50),
                brightnessScale: 1.0,
                gammaCorrection: 1.0,
                colorOrder: LedColorOrderOverride.Brg);

            Assert.Equal((byte)50, brg.R);
            Assert.Equal((byte)200, brg.G);
            Assert.Equal((byte)100, brg.B);

            RgbColor darker = LedStripColorConverter.ConvertToRgb(
                new RgbColor(128, 128, 128),
                brightnessScale: 1.0,
                gammaCorrection: 2.0,
                colorOrder: LedColorOrderOverride.WledDefault);

            Assert.True(darker.R < 80);
        }

        [Fact]
        public void RoomCanvasRuntime_MapAudioReactivePerShape_RendersFullGradientOnVerticalSideLamp()
        {
            var ctrl = new WledControllerItem { Id = "side", IpAddress = "192.168.1.99", LedCount = 20, IsEnabled = true };
            var verticalLamp = new LedShapeItem
            {
                Id = "lamp",
                ControllerId = "side",
                ShapeType = LedShapeType.Line,
                LedCount = 20,
                StartLedIndex = 0,
                IsEnabled = true,
                Points = new List<CanvasPoint2D> { new(0.14, 0.8), new(0.14, 0.2) }
            };

            var settings = new AmbilightSettings
            {
                MasterBrightnessPercent = 100,
                AudioReactiveMode = Core.Audio.AudioReactiveMode.Bar,
                AudioReactiveSettings = new Core.Audio.AudioReactiveSettings
                {
                    Sensitivity = 1.0f,
                    LevelGain = 1.0f,
                    AttackMs = 0,
                    ReleaseMs = 0
                },
                RoomCanvas = new RoomCanvasConfig
                {
                    Enabled = true,
                    Controllers = new List<WledControllerItem> { ctrl },
                    Shapes = new List<LedShapeItem> { verticalLamp }
                }
            };

            using var runtime = new Core.Pipeline.RoomCanvasRuntime(settings, Array.Empty<RgbColor>, () => false);
            var spectrum = new float[16];
            Array.Fill(spectrum, 0.35f);
            var audioFrame = new Core.Audio.AudioSpectrumFrame(0.25f, 0.3f, 0.2f, 0.1f, spectrum, false);

            var frames = runtime.MapAudioReactivePerShape(settings.RoomCanvas, audioFrame);
            RgbColor[] lampFrame = frames["side"];

            Assert.Equal(20, lampFrame.Length);
            // Dolna część lampy powinna świecić, górna powinna być ciemniejsza/zgaszona — nie płaski 1 kolor!
            int firstLum = lampFrame[0].R + lampFrame[0].G + lampFrame[0].B;
            int lastLum = lampFrame[^1].R + lampFrame[^1].G + lampFrame[^1].B;
            Assert.True(firstLum > 0);
            Assert.True(firstLum > lastLum);
        }

        [Fact]
        public void RoomCanvasRuntime_ApplyVideoSyncImagePipeline_AppliesProfileAndCalibrationSettings()
        {
            var settings = new AmbilightSettings
            {
                MasterBrightnessPercent = 100,
                SmoothingFactor = 0f,
                PhaseSmoothingStrength = 0.0,
                MotionAttackSpeed = 1.0,
                MotionDecaySpeed = 1.0,
                WallDistanceBlend = 0.0,
                ColorSensitivity = 1.0,
                ShadowBoostStrength = 1.0,
                NoiseFloor = 0,
                MinimumBrightnessFloor = 0,
                BlackBehavior = BlackBehavior.TurnOff,
                ChannelGainR = 1.0,
                ChannelGainG = 0.5,
                ChannelGainB = 1.0,
                DefaultProfile = new AppProfile
                {
                    BrightnessPercent = 80,
                    SaturationBoost = 1.0,
                    ColorTemperatureKelvin = 4000,
                    BlackCutoffThreshold = 10,
                    GammaValue = 2.2
                }
            };

            using var runtime = new Core.Pipeline.RoomCanvasRuntime(settings, Array.Empty<RgbColor>, () => false);
            var nightOff = new NightScheduleFactors(false, 1f, 1f, 1f, 1f);

            // 1. Próg czerni gasi ciemne piksele, a jasna biel reaguje na temperaturę barwową (4000K = cieplejsza -> R > B) oraz ChannelGainG = 0.5.
            var frames = new Dictionary<string, RgbColor[]>
            {
                ["side"] = new[] { new RgbColor(5, 5, 5), new RgbColor(200, 200, 200) }
            };

            runtime.ApplyVideoSyncImagePipeline(frames, nightOff);
            RgbColor[] outFrame = frames["side"];

            Assert.Equal(new RgbColor(0, 0, 0), outFrame[0]);
            Assert.True(outFrame[1].R > outFrame[1].B, $"Oczekiwano R > B dla 4000K, otrzymano {outFrame[1].R}/{outFrame[1].B}");
            Assert.True(outFrame[1].G < outFrame[1].R, $"Oczekiwano G < R dla ChannelGainG=0.5, otrzymano {outFrame[1].G}/{outFrame[1].R}");

            // 2. Zmiana BrightnessPercent na 40% powinna wyraźnie przyciemnić wynik na tej samej ramce.
            byte prevR = outFrame[1].R;
            settings.DefaultProfile.BrightnessPercent = 40;
            var darkerFrames = new Dictionary<string, RgbColor[]>
            {
                ["side"] = new[] { new RgbColor(5, 5, 5), new RgbColor(200, 200, 200) }
            };
            runtime.ApplyVideoSyncImagePipeline(darkerFrames, nightOff);
            Assert.True(darkerFrames["side"][1].R < prevR);

            // 3. Łuna czerni (BlackBehavior.Glow) działa, gdy cała ramka jest poniżej progu czerni.
            settings.BlackBehavior = BlackBehavior.Glow;
            settings.BlackGlowColorR = 255;
            settings.BlackGlowColorG = 128;
            settings.BlackGlowColorB = 0;
            settings.BlackGlowBrightnessPercent = 20;
            var blackFrames = new Dictionary<string, RgbColor[]>
            {
                ["glowCtrl"] = new[] { new RgbColor(0, 0, 0), new RgbColor(2, 2, 2) }
            };
            runtime.ApplyVideoSyncImagePipeline(blackFrames, nightOff);
            Assert.True(blackFrames["glowCtrl"][0].R > 0);
            Assert.Equal((byte)0, blackFrames["glowCtrl"][0].B);
        }
    }
}
