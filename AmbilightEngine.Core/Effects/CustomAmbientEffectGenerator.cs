using System;
using AmbilightEngine.Core.Processing;
using AmbilightEngine.Core.SystemState;

namespace AmbilightEngine.Core.Effects
{
    /// <summary>
    /// Generator płynnych efektów ambientowych 60 FPS w C# (Kominek, Zorza, Fala, Puls, Tęcza, Temperatura CPU).
    /// </summary>
    public sealed class CustomAmbientEffectGenerator
    {
        private readonly int ledCount;
        private readonly RgbColor[] buffer;
        private readonly float[] fireHeat;
        private readonly Random rng = new(1337);
        private readonly SystemThermalMonitor thermalMonitor = new();
        private double phase;

        public CustomAmbientEffectGenerator(int ledCount)
        {
            if (ledCount <= 0) throw new ArgumentOutOfRangeException(nameof(ledCount));
            this.ledCount = ledCount;
            buffer = new RgbColor[ledCount];
            fireHeat = new float[ledCount];
        }

        public RgbColor[] GenerateFrame(
            CustomAmbientEffect effect,
            double deltaSeconds,
            int speedPercent,
            int intensityPercent,
            RgbColor primaryColor,
            RgbColor secondaryColor,
            int spreadPercent = 50,
            bool reverseDirection = false)
        {
            float speed = Math.Clamp(speedPercent, 1, 100) / 50f;
            float intensity = Math.Clamp(intensityPercent, 10, 100) / 100f;
            float cycles = 0.5f + (Math.Clamp(spreadPercent, 10, 100) / 100f) * 2.5f;
            double dir = reverseDirection ? -1.0 : 1.0;

            phase += Math.Clamp(deltaSeconds, 0.001, 0.25) * speed * dir;

            switch (effect)
            {
                case CustomAmbientEffect.Fireplace:
                    RenderFireplace(intensity, primaryColor);
                    break;
                case CustomAmbientEffect.Aurora:
                    RenderAurora(intensity, cycles, primaryColor, secondaryColor);
                    break;
                case CustomAmbientEffect.Wave:
                    RenderWave(intensity, cycles, primaryColor, secondaryColor);
                    break;
                case CustomAmbientEffect.CpuThermal:
                    RenderCpuThermal(intensity);
                    break;
                case CustomAmbientEffect.Pulse:
                    RenderPulse(intensity, primaryColor, secondaryColor);
                    break;
                case CustomAmbientEffect.RainbowFlow:
                    RenderRainbowFlow(intensity, cycles);
                    break;
            }

            return buffer;
        }

        private void RenderFireplace(float intensity, RgbColor emberAccent)
        {
            for (int i = 0; i < ledCount; i++)
            {
                float cooling = 0.04f + (float)rng.NextDouble() * 0.07f;
                fireHeat[i] = Math.Max(0.18f, fireHeat[i] - cooling);

                if (rng.NextDouble() < 0.14)
                {
                    fireHeat[i] = Math.Min(1.0f, fireHeat[i] + 0.35f + (float)rng.NextDouble() * 0.45f);
                }
            }

            for (int i = 0; i < ledCount; i++)
            {
                float prev = fireHeat[(i - 1 + ledCount) % ledCount];
                float next = fireHeat[(i + 1) % ledCount];
                float h = (fireHeat[i] * 0.5f + prev * 0.25f + next * 0.25f) * intensity;

                float wave = 0.85f + 0.15f * MathF.Sin((float)(phase * 2.2 + i * 0.35));
                float t = Math.Clamp(h * wave, 0f, 1f);

                byte r = (byte)Math.Clamp(t * Math.Max((int)emberAccent.R, 210), 0, 255);
                byte g = (byte)Math.Clamp(MathF.Pow(t, 1.75f) * Math.Max((int)emberAccent.G, 95), 0, 255);
                byte b = (byte)Math.Clamp(MathF.Pow(t, 3.0f) * emberAccent.B, 0, 255);
                buffer[i] = new RgbColor(r, g, b);
            }
        }

        private void RenderAurora(float intensity, float cycles, RgbColor primary, RgbColor secondary)
        {
            for (int i = 0; i < ledCount; i++)
            {
                float pos = (float)i / ledCount;
                float w1 = 0.5f + 0.5f * MathF.Sin((float)(phase * 0.9 + pos * MathF.PI * 2.0 * cycles));
                float w2 = 0.5f + 0.5f * MathF.Sin((float)(-phase * 0.65 + pos * MathF.PI * 3.0 * cycles + 1.3));

                // Mieszanie klasycznej zorzy (szmaragd/fiolet) z akcentami użytkownika
                float r = ((w2 * 0.45f) * 140f + primary.R * 0.25f * w1) * intensity;
                float g = (w1 * 0.72f * 235f + secondary.G * 0.25f * w2) * intensity;
                float b = (w2 * 0.70f * 235f + secondary.B * 0.25f * w1) * intensity;

                buffer[i] = new RgbColor(
                    (byte)Math.Clamp(r, 0f, 255f),
                    (byte)Math.Clamp(g, 0f, 255f),
                    (byte)Math.Clamp(b, 0f, 255f));
            }
        }

        private void RenderWave(float intensity, float cycles, RgbColor primary, RgbColor secondary)
        {
            for (int i = 0; i < ledCount; i++)
            {
                float pos = (float)i / ledCount;
                float mix = 0.5f + 0.5f * MathF.Sin((float)(phase * 1.6 - pos * MathF.PI * 2.0 * cycles));
                float pulse = (0.45f + 0.55f * (0.5f + 0.5f * MathF.Cos((float)(phase * 0.8 + pos * MathF.PI * 2.0)))) * intensity;

                byte r = (byte)Math.Clamp((primary.R * (1f - mix) + secondary.R * mix) * pulse, 0f, 255f);
                byte g = (byte)Math.Clamp((primary.G * (1f - mix) + secondary.G * mix) * pulse, 0f, 255f);
                byte b = (byte)Math.Clamp((primary.B * (1f - mix) + secondary.B * mix) * pulse, 0f, 255f);
                buffer[i] = new RgbColor(r, g, b);
            }
        }

        private void RenderPulse(float intensity, RgbColor primary, RgbColor secondary)
        {
            float breath = 0.5f + 0.5f * MathF.Sin((float)(phase * 1.8));
            float mix = 0.5f + 0.5f * MathF.Cos((float)(phase * 0.7));
            float brightness = (0.12f + 0.88f * breath) * intensity;

            byte r = (byte)Math.Clamp((primary.R * (1f - mix) + secondary.R * mix) * brightness, 0f, 255f);
            byte g = (byte)Math.Clamp((primary.G * (1f - mix) + secondary.G * mix) * brightness, 0f, 255f);
            byte b = (byte)Math.Clamp((primary.B * (1f - mix) + secondary.B * mix) * brightness, 0f, 255f);
            var c = new RgbColor(r, g, b);

            for (int i = 0; i < ledCount; i++)
            {
                buffer[i] = c;
            }
        }

        private void RenderRainbowFlow(float intensity, float cycles)
        {
            for (int i = 0; i < ledCount; i++)
            {
                float pos = (float)i / ledCount;
                float hue = (float)((pos * 360.0 * cycles + phase * 90.0) % 360.0);
                if (hue < 0f) hue += 360f;

                buffer[i] = HsvToRgb(hue, 1f, intensity);
            }
        }

        private void RenderCpuThermal(float intensity)
        {
            thermalMonitor.SampleIfDue();
            float heat = thermalMonitor.NormalizedHeat;

            float baseR, baseG, baseB;
            if (heat < 0.5f)
            {
                float t = heat * 2f;
                baseR = 30f + (250f - 30f) * t;
                baseG = 170f + (190f - 170f) * t;
                baseB = 255f * (1f - t);
            }
            else
            {
                float t = (heat - 0.5f) * 2f;
                baseR = 250f + (255f - 250f) * t;
                baseG = 190f * (1f - t) + 25f * t;
                baseB = 10f;
            }

            for (int i = 0; i < ledCount; i++)
            {
                float shimmer = 0.88f + 0.12f * MathF.Sin((float)(phase * (1.0f + heat * 2.5f) + i * 0.25f));
                float scale = intensity * shimmer;
                buffer[i] = new RgbColor(
                    (byte)Math.Clamp(baseR * scale, 0f, 255f),
                    (byte)Math.Clamp(baseG * scale, 0f, 255f),
                    (byte)Math.Clamp(baseB * scale, 0f, 255f));
            }
        }

        private static RgbColor HsvToRgb(float h, float s, float v)
        {
            float c = v * s;
            float x = c * (1f - MathF.Abs((h / 60f) % 2f - 1f));
            float m = v - c;

            float r, g, b;
            if (h < 60f) { r = c; g = x; b = 0f; }
            else if (h < 120f) { r = x; g = c; b = 0f; }
            else if (h < 180f) { r = 0f; g = c; b = x; }
            else if (h < 240f) { r = 0f; g = x; b = c; }
            else if (h < 300f) { r = x; g = 0f; b = c; }
            else { r = c; g = 0f; b = x; }

            return new RgbColor(
                (byte)Math.Clamp(MathF.Round((r + m) * 255f), 0f, 255f),
                (byte)Math.Clamp(MathF.Round((g + m) * 255f), 0f, 255f),
                (byte)Math.Clamp(MathF.Round((b + m) * 255f), 0f, 255f));
        }
    }
}
