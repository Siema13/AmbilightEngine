using System;
using System.Collections.Generic;

namespace AmbilightEngine.Core.Effects
{
    public enum DiyMotionMode
    {
        Static = 0,
        Marquee = 1,
        Twinkle = 2,
        Breathing = 3,
        Bounce = 4,
        SmoothWave = 5,
        KeyframeSequence = 6,
        Meteor = 7,
        TheaterChase = 8,
        StrobePulse = 9,
        ScannerLarson = 10,
        ColorCycle = 11,
        Fireflies = 12,
        Plasma = 13,
        BreatheWave = 14,
        RainDrops = 15,
        CenterBurst = 16,
        Heartbeat = 17,
        Glitter = 18,
        ColorWipe = 19,
        DualMeteor = 20,
        SplitBounce = 21,
        CandleFlicker = 22,
        AuroraDrift = 23,
        LightningStorm = 24,
        OrbitingDots = 25,
        NewtonCradle = 26,
        Kaleidoscope = 27,
        DnaHelix = 28,
        Shockwave = 29,
        MatrixRain = 30,
        NeonFlicker = 31,
        Sinelon = 32,
        Juggle = 33,
        Confetti = 34,
        BpmPulse = 35,
        LavaLamp = 36,
        SawtoothSweep = 37,
        CurtainOpen = 38,
        ZigZag = 39,
        CometShower = 40,
        ShimmerGrid = 41,
        WarpSpeed = 42,
        ThermalGlow = 43
    }

    public enum DiyBlendMode
    {
        Normal = 0,
        Add = 1,
        Screen = 2,
        Multiply = 3
    }

    public enum DiyGradientMotionMode
    {
        None = 0,
        Flow = 1,
        PingPong = 2,
        SymmetricalMirror = 3,
        PulseExpand = 4,
        WaveDistort = 5,
        ColorCycle = 6,
        BreathFade = 7
    }

    public enum DiyGradientDirection
    {
        Clockwise = 0,
        CounterClockwise = 1,
        CenterOut = 2,
        EdgesIn = 3,
        LeftToRight = 4,
        RightToLeft = 5,
        TopToBottom = 6,
        BottomToTop = 7,
        Diagonal = 8,
        RadialCorners = 9
    }

    public sealed class DiyGradientStop
    {
        public double Offset { get; set; }
        public byte R { get; set; } = 255;
        public byte G { get; set; } = 255;
        public byte B { get; set; } = 255;
    }

    public sealed class DiyAnimationFrame
    {
        public string Name { get; set; } = "Klatka";
        public int DurationMs { get; set; } = 800;
        public int TransitionMs { get; set; } = 400;
        /// <summary>
        /// Kolory diod w formacie spakowanego RGB (0xRRGGBB).
        /// </summary>
        public List<uint> LedColors { get; set; } = new();
    }

    public sealed class DiyEffectLayer
    {
        public string Name { get; set; } = "Warstwa 1";
        public bool IsVisible { get; set; } = true;
        public int OpacityPercent { get; set; } = 100;
        public DiyBlendMode BlendMode { get; set; } = DiyBlendMode.Normal;
        public DiyMotionMode MotionMode { get; set; } = DiyMotionMode.Marquee;
        public int Speed { get; set; } = 50;
        public int Intensity { get; set; } = 85;
        public int Density { get; set; } = 50;
        public int Smoothness { get; set; } = 40;
        public int RepeatCount { get; set; } = 1;
        public bool ReverseDirection { get; set; }
        public DiyGradientMotionMode GradientMotion { get; set; } = DiyGradientMotionMode.None;
        public DiyGradientDirection GradientDirection { get; set; } = DiyGradientDirection.Clockwise;
        public int GradientSpeed { get; set; } = 50;
        public int GradientScale { get; set; } = 100;
        public List<DiyGradientStop> GradientStops { get; set; } = new();
        public List<DiyAnimationFrame> Frames { get; set; } = new();

        public static DiyEffectLayer CreateGradientLayer(string name, int ledCount, IReadOnlyList<DiyGradientStop> stops)
        {
            var layer = new DiyEffectLayer { Name = name };
            var frame = new DiyAnimationFrame { Name = "Klatka 1", DurationMs = 1000, TransitionMs = 500 };
            for (int i = 0; i < ledCount; i++)
            {
                double t = ledCount <= 1 ? 0.0 : i / (double)(ledCount - 1);
                (byte r, byte g, byte b) = CustomDiyEffectConfig.SampleGradient(stops, t);
                frame.LedColors.Add(CustomDiyEffectConfig.PackRgb(r, g, b));
            }
            layer.Frames.Add(frame);
            return layer;
        }
    }

    public sealed class CustomDiyEffectConfig
    {
        public DiyMotionMode MotionMode { get; set; } = DiyMotionMode.Marquee;
        public int Speed { get; set; } = 50;
        public int Intensity { get; set; } = 85;
        public bool ReverseDirection { get; set; }
        public List<DiyAnimationFrame> Frames { get; set; } = new();
        public List<DiyEffectLayer> Layers { get; set; } = new();
        public List<DiyGradientStop> GradientStops { get; set; } = new()
        {
            new DiyGradientStop { Offset = 0.0, R = 255, G = 60, B = 120 },
            new DiyGradientStop { Offset = 0.5, R = 80, G = 120, B = 255 },
            new DiyGradientStop { Offset = 1.0, R = 20, G = 230, B = 180 }
        };

        public static CustomDiyEffectConfig CreateDefault(int ledCount)
        {
            var cfg = new CustomDiyEffectConfig();
            DiyEffectLayer baseLayer = DiyEffectLayer.CreateGradientLayer("Tło gradientowe", ledCount, cfg.GradientStops);
            cfg.Layers.Add(baseLayer);
            cfg.Frames.AddRange(baseLayer.Frames);
            return cfg;
        }

        public static uint PackRgb(byte r, byte g, byte b) => ((uint)r << 16) | ((uint)g << 8) | b;

        public static (byte R, byte G, byte B) UnpackRgb(uint packed)
            => ((byte)((packed >> 16) & 0xFF), (byte)((packed >> 8) & 0xFF), (byte)(packed & 0xFF));

        public static (byte R, byte G, byte B) SampleGradient(IReadOnlyList<DiyGradientStop> stops, double t)
        {
            if (stops is null || stops.Count == 0)
            {
                return (255, 255, 255);
            }

            if (stops.Count == 1)
            {
                return (stops[0].R, stops[0].G, stops[0].B);
            }

            double clamped = Math.Clamp(t, 0.0, 1.0);
            DiyGradientStop left = stops[0];
            DiyGradientStop right = stops[^1];

            for (int i = 0; i < stops.Count - 1; i++)
            {
                if (clamped >= stops[i].Offset && clamped <= stops[i + 1].Offset)
                {
                    left = stops[i];
                    right = stops[i + 1];
                    break;
                }
            }

            if (clamped <= stops[0].Offset) return (stops[0].R, stops[0].G, stops[0].B);
            if (clamped >= stops[^1].Offset) return (stops[^1].R, stops[^1].G, stops[^1].B);

            double span = right.Offset - left.Offset;
            double localT = span <= 0.0001 ? 0.0 : (clamped - left.Offset) / span;
            byte r = (byte)Math.Clamp(left.R + (right.R - left.R) * localT, 0, 255);
            byte g = (byte)Math.Clamp(left.G + (right.G - left.G) * localT, 0, 255);
            byte b = (byte)Math.Clamp(left.B + (right.B - left.B) * localT, 0, 255);
            return (r, g, b);
        }

        /// <summary>
        /// Próbkuje gradient w sposób cykliczny (bezszwowy powrót od ostatniego koloru do pierwszego).
        /// </summary>
        public static (byte R, byte G, byte B) SampleGradientCyclic(IReadOnlyList<DiyGradientStop> stops, double t)
        {
            if (stops is null || stops.Count == 0)
            {
                return (255, 255, 255);
            }

            if (stops.Count == 1)
            {
                return (stops[0].R, stops[0].G, stops[0].B);
            }

            double wrapped = ((t % 1.0) + 1.0) % 1.0;
            double scaled = wrapped * stops.Count;
            int idx0 = (int)Math.Floor(scaled) % stops.Count;
            int idx1 = (idx0 + 1) % stops.Count;
            double localT = scaled - Math.Floor(scaled);

            DiyGradientStop a = stops[idx0];
            DiyGradientStop b = stops[idx1];
            byte r = (byte)Math.Clamp(a.R + (b.R - a.R) * localT, 0, 255);
            byte g = (byte)Math.Clamp(a.G + (b.G - a.G) * localT, 0, 255);
            byte bl = (byte)Math.Clamp(a.B + (b.B - a.B) * localT, 0, 255);
            return (r, g, bl);
        }
    }
}
