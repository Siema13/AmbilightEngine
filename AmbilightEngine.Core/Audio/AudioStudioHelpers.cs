using System;
using System.Collections.Generic;
using System.Linq;

namespace AmbilightEngine.Core.Audio
{
    /// <summary>
    /// Gotowy scenariusz Audio Reactive (1-klik) ustawiający tryb, kolory i dynamikę pod konkretny typ dźwięku.
    /// </summary>
    public sealed record AudioScenarioProfile(
        string Id,
        string Title,
        string Subtitle,
        AudioReactiveMode Mode,
        Action<AudioReactiveSettings> ApplyPreset);

    /// <summary>
    /// Logika pomocnicza dla Audio Studio: 3 proste suwaki makro, auto-kalibracja,
    /// gotowe profile scenariuszy oraz palety kolorów 1-klik.
    /// </summary>
    public static class AudioStudioHelpers
    {
        public static IReadOnlyList<AudioScenarioProfile> GetBuiltInScenarios() => new AudioScenarioProfile[]
        {
            new(
                "EdmClub",
                "Klub / EDM",
                "Mocny bas, szybkie błyski i neonowe kolory",
                AudioReactiveMode.BeatPulse,
                s =>
                {
                    ApplyColorPalette(s, "Cyberpunk");
                    s.Sensitivity = 1.25f;
                    s.LevelGain = 1.35f;
                    s.Decay = 0.84f;
                    s.BeatThreshold = 0.20f;
                    s.BassGain = 1.45f;
                    s.MidGain = 0.90f;
                    s.TrebleGain = 1.10f;
                    s.AttackMs = 5;
                    s.ReleaseMs = 90;
                    s.SegmentCount = 1;
                    s.Direction = AudioEffectDirection.MirrorCenter;
                    s.MinBrightnessPercent = 5;
                    s.MaxBrightnessPercent = 100;
                }),
            new(
                "RockMetal",
                "Rock / Metal",
                "Szybki atak perkusji i gitar w 3 pasmach",
                AudioReactiveMode.MultiColorSpectrum,
                s =>
                {
                    ApplyColorPalette(s, "Fire");
                    s.Sensitivity = 1.15f;
                    s.LevelGain = 1.20f;
                    s.Decay = 0.80f;
                    s.BeatThreshold = 0.22f;
                    s.BassGain = 1.20f;
                    s.MidGain = 1.25f;
                    s.TrebleGain = 1.30f;
                    s.MultiColorBoost = 1.4f;
                    s.AttackMs = 0;
                    s.ReleaseMs = 60;
                    s.SegmentCount = 2;
                    s.Direction = AudioEffectDirection.MirrorEdges;
                    s.MinBrightnessPercent = 8;
                    s.MaxBrightnessPercent = 100;
                }),
            new(
                "LoFiChill",
                "Lo-Fi / Chill",
                "Miękkie, spokojne oddychanie bez ostrych skoków",
                AudioReactiveMode.Fade,
                s =>
                {
                    ApplyColorPalette(s, "Sunset");
                    s.Sensitivity = 0.95f;
                    s.LevelGain = 1.10f;
                    s.Decay = 0.95f;
                    s.FadeSmoothing = 0.92f;
                    s.BeatThreshold = 0.28f;
                    s.BassGain = 1.05f;
                    s.MidGain = 1.05f;
                    s.TrebleGain = 0.85f;
                    s.AttackMs = 45;
                    s.ReleaseMs = 520;
                    s.SegmentCount = 1;
                    s.Direction = AudioEffectDirection.Normal;
                    s.MinBrightnessPercent = 18;
                    s.MaxBrightnessPercent = 85;
                }),
            new(
                "GamingAction",
                "Gry / Akcja",
                "Podkreślone wybuchy i strzały, ciemne tło",
                AudioReactiveMode.Energy,
                s =>
                {
                    ApplyColorPalette(s, "Aurora");
                    s.Sensitivity = 1.30f;
                    s.LevelGain = 1.40f;
                    s.Decay = 0.82f;
                    s.BeatThreshold = 0.18f;
                    s.BassGain = 1.60f;
                    s.MidGain = 1.00f;
                    s.TrebleGain = 1.15f;
                    s.EnergyMinBrightness = 0.04f;
                    s.AttackMs = 5;
                    s.ReleaseMs = 140;
                    s.SegmentCount = 1;
                    s.Direction = AudioEffectDirection.MirrorCenter;
                    s.MinBrightnessPercent = 4;
                    s.MaxBrightnessPercent = 100;
                }),
            new(
                "VocalPodcast",
                "Wokal / Stream",
                "Podbite pasmo mowy, płynne i niemęczące światło",
                AudioReactiveMode.Energy,
                s =>
                {
                    ApplyColorPalette(s, "Ocean");
                    s.Sensitivity = 1.10f;
                    s.LevelGain = 1.15f;
                    s.Decay = 0.92f;
                    s.BeatThreshold = 0.30f;
                    s.BassGain = 0.80f;
                    s.MidGain = 1.45f;
                    s.TrebleGain = 1.05f;
                    s.EnergyMinBrightness = 0.15f;
                    s.AttackMs = 30;
                    s.ReleaseMs = 300;
                    s.SegmentCount = 1;
                    s.Direction = AudioEffectDirection.Normal;
                    s.MinBrightnessPercent = 15;
                    s.MaxBrightnessPercent = 80;
                })
        };

        public static void ApplyColorPalette(AudioReactiveSettings s, string paletteTag)
        {
            if (s is null) return;

            switch (paletteTag)
            {
                case "Cyberpunk":
                    SetColors(s, (255, 0, 160), (0, 225, 255), (255, 0, 120), (130, 50, 255), (0, 235, 255));
                    break;
                case "Fire":
                    SetColors(s, (255, 70, 0), (140, 10, 0), (255, 25, 0), (255, 115, 0), (255, 210, 40));
                    break;
                case "Aurora":
                    SetColors(s, (20, 240, 145), (120, 50, 255), (15, 235, 120), (20, 200, 230), (150, 70, 255));
                    break;
                case "Ocean":
                    SetColors(s, (20, 180, 255), (10, 35, 120), (10, 60, 220), (20, 175, 255), (70, 245, 220));
                    break;
                case "Sunset":
                    SetColors(s, (255, 130, 40), (160, 35, 120), (255, 65, 30), (255, 155, 45), (210, 60, 155));
                    break;
                case "ClassicVu":
                    SetColors(s, (0, 235, 60), (255, 25, 25), (0, 235, 60), (255, 215, 0), (255, 25, 25));
                    break;
                case "NeonMatrix":
                default:
                    SetColors(s, (40, 255, 100), (0, 70, 35), (0, 255, 70), (120, 255, 40), (0, 230, 180));
                    break;
            }
        }

        private static void SetColors(
            AudioReactiveSettings s,
            (byte R, byte G, byte B) primary,
            (byte R, byte G, byte B) secondary,
            (byte R, byte G, byte B) bass,
            (byte R, byte G, byte B) mid,
            (byte R, byte G, byte B) treble)
        {
            s.PrimaryColorR = primary.R;
            s.PrimaryColorG = primary.G;
            s.PrimaryColorB = primary.B;

            s.SecondaryColorR = secondary.R;
            s.SecondaryColorG = secondary.G;
            s.SecondaryColorB = secondary.B;

            s.BassColorR = bass.R;
            s.BassColorG = bass.G;
            s.BassColorB = bass.B;

            s.MidColorR = mid.R;
            s.MidColorG = mid.G;
            s.MidColorB = mid.B;

            s.TrebleColorR = treble.R;
            s.TrebleColorG = treble.G;
            s.TrebleColorB = treble.B;

            s.VuStartColorR = bass.R;
            s.VuStartColorG = bass.G;
            s.VuStartColorB = bass.B;

            s.VuMidColorR = mid.R;
            s.VuMidColorG = mid.G;
            s.VuMidColorB = mid.B;

            s.VuPeakColorR = treble.R;
            s.VuPeakColorG = treble.G;
            s.VuPeakColorB = treble.B;
        }

        /// <summary>
        /// Przelicza 3 intuicyjne suwaki makro (0..100%) na techniczne parametry AudioReactiveSettings.
        /// </summary>
        public static void ApplyMacroSliders(
            AudioReactiveSettings s,
            double reactionPercent,
            double smoothnessToPunchPercent,
            double bassFocusPercent)
        {
            if (s is null) return;

            double react = Math.Clamp(reactionPercent, 0.0, 100.0) / 100.0;
            double punch = Math.Clamp(smoothnessToPunchPercent, 0.0, 100.0) / 100.0;
            double bass = Math.Clamp(bassFocusPercent, 0.0, 100.0) / 100.0;

            // 1. Reakcja na dźwięk: 0% -> delikatna (0.5x), 50% -> domyślna (~1.25x), 100% -> bardzo czuła (2.4x)
            s.Sensitivity = (float)Math.Round(0.45 + react * 1.95, 2);
            s.LevelGain = (float)Math.Round(0.60 + react * 1.60, 2);

            // 2. Charakter ruchu: 0% = bardzo płynny/miękki, 100% = ostry/stroboskopowy
            double soft = 1.0 - punch;
            s.AttackMs = (int)Math.Round(soft * 65.0);
            s.ReleaseMs = (int)Math.Round(30.0 + soft * 650.0);
            s.Decay = (float)Math.Round(0.96 - punch * 0.22, 2);
            s.FadeSmoothing = (float)Math.Round(0.95 - punch * 0.45, 2);

            // 3. Skupienie na basie: 0% = zbalansowane całe pasmo, 100% = dominujący bas i niższy próg beatu
            s.BassGain = (float)Math.Round(0.90 + bass * 1.15, 2);
            s.MidGain = (float)Math.Round(1.20 - bass * 0.50, 2);
            s.TrebleGain = (float)Math.Round(1.15 - bass * 0.45, 2);
            s.BeatThreshold = (float)Math.Round(0.32 - bass * 0.18, 2);
        }

        /// <summary>
        /// Oszacowuje pozycje 3 suwaków makro (0..100%) na podstawie bieżących ustawień zaawansowanych.
        /// </summary>
        public static (double Reaction, double Punch, double BassFocus) ExtractMacroSliders(AudioReactiveSettings s)
        {
            if (s is null) return (50, 50, 50);

            double reaction = Math.Clamp((s.Sensitivity - 0.45) / 1.95 * 100.0, 0.0, 100.0);
            double punchFromDecay = (0.96 - s.Decay) / 0.22;
            double punchFromRelease = 1.0 - Math.Clamp((s.ReleaseMs - 30.0) / 650.0, 0.0, 1.0);
            double punch = Math.Clamp((punchFromDecay * 0.6 + punchFromRelease * 0.4) * 100.0, 0.0, 100.0);
            double bassFocus = Math.Clamp((s.BassGain - 0.90) / 1.15 * 100.0, 0.0, 100.0);

            return (Math.Round(reaction), Math.Round(punch), Math.Round(bassFocus));
        }

        /// <summary>
        /// Wylicza optymalną czułość, wzmocnienie poziomu i próg beatu z próbek zebranych podczas 3-sekundowej auto-kalibracji.
        /// Nie zmienia wybranego trybu ani kolorów.
        /// </summary>
        public static (float Sensitivity, float LevelGain, float BeatThreshold) ComputeAutoCalibration(
            IReadOnlyList<AudioSpectrumFrame> samples,
            float currentSensitivity)
        {
            if (samples is null || samples.Count == 0)
            {
                return (Math.Clamp(currentSensitivity, 0.25f, 3.0f), 1.0f, 0.22f);
            }

            float sens = Math.Max(0.25f, currentSensitivity);
            var rmsValues = new List<float>(samples.Count);
            var bassValues = new List<float>(samples.Count);

            for (int i = 0; i < samples.Count; i++)
            {
                rmsValues.Add(Math.Clamp(samples[i].Rms / sens, 0f, 1.5f));
                bassValues.Add(Math.Clamp(samples[i].Bass / sens, 0f, 1.5f));
            }

            rmsValues.Sort();
            float p90Rms = rmsValues[(int)Math.Clamp(rmsValues.Count * 0.90, 0, rmsValues.Count - 1)];
            float avgRms = rmsValues.Average();

            // Jeśli muzyka jest cicha, podbijamy czułość tak, aby P90 trafiało w okolice ~0.78
            float targetSensitivity = p90Rms < 0.03f
                ? 1.5f
                : Math.Clamp(0.78f / Math.Max(0.10f, p90Rms), 0.35f, 2.80f);

            float targetLevelGain = avgRms < 0.02f
                ? 1.15f
                : Math.Clamp(0.45f / Math.Max(0.12f, avgRms * targetSensitivity), 0.70f, 2.10f);

            // Analiza skoków basu do ustalenia progu beatu
            float maxDelta = 0f;
            float sumDelta = 0f;
            int deltaCount = 0;
            for (int i = 1; i < bassValues.Count; i++)
            {
                float d = Math.Max(0f, (bassValues[i] - bassValues[i - 1]) * targetSensitivity);
                if (d > maxDelta) maxDelta = d;
                sumDelta += d;
                deltaCount++;
            }

            float avgDelta = deltaCount > 0 ? sumDelta / deltaCount : 0.05f;
            float targetBeatThreshold = Math.Clamp(avgDelta * 2.2f + maxDelta * 0.28f, 0.10f, 0.42f);

            return (
                (float)Math.Round(targetSensitivity, 2),
                (float)Math.Round(targetLevelGain, 2),
                (float)Math.Round(targetBeatThreshold, 2));
        }
    }
}
