using System;

namespace AmbilightEngine.Core.SystemState
{
    public readonly record struct NightScheduleFactors(
        bool IsActive,
        float BrightnessScale,
        float RedScale,
        float GreenScale,
        float BlueScale)
    {
        public static NightScheduleFactors Identity => new(false, 1f, 1f, 1f, 1f);
    }

    /// <summary>
    /// Ewaluator harmonogramu nocnego (Day/Night Brightness &amp; Whitepoint).
    /// Obsługuje okna przechodzące przez północ (np. 22:00 - 07:00) oraz okna dzienne.
    /// </summary>
    public static class NightScheduleEvaluator
    {
        public static bool IsNightTime(
            TimeOnly currentTime,
            int startHour,
            int startMinute,
            int endHour,
            int endMinute)
        {
            var start = new TimeOnly(Math.Clamp(startHour, 0, 23), Math.Clamp(startMinute, 0, 59));
            var end = new TimeOnly(Math.Clamp(endHour, 0, 23), Math.Clamp(endMinute, 0, 59));

            if (start == end)
            {
                return true;
            }

            if (start < end)
            {
                return currentTime >= start && currentTime < end;
            }

            // Okno przez północ (np. 22:00 -> 07:00)
            return currentTime >= start || currentTime < end;
        }

        public static NightScheduleFactors Evaluate(AmbilightSettings settings, TimeOnly currentTime)
        {
            if (settings is null || !settings.EnableNightSchedule)
            {
                return NightScheduleFactors.Identity;
            }

            if (!IsNightTime(
                    currentTime,
                    settings.NightScheduleStartHour,
                    settings.NightScheduleStartMinute,
                    settings.NightScheduleEndHour,
                    settings.NightScheduleEndMinute))
            {
                return NightScheduleFactors.Identity;
            }

            float brightnessScale = Math.Clamp(settings.NightModeBrightnessPercent, 5, 100) / 100f;
            (float r, float g, float b) = KelvinToRgbMultipliers(settings.NightModeWarmthKelvin);

            return new NightScheduleFactors(true, brightnessScale, r, g, b);
        }

        /// <summary>
        /// Wyznacza mnożniki RGB dla punktu bieli w kelwinach (6500 K = neutralne 1,1,1; niższe = cieplejsze).
        /// </summary>
        public static (float R, float G, float B) KelvinToRgbMultipliers(int kelvin)
        {
            int clamped = Math.Clamp(kelvin, 1800, 6500);
            if (clamped >= 6450)
            {
                return (1f, 1f, 1f);
            }

            double temp = clamped / 100.0;
            double r = 255.0;
            double g = 99.4708025861 * Math.Log(temp) - 161.1195681661;
            double b = temp <= 19.0
                ? 0.0
                : 138.5177312231 * Math.Log(temp - 10.0) - 305.0447927307;

            r = Math.Clamp(r / 255.0, 0.05, 1.0);
            g = Math.Clamp(g / 255.0, 0.05, 1.0);
            b = Math.Clamp(b / 255.0, 0.05, 1.0);

            return ((float)r, (float)g, (float)b);
        }
    }
}
