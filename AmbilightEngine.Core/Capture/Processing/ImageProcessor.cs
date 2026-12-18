// AmbilightEngine.Core/Capture/Processing/ImageProcessor.cs
using System;
using System.Runtime.CompilerServices;
using AmbilightEngine.Core.ColorCalibration;

namespace AmbilightEngine.Core.Processing
{
    public sealed class ImageProcessor
    {
        private readonly CaptureZone[] zones;
        private readonly RgbColor[] finalColors;
        private int zoneSpaceWidth;
        private int zoneSpaceHeight;
        private bool hasExplicitSourceDimensions;

        private readonly float[] previousR;
        private readonly float[] previousG;
        private readonly float[] previousB;

        private readonly float[] previousRawR;
        private readonly float[] previousRawG;
        private readonly float[] previousRawB;
        private bool hasPreviousRaw;

        // Docelowe kolory stref po całym przetwarzaniu przed wygładzaniem czasowym - pierwsza
        // pętla ProcessFrame je wylicza, druga stosuje wygładzanie, jasność i gammę. Rozdzielenie
        // pętli pozwala podjąć decyzję na poziomie CAŁEGO obrazu (np. "cała scena jest czarna").
        private readonly float[] targetR;
        private readonly float[] targetG;
        private readonly float[] targetB;

        private int pixelSkipStep = 4;
        private float attackFactor = 0.3f;
        private float decayFactor = 0.3f;
        private float sensitivityMultiplier = 1.0f;
        private float minBrightnessFloor = 0f;

        private float brightnessMultiplier = 1.0f;
        private float saturationBoost = 1.0f;
        private float colorTemperatureKelvin = 6500f;
        private int blackCutoffThreshold = 8;
        private float gammaValue = 2.2f;

        private float temperatureFactorR = 1.0f;
        private float temperatureFactorG = 1.0f;
        private float temperatureFactorB = 1.0f;

        // Algorytm wygładzania czasowego: false = wykładniczy (EMA, domyślny), true = liniowy
        // (stała prędkość zmiany na klatkę - światło "jedzie" do celu ze stałą szybkością).
        private bool linearSmoothing;

        // Zachowanie przy czerni: gdy WSZYSTKIE strefy są poniżej progu czerni, zamiast
        // całkowitego wygaszenia pokazujemy delikatną łunę wybranego koloru (bias lighting).
        private bool blackGlowEnabled;
        private byte blackGlowR = 255;
        private byte blackGlowG = 255;
        private byte blackGlowB = 255;
        private float blackGlowBrightnessPercent = 5f;

        // Niezależne mnożniki kalibracji per kanał RGB (Gain), stosowane po korekcji
        // temperatury barwowej, przed nasyceniem. Koryguje rozjazd koloru ekran <-> LED.
        private float channelGainR = 1.0f;
        private float channelGainG = 1.0f;
        private float channelGainB = 1.0f;
        private byte[] channelLutR = BuildIdentityLut();
        private byte[] channelLutG = BuildIdentityLut();
        private byte[] channelLutB = BuildIdentityLut();
        private float[] gammaLut = BuildGammaLut(2.2f);
        private float[] shadowBoostLut = BuildShadowBoostLut(1.0f);

        // Macierz korekcji kolorów 3x3 (RGB Primaries Matrix) - koryguje przesunięcia
        // barw wtórnych (żółty, cyjan, magenta, skóra) na fizycznej taśmie LED.
        private float cmRR = 1f, cmRG = 0f, cmRB = 0f;
        private float cmGR = 0f, cmGG = 1f, cmGB = 0f;
        private float cmBR = 0f, cmBG = 0f, cmBB = 1f;
        private bool hasCustomColorMatrix;

        private readonly SixAxisColorCalibrator sixAxisCalibrator = new();
        private bool useWs2812CurveCompensation;
        private volatile bool calibrationSceneBypass;
        private float wallDistanceBlend;
        private readonly float[] spatialTempR;
        private readonly float[] spatialTempG;
        private readonly float[] spatialTempB;

        private static readonly float[] MeasuredWs2812Curve = BuildMeasuredWs2812Curve();
        // NOWOŚĆ: kalibracja per-kanał RGB - model Lift/Gamma/Gain znany z kolorystyki
        // filmowej. Offset (Lift) podnosi/opuszcza czernie danego kanału - koryguje sytuację,
        // gdy dioda "czerwona" świeci lekko pomarańczowo nawet przy zerowym sygnale wejściowym.
        // Gamma koryguje nieliniowość w środkowych tonach NIEZALEŻNIE per kanał (w przeciwieństwie
        // do globalnego gammaValue, które działa jednakowo na R/G/B). Zakres offsetu: -0.2..0.2
        // (w jednostkach znormalizowanych 0..1), zakres gammy per kanał: 0.3..3.0.
        private float channelGammaR = 1.0f;
        private float channelGammaG = 1.0f;
        private float channelGammaB = 1.0f;

        private float channelOffsetR = 0.0f;
        private float channelOffsetG = 0.0f;
        private float channelOffsetB = 0.0f;

        // ── Wall Color Compensation ──────────────────────────────────────────────
        private float wallCompR = 1.0f;
        private float wallCompG = 1.0f;
        private float wallCompB = 1.0f;
        private bool wallCompEnabled = false;
        // ────────────────────────────────────────────────────────────────────────

        private const float AttackSpeedupFactor = 4.0f;

        private float zonePeakWeight = 0.3f;
        private float shadowBoostStrength = 1.0f;
        private byte noiseFloor = 4;

        private int edgeFeatherPixels = 2;
        private const float MinEdgeWeight = 0.05f;
        private const int TargetSamplesPerAxis = 16;

        private float phaseSmoothingStrength = 0.0f;

        public ImageProcessor(CaptureZone[] zones)
        {
            if (zones == null || zones.Length == 0)
                throw new ArgumentException("Musisz zdefiniować przynajmniej jedną strefę diod.");

            this.zones = zones;
            int ledCount = zones.Length;

            int maxRight = 1;
            int maxBottom = 1;
            for (int i = 0; i < zones.Length; i++)
            {
                int r = zones[i].X + zones[i].Width;
                int b = zones[i].Y + zones[i].Height;
                if (r > maxRight) maxRight = r;
                if (b > maxBottom) maxBottom = b;
            }
            zoneSpaceWidth = maxRight;
            zoneSpaceHeight = maxBottom;

            finalColors = new RgbColor[ledCount];
            previousR = new float[ledCount];
            previousG = new float[ledCount];
            previousB = new float[ledCount];

            previousRawR = new float[ledCount];
            previousRawG = new float[ledCount];
            previousRawB = new float[ledCount];

            targetR = new float[ledCount];
            targetG = new float[ledCount];
            targetB = new float[ledCount];

            spatialTempR = new float[ledCount];
            spatialTempG = new float[ledCount];
            spatialTempB = new float[ledCount];
        }

        /// <summary>
        /// Ustawia rzeczywisty rozmiar ekranu źródłowego, dla którego wygenerowano strefy LED.
        /// Zapobiega błędnemu skalowaniu stref przy wykrytych czarnych pasach (letterbox/pillarbox).
        /// </summary>
        public void SetSourceDimensions(int sourceWidth, int sourceHeight)
        {
            if (sourceWidth > 0 && sourceHeight > 0)
            {
                zoneSpaceWidth = sourceWidth;
                zoneSpaceHeight = sourceHeight;
                hasExplicitSourceDimensions = true;
            }
        }

        // Wybór algorytmu wygładzania czasowego: true = liniowy, false = wykładniczy (EMA).
        public void SetSmoothingAlgorithm(bool useLinear)
        {
            linearSmoothing = useLinear;
        }

        // Ustawia zachowanie przy czerni. glowEnabled = true: gdy cały obraz jest czarny, diody
        // świecą łuną w podanym kolorze i jasności (w procentach); false: pełne wygaszenie.
        public void SetBlackBehavior(bool glowEnabled, byte glowR, byte glowG, byte glowB, float brightnessPercent)
        {
            blackGlowEnabled = glowEnabled;
            blackGlowR = glowR;
            blackGlowG = glowG;
            blackGlowB = glowB;
            blackGlowBrightnessPercent = Math.Clamp(brightnessPercent, 0f, 100f);
        }

        public void SetWallColor(byte wallR, byte wallG, byte wallB, float strength)
        {
            strength = Math.Clamp(strength, 0f, 1f);

            if (strength < 0.001f)
            {
                wallCompEnabled = false;
                wallCompR = wallCompG = wallCompB = 1.0f;
                return;
            }

            wallCompR = 1.0f + strength * (1.0f - wallR / 128.0f);
            wallCompG = 1.0f + strength * (1.0f - wallG / 128.0f);
            wallCompB = 1.0f + strength * (1.0f - wallB / 128.0f);

            wallCompR = Math.Max(wallCompR, 0.05f);
            wallCompG = Math.Max(wallCompG, 0.05f);
            wallCompB = Math.Max(wallCompB, 0.05f);

            wallCompEnabled = true;
        }

        public void SetWallColorFromHex(string? hexColor, float strength)
        {
            if (string.IsNullOrWhiteSpace(hexColor))
            {
                SetWallColor(128, 128, 128, 0f);
                return;
            }

            try
            {
                string hex = hexColor.TrimStart('#');
                if (hex.Length == 6)
                {
                    byte r = Convert.ToByte(hex[0..2], 16);
                    byte g = Convert.ToByte(hex[2..4], 16);
                    byte b = Convert.ToByte(hex[4..6], 16);
                    SetWallColor(r, g, b, strength);
                    return;
                }
            }
            catch { /* złe dane – wyłącz kompensację */ }

            SetWallColor(128, 128, 128, 0f);
        }

        public void ApplyDspParameters(int brightnessPercent, double saturation, int smoothingMs, int blackCutoff, int kelvin, double gamma = 2.2)
        {
            brightnessMultiplier = Math.Clamp(brightnessPercent, 0, 100) / 100f;
            saturationBoost = (float)Math.Clamp(saturation, 0.0, 3.0);
            blackCutoffThreshold = Math.Clamp(blackCutoff, 0, 255);
            colorTemperatureKelvin = Math.Clamp(kelvin, 1000, 12000);
            gammaValue = (float)Math.Clamp(gamma, 1.0, 4.0);
            gammaLut = BuildGammaLut(gammaValue);

            RecalculateTemperatureFactors();

            float decayMs = smoothingMs;
            float attackMs = smoothingMs / AttackSpeedupFactor;

            float derivedDecayRate = 1.0f / Math.Max(1, decayMs / 16f);
            float derivedAttackRate = 1.0f / Math.Max(1, attackMs / 16f);

            SetDynamics(derivedAttackRate, derivedDecayRate, sensitivityMultiplier, minBrightnessFloor);
        }

        public void SetDynamics(float attack, float decay, float sensitivity, float minBrightness)
        {
            attackFactor = Math.Clamp(attack, 0.01f, 1.0f);
            decayFactor = Math.Clamp(decay, 0.01f, 1.0f);
            sensitivityMultiplier = Math.Clamp(sensitivity, 0.1f, 6.0f);
            minBrightnessFloor = Math.Clamp(minBrightness, 0f, 255f);
        }

        public void SetQuality(int skipStep)
        {
            pixelSkipStep = Math.Clamp(skipStep, 1, 20);
        }

        public void SetAdvancedSampling(
            float peakWeight,
            float shadowBoost,
            byte noiseFloorValue,
            int edgeFeather,
            float phaseSmoothing,
            float channelGainRValue,
            float channelGainGValue,
            float channelGainBValue)
        {
            zonePeakWeight = Math.Clamp(peakWeight, 0f, 1f);
            shadowBoostStrength = Math.Clamp(shadowBoost, 1.0f, 4.0f);
            shadowBoostLut = BuildShadowBoostLut(shadowBoostStrength);
            noiseFloor = noiseFloorValue;
            edgeFeatherPixels = Math.Clamp(edgeFeather, 0, 40);
            phaseSmoothingStrength = Math.Clamp(phaseSmoothing, 0f, 1f);
            channelGainR = Math.Clamp(channelGainRValue, 0.2f, 2.0f);
            channelGainG = Math.Clamp(channelGainGValue, 0.2f, 2.0f);
            channelGainB = Math.Clamp(channelGainBValue, 0.2f, 2.0f);
        }

        // NOWOŚĆ: ustawia pełną kalibrację per-kanał (Gain + Gamma + Offset) dla R/G/B.
        // Wywołuj to OBOK SetAdvancedSampling (który wciąż steruje samym Gain, zachowane
        // dla zgodności z istniejącym UI) - ta metoda dodaje dwa kolejne stopnie swobody
        // per kanał, niezbędne, gdy sam mnożnik nie wystarcza do skorygowania koloru LED.
        public void SetChannelCalibration(
     float gainR, float gammaR, float offsetR,
     float gainG, float gammaG, float offsetG,
     float gainB, float gammaB, float offsetB)
        {
            channelGainR = Math.Clamp(gainR, 0.2f, 2.0f);
            channelGainG = Math.Clamp(gainG, 0.2f, 2.0f);
            channelGainB = Math.Clamp(gainB, 0.2f, 2.0f);

            channelGammaR = Math.Clamp(gammaR, 0.3f, 3.0f);
            channelGammaG = Math.Clamp(gammaG, 0.3f, 3.0f);
            channelGammaB = Math.Clamp(gammaB, 0.3f, 3.0f);

            channelOffsetR = Math.Clamp(offsetR, -0.2f, 0.2f);
            channelOffsetG = Math.Clamp(offsetG, -0.2f, 0.2f);
            channelOffsetB = Math.Clamp(offsetB, -0.2f, 0.2f);

            RebuildHardwareChannelLuts();
        }

        private void RebuildHardwareChannelLuts()
        {
            channelLutR = BuildChannelLut(channelGainR, channelGammaR, channelOffsetR, useWs2812CurveCompensation);
            channelLutG = BuildChannelLut(channelGainG, channelGammaG, channelOffsetG, useWs2812CurveCompensation);
            channelLutB = BuildChannelLut(channelGainB, channelGammaB, channelOffsetB, useWs2812CurveCompensation);
        }

        /// <summary>
        /// Włącza lub wyłącza kompensację nieliniowej krzywej chipu WS2812.
        /// Domyślnie wyłączona, gdy użytkownik korzysta z własnego White Balance / Gamma w WLED.
        /// </summary>
        public void SetWs2812CurveCompensation(bool enabled)
        {
            if (useWs2812CurveCompensation == enabled)
            {
                return;
            }

            useWs2812CurveCompensation = enabled;
            RebuildHardwareChannelLuts();
        }

        /// <summary>
        /// Konfiguruje 6-osiową korekcję barw HSV (Czerwony, Żółty, Zielony, Cyjan, Niebieski, Magenta).
        /// Działa wyłącznie na kolorach nasyconych (S &gt; 0) - nigdy nie zmienia bieli ani szarości.
        /// </summary>
        public void SetSixAxisCalibration(
            float redHueDeg, float redSatScale,
            float yellowHueDeg, float yellowSatScale,
            float greenHueDeg, float greenSatScale,
            float cyanHueDeg, float cyanSatScale,
            float blueHueDeg, float blueSatScale,
            float magentaHueDeg, float magentaSatScale)
        {
            sixAxisCalibrator.Configure(
                redHueDeg, redSatScale,
                yellowHueDeg, yellowSatScale,
                greenHueDeg, greenSatScale,
                cyanHueDeg, cyanSatScale,
                blueHueDeg, blueSatScale,
                magentaHueDeg, magentaSatScale);
        }

        /// <summary>
        /// Włącza/wyłącza czysty tor referencyjny na czas pracy kreatora kalibracji (pomija artystyczne
        /// efekty profilu: temperaturę barwową K, podbicie nasycenia, shadow boost i łunę czerni).
        /// </summary>
        public void SetCalibrationSceneBypass(bool bypassSceneEffects)
        {
            calibrationSceneBypass = bypassSceneEffects;
        }

        /// <summary>
        /// Ustawia przestrzenne mieszanie sąsiednich stref LED (Wall Distance Blending, 0.0 - 1.0).
        /// Większa odległość monitora od ściany = szersze, bardziej miękkie przejścia między diodami.
        /// </summary>
        public void SetWallDistanceBlend(float strength)
        {
            wallDistanceBlend = Math.Clamp(strength, 0f, 1f);
        }

        /// <summary>
        /// Ustawia macierz korekcji kolorów 3x3 (RGB Primaries Matrix) do kalibracji barw bazowych i wtórnych LED.
        /// Macierz jednostkowa (1,0,0 / 0,1,0 / 0,0,1) wyłącza mnożenie bez narzutu CPU.
        /// </summary>
        public void SetColorMatrix(
            float rr, float rg, float rb,
            float gr, float gg, float gb,
            float br, float bg, float bb)
        {
            cmRR = Math.Clamp(rr, -0.5f, 1.5f);
            cmRG = Math.Clamp(rg, -0.5f, 1.5f);
            cmRB = Math.Clamp(rb, -0.5f, 1.5f);

            cmGR = Math.Clamp(gr, -0.5f, 1.5f);
            cmGG = Math.Clamp(gg, -0.5f, 1.5f);
            cmGB = Math.Clamp(gb, -0.5f, 1.5f);

            cmBR = Math.Clamp(br, -0.5f, 1.5f);
            cmBG = Math.Clamp(bg, -0.5f, 1.5f);
            cmBB = Math.Clamp(bb, -0.5f, 1.5f);

            const float eps = 0.001f;
            hasCustomColorMatrix =
                MathF.Abs(cmRR - 1f) > eps || MathF.Abs(cmRG) > eps || MathF.Abs(cmRB) > eps ||
                MathF.Abs(cmGR) > eps || MathF.Abs(cmGG - 1f) > eps || MathF.Abs(cmGB) > eps ||
                MathF.Abs(cmBR) > eps || MathF.Abs(cmBG) > eps || MathF.Abs(cmBB - 1f) > eps;
        }

        internal static float[] BuildGammaLut(float gamma)
        {
            var lut = new float[256];
            for (int i = 0; i < 256; i++)
            {
                lut[i] = MathF.Pow(i / 255f, gamma) * 255f;
            }
            return lut;
        }

        internal static float[] BuildShadowBoostLut(float strength)
        {
            var lut = new float[256];
            if (strength <= 1.0f)
            {
                for (int i = 0; i < 256; i++) lut[i] = i;
                return lut;
            }

            float exponent = 1.0f / strength;
            for (int i = 0; i < 256; i++)
            {
                lut[i] = MathF.Pow(i / 255f, exponent) * 255f;
            }
            return lut;
        }

        // NOWOŚĆ: budowa jednej tablicy LUT 256-elementowej. Dla każdego z 256 możliwych
        // wejść liczymy docelową, POSTRZEGANĄ jasność (Lift -> Gamma -> Gain, tak jak
        // dotychczas w ApplyChannelCalibration), a następnie znajdujemy kod wejściowy,
        // który na ZMIERZONEJ krzywej WS2812 faktycznie produkuje tę jasność - to jest
        // różnica względem czystej funkcji gamma, która zakłada liniowy PWM.
        internal static byte[] BuildChannelLut(float gain, float gamma, float offset, bool useWs2812Curve = false)
        {
            var lut = new byte[256];

            for (int input = 0; input < 256; input++)
            {
                if (input == 0 && offset <= 0f)
                {
                    lut[0] = 0;
                    continue;
                }

                float normalized = input / 255f;
                // Wykładnik gamma działa wokół środka skali: dla 0 daje 0, dla 1.0 daje dokładnie 1.0,
                // dzięki czemu regulacja Szarości 50% NIGDY nie przesuwa ustalonego Balansu Bieli 100%!
                float midtoned = MathF.Pow(normalized, 1.0f / gamma);
                float target = Math.Clamp(midtoned * gain + offset, 0f, 1f);

                lut[input] = useWs2812Curve
                    ? FindClosestWs2812Code(target)
                    : (byte)Math.Clamp(MathF.Round(target * 255f), 0f, 255f);
            }

            return lut;
        }

        private static byte FindClosestWs2812Code(float targetPerceived)
        {
            int low = 0, high = 255;

            while (low < high)
            {
                int mid = (low + high) / 2;
                if (MeasuredWs2812Curve[mid] < targetPerceived) low = mid + 1;
                else high = mid;
            }

            if (low > 0 && MathF.Abs(MeasuredWs2812Curve[low - 1] - targetPerceived) < MathF.Abs(MeasuredWs2812Curve[low] - targetPerceived))
            {
                return (byte)(low - 1);
            }

            return (byte)low;
        }

        private static byte[] BuildIdentityLut()
        {
            var lut = new byte[256];
            for (int i = 0; i < 256; i++) lut[i] = (byte)i;
            return lut;
        }

        // Punkty referencyjne oparte na publikowanych pomiarach duty-cycle WS2812
        // (profil ogólny rodziny chipów - nie pomiar konkretnego egzemplarza taśmy).
        private static float[] BuildMeasuredWs2812Curve()
        {
            (int input, float output)[] referencePoints =
            {
                (0, 0f), (2, 0.0004f), (3, 0.001f), (5, 0.003f), (10, 0.01f),
                (16, 0.018f), (32, 0.045f), (48, 0.075f), (64, 0.11f), (96, 0.19f),
                (128, 0.29f), (160, 0.42f), (192, 0.58f), (224, 0.78f), (255, 1.0f)
            };

            var curve = new float[256];

            for (int i = 0; i < referencePoints.Length - 1; i++)
            {
                var (x0, y0) = referencePoints[i];
                var (x1, y1) = referencePoints[i + 1];

                for (int x = x0; x <= x1; x++)
                {
                    float t = x1 == x0 ? 0f : (x - x0) / (float)(x1 - x0);
                    curve[x] = y0 + t * (y1 - y0);
                }
            }

            return curve;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private float ComputeEdgeWeight(int coordinate, int dimensionSize, int effectiveFeather)
        {
            if (effectiveFeather <= 0)
            {
                return 1.0f;
            }

            int distanceFromNearEdge = coordinate;
            int distanceFromFarEdge = (dimensionSize - 1) - coordinate;
            int distanceFromEdge = Math.Min(distanceFromNearEdge, distanceFromFarEdge);

            if (distanceFromEdge >= effectiveFeather)
            {
                return 1.0f;
            }

            float ratio = distanceFromEdge / (float)effectiveFeather;
            return MinEdgeWeight + (1.0f - MinEdgeWeight) * ratio;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ReadOnlySpan<RgbColor> ProcessFrame(ReadOnlySpan<byte> rawPixels, int stride, int imageWidth, int imageHeight)
        {
            // Czy którakolwiek strefa jest jaśniejsza niż próg czerni - jeśli nie, cały obraz
            // jest "czarny" i (przy włączonej łunie) pokazujemy bias lighting zamiast wygaszenia.
            bool anyZoneLit = false;

            // Skalujemy strefy tylko gdy:
            // 1) znamy jawny rozmiar źródłowy ekranu i klatka ma inną rozdzielczość (GPU Downscaling), LUB
            // 2) klatka jest mniejsza niż zakres stref (fallback bez wywołania SetSourceDimensions).
            // Dzięki temu wykryte czarne pasy (strefy mniejsze niż ekran) nigdy nie są rozciągane z powrotem.
            bool needsScaling = imageWidth > 0 && imageHeight > 0 && zoneSpaceWidth > 0 && zoneSpaceHeight > 0 &&
                                (hasExplicitSourceDimensions
                                    ? (imageWidth != zoneSpaceWidth || imageHeight != zoneSpaceHeight)
                                    : (imageWidth < zoneSpaceWidth || imageHeight < zoneSpaceHeight));
            float scaleX = needsScaling ? imageWidth / (float)zoneSpaceWidth : 1f;
            float scaleY = needsScaling ? imageHeight / (float)zoneSpaceHeight : 1f;
            int featherX = needsScaling
                ? (edgeFeatherPixels > 0 ? Math.Max(1, (int)MathF.Ceiling(edgeFeatherPixels * scaleX)) : 0)
                : edgeFeatherPixels;
            int featherY = needsScaling
                ? (edgeFeatherPixels > 0 ? Math.Max(1, (int)MathF.Ceiling(edgeFeatherPixels * scaleY)) : 0)
                : edgeFeatherPixels;

            // ── Pętla 1: kolor docelowy każdej strefy (próbkowanie, kalibracja, nasycenie) ──
            for (int i = 0; i < zones.Length; i++)
            {
                CaptureZone zone = zones[i];
                int zx = needsScaling ? Math.Clamp((int)MathF.Floor(zone.X * scaleX), 0, Math.Max(0, imageWidth - 1)) : zone.X;
                int zy = needsScaling ? Math.Clamp((int)MathF.Floor(zone.Y * scaleY), 0, Math.Max(0, imageHeight - 1)) : zone.Y;
                int zw = needsScaling ? Math.Max(1, Math.Min(imageWidth - zx, (int)MathF.Ceiling(zone.Width * scaleX))) : zone.Width;
                int zh = needsScaling ? Math.Max(1, Math.Min(imageHeight - zy, (int)MathF.Ceiling(zone.Height * scaleY))) : zone.Height;

                float sumB = 0f, sumG = 0f, sumR = 0f;
                float weightSum = 0f;

                int peakLuminanceScaled = -1;
                byte peakR = 0, peakG = 0, peakB = 0;

                int stepX = Math.Max(1, Math.Min(pixelSkipStep, zw / TargetSamplesPerAxis));
                int stepY = Math.Max(1, Math.Min(pixelSkipStep, zh / TargetSamplesPerAxis));

                for (int y = zy; y < zy + zh; y += stepY)
                {
                    int rowOffset = y * stride;
                    float weightY = ComputeEdgeWeight(y, imageHeight, featherY);

                    for (int x = zx; x < zx + zw; x += stepX)
                    {
                        int offset = rowOffset + x * 4;
                        if (offset + 2 >= rawPixels.Length) continue;

                        byte pixelB = rawPixels[offset];
                        byte pixelG = rawPixels[offset + 1];
                        byte pixelR = rawPixels[offset + 2];

                        float weightX = ComputeEdgeWeight(x, imageWidth, featherX);
                        float pixelWeight = weightX * weightY;

                        sumB += pixelB * pixelWeight;
                        sumG += pixelG * pixelWeight;
                        sumR += pixelR * pixelWeight;
                        weightSum += pixelWeight;

                        int pixelLuminanceScaled = 299 * pixelR + 587 * pixelG + 114 * pixelB;
                        if (pixelLuminanceScaled > peakLuminanceScaled)
                        {
                            peakLuminanceScaled = pixelLuminanceScaled;
                            peakR = pixelR;
                            peakG = pixelG;
                            peakB = pixelB;
                        }
                    }
                }

                if (weightSum <= 0f) weightSum = 1f;

                float rawAvgR = sumR / weightSum;
                float rawAvgG = sumG / weightSum;
                float rawAvgB = sumB / weightSum;

                // Najpierw łączymy średnią z pikiem (ZonePeakWeight), a DOPIERO POTEM nakładamy
                // wygładzanie fazowe (PhaseSmoothing) — dzięki temu pojedynczy jasny piksel przesuwany
                // przez granicę strefy nie powoduje nagłego błysku omijającego filtr fazowy.
                float prePhaseR = rawAvgR + (peakR - rawAvgR) * zonePeakWeight;
                float prePhaseG = rawAvgG + (peakG - rawAvgG) * zonePeakWeight;
                float prePhaseB = rawAvgB + (peakB - rawAvgB) * zonePeakWeight;

                if (phaseSmoothingStrength > 0f && hasPreviousRaw)
                {
                    float alpha = 1.0f - phaseSmoothingStrength;
                    prePhaseR = previousRawR[i] + (prePhaseR - previousRawR[i]) * alpha;
                    prePhaseG = previousRawG[i] + (prePhaseG - previousRawG[i]) * alpha;
                    prePhaseB = previousRawB[i] + (prePhaseB - previousRawB[i]) * alpha;
                }

                previousRawR[i] = prePhaseR;
                previousRawG[i] = prePhaseG;
                previousRawB[i] = prePhaseB;

                float blendedR = prePhaseR;
                float blendedG = prePhaseG;
                float blendedB = prePhaseB;

                if (calibrationSceneBypass)
                {
                    // Czysty sygnał referencyjny w trakcie kalibracji sprzętu (6500K, nasycenie 1.0).
                    float refLum = 0.299f * blendedR + 0.587f * blendedG + 0.114f * blendedB;
                    if (refLum < 1.5f)
                    {
                        targetR[i] = 0f;
                        targetG[i] = 0f;
                        targetB[i] = 0f;
                    }
                    else
                    {
                        anyZoneLit = true;
                        targetR[i] = Math.Clamp(blendedR, 0f, 255f);
                        targetG[i] = Math.Clamp(blendedG, 0f, 255f);
                        targetB[i] = Math.Clamp(blendedB, 0f, 255f);
                    }
                }
                else
                {
                    // Etap 1: Artystyczne przetwarzanie obrazu w czystej przestrzeni sRGB monitora
                    // (PRZED kalibracją sprzętową taśmy LED - dzięki temu SaturationBoost nigdy nie
                    // traktuje korekty bieli taśmy jako koloru i nie zażółca szarości!).
                    float denoisedR = ApplyNoiseFloor(blendedR);
                    float denoisedG = ApplyNoiseFloor(blendedG);
                    float denoisedB = ApplyNoiseFloor(blendedB);

                    float shadowedR = ApplyShadowBoost(denoisedR);
                    float shadowedG = ApplyShadowBoost(denoisedG);
                    float shadowedB = ApplyShadowBoost(denoisedB);

                    float gainedR = Math.Clamp(shadowedR * sensitivityMultiplier * temperatureFactorR, 0f, 255f);
                    float gainedG = Math.Clamp(shadowedG * sensitivityMultiplier * temperatureFactorG, 0f, 255f);
                    float gainedB = Math.Clamp(shadowedB * sensitivityMultiplier * temperatureFactorB, 0f, 255f);

                    float luminance = 0.299f * gainedR + 0.587f * gainedG + 0.114f * gainedB;

                    if (luminance < blackCutoffThreshold)
                    {
                        gainedR = 0f;
                        gainedG = 0f;
                        gainedB = 0f;
                    }
                    else
                    {
                        anyZoneLit = true;

                        if (saturationBoost != 1.0f)
                        {
                            gainedR = Math.Clamp(luminance + (gainedR - luminance) * saturationBoost, 0f, 255f);
                            gainedG = Math.Clamp(luminance + (gainedG - luminance) * saturationBoost, 0f, 255f);
                            gainedB = Math.Clamp(luminance + (gainedB - luminance) * saturationBoost, 0f, 255f);
                        }
                    }

                    targetR[i] = gainedR;
                    targetG[i] = gainedG;
                    targetB[i] = gainedB;
                }
            }

            // ── Czerń: łuna zamiast wygaszenia ─────────────────────────────────────────
            // Poziom łuny jest liczony "przed gammą", żeby po końcowej korekcji gamma diody
            // świeciły z żądaną jasnością (inaczej 5% zniknęłoby po potęgowaniu 2.2).
            if (!calibrationSceneBypass && blackGlowEnabled && !anyZoneLit)
            {
                float fraction = blackGlowBrightnessPercent / 100f;
                float level = 255f * MathF.Pow(fraction, 1.0f / gammaValue);

                float glowTargetR = blackGlowR / 255f * level;
                float glowTargetG = blackGlowG / 255f * level;
                float glowTargetB = blackGlowB / 255f * level;

                for (int i = 0; i < zones.Length; i++)
                {
                    targetR[i] = glowTargetR;
                    targetG[i] = glowTargetG;
                    targetB[i] = glowTargetB;
                }
            }

            // ── Wall Distance Blending: przestrzenne mieszanie sąsiednich stref LED ───
            if (!calibrationSceneBypass && wallDistanceBlend > 0.005f && zones.Length >= 3)
            {
                int n = zones.Length;
                Array.Copy(targetR, spatialTempR, n);
                Array.Copy(targetG, spatialTempG, n);
                Array.Copy(targetB, spatialTempB, n);

                // Wagi Gaussa dla promienia 1 i 2 sąsiadów zależnie od odległości od ściany.
                float w1 = wallDistanceBlend * 0.28f;
                float w2 = wallDistanceBlend > 0.35f ? (wallDistanceBlend - 0.35f) * 0.14f : 0f;

                for (int i = 0; i < n; i++)
                {
                    if (zones[i].Width <= 0 || zones[i].Height <= 0)
                    {
                        continue;
                    }

                    int iPrev1 = (i - 1 + n) % n;
                    int iNext1 = (i + 1) % n;
                    int iPrev2 = (i - 2 + n) % n;
                    int iNext2 = (i + 2) % n;

                    float wSelf = 1f;
                    float accR = spatialTempR[i];
                    float accG = spatialTempG[i];
                    float accB = spatialTempB[i];
                    float wSum = wSelf;

                    if (zones[iPrev1].Width > 0 && zones[iPrev1].Height > 0) { accR += spatialTempR[iPrev1] * w1; accG += spatialTempG[iPrev1] * w1; accB += spatialTempB[iPrev1] * w1; wSum += w1; }
                    if (zones[iNext1].Width > 0 && zones[iNext1].Height > 0) { accR += spatialTempR[iNext1] * w1; accG += spatialTempG[iNext1] * w1; accB += spatialTempB[iNext1] * w1; wSum += w1; }

                    if (w2 > 0f && n >= 5)
                    {
                        if (zones[iPrev2].Width > 0 && zones[iPrev2].Height > 0) { accR += spatialTempR[iPrev2] * w2; accG += spatialTempG[iPrev2] * w2; accB += spatialTempB[iPrev2] * w2; wSum += w2; }
                        if (zones[iNext2].Width > 0 && zones[iNext2].Height > 0) { accR += spatialTempR[iNext2] * w2; accG += spatialTempG[iNext2] * w2; accB += spatialTempB[iNext2] * w2; wSum += w2; }
                    }

                    targetR[i] = accR / wSum;
                    targetG[i] = accG / wSum;
                    targetB[i] = accB / wSum;
                }
            }

            // ── Pętla 2: wygładzanie -> Gamma -> 6-osiowa korekcja barw -> sprzętowe LUT taśmy LED ──
            for (int i = 0; i < zones.Length; i++)
            {
                float smoothedR = calibrationSceneBypass
                    ? (targetR[i] * 0.55f + previousR[i] * 0.45f)
                    : Smooth(previousR[i], targetR[i]);
                float smoothedG = calibrationSceneBypass
                    ? (targetG[i] * 0.55f + previousG[i] * 0.45f)
                    : Smooth(previousG[i], targetG[i]);
                float smoothedB = calibrationSceneBypass
                    ? (targetB[i] * 0.55f + previousB[i] * 0.45f)
                    : Smooth(previousB[i], targetB[i]);

                previousR[i] = smoothedR;
                previousG[i] = smoothedG;
                previousB[i] = smoothedB;

                float effectiveBrightness = calibrationSceneBypass ? 1.0f : brightnessMultiplier;
                float brightR = Math.Clamp(smoothedR * effectiveBrightness, 0f, 255f);
                float brightG = Math.Clamp(smoothedG * effectiveBrightness, 0f, 255f);
                float brightB = Math.Clamp(smoothedB * effectiveBrightness, 0f, 255f);

                // Globalna krzywa Gamma (dla równych kanałów R=G=B zachowuje 100% neutralności S==0).
                float finalR = ApplyGamma(brightR);
                float finalG = ApplyGamma(brightG);
                float finalB = ApplyGamma(brightB);

                // Etap 2: 6-osiowa kalibracja barw HSV (dla bieli i szarości S==0 -> 0 wpływu!).
                sixAxisCalibrator.Apply(ref finalR, ref finalG, ref finalB);

                // Etap 3 (NA SAMYM KOŃCU): kalibracja sprzętowa fizycznej taśmy LED (Biel 100%, Szarość 50%, Offset).
                finalR = channelLutR[(byte)Math.Clamp(MathF.Round(finalR), 0f, 255f)];
                finalG = channelLutG[(byte)Math.Clamp(MathF.Round(finalG), 0f, 255f)];
                finalB = channelLutB[(byte)Math.Clamp(MathF.Round(finalB), 0f, 255f)];

                if (hasCustomColorMatrix)
                {
                    float mr = Math.Clamp(finalR * cmRR + finalG * cmRG + finalB * cmRB, 0f, 255f);
                    float mg = Math.Clamp(finalR * cmGR + finalG * cmGG + finalB * cmGB, 0f, 255f);
                    float mb = Math.Clamp(finalR * cmBR + finalG * cmBG + finalB * cmBB, 0f, 255f);
                    finalR = mr;
                    finalG = mg;
                    finalB = mb;
                }

                if (!calibrationSceneBypass && wallCompEnabled)
                {
                    finalR = Math.Clamp(finalR * wallCompR, 0f, 255f);
                    finalG = Math.Clamp(finalG * wallCompG, 0f, 255f);
                    finalB = Math.Clamp(finalB * wallCompB, 0f, 255f);
                }

                if (!calibrationSceneBypass && minBrightnessFloor > 0f)
                {
                    float peak = MathF.Max(finalR, MathF.Max(finalG, finalB));
                    if (peak > 0f && peak < minBrightnessFloor)
                    {
                        float scale = minBrightnessFloor / peak;
                        finalR = Math.Clamp(finalR * scale, 0f, 255f);
                        finalG = Math.Clamp(finalG * scale, 0f, 255f);
                        finalB = Math.Clamp(finalB * scale, 0f, 255f);
                    }
                }

                finalColors[i] = new RgbColor(
                    (byte)Math.Clamp(MathF.Round(finalR), 0f, 255f),
                    (byte)Math.Clamp(MathF.Round(finalG), 0f, 255f),
                    (byte)Math.Clamp(MathF.Round(finalB), 0f, 255f));
            }

            hasPreviousRaw = true;

            return new ReadOnlySpan<RgbColor>(finalColors);
        }

        // Wygładzanie jednego kanału: attack przy rozjaśnianiu, decay przy ściemnianiu.
        // EMA zbliża się do celu wykładniczo (szybko na początku, wolniej przy końcu), tryb
        // liniowy zmienia wartość o stały krok na klatkę (rate * 255), aż osiągnie cel.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private float Smooth(float previous, float target)
        {
            float rate = target > previous ? attackFactor : decayFactor;

            if (linearSmoothing)
            {
                float maxStep = rate * 255f;
                float delta = target - previous;

                return previous + Math.Clamp(delta, -maxStep, maxStep);
            }

            return target * rate + previous * (1.0f - rate);
        }

        private float ApplyNoiseFloor(float channelValue)
        {
            if (noiseFloor <= 0 || channelValue <= 0f)
            {
                return Math.Max(0f, channelValue);
            }

            if (channelValue >= noiseFloor)
            {
                return channelValue;
            }

            float ratio = channelValue / noiseFloor;
            return channelValue * ratio;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private float ApplyShadowBoost(float channelValue)
        {
            if (shadowBoostStrength <= 1.0f)
            {
                return channelValue;
            }

            return shadowBoostLut[(byte)Math.Clamp(MathF.Round(channelValue), 0f, 255f)];
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private float ApplyGamma(float channelValue)
        {
            return gammaLut[(byte)Math.Clamp(MathF.Round(channelValue), 0f, 255f)];
        }

        public void ClearState()
        {
            Array.Clear(previousR, 0, previousR.Length);
            Array.Clear(previousG, 0, previousG.Length);
            Array.Clear(previousB, 0, previousB.Length);
            Array.Clear(finalColors, 0, finalColors.Length);

            Array.Clear(previousRawR, 0, previousRawR.Length);
            Array.Clear(previousRawG, 0, previousRawG.Length);
            Array.Clear(previousRawB, 0, previousRawB.Length);
            hasPreviousRaw = false;
        }

        public void SeedState(ImageProcessor previousProcessor)
        {
            if (previousProcessor == null) return;
            if (previousProcessor.previousR.Length != previousR.Length) return;

            Array.Copy(previousProcessor.previousR, previousR, previousR.Length);
            Array.Copy(previousProcessor.previousG, previousG, previousG.Length);
            Array.Copy(previousProcessor.previousB, previousB, previousB.Length);

            if (previousProcessor.previousRawR.Length == previousRawR.Length)
            {
                Array.Copy(previousProcessor.previousRawR, previousRawR, previousRawR.Length);
                Array.Copy(previousProcessor.previousRawG, previousRawG, previousRawG.Length);
                Array.Copy(previousProcessor.previousRawB, previousRawB, previousRawB.Length);
                hasPreviousRaw = previousProcessor.hasPreviousRaw;
            }
        }

        public void ApplyColorCalibration(int brightnessPercent, double saturation, int blackCutoff, int kelvin, double gamma)
        {
            brightnessMultiplier = Math.Clamp(brightnessPercent, 0, 100) / 100f;
            saturationBoost = (float)Math.Clamp(saturation, 0.0, 3.0);
            blackCutoffThreshold = Math.Clamp(blackCutoff, 0, 255);
            colorTemperatureKelvin = Math.Clamp(kelvin, 1000, 12000);
            gammaValue = (float)Math.Clamp(gamma, 1.0, 4.0);
            gammaLut = BuildGammaLut(gammaValue);

            RecalculateTemperatureFactors();
        }
        /// <summary>
        /// Aktualizuje tylko temperaturę barwową na żywym procesorze obrazu.
        /// Nie zmienia parametrów DSP, kalibracji ani stanu wygładzania EMA, dzięki czemu
        /// może być wywoływana wielokrotnie podczas płynnej animacji pomiędzy presetami bieli.
        /// </summary>
        public void SetColorTemperatureKelvin(float kelvin)
        {
            colorTemperatureKelvin = Math.Clamp(kelvin, 1000f, 12000f);
            RecalculateTemperatureFactors();
        }

        /// <summary>
        /// Zwraca aktualną, także pośrednią, temperaturę barwową procesora.
        /// Używane jako punkt startowy nowej animacji, gdy użytkownik szybko przełącza presety.
        /// </summary>
        public float GetColorTemperatureKelvin()
        {
            return colorTemperatureKelvin;
        }
        private void RecalculateTemperatureFactors()
        {
            (float rNeutral, float gNeutral, float bNeutral) = KelvinToRgb(6500f);
            (float rTarget, float gTarget, float bTarget) = KelvinToRgb(colorTemperatureKelvin);

            temperatureFactorR = rNeutral <= 0f ? 1.0f : rTarget / rNeutral;
            temperatureFactorG = gNeutral <= 0f ? 1.0f : gTarget / gNeutral;
            temperatureFactorB = bNeutral <= 0f ? 1.0f : bTarget / bNeutral;
        }

        internal static (float r, float g, float b) KelvinToRgb(float kelvin)
        {
            float temp = kelvin / 100f;
            float r, g, b;

            if (temp <= 66f)
            {
                r = 255f;
                g = 99.4708025861f * MathF.Log(temp) - 161.1195681661f;
            }
            else
            {
                float tempMinus60 = temp - 60f;
                r = 329.698727446f * MathF.Pow(tempMinus60, -0.1332047592f);
                g = 288.1221695283f * MathF.Pow(tempMinus60, -0.0755148492f);
            }

            if (temp >= 66f)
            {
                b = 255f;
            }
            else if (temp <= 19f)
            {
                b = 0f;
            }
            else
            {
                b = 138.5177312231f * MathF.Log(temp - 10f) - 305.0447927307f;
            }

            r = Math.Clamp(r, 0f, 255f);
            g = Math.Clamp(g, 0f, 255f);
            b = Math.Clamp(b, 0f, 255f);

            return (r, g, b);
        }
    }
}
