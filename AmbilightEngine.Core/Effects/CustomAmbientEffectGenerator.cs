using System;
using AmbilightEngine.Core.Processing;
using AmbilightEngine.Core.SystemState;

namespace AmbilightEngine.Core.Effects
{
    /// <summary>
    /// Generator płynnych efektów ambientowych 60 FPS w C# (Kominek, Zorza, Fala, Temperatura CPU/GPU).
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
            RgbColor secondaryColor)
        {
            float speed = Math.Clamp(speedPercent, 1, 100) / 50f; // 1.0 = domyślnie
            float intensity = Math.Clamp(intensityPercent, 10, 100) / 100f;
            phase += Math.Clamp(deltaSeconds, 0.001, 0.25) * speed;

            switch (effect)
            {
                case CustomAmbientEffect.Fireplace:
                    RenderFireplace(intensity, primaryColor);
                    break;
                case CustomAmbientEffect.Aurora:
                    RenderAurora(intensity);
                    break;
                case CustomAmbientEffect.Wave:
                    RenderWave(intensity, primaryColor, secondaryColor);
                    break;
                case CustomAmbientEffect.CpuThermal:
                    RenderCpuThermal(intensity);
                    break;
            }

            return buffer;
        }

        private void RenderFireplace(float intensity, RgbColor emberAccent)
        {
            // Organiczne migotanie żaru: lekkie chłodzenie + losowe iskry + wygładzanie przestrzenne.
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

                // Od głębokiego żaru (ciemnoczerwony) przez pomarańcz po złoto
                float wave = 0.85f + 0.15f * MathF.Sin((float)(phase * 2.2 + i * 0.35));
                float t = Math.Clamp(h * wave, 0f, 1f);

                byte r = (byte)Math.Clamp(t * Math.Max((int)emberAccent.R, 230), 0, 255);
                byte g = (byte)Math.Clamp(MathF.Pow(t, 1.85f) * Math.Max((int)emberAccent.G, 115), 0, 255);
                byte b = (byte)Math.Clamp(MathF.Pow(t, 3.2f) * Math.Min((int)emberAccent.B + 16, 45), 0, 255);
                buffer[i] = new RgbColor(r, g, b);
            }
        }

        private void RenderAurora(float intensity)
        {
            for (int i = 0; i < ledCount; i++)
            {
                float pos = (float)i / ledCount;
                float w1 = 0.5f + 0.5f * MathF.Sin((float)(phase * 0.9 + pos * MathF.PI * 2.0));
                float w2 = 0.5f + 0.5f * MathF.Sin((float)(-phase * 0.65 + pos * MathF.PI * 4.0 + 1.3));
                float w3 = 0.5f + 0.5f * MathF.Cos((float)(phase * 0.45 + pos * MathF.PI * 3.0));

                // Szmaragd + Turkus + Fiolet zorzy polarnej
                float r = (w3 * 0.55f) * 145f * intensity;
                float g = (w1 * 0.78f + w2 * 0.22f) * 245f * intensity;
                float b = (w2 * 0.65f + w3 * 0.45f) * 235f * intensity;

                buffer[i] = new RgbColor(
                    (byte)Math.Clamp(r, 0f, 255f),
                    (byte)Math.Clamp(g, 0f, 255f),
                    (byte)Math.Clamp(b, 0f, 255f));
            }
        }

        private void RenderWave(float intensity, RgbColor primary, RgbColor secondary)
        {
            for (int i = 0; i < ledCount; i++)
            {
                float pos = (float)i / ledCount;
                float mix = 0.5f + 0.5f * MathF.Sin((float)(phase * 1.6 - pos * MathF.PI * 2.0));
                float pulse = (0.45f + 0.55f * (0.5f + 0.5f * MathF.Cos((float)(phase * 0.8 + pos * MathF.PI * 2.0)))) * intensity;

                byte r = (byte)Math.Clamp((primary.R * (1f - mix) + secondary.R * mix) * pulse, 0f, 255f);
                byte g = (byte)Math.Clamp((primary.G * (1f - mix) + secondary.G * mix) * pulse, 0f, 255f);
                byte b = (byte)Math.Clamp((primary.B * (1f - mix) + secondary.B * mix) * pulse, 0f, 255f);
                buffer[i] = new RgbColor(r, g, b);
            }
        }

        private void RenderCpuThermal(float intensity)
        {
            thermalMonitor.SampleIfDue();
            float heat = thermalMonitor.NormalizedHeat;

            // 0.0 = chłodny błękit (30, 170, 255) -> 0.5 = zieleń/bursztyn -> 1.0 = czerwień (255, 30, 15)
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
    }
}
