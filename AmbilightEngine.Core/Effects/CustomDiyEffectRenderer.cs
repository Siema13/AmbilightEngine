using System;
using System.Collections.Generic;
using AmbilightEngine.Core.Processing;

namespace AmbilightEngine.Core.Effects
{
    /// <summary>
    /// Renderer DIY Studio 60 FPS: obsługuje malowane klatki, oś czasu z płynnym morphingiem
    /// oraz tryby ruchu (Przesuw, Migotanie/Iskry, Oddech, Odbicie, Płynna fala).
    /// </summary>
    public sealed class CustomDiyEffectRenderer
    {
        private readonly RgbColor[] buffer;
        private readonly float[] twinkleEnergy;
        private readonly Random rng = new(4242);
        private double motionPhase;
        private double timelineMs;

        public CustomDiyEffectRenderer(int ledCount)
        {
            if (ledCount <= 0) throw new ArgumentOutOfRangeException(nameof(ledCount));
            buffer = new RgbColor[ledCount];
            twinkleEnergy = new float[ledCount];
            for (int i = 0; i < ledCount; i++)
            {
                twinkleEnergy[i] = 1f;
            }
        }

        public RgbColor[] RenderFrame(CustomDiyEffectConfig config, double deltaSeconds)
        {
            int ledCount = buffer.Length;
            if (config is null || config.Frames.Count == 0)
            {
                Array.Clear(buffer, 0, ledCount);
                return buffer;
            }

            float dt = (float)Math.Clamp(deltaSeconds, 0.001, 0.25);
            float speedScale = Math.Clamp(config.Speed, 1, 100) / 50f;
            float intensity = Math.Clamp(config.Intensity, 5, 100) / 100f;
            double dir = config.ReverseDirection ? -1.0 : 1.0;

            motionPhase += dt * speedScale * dir;
            timelineMs += dt * 1000.0 * speedScale;

            if (config.MotionMode == DiyMotionMode.KeyframeSequence && config.Frames.Count > 1)
            {
                RenderKeyframeSequence(config.Frames, timelineMs, intensity);
                return buffer;
            }

            DiyAnimationFrame activeFrame = config.Frames[0];
            ApplyMotionToFrame(activeFrame.LedColors, config.MotionMode, motionPhase, intensity);
            return buffer;
        }

        private void RenderKeyframeSequence(IReadOnlyList<DiyAnimationFrame> frames, double elapsedMs, float intensity)
        {
            double totalCycleMs = 0;
            for (int i = 0; i < frames.Count; i++)
            {
                totalCycleMs += Math.Max(50, frames[i].DurationMs);
            }

            double posMs = totalCycleMs > 0 ? elapsedMs % totalCycleMs : 0;
            int currentIndex = 0;
            double inFrameMs = posMs;

            for (int i = 0; i < frames.Count; i++)
            {
                double dur = Math.Max(50, frames[i].DurationMs);
                if (inFrameMs < dur)
                {
                    currentIndex = i;
                    break;
                }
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

            // Smoothstep dla eleganckiego przejścia między klatkami
            blend = blend * blend * (3f - 2f * blend);

            for (int i = 0; i < buffer.Length; i++)
            {
                RgbColor a = SampleLedFromFrame(curr.LedColors, i, buffer.Length);
                RgbColor b = SampleLedFromFrame(next.LedColors, i, buffer.Length);

                byte r = (byte)Math.Clamp((a.R + (b.R - a.R) * blend) * intensity, 0f, 255f);
                byte g = (byte)Math.Clamp((a.G + (b.G - a.G) * blend) * intensity, 0f, 255f);
                byte bl = (byte)Math.Clamp((a.B + (b.B - a.B) * blend) * intensity, 0f, 255f);
                buffer[i] = new RgbColor(r, g, bl);
            }
        }

        private void ApplyMotionToFrame(IReadOnlyList<uint> ledColors, DiyMotionMode mode, double phase, float intensity)
        {
            int n = buffer.Length;
            switch (mode)
            {
                case DiyMotionMode.Static:
                case DiyMotionMode.KeyframeSequence:
                    for (int i = 0; i < n; i++)
                    {
                        RgbColor c = SampleLedFromFrame(ledColors, i, n);
                        buffer[i] = Scale(c, intensity);
                    }
                    break;

                case DiyMotionMode.Marquee:
                    {
                        double offset = ((phase * Math.Max(4, n * 0.25)) % n + n) % n;
                        for (int i = 0; i < n; i++)
                        {
                            double srcPos = ((i - offset) % n + n) % n;
                            buffer[i] = Scale(SampleInterpolated(ledColors, srcPos, n), intensity);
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
                            buffer[i] = Scale(SampleInterpolated(ledColors, srcPos, n), intensity);
                        }
                        break;
                    }

                case DiyMotionMode.Breathing:
                    {
                        float breath = 0.12f + 0.88f * (0.5f + 0.5f * MathF.Sin((float)(phase * 1.8)));
                        float factor = breath * intensity;
                        for (int i = 0; i < n; i++)
                        {
                            buffer[i] = Scale(SampleLedFromFrame(ledColors, i, n), factor);
                        }
                        break;
                    }

                case DiyMotionMode.SmoothWave:
                    {
                        for (int i = 0; i < n; i++)
                        {
                            float pos = (float)i / n;
                            float wave = 0.35f + 0.65f * (0.5f + 0.5f * MathF.Sin((float)(phase * 2.2 - pos * MathF.PI * 4.0)));
                            buffer[i] = Scale(SampleLedFromFrame(ledColors, i, n), wave * intensity);
                        }
                        break;
                    }

                case DiyMotionMode.Twinkle:
                    {
                        for (int i = 0; i < n; i++)
                        {
                            twinkleEnergy[i] = Math.Max(0.22f, twinkleEnergy[i] - 0.035f);
                            if (rng.NextDouble() < 0.045)
                            {
                                twinkleEnergy[i] = 1.0f;
                            }
                            buffer[i] = Scale(SampleLedFromFrame(ledColors, i, n), twinkleEnergy[i] * intensity);
                        }
                        break;
                    }
            }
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
            if (frame is null || frame.Count == 0)
            {
                return default;
            }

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
