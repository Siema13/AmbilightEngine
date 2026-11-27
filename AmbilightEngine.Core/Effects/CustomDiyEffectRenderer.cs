using System;
using System.Collections.Generic;
using AmbilightEngine.Core.Processing;

namespace AmbilightEngine.Core.Effects
{
    /// <summary>
    /// Wielowarstwowy renderer DIY Studio 60 FPS: obsługuje warstwy z trybami mieszania,
    /// oś czasu klatek oraz 22 animacje z modyfikatorami (Speed, Intensity, Density, Smoothness, RepeatCount).
    /// </summary>
    public sealed class CustomDiyEffectRenderer
    {
        private sealed class LayerRuntimeState
        {
            public double MotionPhase;
            public double GradientPhase;
            public double TimelineMs;
            public float[]? TwinkleEnergy;
            public float[]? RainEnergy;
            public RgbColor[]? SmoothedOutput;
            public bool HasSmoothedFrame;
        }

        private readonly RgbColor[] compositeBuffer;
        private readonly RgbColor[] layerBuffer;
        private readonly uint[] dynamicGradientFrame;
        private readonly List<LayerRuntimeState> layerStates = new();
        private readonly Random rng = new(4242);

        public CustomDiyEffectRenderer(int ledCount)
        {
            if (ledCount <= 0) throw new ArgumentOutOfRangeException(nameof(ledCount));
            compositeBuffer = new RgbColor[ledCount];
            layerBuffer = new RgbColor[ledCount];
            dynamicGradientFrame = new uint[ledCount];
        }

        public RgbColor[] RenderFrame(CustomDiyEffectConfig config, double deltaSeconds)
        {
            int ledCount = compositeBuffer.Length;
            Array.Clear(compositeBuffer, 0, ledCount);

            if (config is null)
            {
                return compositeBuffer;
            }

            float dt = (float)Math.Clamp(deltaSeconds, 0.001, 0.25);

            if (config.Layers is null || config.Layers.Count == 0)
            {
                if (config.Frames.Count == 0)
                {
                    return compositeBuffer;
                }

                EnsureLayerStates(1);
                RenderSingleLayer(
                    config.Frames,
                    config.MotionMode,
                    config.Speed,
                    config.Intensity,
                    50,
                    30,
                    1,
                    config.ReverseDirection,
                    DiyGradientMotionMode.None,
                    DiyGradientDirection.Clockwise,
                    50,
                    100,
                    config.GradientStops,
                    dt,
                    layerStates[0],
                    compositeBuffer);
                return compositeBuffer;
            }

            EnsureLayerStates(config.Layers.Count);

            for (int l = 0; l < config.Layers.Count; l++)
            {
                DiyEffectLayer layer = config.Layers[l];
                if (!layer.IsVisible || layer.OpacityPercent <= 0 || layer.Frames.Count == 0)
                {
                    continue;
                }

                IReadOnlyList<DiyGradientStop> stops = layer.GradientStops is { Count: >= 2 }
                    ? layer.GradientStops
                    : config.GradientStops;

                RenderSingleLayer(
                    layer.Frames,
                    layer.MotionMode,
                    layer.Speed,
                    layer.Intensity,
                    layer.Density,
                    layer.Smoothness,
                    layer.RepeatCount,
                    layer.ReverseDirection,
                    layer.GradientMotion,
                    layer.GradientDirection,
                    layer.GradientSpeed,
                    layer.GradientScale,
                    stops,
                    dt,
                    layerStates[l],
                    layerBuffer);

                CompositeLayer(compositeBuffer, layerBuffer, layer.BlendMode, Math.Clamp(layer.OpacityPercent, 0, 100) / 100f);
            }

            return compositeBuffer;
        }

        private void EnsureLayerStates(int count)
        {
            while (layerStates.Count < count)
            {
                int n = compositeBuffer.Length;
                var energy = new float[n];
                Array.Fill(energy, 1f);
                layerStates.Add(new LayerRuntimeState
                {
                    TwinkleEnergy = energy,
                    RainEnergy = new float[n],
                    SmoothedOutput = new RgbColor[n]
                });
            }
        }

        private void RenderSingleLayer(
            IReadOnlyList<DiyAnimationFrame> frames,
            DiyMotionMode mode,
            int speedPercent,
            int intensityPercent,
            int densityPercent,
            int smoothnessPercent,
            int repeatCount,
            bool reverseDirection,
            DiyGradientMotionMode gradientMotion,
            DiyGradientDirection gradientDirection,
            int gradientSpeedPercent,
            int gradientScalePercent,
            IReadOnlyList<DiyGradientStop> gradientStops,
            float dt,
            LayerRuntimeState state,
            RgbColor[] target)
        {
            float speedScale = Math.Clamp(speedPercent, 1, 100) / 50f;
            float gradSpeedScale = Math.Clamp(gradientSpeedPercent, 1, 100) / 50f;
            float intensity = Math.Clamp(intensityPercent, 5, 100) / 100f;
            float density = Math.Clamp(densityPercent, 5, 100) / 100f;
            float smoothness = Math.Clamp(smoothnessPercent, 0, 100) / 100f;
            int repeats = Math.Clamp(repeatCount, 1, 8);
            double dir = reverseDirection ? -1.0 : 1.0;

            state.MotionPhase += dt * speedScale * dir;
            state.GradientPhase += dt * gradSpeedScale * 0.45;
            state.TimelineMs += dt * 1000.0 * speedScale;

            if (mode == DiyMotionMode.KeyframeSequence && frames.Count > 1)
            {
                RenderKeyframeSequence(frames, state.TimelineMs, intensity, target);
            }
            else
            {
                IReadOnlyList<uint> sourceColors = frames[0].LedColors;
                if (gradientMotion != DiyGradientMotionMode.None && gradientStops is { Count: >= 2 })
                {
                    BuildDynamicGradientFrame(
                        gradientStops,
                        gradientMotion,
                        gradientDirection,
                        state.GradientPhase,
                        gradientScalePercent,
                        dynamicGradientFrame);
                    sourceColors = dynamicGradientFrame;
                }

                ApplyMotionToFrame(sourceColors, mode, state.MotionPhase, intensity, density, repeats, state, target);
            }

            // Miękkość / temporal smoothing per warstwa (0 = ostre/natychmiastowe, 100 = bardzo miękkie)
            if (smoothness > 0.05f && state.SmoothedOutput is { Length: var len } && len == target.Length)
            {
                if (!state.HasSmoothedFrame)
                {
                    Array.Copy(target, state.SmoothedOutput, len);
                    state.HasSmoothedFrame = true;
                }
                else
                {
                    float blend = 1f - smoothness * 0.82f;
                    for (int i = 0; i < len; i++)
                    {
                        RgbColor prev = state.SmoothedOutput[i];
                        RgbColor curr = target[i];
                        var next = new RgbColor(
                            (byte)(prev.R + (curr.R - prev.R) * blend),
                            (byte)(prev.G + (curr.G - prev.G) * blend),
                            (byte)(prev.B + (curr.B - prev.B) * blend));
                        state.SmoothedOutput[i] = next;
                        target[i] = next;
                    }
                }
            }
        }

        private static void CompositeLayer(RgbColor[] dst, RgbColor[] src, DiyBlendMode mode, float opacity)
        {
            for (int i = 0; i < dst.Length; i++)
            {
                RgbColor d = dst[i];
                RgbColor s = src[i];

                float outR, outG, outB;
                switch (mode)
                {
                    case DiyBlendMode.Add:
                        outR = d.R + s.R * opacity;
                        outG = d.G + s.G * opacity;
                        outB = d.B + s.B * opacity;
                        break;

                    case DiyBlendMode.Screen:
                        {
                            float sr = s.R * opacity / 255f;
                            float sg = s.G * opacity / 255f;
                            float sb = s.B * opacity / 255f;
                            outR = (1f - (1f - d.R / 255f) * (1f - sr)) * 255f;
                            outG = (1f - (1f - d.G / 255f) * (1f - sg)) * 255f;
                            outB = (1f - (1f - d.B / 255f) * (1f - sb)) * 255f;
                            break;
                        }

                    case DiyBlendMode.Multiply:
                        {
                            float mr = (d.R * s.R) / 255f;
                            float mg = (d.G * s.G) / 255f;
                            float mb = (d.B * s.B) / 255f;
                            outR = d.R * (1f - opacity) + mr * opacity;
                            outG = d.G * (1f - opacity) + mg * opacity;
                            outB = d.B * (1f - opacity) + mb * opacity;
                            break;
                        }

                    case DiyBlendMode.Normal:
                    default:
                        outR = d.R * (1f - opacity) + s.R * opacity;
                        outG = d.G * (1f - opacity) + s.G * opacity;
                        outB = d.B * (1f - opacity) + s.B * opacity;
                        break;
                }

                dst[i] = new RgbColor(
                    (byte)Math.Clamp(outR, 0f, 255f),
                    (byte)Math.Clamp(outG, 0f, 255f),
                    (byte)Math.Clamp(outB, 0f, 255f));
            }
        }

        private static void RenderKeyframeSequence(
            IReadOnlyList<DiyAnimationFrame> frames,
            double elapsedMs,
            float intensity,
            RgbColor[] target)
        {
            double totalCycleMs = 0;
            for (int i = 0; i < frames.Count; i++) totalCycleMs += Math.Max(50, frames[i].DurationMs);

            double posMs = totalCycleMs > 0 ? elapsedMs % totalCycleMs : 0;
            int currentIndex = 0;
            double inFrameMs = posMs;

            for (int i = 0; i < frames.Count; i++)
            {
                double dur = Math.Max(50, frames[i].DurationMs);
                if (inFrameMs < dur) { currentIndex = i; break; }
                inFrameMs -= dur;
            }

            int nextIndex = (currentIndex + 1) % frames.Count;
            DiyAnimationFrame curr = frames[currentIndex];
            DiyAnimationFrame next = frames[nextIndex];

            double frameDur = Math.Max(50, curr.DurationMs);
            double fadeDur = Math.Clamp(curr.TransitionMs, 0, frameDur);
            double holdDur = frameDur - fadeDur;
            float blend = (fadeDur > 1 && inFrameMs > holdDur)
                ? (float)Math.Clamp((inFrameMs - holdDur) / fadeDur, 0.0, 1.0)
                : 0f;
            blend = blend * blend * (3f - 2f * blend);

            for (int i = 0; i < target.Length; i++)
            {
                RgbColor a = SampleLedFromFrame(curr.LedColors, i, target.Length);
                RgbColor b = SampleLedFromFrame(next.LedColors, i, target.Length);

                target[i] = new RgbColor(
                    (byte)Math.Clamp((a.R + (b.R - a.R) * blend) * intensity, 0f, 255f),
                    (byte)Math.Clamp((a.G + (b.G - a.G) * blend) * intensity, 0f, 255f),
                    (byte)Math.Clamp((a.B + (b.B - a.B) * blend) * intensity, 0f, 255f));
            }
        }

        private void ApplyMotionToFrame(
            IReadOnlyList<uint> ledColors,
            DiyMotionMode mode,
            double phase,
            float intensity,
            float density,
            int repeats,
            LayerRuntimeState state,
            RgbColor[] target)
        {
            int n = target.Length;
            switch (mode)
            {
                case DiyMotionMode.Static:
                case DiyMotionMode.KeyframeSequence:
                    for (int i = 0; i < n; i++) target[i] = Scale(SampleLedFromFrame(ledColors, i, n), intensity);
                    break;

                case DiyMotionMode.Marquee:
                    {
                        double offset = ((phase * Math.Max(4, n * 0.25)) % n + n) % n;
                        for (int i = 0; i < n; i++)
                        {
                            double srcPos = ((i - offset) % n + n) % n;
                            target[i] = Scale(SampleInterpolated(ledColors, srcPos, n), intensity);
                        }
                        break;
                    }

                case DiyMotionMode.Bounce:
                    {
                        double pingPong = 0.5 - 0.5 * Math.Cos(phase * 1.4);
                        double offset = pingPong * Math.Max(1, n - 1);
                        for (int i = 0; i < n; i++)
                        {
                            double srcPos = ((i - offset) % n + n) % n;
                            target[i] = Scale(SampleInterpolated(ledColors, srcPos, n), intensity);
                        }
                        break;
                    }

                case DiyMotionMode.Breathing:
                    {
                        float breath = 0.10f + 0.90f * (0.5f + 0.5f * MathF.Sin((float)(phase * 1.8)));
                        for (int i = 0; i < n; i++) target[i] = Scale(SampleLedFromFrame(ledColors, i, n), breath * intensity);
                        break;
                    }

                case DiyMotionMode.SmoothWave:
                    {
                        double cycles = repeats * (1.0 + density * 2.5);
                        for (int i = 0; i < n; i++)
                        {
                            float pos = (float)i / n;
                            float wave = 0.25f + 0.75f * (0.5f + 0.5f * MathF.Sin((float)(phase * 2.2 - pos * MathF.PI * 2.0 * cycles)));
                            target[i] = Scale(SampleLedFromFrame(ledColors, i, n), wave * intensity);
                        }
                        break;
                    }

                case DiyMotionMode.Twinkle:
                    {
                        float[] energy = state.TwinkleEnergy!;
                        double spawnChance = 0.015 + density * 0.08;
                        for (int i = 0; i < n; i++)
                        {
                            energy[i] = Math.Max(0.12f, energy[i] - 0.04f);
                            if (rng.NextDouble() < spawnChance) energy[i] = 1.0f;
                            target[i] = Scale(SampleLedFromFrame(ledColors, i, n), energy[i] * intensity);
                        }
                        break;
                    }

                case DiyMotionMode.Meteor:
                    {
                        double spacing = n / (double)repeats;
                        double headBase = ((phase * Math.Max(6, n * 0.45)) % n + n) % n;
                        double tailLen = Math.Max(2.0, (n / (double)repeats) * (0.18 + density * 0.45));
                        for (int i = 0; i < n; i++)
                        {
                            float best = 0f;
                            for (int r = 0; r < repeats; r++)
                            {
                                double head = (headBase + r * spacing) % n;
                                double dist = ((head - i) % n + n) % n;
                                if (dist <= tailLen)
                                {
                                    float f = MathF.Pow((float)(1.0 - dist / tailLen), 2.1f);
                                    if (f > best) best = f;
                                }
                            }
                            target[i] = Scale(SampleLedFromFrame(ledColors, i, n), best * intensity);
                        }
                        break;
                    }

                case DiyMotionMode.TheaterChase:
                    {
                        int groupSize = Math.Max(2, (int)Math.Round(2 + (1f - density) * 5));
                        int step = ((int)Math.Floor(phase * 6.0) % groupSize + groupSize) % groupSize;
                        for (int i = 0; i < n; i++)
                        {
                            float factor = (i % groupSize) == step ? 1.0f : 0.08f;
                            target[i] = Scale(SampleLedFromFrame(ledColors, i, n), factor * intensity);
                        }
                        break;
                    }

                case DiyMotionMode.StrobePulse:
                    {
                        double cycle = ((phase * (1.2 + density * 2.0)) % 1.0 + 1.0) % 1.0;
                        float factor = MathF.Pow((float)(1.0 - cycle), 3.0f) * intensity;
                        for (int i = 0; i < n; i++) target[i] = Scale(SampleLedFromFrame(ledColors, i, n), factor);
                        break;
                    }

                case DiyMotionMode.ScannerLarson:
                    {
                        double center = (0.5 - 0.5 * Math.Cos(phase * 2.0)) * Math.Max(1, n - 1);
                        double beamWidth = Math.Max(1.5, n * (0.06 + density * 0.16));
                        for (int i = 0; i < n; i++)
                        {
                            double dist = Math.Abs(i - center);
                            float factor = dist < beamWidth ? MathF.Pow((float)(1.0 - dist / beamWidth), 1.6f) : 0f;
                            target[i] = Scale(SampleLedFromFrame(ledColors, i, n), factor * intensity);
                        }
                        break;
                    }

                case DiyMotionMode.ColorCycle:
                    {
                        float hueShift = (float)(((phase * (45.0 + density * 90.0)) % 360.0 + 360.0) % 360.0);
                        for (int i = 0; i < n; i++)
                        {
                            RgbColor baseColor = SampleLedFromFrame(ledColors, i, n);
                            target[i] = Scale(ShiftHue(baseColor, hueShift), intensity);
                        }
                        break;
                    }

                case DiyMotionMode.Fireflies:
                    {
                        float[] energy = state.TwinkleEnergy!;
                        double spawnChance = 0.008 + density * 0.04;
                        for (int i = 0; i < n; i++)
                        {
                            energy[i] = Math.Max(0.03f, energy[i] - 0.015f);
                            if (rng.NextDouble() < spawnChance) energy[i] = 1.0f;
                            float glow = energy[i] * energy[i];
                            target[i] = Scale(SampleLedFromFrame(ledColors, i, n), glow * intensity);
                        }
                        break;
                    }

                case DiyMotionMode.Plasma:
                    {
                        for (int i = 0; i < n; i++)
                        {
                            double x = (i / (double)n) * Math.PI * 2.0 * repeats;
                            double v = Math.Sin(x * (1.0 + density) + phase * 1.8)
                                     + Math.Sin(x * 2.1 - phase * 1.3)
                                     + Math.Cos(x * 0.7 + phase * 0.9);
                            float factor = (float)Math.Clamp((v + 3.0) / 6.0, 0.05, 1.0) * intensity;
                            target[i] = Scale(SampleLedFromFrame(ledColors, i, n), factor);
                        }
                        break;
                    }

                case DiyMotionMode.BreatheWave:
                    {
                        for (int i = 0; i < n; i++)
                        {
                            double pos = (i / (double)n) * repeats;
                            float wave = (float)Math.Pow(0.5 + 0.5 * Math.Sin(pos * Math.PI * 2.0 - phase * 1.6), 2.4);
                            target[i] = Scale(SampleLedFromFrame(ledColors, i, n), (0.08f + 0.92f * wave) * intensity);
                        }
                        break;
                    }

                case DiyMotionMode.RainDrops:
                    {
                        float[] rain = state.RainEnergy!;
                        bool anyLit = false;
                        for (int i = 0; i < n; i++)
                        {
                            rain[i] *= 0.90f;
                            if (rain[i] > 0.08f) anyLit = true;
                        }
                        if (!anyLit || rng.NextDouble() < 0.06 + density * 0.22)
                        {
                            int drop = rng.Next(n);
                            rain[drop] = 1.0f;
                            rain[(drop - 1 + n) % n] = Math.Max(rain[(drop - 1 + n) % n], 0.55f);
                            rain[(drop + 1) % n] = Math.Max(rain[(drop + 1) % n], 0.55f);
                        }
                        for (int i = 0; i < n; i++) target[i] = Scale(SampleLedFromFrame(ledColors, i, n), rain[i] * intensity);
                        break;
                    }

                case DiyMotionMode.CenterBurst:
                    {
                        double half = Math.Max(1.0, n / 2.0);
                        for (int i = 0; i < n; i++)
                        {
                            double dist = Math.Abs(i - half) / half;
                            float wave = 0.5f + 0.5f * MathF.Sin((float)((dist * repeats * 2.0 - phase * 1.8) * Math.PI));
                            target[i] = Scale(SampleLedFromFrame(ledColors, i, n), wave * intensity);
                        }
                        break;
                    }

                case DiyMotionMode.Heartbeat:
                    {
                        double t = ((phase * 0.9) % 1.0 + 1.0) % 1.0;
                        // Podwójny pik EKG: pierwszy w t=0.12, drugi w t=0.30
                        float p1 = MathF.Exp(-MathF.Pow((float)((t - 0.12) * 14.0), 2f));
                        float p2 = 0.72f * MathF.Exp(-MathF.Pow((float)((t - 0.30) * 14.0), 2f));
                        float beat = Math.Clamp(0.08f + p1 + p2, 0f, 1f);
                        for (int i = 0; i < n; i++) target[i] = Scale(SampleLedFromFrame(ledColors, i, n), beat * intensity);
                        break;
                    }

                case DiyMotionMode.Glitter:
                    {
                        for (int i = 0; i < n; i++)
                        {
                            RgbColor baseC = SampleLedFromFrame(ledColors, i, n);
                            if (rng.NextDouble() < 0.02 + density * 0.10)
                            {
                                target[i] = new RgbColor((byte)(255 * intensity), (byte)(255 * intensity), (byte)(255 * intensity));
                            }
                            else
                            {
                                target[i] = Scale(baseC, 0.35f * intensity);
                            }
                        }
                        break;
                    }

                case DiyMotionMode.ColorWipe:
                    {
                        double cycle = ((phase * 0.55) % 2.0 + 2.0) % 2.0;
                        double fillCount = cycle <= 1.0 ? cycle * n : (2.0 - cycle) * n;
                        for (int i = 0; i < n; i++)
                        {
                            float f = i <= fillCount ? 1.0f : 0.05f;
                            target[i] = Scale(SampleLedFromFrame(ledColors, i, n), f * intensity);
                        }
                        break;
                    }

                case DiyMotionMode.DualMeteor:
                    {
                        double h1 = ((phase * Math.Max(6, n * 0.42)) % n + n) % n;
                        double h2 = ((n - h1) % n + n) % n;
                        double tailLen = Math.Max(2.0, n * (0.12 + density * 0.28));
                        for (int i = 0; i < n; i++)
                        {
                            double d1 = ((h1 - i) % n + n) % n;
                            double d2 = ((i - h2) % n + n) % n;
                            float f1 = d1 <= tailLen ? MathF.Pow((float)(1.0 - d1 / tailLen), 2f) : 0f;
                            float f2 = d2 <= tailLen ? MathF.Pow((float)(1.0 - d2 / tailLen), 2f) : 0f;
                            target[i] = Scale(SampleLedFromFrame(ledColors, i, n), MathF.Max(f1, f2) * intensity);
                        }
                        break;
                    }

                case DiyMotionMode.SplitBounce:
                    {
                        double half = Math.Max(1.0, (n - 1) / 2.0);
                        double pos = (0.5 - 0.5 * Math.Cos(phase * 2.0)) * half;
                        double beam = Math.Max(1.5, n * (0.05 + density * 0.14));
                        for (int i = 0; i < n; i++)
                        {
                            double dLeft = Math.Abs(i - pos);
                            double dRight = Math.Abs((n - 1 - i) - pos);
                            float f = MathF.Max(
                                dLeft < beam ? MathF.Pow((float)(1.0 - dLeft / beam), 1.6f) : 0f,
                                dRight < beam ? MathF.Pow((float)(1.0 - dRight / beam), 1.6f) : 0f);
                            target[i] = Scale(SampleLedFromFrame(ledColors, i, n), f * intensity);
                        }
                        break;
                    }

                case DiyMotionMode.CandleFlicker:
                    {
                        float[] energy = state.TwinkleEnergy!;
                        for (int i = 0; i < n; i++)
                        {
                            float targetE = 0.55f + 0.45f * MathF.Sin((float)(phase * 3.5 + i * 0.7)) * (0.7f + 0.3f * (float)rng.NextDouble());
                            energy[i] = energy[i] * 0.75f + targetE * 0.25f;
                            target[i] = Scale(SampleLedFromFrame(ledColors, i, n), energy[i] * intensity);
                        }
                        break;
                    }

                case DiyMotionMode.AuroraDrift:
                    {
                        for (int i = 0; i < n; i++)
                        {
                            double pos = i / (double)n;
                            float w = 0.35f + 0.65f * (0.5f + 0.5f * MathF.Sin((float)(pos * Math.PI * 2.0 * repeats + phase * 0.75)));
                            float hueShift = (float)(Math.Sin(phase * 0.5 + pos * 3.0) * (25.0 + density * 35.0));
                            target[i] = Scale(ShiftHue(SampleLedFromFrame(ledColors, i, n), hueShift), w * intensity);
                        }
                        break;
                    }

                case DiyMotionMode.LightningStorm:
                    {
                        float[] bolt = state.RainEnergy!;
                        for (int i = 0; i < n; i++) bolt[i] *= 0.78f;
                        if (rng.NextDouble() < 0.03 + density * 0.08)
                        {
                            int center = rng.Next(n);
                            int span = Math.Max(2, (int)(n * (0.08 + density * 0.22)));
                            for (int k = -span; k <= span; k++)
                            {
                                int idx = (center + k + n) % n;
                                bolt[idx] = MathF.Max(bolt[idx], 1.0f - MathF.Abs(k) / (span + 1f));
                            }
                        }
                        for (int i = 0; i < n; i++)
                        {
                            RgbColor baseC = SampleLedFromFrame(ledColors, i, n);
                            float f = Math.Max(0.06f, bolt[i]);
                            target[i] = Scale(baseC, f * intensity);
                        }
                        break;
                    }

                case DiyMotionMode.OrbitingDots:
                    {
                        int dots = Math.Max(2, repeats + 1);
                        double spacing = n / (double)dots;
                        double head = ((phase * Math.Max(4, n * 0.3)) % n + n) % n;
                        double width = Math.Max(1.2, 1.5 + density * 3.5);
                        for (int i = 0; i < n; i++)
                        {
                            float best = 0f;
                            for (int d = 0; d < dots; d++)
                            {
                                double center = (head + d * spacing) % n;
                                double dist = Math.Min(Math.Abs(i - center), n - Math.Abs(i - center));
                                if (dist < width) best = Math.Max(best, 1f - (float)(dist / width));
                            }
                            target[i] = Scale(SampleLedFromFrame(ledColors, i, n), best * intensity);
                        }
                        break;
                    }

                case DiyMotionMode.NewtonCradle:
                    {
                        double t = ((phase * 1.6) % 2.0 + 2.0) % 2.0;
                        double center = t < 1.0
                            ? (0.5 - 0.5 * Math.Cos(t * Math.PI)) * (n * 0.45)
                            : n - 1 - (0.5 - 0.5 * Math.Cos((t - 1.0) * Math.PI)) * (n * 0.45);
                        double beam = Math.Max(1.8, n * (0.06 + density * 0.12));
                        for (int i = 0; i < n; i++)
                        {
                            double d = Math.Abs(i - center);
                            float f = d < beam ? (1f - (float)(d / beam)) : 0f;
                            target[i] = Scale(SampleLedFromFrame(ledColors, i, n), f * intensity);
                        }
                        break;
                    }

                case DiyMotionMode.Kaleidoscope:
                    {
                        int half = Math.Max(1, n / 2);
                        double offset = ((phase * Math.Max(3, half * 0.4)) % half + half) % half;
                        for (int i = 0; i < n; i++)
                        {
                            int mirrorIdx = i < half ? i : (n - 1 - i);
                            double srcPos = ((mirrorIdx - offset) % n + n) % n;
                            target[i] = Scale(SampleInterpolated(ledColors, srcPos, n), intensity);
                        }
                        break;
                    }

                case DiyMotionMode.DnaHelix:
                    {
                        double cycles = repeats * (1.0 + density * 2.0);
                        for (int i = 0; i < n; i++)
                        {
                            double x = (i / (double)n) * Math.PI * 2.0 * cycles;
                            float strandA = MathF.Pow(0.5f + 0.5f * MathF.Sin((float)(x - phase * 2.2)), 2f);
                            float strandB = MathF.Pow(0.5f + 0.5f * MathF.Sin((float)(x + phase * 2.2 + Math.PI)), 2f);
                            RgbColor cA = SampleLedFromFrame(ledColors, i, n);
                            RgbColor cB = ShiftHue(cA, 140f);
                            target[i] = new RgbColor(
                                (byte)Math.Clamp((cA.R * strandA + cB.R * strandB) * intensity, 0f, 255f),
                                (byte)Math.Clamp((cA.G * strandA + cB.G * strandB) * intensity, 0f, 255f),
                                (byte)Math.Clamp((cA.B * strandA + cB.B * strandB) * intensity, 0f, 255f));
                        }
                        break;
                    }

                case DiyMotionMode.Shockwave:
                    {
                        double half = Math.Max(1.0, n / 2.0);
                        double radius = (((phase * 1.5) % 1.0 + 1.0) % 1.0) * half;
                        double ringW = Math.Max(1.5, half * (0.12 + density * 0.2));
                        for (int i = 0; i < n; i++)
                        {
                            double d = Math.Abs(Math.Abs(i - half) - radius);
                            float f = d < ringW ? MathF.Pow((float)(1.0 - d / ringW), 1.5f) : 0f;
                            target[i] = Scale(SampleLedFromFrame(ledColors, i, n), f * intensity);
                        }
                        break;
                    }

                case DiyMotionMode.MatrixRain:
                    {
                        float[] rain = state.RainEnergy!;
                        for (int i = 0; i < n; i++) rain[i] *= (0.82f + density * 0.12f);
                        int head = ((int)Math.Floor(phase * Math.Max(6, n * 0.6)) % n + n) % n;
                        rain[head] = 1.0f;
                        if (repeats > 1)
                        {
                            for (int r = 1; r < repeats; r++)
                            {
                                rain[(head + r * (n / repeats)) % n] = 1.0f;
                            }
                        }
                        for (int i = 0; i < n; i++) target[i] = Scale(SampleLedFromFrame(ledColors, i, n), rain[i] * intensity);
                        break;
                    }

                case DiyMotionMode.NeonFlicker:
                    {
                        float flick = rng.NextDouble() < (0.04 + density * 0.08) ? 0.25f + (float)rng.NextDouble() * 0.4f : 1.0f;
                        for (int i = 0; i < n; i++) target[i] = Scale(SampleLedFromFrame(ledColors, i, n), flick * intensity);
                        break;
                    }

                case DiyMotionMode.Sinelon:
                    {
                        float[] trail = state.RainEnergy!;
                        for (int i = 0; i < n; i++) trail[i] *= (0.86f + density * 0.09f);
                        int pos = Math.Clamp((int)Math.Round((0.5 - 0.5 * Math.Cos(phase * 2.2)) * (n - 1)), 0, n - 1);
                        trail[pos] = 1.0f;
                        for (int i = 0; i < n; i++) target[i] = Scale(SampleLedFromFrame(ledColors, i, n), trail[i] * intensity);
                        break;
                    }

                case DiyMotionMode.Juggle:
                    {
                        float[] trail = state.RainEnergy!;
                        for (int i = 0; i < n; i++) trail[i] *= 0.85f;
                        int balls = Math.Max(3, repeats + 2);
                        for (int b = 0; b < balls; b++)
                        {
                            double freq = 1.1 + b * 0.45;
                            int pos = Math.Clamp((int)Math.Round((0.5 - 0.5 * Math.Cos(phase * freq)) * (n - 1)), 0, n - 1);
                            trail[pos] = 1.0f;
                        }
                        for (int i = 0; i < n; i++) target[i] = Scale(SampleLedFromFrame(ledColors, i, n), trail[i] * intensity);
                        break;
                    }

                case DiyMotionMode.Confetti:
                    {
                        float[] energy = state.TwinkleEnergy!;
                        for (int i = 0; i < n; i++) energy[i] = Math.Max(0.05f, energy[i] - 0.05f);
                        int drops = Math.Max(1, (int)Math.Round(1 + density * 3));
                        for (int d = 0; d < drops; d++) energy[rng.Next(n)] = 1.0f;
                        for (int i = 0; i < n; i++)
                        {
                            RgbColor c = ShiftHue(SampleLedFromFrame(ledColors, i, n), (float)((i * 37 + phase * 120) % 360));
                            target[i] = Scale(c, energy[i] * intensity);
                        }
                        break;
                    }

                case DiyMotionMode.BpmPulse:
                    {
                        double bpmBeat = Math.Pow(0.5 + 0.5 * Math.Sin(phase * 4.2), 3.0);
                        for (int i = 0; i < n; i++)
                        {
                            float spatial = 0.4f + 0.6f * (0.5f + 0.5f * MathF.Sin((float)(i * 0.35 * repeats - phase * 3.0)));
                            target[i] = Scale(SampleLedFromFrame(ledColors, i, n), (float)bpmBeat * spatial * intensity);
                        }
                        break;
                    }

                case DiyMotionMode.LavaLamp:
                    {
                        for (int i = 0; i < n; i++)
                        {
                            double p = (i / (double)n) * Math.PI * 2.0 * repeats;
                            double blob = 0.5 + 0.5 * Math.Sin(p + Math.Sin(phase * 0.45) * 2.2) * Math.Cos(p * 0.5 - phase * 0.3);
                            float f = MathF.Pow((float)Math.Clamp(blob, 0.08, 1.0), 1.4f);
                            target[i] = Scale(SampleLedFromFrame(ledColors, i, n), f * intensity);
                        }
                        break;
                    }

                case DiyMotionMode.SawtoothSweep:
                    {
                        double shift = ((phase * 1.4) % 1.0 + 1.0) % 1.0;
                        for (int i = 0; i < n; i++)
                        {
                            double v = (((i / (double)n) * repeats - shift) % 1.0 + 1.0) % 1.0;
                            target[i] = Scale(SampleLedFromFrame(ledColors, i, n), (float)v * intensity);
                        }
                        break;
                    }

                case DiyMotionMode.CurtainOpen:
                    {
                        double half = Math.Max(1.0, n / 2.0);
                        double openRatio = 0.5 - 0.5 * Math.Cos(phase * 1.5);
                        double openWidth = openRatio * half;
                        for (int i = 0; i < n; i++)
                        {
                            double dist = Math.Abs(i - half);
                            float f = dist <= openWidth ? 1.0f : 0.04f;
                            target[i] = Scale(SampleLedFromFrame(ledColors, i, n), f * intensity);
                        }
                        break;
                    }

                case DiyMotionMode.ZigZag:
                    {
                        int segLen = Math.Max(3, n / Math.Max(2, repeats * 2));
                        int tick = ((int)Math.Floor(phase * 8.0) % (segLen * 2) + segLen * 2) % (segLen * 2);
                        int activeOffset = tick < segLen ? tick : (segLen * 2 - 1 - tick);
                        for (int i = 0; i < n; i++)
                        {
                            float f = (i % segLen) == activeOffset ? 1.0f : 0.10f;
                            target[i] = Scale(SampleLedFromFrame(ledColors, i, n), f * intensity);
                        }
                        break;
                    }

                case DiyMotionMode.CometShower:
                    {
                        float[] energy = state.RainEnergy!;
                        for (int i = 0; i < n; i++) energy[i] *= 0.84f;
                        int comets = Math.Max(2, repeats + 1);
                        for (int c = 0; c < comets; c++)
                        {
                            double speedMul = 1.0 + c * 0.33;
                            int idx = ((int)Math.Floor(phase * Math.Max(6, n * 0.5) * speedMul + c * 7) % n + n) % n;
                            energy[idx] = 1.0f;
                        }
                        for (int i = 0; i < n; i++) target[i] = Scale(SampleLedFromFrame(ledColors, i, n), energy[i] * intensity);
                        break;
                    }

                case DiyMotionMode.ShimmerGrid:
                    {
                        int block = Math.Max(1, (int)Math.Round(1 + (1f - density) * 4));
                        float a = 0.25f + 0.75f * (0.5f + 0.5f * MathF.Sin((float)(phase * 3.0)));
                        float b = 1.25f - a;
                        for (int i = 0; i < n; i++)
                        {
                            bool even = ((i / block) % 2) == 0;
                            target[i] = Scale(SampleLedFromFrame(ledColors, i, n), Math.Clamp(even ? a : b, 0.05f, 1f) * intensity);
                        }
                        break;
                    }

                case DiyMotionMode.WarpSpeed:
                    {
                        double half = Math.Max(1.0, n / 2.0);
                        for (int i = 0; i < n; i++)
                        {
                            double norm = Math.Abs(i - half) / half;
                            double streak = (((norm * norm * (1.5 + density * 3.0) - phase * 2.8) % 1.0) + 1.0) % 1.0;
                            float f = streak < 0.35 ? (float)(1.0 - streak / 0.35) : 0.05f;
                            target[i] = Scale(SampleLedFromFrame(ledColors, i, n), f * intensity);
                        }
                        break;
                    }

                case DiyMotionMode.ThermalGlow:
                    {
                        for (int i = 0; i < n; i++)
                        {
                            float ember = 0.35f + 0.65f * (0.5f + 0.5f * MathF.Sin((float)(phase * 1.1 + i * 0.55)));
                            RgbColor warm = ShiftHue(SampleLedFromFrame(ledColors, i, n), -12f * ember);
                            target[i] = Scale(warm, ember * intensity);
                        }
                        break;
                    }
            }
        }

        private static void BuildDynamicGradientFrame(
            IReadOnlyList<DiyGradientStop> stops,
            DiyGradientMotionMode motion,
            DiyGradientDirection direction,
            double phase,
            int scalePercent,
            uint[] destination)
        {
            int n = destination.Length;
            double scale = Math.Clamp(scalePercent, 25, 300) / 100.0;

            for (int i = 0; i < n; i++)
            {
                double coord = GetGradientCoordForLed(i, n, direction) * scale;
                double t;
                float brightness = 1.0f;
                bool useCyclic = true;

                switch (motion)
                {
                    case DiyGradientMotionMode.Flow:
                        t = coord - phase;
                        break;

                    case DiyGradientMotionMode.PingPong:
                        {
                            double swing = 0.5 - 0.5 * Math.Cos(phase * Math.PI * 1.4);
                            t = Math.Clamp((coord % 1.0 + 1.0) % 1.0 * 0.65 + swing * 0.35, 0.0, 1.0);
                            useCyclic = false;
                            break;
                        }

                    case DiyGradientMotionMode.SymmetricalMirror:
                        {
                            double u = ((coord - phase) % 1.0 + 1.0) % 1.0;
                            t = 1.0 - Math.Abs(2.0 * u - 1.0);
                            useCyclic = false;
                            break;
                        }

                    case DiyGradientMotionMode.PulseExpand:
                        {
                            double pulse = 0.55 + 0.45 * Math.Sin(phase * 2.2);
                            double centered = (coord - 0.5 * scale) / Math.Max(0.25, pulse) + 0.5;
                            t = centered - phase * 0.25;
                            break;
                        }

                    case DiyGradientMotionMode.WaveDistort:
                        {
                            double wave = 0.18 * Math.Sin(coord * Math.PI * 2.0 + phase * 3.0);
                            t = coord - phase * 0.55 + wave;
                            break;
                        }

                    case DiyGradientMotionMode.ColorCycle:
                        t = coord * 0.35 + phase * 0.85;
                        break;

                    case DiyGradientMotionMode.BreathFade:
                        {
                            brightness = 0.32f + 0.68f * (0.5f + 0.5f * MathF.Sin((float)(phase * 2.4)));
                            t = coord - phase * 0.3;
                            break;
                        }

                    case DiyGradientMotionMode.None:
                    default:
                        t = Math.Clamp(coord, 0.0, 1.0);
                        useCyclic = false;
                        break;
                }

                (byte r, byte g, byte b) = useCyclic
                    ? CustomDiyEffectConfig.SampleGradientCyclic(stops, t)
                    : CustomDiyEffectConfig.SampleGradient(stops, t);

                if (brightness < 0.999f)
                {
                    r = (byte)Math.Clamp(r * brightness, 0f, 255f);
                    g = (byte)Math.Clamp(g * brightness, 0f, 255f);
                    b = (byte)Math.Clamp(b * brightness, 0f, 255f);
                }

                destination[i] = CustomDiyEffectConfig.PackRgb(r, g, b);
            }
        }

        private static double GetGradientCoordForLed(int index, int ledCount, DiyGradientDirection direction)
        {
            if (ledCount <= 1) return 0.0;

            double t = index / (double)ledCount;
            if (direction == DiyGradientDirection.Clockwise) return t;
            if (direction == DiyGradientDirection.CounterClockwise) return 1.0 - t;
            if (direction == DiyGradientDirection.CenterOut) return Math.Abs(t * 2.0 - 1.0);
            if (direction == DiyGradientDirection.EdgesIn) return 1.0 - Math.Abs(t * 2.0 - 1.0);

            // Rzutowanie obwodu 16:9 (góra -> prawa -> dół -> lewa) na współrzędne 2D [0..1] x [0..1]
            const double w = 16.0;
            const double h = 9.0;
            const double perimeter = 2.0 * (w + h);
            double dist = t * perimeter;
            double x, y;
            if (dist < w)
            {
                x = dist / w;
                y = 0.0;
            }
            else if (dist < w + h)
            {
                x = 1.0;
                y = (dist - w) / h;
            }
            else if (dist < 2.0 * w + h)
            {
                x = 1.0 - (dist - (w + h)) / w;
                y = 1.0;
            }
            else
            {
                x = 0.0;
                y = 1.0 - (dist - (2.0 * w + h)) / h;
            }

            return direction switch
            {
                DiyGradientDirection.LeftToRight => x,
                DiyGradientDirection.RightToLeft => 1.0 - x,
                DiyGradientDirection.TopToBottom => y,
                DiyGradientDirection.BottomToTop => 1.0 - y,
                DiyGradientDirection.Diagonal => (x + y) * 0.5,
                DiyGradientDirection.RadialCorners => Math.Clamp(Math.Sqrt((x - 0.5) * (x - 0.5) + (y - 0.5) * (y - 0.5)) / 0.70710678, 0.0, 1.0),
                _ => t
            };
        }

        private static RgbColor ShiftHue(RgbColor c, float shiftDeg)
        {
            float r = c.R / 255f, g = c.G / 255f, b = c.B / 255f;
            float max = MathF.Max(r, MathF.Max(g, b));
            float min = MathF.Min(r, MathF.Min(g, b));
            float delta = max - min;
            if (delta < 0.004f) return c;

            float h;
            if (max == r) h = 60f * (((g - b) / delta) % 6f);
            else if (max == g) h = 60f * (((b - r) / delta) + 2f);
            else h = 60f * (((r - g) / delta) + 4f);
            h = ((h + shiftDeg) % 360f + 360f) % 360f;

            float s = delta / max;
            float ch = max * s;
            float x = ch * (1f - MathF.Abs((h / 60f) % 2f - 1f));
            float m = max - ch;

            float r1, g1, b1;
            if (h < 60f) { r1 = ch; g1 = x; b1 = 0f; }
            else if (h < 120f) { r1 = x; g1 = ch; b1 = 0f; }
            else if (h < 180f) { r1 = 0f; g1 = ch; b1 = x; }
            else if (h < 240f) { r1 = 0f; g1 = x; b1 = ch; }
            else if (h < 300f) { r1 = x; g1 = 0f; b1 = ch; }
            else { r1 = ch; g1 = 0f; b1 = x; }

            return new RgbColor(
                (byte)Math.Clamp((r1 + m) * 255f, 0f, 255f),
                (byte)Math.Clamp((g1 + m) * 255f, 0f, 255f),
                (byte)Math.Clamp((b1 + m) * 255f, 0f, 255f));
        }

        private static RgbColor SampleInterpolated(IReadOnlyList<uint> frame, double exactIndex, int targetLedCount)
        {
            int idx0 = ((int)Math.Floor(exactIndex)) % targetLedCount;
            if (idx0 < 0) idx0 += targetLedCount;
            int idx1 = (idx0 + 1) % targetLedCount;
            float frac = (float)(exactIndex - Math.Floor(exactIndex));

            RgbColor c0 = SampleLedFromFrame(frame, idx0, targetLedCount);
            RgbColor c1 = SampleLedFromFrame(frame, idx1, targetLedCount);

            return new RgbColor(
                (byte)(c0.R + (c1.R - c0.R) * frac),
                (byte)(c0.G + (c1.G - c0.G) * frac),
                (byte)(c0.B + (c1.B - c0.B) * frac));
        }

        private static RgbColor SampleLedFromFrame(IReadOnlyList<uint> frame, int targetIndex, int targetLedCount)
        {
            if (frame is null || frame.Count == 0) return default;

            int mappedIdx = frame.Count == targetLedCount
                ? targetIndex
                : Math.Clamp((int)Math.Round(targetIndex * (frame.Count - 1) / (double)Math.Max(1, targetLedCount - 1)), 0, frame.Count - 1);

            (byte r, byte g, byte b) = CustomDiyEffectConfig.UnpackRgb(frame[mappedIdx]);
            return new RgbColor(r, g, b);
        }

        private static RgbColor Scale(RgbColor c, float factor)
            => new RgbColor(
                (byte)Math.Clamp(c.R * factor, 0f, 255f),
                (byte)Math.Clamp(c.G * factor, 0f, 255f),
                (byte)Math.Clamp(c.B * factor, 0f, 255f));
    }
}
