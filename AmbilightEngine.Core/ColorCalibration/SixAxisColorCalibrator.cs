using System;
using System.Runtime.CompilerServices;

namespace AmbilightEngine.Core.ColorCalibration
{
    /// <summary>
    /// 6-osiowy kalibrator barw (Czerwony, Żółty, Zielony, Cyjan, Niebieski, Magenta) w przestrzeni HSV.
    /// Korekta jest proporcjonalna do nasycenia (S), dzięki czemu matematycznie NIGDY nie zmienia
    /// odcienia czystej bieli, czerni ani żadnego poziomu neutralnej szarości (gdzie S == 0).
    /// </summary>
    public sealed class SixAxisColorCalibrator
    {
        // Centra 6 osi na kole barw (co 60 stopni): R=0, Y=60, G=120, C=180, B=240, M=300.
        private readonly float[] hueShiftsDeg = new float[6];
        private readonly float[] satMultipliers = { 1f, 1f, 1f, 1f, 1f, 1f };
        private bool isActive;

        public bool IsActive => isActive;

        public void Configure(
            float redHueDeg, float redSatScale,
            float yellowHueDeg, float yellowSatScale,
            float greenHueDeg, float greenSatScale,
            float cyanHueDeg, float cyanSatScale,
            float blueHueDeg, float blueSatScale,
            float magentaHueDeg, float magentaSatScale)
        {
            hueShiftsDeg[0] = Math.Clamp(redHueDeg, -45f, 45f);
            hueShiftsDeg[1] = Math.Clamp(yellowHueDeg, -45f, 45f);
            hueShiftsDeg[2] = Math.Clamp(greenHueDeg, -45f, 45f);
            hueShiftsDeg[3] = Math.Clamp(cyanHueDeg, -45f, 45f);
            hueShiftsDeg[4] = Math.Clamp(blueHueDeg, -45f, 45f);
            hueShiftsDeg[5] = Math.Clamp(magentaHueDeg, -45f, 45f);

            satMultipliers[0] = Math.Clamp(redSatScale, 0.2f, 2.0f);
            satMultipliers[1] = Math.Clamp(yellowSatScale, 0.2f, 2.0f);
            satMultipliers[2] = Math.Clamp(greenSatScale, 0.2f, 2.0f);
            satMultipliers[3] = Math.Clamp(cyanSatScale, 0.2f, 2.0f);
            satMultipliers[4] = Math.Clamp(blueSatScale, 0.2f, 2.0f);
            satMultipliers[5] = Math.Clamp(magentaSatScale, 0.2f, 2.0f);

            const float eps = 0.001f;
            bool any = false;
            for (int i = 0; i < 6; i++)
            {
                if (MathF.Abs(hueShiftsDeg[i]) > eps || MathF.Abs(satMultipliers[i] - 1f) > eps)
                {
                    any = true;
                    break;
                }
            }

            isActive = any;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Apply(ref float r255, ref float g255, ref float b255)
        {
            if (!isActive)
            {
                return;
            }

            float max = MathF.Max(r255, MathF.Max(g255, b255));
            float min = MathF.Min(r255, MathF.Min(g255, b255));
            float delta = max - min;

            // Neutralne odcienie (biel, czerń, szarości) mają delta == 0 -> S == 0 -> 100% bez zmian!
            if (max <= 0.5f || delta <= 0.5f)
            {
                return;
            }

            float s = delta / max;
            if (s <= 0.004f)
            {
                return;
            }

            float h;
            if (max == r255)
            {
                h = 60f * (((g255 - b255) / delta) % 6f);
            }
            else if (max == g255)
            {
                h = 60f * (((b255 - r255) / delta) + 2f);
            }
            else
            {
                h = 60f * (((r255 - g255) / delta) + 4f);
            }

            if (h < 0f)
            {
                h += 360f;
            }

            // Interpolacja liniowa na kole barw między dwiema sąsiednimi osiami (co 60 stopni).
            float sector = h / 60f;
            int idx0 = ((int)MathF.Floor(sector)) % 6;
            if (idx0 < 0) idx0 += 6;
            int idx1 = (idx0 + 1) % 6;
            float frac = sector - MathF.Floor(sector);
            // Wygładzenie Hermite'a (smoothstep) zapobiega ostrym załamaniom przejść w tęczy/gradiencie.
            float t = frac * frac * (3f - 2f * frac);

            float hueShift = hueShiftsDeg[idx0] * (1f - t) + hueShiftsDeg[idx1] * t;
            float satScale = satMultipliers[idx0] * (1f - t) + satMultipliers[idx1] * t;

            // Ważenie przez nasycenie 's': kolory blade/bliskie szarości dostają proporcjonalnie
            // łagodniejszą korektę, a czyste barwy (s=1) pełną korektę.
            float newH = (h + hueShift * s) % 360f;
            if (newH < 0f)
            {
                newH += 360f;
            }

            float effectiveSatFactor = 1f + (satScale - 1f) * s;
            float newS = Math.Clamp(s * effectiveSatFactor, 0f, 1f);

            HsvToRgb255(newH, newS, max, out r255, out g255, out b255);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void HsvToRgb255(float h, float s, float v255, out float r, out float g, out float b)
        {
            float c = v255 * s;
            float hPrime = h / 60f;
            float x = c * (1f - MathF.Abs((hPrime % 2f) - 1f));
            float m = v255 - c;

            float r1, g1, b1;
            if (hPrime < 1f) { r1 = c; g1 = x; b1 = 0f; }
            else if (hPrime < 2f) { r1 = x; g1 = c; b1 = 0f; }
            else if (hPrime < 3f) { r1 = 0f; g1 = c; b1 = x; }
            else if (hPrime < 4f) { r1 = 0f; g1 = x; b1 = c; }
            else if (hPrime < 5f) { r1 = x; g1 = 0f; b1 = c; }
            else { r1 = c; g1 = 0f; b1 = x; }

            r = Math.Clamp(r1 + m, 0f, 255f);
            g = Math.Clamp(g1 + m, 0f, 255f);
            b = Math.Clamp(b1 + m, 0f, 255f);
        }
    }
}
