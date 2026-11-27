using System.Collections.Generic;
using AmbilightEngine.Core.Effects;

namespace AmbilightEngine.Core.SystemState
{
    // Algorytm wygładzania czasowego kolorów w trybie Video Sync.
    public enum SmoothingAlgorithm
    {
        // Wykładniczy (EMA): szybka reakcja na początku zmiany, zwalnianie przy jej końcu.
        Ema = 0,

        // Liniowy: stała prędkość zmiany jasności i barwy na klatkę.
        Linear = 1
    }

    // Co mają robić diody, gdy cały obraz jest czarny (wszystkie strefy poniżej progu czerni).
    public enum BlackBehavior
    {
        // Pełne wygaszenie diod.
        TurnOff = 0,

        // Delikatna łuna (bias lighting) w wybranym kolorze i jasności.
        Glow = 1
    }

    // Reakcja Low-FPS Watchdoga przy długiej przerwie w klatkach lub przycięciu gry.
    public enum LowFpsWatchdogAction
    {
        // Utrzymuje ostatnią stabilną ramkę LED bez migotania.
        Freeze = 0,

        // Płynnie wygasza diody do czerni po przekroczeniu progu czasu.
        FadeOut = 1
    }

    // Tryb obsługi HDR podczas przechwytywania ekranu (Windows HDR / Auto HDR).
    public enum HdrToneMappingMode
    {
        Auto = 0,
        Off = 1,
        ForceHdr = 2
    }

    // Algorytm mapowania tonalnego HDR (scRGB float16) -> SDR (sRGB 8-bit).
    public enum HdrToneMappingAlgorithm
    {
        Aces = 0,
        Reinhard = 1
    }

    // Własne efekty ambientowe generowane w C# (60 FPS przez DDP).
    public enum CustomAmbientEffect
    {
        Fireplace = 0,
        Aurora = 1,
        Wave = 2,
        CpuThermal = 3,
        Pulse = 4,
        RainbowFlow = 5
    }

    // Poziom sprzętowego skalowania klatki na GPU (balans szczegółowość vs obciążenie PCIe/CPU).
    public enum GpuDownscaleQuality
    {
        Off = 0,
        UltraLight320x180 = 1,
        Balanced640x360 = 2,
        High960x540 = 3
    }

    // Rozszerzenie AmbilightSettings (klasa jest partial) o ustawienia przetwarzania obrazu:
    // wygładzanie i zachowanie przy czerni. Brak pól w starszym settings.json oznacza wartości
    // domyślne (EMA, wygaszenie), więc dotychczasowe zachowanie się nie zmienia.
    public sealed partial class AmbilightSettings
    {
        public SmoothingAlgorithm SmoothingAlgorithm { get; set; } = SmoothingAlgorithm.Ema;

        public BlackBehavior BlackBehavior { get; set; } = BlackBehavior.TurnOff;

        // Kolor łuny przy czerni (domyślnie biały) i jej jasność w procentach (1-30).
        public byte BlackGlowColorR { get; set; } = 255;

        public byte BlackGlowColorG { get; set; } = 255;

        public byte BlackGlowColorB { get; set; } = 255;

        public int BlackGlowBrightnessPercent { get; set; } = 5;

        // Low-FPS Watchdog: wykrywanie długich przerw w dostarczaniu klatek (np. przycięcie gry).
        public bool EnableLowFpsWatchdog { get; set; } = false;

        public int LowFpsWatchdogThresholdMs { get; set; } = 1500;

        public LowFpsWatchdogAction LowFpsWatchdogAction { get; set; } = LowFpsWatchdogAction.Freeze;

        // Wydajność przechwytywania: GPU Downscaling + limiter FPS (0 = bez limitu).
        public bool EnableGpuDownscaling { get; set; } = true;

        public GpuDownscaleQuality GpuDownscaleQuality { get; set; } = GpuDownscaleQuality.Balanced640x360;

        public int CaptureMaxFps { get; set; } = 60;

        // Macierz korekcji kolorów 3x3 (zachowana dla kompatybilności wstecznej konfiguracji).
        public double ColorMatrixRR { get; set; } = 1.0;
        public double ColorMatrixRG { get; set; } = 0.0;
        public double ColorMatrixRB { get; set; } = 0.0;

        public double ColorMatrixGR { get; set; } = 0.0;
        public double ColorMatrixGG { get; set; } = 1.0;
        public double ColorMatrixGB { get; set; } = 0.0;

        public double ColorMatrixBR { get; set; } = 0.0;
        public double ColorMatrixBG { get; set; } = 0.0;
        public double ColorMatrixBB { get; set; } = 1.0;

        // Fizycznie poprawna kalibracja taśmy LED:
        // 1) Opcjonalna krzywa chipu WS2812 (domyślnie wyłączona, aby nie dublować Gamma/WB w WLED).
        public bool UseWs2812CurveCompensation { get; set; } = false;

        // 2) 6-osiowa korekcja barw HSV (nie rusza bieli ani szarości!).
        public double SixAxisRedHue { get; set; } = 0.0;
        public double SixAxisRedSat { get; set; } = 1.0;
        public double SixAxisYellowHue { get; set; } = 0.0;
        public double SixAxisYellowSat { get; set; } = 1.0;
        public double SixAxisGreenHue { get; set; } = 0.0;
        public double SixAxisGreenSat { get; set; } = 1.0;
        public double SixAxisCyanHue { get; set; } = 0.0;
        public double SixAxisCyanSat { get; set; } = 1.0;
        public double SixAxisBlueHue { get; set; } = 0.0;
        public double SixAxisBlueSat { get; set; } = 1.0;
        public double SixAxisMagentaHue { get; set; } = 0.0;
        public double SixAxisMagentaSat { get; set; } = 1.0;

        // Wall Distance Blending: przestrzenne mieszanie sąsiednich stref LED (0.0 - 1.0).
        public double WallDistanceBlend { get; set; } = 0.0;

        // Własne efekty ambientowe C# (60 FPS) + zapisane presety generatora.
        public CustomAmbientEffect CustomEffect { get; set; } = CustomAmbientEffect.Fireplace;
        public int CustomEffectSpeed { get; set; } = 50;
        public int CustomEffectIntensity { get; set; } = 75;
        public int CustomEffectSpread { get; set; } = 50;
        public bool CustomEffectReverse { get; set; } = false;
        public byte CustomEffectPrimaryR { get; set; } = 255;
        public byte CustomEffectPrimaryG { get; set; } = 110;
        public byte CustomEffectPrimaryB { get; set; } = 20;
        public byte CustomEffectSecondaryR { get; set; } = 30;
        public byte CustomEffectSecondaryG { get; set; } = 180;
        public byte CustomEffectSecondaryB { get; set; } = 255;
        public bool UseDiyStudioEffect { get; set; }
        public CustomDiyEffectConfig? ActiveDiyEffectConfig { get; set; }
        public List<CustomEffectPreset> CustomEffectPresets { get; set; } = new();

        // Natywny HDR -> SDR Tone Mapping (Windows HDR / Auto HDR).
        public HdrToneMappingMode HdrToneMappingMode { get; set; } = HdrToneMappingMode.Auto;

        public HdrToneMappingAlgorithm HdrToneMappingAlgorithm { get; set; } = HdrToneMappingAlgorithm.Aces;

        public double HdrExposure { get; set; } = 1.0;

        // Harmonogram czasowy / tryb nocny (Day/Night Brightness & Whitepoint).
        public bool EnableNightSchedule { get; set; } = false;

        public int NightScheduleStartHour { get; set; } = 22;

        public int NightScheduleStartMinute { get; set; } = 0;

        public int NightScheduleEndHour { get; set; } = 7;

        public int NightScheduleEndMinute { get; set; } = 0;

        public int NightModeBrightnessPercent { get; set; } = 50;

        public int NightModeWarmthKelvin { get; set; } = 3500;
    }
}
