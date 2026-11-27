using System;
using System.Diagnostics;
using AmbilightEngine.Core.Processing;

namespace AmbilightEngine.Core.Audio
{
    // Zamienia wynik analizy audio (AudioSpectrumFrame) na ramkę kolorów LED (RgbColor[]),
    // zgodnie z wybranym trybem i pełną konfiguracją użytkownika (AudioReactiveSettings).
    // Analogicznie do PipelineManager.TransitionToStaticColor - ta klasa NIE wysyła nic do
    // urządzenia sama; tylko produkuje docelową ramkę, którą wywołujący (PipelineManager)
    // przekazuje dalej do SendAndRememberFrame/StartFrameTransition.
    //
    // Zestaw trybów wzorowany na najpopularniejszych efektach z LedFx
    // (https://github.com/LedFx/LedFx): VuMeter/Energy ~ "Scan"/"Energy", Wave ~ "Scroll",
    // BassStrobe ~ "Bass strobe", MultiColorSpectrum ~ "Multi color", Bar ~ "Bar",
    // Scroll ~ "Scroll", Fade ~ "Fade", Blocks ~ "Blocks", Wavelength ~ "Wavelength".
    public sealed class AudioReactiveEffectGenerator
    {
        private readonly int ledCount;
        private readonly Random random = new Random();

        // Zegar wewnętrzny dla efektów zależnych od czasu rzeczywistego (Scroll/Wavelength) -
        // mierzony lokalnie, żeby ruch pozostał płynny i niezależny od FPS pipeline'u, bez
        // konieczności przekazywania delta-time przez sygnaturę GenerateFrame (co wymagałoby
        // zmiany wywołującego kodu w PipelineManager).
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private double lastElapsedSeconds;

        // Stan wygaszania błysku dla trybów BeatPulse/BassStrobe - niezależny od pojedynczej
        // ramki, bo błysk musi płynnie zgasnąć w ciągu kilku kolejnych klatek, nie tylko tej,
        // w której wykryto beat.
        private float beatPulseIntensity;
        private float bassStrobeIntensity;

        // Pozycja "głowy" animacji dla trybu Wave - w zakresie 0.0..1.0, przesuwana o krok
        // przy każdym wykrytym beacie (nie w czasie rzeczywistym), żeby ruch był wyraźnie
        // zsynchronizowany z rytmem muzyki, a nie tylko z upływem czasu.
        private float wavePosition;

        // Peak indicator dla trybu Bar - narasta natychmiast do aktualnego RMS, ale opada
        // wolno (jak wskaźnik szczytowy analogowego VU-metra), niezależnie od głównego
        // wypełnienia paska, które śledzi RMS bezpośrednio i płynnie.
        private float barPeakLevel;

        // Lista aktywnych "pakietów" koloru w trybie Scroll - każdy ma pozycję (0.0 = start
        // paska, rośnie w czasie) i kolor przypisany w momencie powstania (na beacie).
        // Ograniczona do rozsądnej liczby elementów, żeby uniknąć nieograniczonego wzrostu
        // przy bardzo długim, nieprzerwanym paśmie uderzeń beatu.
        private readonly System.Collections.Generic.List<ScrollPulse> scrollPulses = new();
        private const int MaxScrollPulses = 24;

        // Wygładzona (EMA) głośność dla trybu Fade - aktualizowana co klatkę zgodnie z
        // FadeSmoothing z ustawień, dająca efekt "oddychania" zamiast surowego RMS.
        private float fadeSmoothedRms;

        // Bieżący układ bloków dla trybu Blocks - przelosowywany na każdym beacie, między
        // beatami pozostaje stabilny (żadnego migotania w ciszy/na szumie FFT).
        private RgbColor[]? blocksPattern;
        private int blocksPatternLedCount;
        private int lastBlocksCount;

        // Stan dla dodatkowych trybów wizualizacji (CenterPulse, FireBeats, EqualizerBands, MeteorAudio, PlasmaAudio).
        private float centerPulseRadius;
        private float centerPulseEnergy;
        private float[]? fireHeat;
        private float[]? eqBandLevels;
        private float meteorPos;
        private double plasmaPhase;

        public AudioReactiveEffectGenerator(int ledCount)
        {
            this.ledCount = ledCount;
        }

        public RgbColor[] GenerateFrame(
            AudioSpectrumFrame audioFrame,
            AudioReactiveMode mode,
            AudioReactiveSettings settings)
        {
            double elapsedSeconds = clock.Elapsed.TotalSeconds;
            double deltaSeconds = Math.Max(0.0, elapsedSeconds - lastElapsedSeconds);
            lastElapsedSeconds = elapsedSeconds;

            // Ochrona przed nienaturalnie dużym skokiem czasu (np. aplikacja wznowiona po
            // uśpieniu systemu, albo pierwsza klatka po starcie) - bez tego animacje czasowe
            // (Scroll/Wavelength) mogłyby wykonać jeden gigantyczny "skok" w pierwszej klatce.
            deltaSeconds = Math.Min(deltaSeconds, 0.25);

            // Wejście przechodzi najpierw przez wzmocnienie poziomu i wygładzanie attack/release
            // (ConditionFrame), a gotowa klatka LED przez segmenty, kierunek i limity jasności
            // (PostProcessFrame). Przy ustawieniach domyślnych oba kroki nic nie zmieniają.
            AudioSpectrumFrame conditioned = ConditionFrame(audioFrame, settings, deltaSeconds);

            RgbColor[] rawFrame = mode switch
            {
                AudioReactiveMode.VuMeter => GenerateVuMeterFrame(conditioned, settings),
                AudioReactiveMode.SpectrumBar => GenerateSpectrumBarFrame(conditioned, settings),
                AudioReactiveMode.BeatPulse => GenerateBeatPulseFrame(conditioned, settings),
                AudioReactiveMode.Energy => GenerateEnergyFrame(conditioned, settings),
                AudioReactiveMode.Wave => GenerateWaveFrame(conditioned, settings),
                AudioReactiveMode.BassStrobe => GenerateBassStrobeFrame(conditioned, settings),
                AudioReactiveMode.MultiColorSpectrum => GenerateMultiColorSpectrumFrame(conditioned, settings),
                AudioReactiveMode.Bar => GenerateBarFrame(conditioned, settings, deltaSeconds),
                AudioReactiveMode.Scroll => GenerateScrollFrame(conditioned, settings, deltaSeconds),
                AudioReactiveMode.Fade => GenerateFadeFrame(conditioned, settings),
                AudioReactiveMode.Blocks => GenerateBlocksFrame(conditioned, settings),
                AudioReactiveMode.Wavelength => GenerateWavelengthFrame(conditioned, settings, deltaSeconds),
                AudioReactiveMode.CenterPulse => GenerateCenterPulseFrame(conditioned, settings, deltaSeconds),
                AudioReactiveMode.VuRainbow => GenerateVuRainbowFrame(conditioned, settings, deltaSeconds),
                AudioReactiveMode.FireBeats => GenerateFireBeatsFrame(conditioned, settings),
                AudioReactiveMode.SparkleAudio => GenerateSparkleAudioFrame(conditioned, settings),
                AudioReactiveMode.EqualizerBands => GenerateEqualizerBandsFrame(conditioned, settings, deltaSeconds),
                AudioReactiveMode.MeteorAudio => GenerateMeteorAudioFrame(conditioned, settings, deltaSeconds),
                AudioReactiveMode.DualBandClash => GenerateDualBandClashFrame(conditioned, settings),
                AudioReactiveMode.PlasmaAudio => GeneratePlasmaAudioFrame(conditioned, settings, deltaSeconds),
                AudioReactiveMode.ClassicVu => GenerateClassicVuFrame(conditioned, settings, deltaSeconds),
                _ => GenerateVuMeterFrame(conditioned, settings)
            };

            return PostProcessFrame(rawFrame, settings);
        }

        // --- Kondycjonowanie wejścia: wzmocnienie poziomu i wygładzanie attack/release ---

        // Stan wygładzania (EMA z osobnymi stałymi czasowymi narastania i opadania).
        private float smoothedRms;
        private float smoothedBass;
        private float smoothedMid;
        private float smoothedTreble;
        private float[]? smoothedSpectrum;

        private AudioSpectrumFrame ConditionFrame(
            AudioSpectrumFrame frame,
            AudioReactiveSettings settings,
            double deltaSeconds)
        {
            float levelGain = Math.Clamp(settings.LevelGain, 0.1f, 4f);
            int attackMs = Math.Max(0, settings.AttackMs);
            int releaseMs = Math.Max(0, settings.ReleaseMs);
            bool smoothingEnabled = attackMs > 0 || releaseMs > 0;

            if (!smoothingEnabled && Math.Abs(levelGain - 1f) < 0.001f)
            {
                // Ustawienia domyślne: oryginalna klatka bez żadnych kosztów.
                smoothedRms = frame.Rms;
                smoothedBass = frame.Bass;
                smoothedMid = frame.Mid;
                smoothedTreble = frame.Treble;
                smoothedSpectrum = null;
                return frame;
            }

            float rms = Math.Max(0f, frame.Rms * levelGain);

            if (!smoothingEnabled)
            {
                return new AudioSpectrumFrame(rms, frame.Bass, frame.Mid, frame.Treble, frame.Spectrum, frame.BeatDetected);
            }

            smoothedRms = SmoothValue(smoothedRms, rms, attackMs, releaseMs, deltaSeconds);
            smoothedBass = SmoothValue(smoothedBass, frame.Bass, attackMs, releaseMs, deltaSeconds);
            smoothedMid = SmoothValue(smoothedMid, frame.Mid, attackMs, releaseMs, deltaSeconds);
            smoothedTreble = SmoothValue(smoothedTreble, frame.Treble, attackMs, releaseMs, deltaSeconds);

            float[] sourceSpectrum = frame.Spectrum ?? Array.Empty<float>();

            if (smoothedSpectrum is null || smoothedSpectrum.Length != sourceSpectrum.Length)
            {
                smoothedSpectrum = new float[sourceSpectrum.Length];
            }

            for (int bin = 0; bin < sourceSpectrum.Length; bin++)
            {
                smoothedSpectrum[bin] = SmoothValue(
                    smoothedSpectrum[bin], sourceSpectrum[bin], attackMs, releaseMs, deltaSeconds);
            }

            // Kopia widma, bo generator może trzymać wynik dłużej niż jedna klatka, a bufor
            // wygładzania jest nadpisywany w następnej.
            return new AudioSpectrumFrame(
                smoothedRms,
                smoothedBass,
                smoothedMid,
                smoothedTreble,
                (float[])smoothedSpectrum.Clone(),
                frame.BeatDetected);
        }

        // Filtr jednobiegunowy z różnymi stałymi czasowymi dla wzrostu (attack) i spadku (release).
        private static float SmoothValue(float previous, float target, int attackMs, int releaseMs, double deltaSeconds)
        {
            int timeConstantMs = target > previous ? attackMs : releaseMs;

            if (timeConstantMs <= 0)
            {
                return target;
            }

            double alpha = 1.0 - Math.Exp(-(deltaSeconds * 1000.0) / timeConstantMs);

            return previous + (float)((target - previous) * alpha);
        }

        // --- Układ gotowej klatki: segmenty, kierunek, limity jasności ---

        private RgbColor[] PostProcessFrame(RgbColor[] frame, AudioReactiveSettings settings)
        {
            if (frame.Length == 0)
            {
                return frame;
            }

            RgbColor[] result = frame;

            int segments = Math.Clamp(settings.SegmentCount, 1, Math.Max(1, frame.Length));

            if (segments > 1)
            {
                result = ApplySegments(result, segments);
            }

            if (settings.Direction != AudioEffectDirection.Normal)
            {
                result = ApplyDirection(result, settings.Direction);
            }

            // Bazowe 16% ustawia 0% użytkownika na środku dolnej krawędzi ekranu we wszystkich trybach.
            const int DefaultBaseOffsetPercent = 16;
            int offsetPercent = ((DefaultBaseOffsetPercent + settings.StripOffsetPercent) % 100 + 100) % 100;
            if (offsetPercent != 0)
            {
                result = ApplyStripOffset(result, offsetPercent);
            }

            ApplyBrightnessLimits(result, settings);

            return result;
        }

        // Efekt (wygenerowany na całej długości paska) jest próbkowany do długości jednego
        // segmentu i powielany tak, żeby wypełnić cały pasek.
        private static RgbColor[] ApplySegments(RgbColor[] source, int segments)
        {
            int length = source.Length;
            int segmentLength = (int)Math.Ceiling(length / (double)segments);
            var result = new RgbColor[length];

            for (int led = 0; led < length; led++)
            {
                int positionInSegment = led % segmentLength;

                double ratio = segmentLength > 1
                    ? positionInSegment / (double)(segmentLength - 1)
                    : 0.0;

                int sourceIndex = Math.Clamp((int)Math.Round(ratio * (length - 1)), 0, length - 1);
                result[led] = source[sourceIndex];
            }

            return result;
        }

        private static RgbColor[] ApplyDirection(RgbColor[] source, AudioEffectDirection direction)
        {
            int length = source.Length;
            var result = new RgbColor[length];

            for (int led = 0; led < length; led++)
            {
                int sourceIndex;
                double cyclicDist = length > 1 ? Math.Min(led, length - led) / (length / 2.0) : 0.0;

                switch (direction)
                {
                    case AudioEffectDirection.Reverse:
                        sourceIndex = length - 1 - led;
                        break;

                    case AudioEffectDirection.MirrorEdges:
                        // Schodzi się z przeciwnej strony do znacznika ŚRODEK.
                        sourceIndex = (int)Math.Round(Math.Clamp(1.0 - cyclicDist, 0.0, 1.0) * (length - 1));
                        break;

                    case AudioEffectDirection.MirrorCenter:
                        // Startuje od znacznika ŚRODEK i rośnie na boki ku górze.
                        sourceIndex = (int)Math.Round(Math.Clamp(cyclicDist, 0.0, 1.0) * (length - 1));
                        break;

                    default:
                        sourceIndex = led;
                        break;
                }

                result[led] = source[Math.Clamp(sourceIndex, 0, length - 1)];
            }

            return result;
        }

        private static RgbColor[] ApplyStripOffset(RgbColor[] source, int offsetPercent)
        {
            int length = source.Length;
            if (length <= 1) return source;

            int shift = (int)Math.Round(offsetPercent / 100.0 * length) % length;
            if (shift == 0) return source;

            var result = new RgbColor[length];
            for (int led = 0; led < length; led++)
            {
                int srcIdx = ((led - shift) % length + length) % length;
                result[led] = source[srcIdx];
            }

            return result;
        }

        // Minimum jasności tworzy delikatne podświetlenie kolorem podstawowym tam, gdzie efekt
        // jest czarny; maksimum skaluje szczytową jasność. Modyfikuje tablicę w miejscu (każda
        // klatka z generatora jest nową tablicą, więc nie psuje to stanu efektów).
        private static void ApplyBrightnessLimits(RgbColor[] frame, AudioReactiveSettings settings)
        {
            float minBrightness = Math.Clamp(settings.MinBrightnessPercent, 0, 100) / 100f;
            float maxBrightness = Math.Clamp(settings.MaxBrightnessPercent, 0, 100) / 100f;

            if (maxBrightness < minBrightness)
            {
                maxBrightness = minBrightness;
            }

            if (minBrightness <= 0f && maxBrightness >= 1f)
            {
                return;
            }

            RgbColor floorColor = ScaleColor(PrimaryColor(settings), minBrightness);

            for (int led = 0; led < frame.Length; led++)
            {
                RgbColor color = frame[led];
                float peak = Math.Max(color.R, Math.Max(color.G, color.B)) / 255f;

                if (peak <= 0f)
                {
                    if (minBrightness > 0f)
                    {
                        frame[led] = floorColor;
                    }

                    continue;
                }

                float targetPeak = minBrightness + (peak * (maxBrightness - minBrightness));
                frame[led] = ScaleColor(color, targetPeak / peak);
            }
        }

        private RgbColor[] GenerateVuMeterFrame(AudioSpectrumFrame audioFrame, AudioReactiveSettings settings)
        {
            var frame = new RgbColor[ledCount];

            // Głośność RMS steruje bezpośrednio jasnością koloru podstawowego wybranego przez
            // użytkownika - najprostszy, najbardziej "spokojny" efekt.
            float brightness = Math.Clamp(audioFrame.Rms * 1.6f, 0f, 1f);
            var color = ScaleColor(PrimaryColor(settings), brightness);

            Array.Fill(frame, color);
            return frame;
        }

        private RgbColor[] GenerateSpectrumBarFrame(AudioSpectrumFrame audioFrame, AudioReactiveSettings settings)
        {
            var frame = new RgbColor[ledCount];

            // FIX (defense-in-depth): Spectrum może teoretycznie być null, jeśli ktoś w przyszłości
            // stworzy AudioSpectrumFrame przez default(...) zamiast AudioSpectrumFrame.Silence(...).
            // Bez tej ochrony wyjątek tutaj cicho zabija pętlę wysyłki ramek w PipelineManager
            // (patrz komentarz przy polu latestAudioFrame) - lepiej zwrócić czarną klatkę.
            int spectrumLength = audioFrame.Spectrum?.Length ?? 0;

            if (spectrumLength == 0)
            {
                Array.Fill(frame, new RgbColor(0, 0, 0));
                return frame;
            }

            for (int led = 0; led < ledCount; led++)
            {
                // Mapujemy pozycję diody na fragment widma (bas na jednym końcu paska,
                // wysokie tony na drugim) - im więcej diod niż binów FFT, tym więcej diod
                // dzieli ten sam fragment widma (i odwrotnie), Array.Length obu stron różni się.
                double spectrumPosition = (double)led / ledCount;

                // Skala logarytmiczna - ucho ludzkie i typowa muzyka mają znacznie więcej
                // istotnej informacji w niskich/średnich częstotliwościach niż w wysokich;
                // mapowanie liniowe "spłaszczałoby" cały ruch do pierwszych kilku diod.
                double logPosition = Math.Pow(spectrumPosition, Math.Clamp(settings.SpectrumCurve, 1.0f, 3.0f));
                int bin = Math.Min(spectrumLength - 1, (int)(logPosition * spectrumLength));

                float magnitude = Math.Clamp(audioFrame.Spectrum![bin] * 1.45f, 0f, 1f);
                RgbColor bandColor = spectrumPosition < 0.5
                    ? LerpColor(BassColor(settings), MidColor(settings), (float)(spectrumPosition * 2.0))
                    : LerpColor(MidColor(settings), TrebleColor(settings), (float)((spectrumPosition - 0.5) * 2.0));
                frame[led] = ScaleColor(bandColor, magnitude);
            }

            return frame;
        }

        private RgbColor[] GenerateBeatPulseFrame(AudioSpectrumFrame audioFrame, AudioReactiveSettings settings)
        {
            var frame = new RgbColor[ledCount];

            if (audioFrame.BeatDetected)
            {
                beatPulseIntensity = 1f;
            }
            else
            {
                beatPulseIntensity *= EffectiveDecay(settings);
            }

            var color = ScaleColor(PrimaryColor(settings), Math.Clamp(beatPulseIntensity, 0f, 1f));
            Array.Fill(frame, color);
            return frame;
        }

        // Odpowiednik LedFx "Energy" - jasność całego paska śledzi RMS (jak VuMeter), ale kolor
        // jest interpolowany wzdłuż gradientu Primary->Secondary zależnie od aktualnej głośności,
        // zamiast pozostawać jednym stałym kolorem - przy ciszy pasek dryfuje w stronę Secondary,
        // przy szczytach głośności w stronę Primary.
        private RgbColor[] GenerateEnergyFrame(AudioSpectrumFrame audioFrame, AudioReactiveSettings settings)
        {
            var frame = new RgbColor[ledCount];

            float rms = Math.Clamp(audioFrame.Rms * 1.6f, 0f, 1f);
            var gradientColor = LerpColor(SecondaryColor(settings), PrimaryColor(settings), rms);
            var color = ScaleColor(gradientColor, Math.Max(Math.Clamp(settings.EnergyMinBrightness, 0f, 0.6f), rms));

            Array.Fill(frame, color);
            return frame;
        }

        // Odpowiednik LedFx "Scroll"/"Wave" - jednolity blok koloru Primary (na tle Secondary)
        // przesuwający się wzdłuż paska; pozycja przesuwa się skokowo o ustalony krok przy
        // każdym wykrytym beacie, więc ruch jest wyraźnie zsynchronizowany z rytmem utworu.
        private RgbColor[] GenerateWaveFrame(AudioSpectrumFrame audioFrame, AudioReactiveSettings settings)
        {
            var frame = new RgbColor[ledCount];

            if (audioFrame.BeatDetected)
            {
                float StepPerBeat = Math.Clamp(settings.WaveStepPerBeat, 0.01f, 0.5f);
                wavePosition = (wavePosition + StepPerBeat) % 1.0f;
            }

            // Szerokość "bloku" fali proporcjonalna do liczby diod, minimum 2 diody, żeby
            // efekt był widoczny nawet na bardzo krótkich paskach.
            int waveWidth = Math.Max(2, (int)(ledCount * Math.Clamp(settings.WaveWidthPercent, 0.05f, 1f)));
            int headPosition = (int)(wavePosition * ledCount);

            var backgroundColor = ScaleColor(SecondaryColor(settings), 0.25f);
            Array.Fill(frame, backgroundColor);

            for (int offset = 0; offset < waveWidth; offset++)
            {
                int led = (headPosition + offset) % ledCount;

                // Zanikanie jasności od głowy do ogona bloku - wygląda jak "kometa",
                // nie jak sztywno wycięty prostokąt koloru.
                float fade = 1f - ((float)offset / waveWidth);
                frame[led] = ScaleColor(PrimaryColor(settings), fade);
            }

            return frame;
        }

        // Odpowiednik LedFx "Bass strobe" - w przeciwieństwie do BeatPulse (który reaguje na
        // RMS i zawsze jest aktywny), ten tryb pokazuje kolor Secondary jako spokojne tło i
        // tylko na WYKRYTYM uderzeniu basu (BeatDetected == true) zalewa cały pasek jaskrawym
        // błyskiem koloru Primary, który następnie gaśnie zgodnie z Decay.
        private RgbColor[] GenerateBassStrobeFrame(AudioSpectrumFrame audioFrame, AudioReactiveSettings settings)
        {
            var frame = new RgbColor[ledCount];

            if (audioFrame.BeatDetected)
            {
                bassStrobeIntensity = 1f;
            }
            else
            {
                bassStrobeIntensity *= EffectiveDecay(settings);
            }

            float intensity = Math.Clamp(bassStrobeIntensity, 0f, 1f);
            var color = LerpColor(SecondaryColor(settings), PrimaryColor(settings), intensity);

            Array.Fill(frame, color);
            return frame;
        }

        // Odpowiednik LedFx "Multi color" - pasek dzielony na trzy równe segmenty (bas/mid/
        // treble), każdy w osobnym, konfigurowalnym kolorze (BassColor/MidColor/TrebleColor),
        // z jasnością segmentu proporcjonalną do znormalizowanej energii odpowiadającego mu
        // pasma częstotliwości.
        private RgbColor[] GenerateMultiColorSpectrumFrame(AudioSpectrumFrame audioFrame, AudioReactiveSettings settings)
        {
            var frame = new RgbColor[ledCount];

            var bassColor = ScaleColor(BassColor(settings), Math.Clamp(audioFrame.Bass * Math.Clamp(settings.MultiColorBoost, 0.5f, 3f), 0.05f, 1f));
            var midColor = ScaleColor(MidColor(settings), Math.Clamp(audioFrame.Mid * Math.Clamp(settings.MultiColorBoost, 0.5f, 3f), 0.05f, 1f));
            var trebleColor = ScaleColor(TrebleColor(settings), Math.Clamp(audioFrame.Treble * Math.Clamp(settings.MultiColorBoost, 0.5f, 3f), 0.05f, 1f));

            int segmentSize = Math.Max(1, ledCount / 3);

            for (int led = 0; led < ledCount; led++)
            {
                frame[led] = led < segmentSize
                    ? bassColor
                    : led < segmentSize * 2
                        ? midColor
                        : trebleColor;
            }

            return frame;
        }

        // Odpowiednik LedFx "Bar" - pasek wypełnia się od pozycji 0 proporcjonalnie do RMS,
        // jak analogowy wskaźnik poziomu. Osobno śledzimy "peak indicator" - jedną diodę tuż
        // za czołem wypełnienia, która narasta natychmiast do nowego szczytu, ale opada wolno
        // (klasyczne zachowanie VU-metra: łatwo zauważyć NAJGŁOŚNIEJSZY moment, nie tylko
        // aktualny poziom).
        private RgbColor[] GenerateBarFrame(AudioSpectrumFrame audioFrame, AudioReactiveSettings settings, double deltaSeconds)
        {
            var frame = new RgbColor[ledCount];

            float level = Math.Clamp(audioFrame.Rms * 1.6f, 0f, 1f);

            // Peak narasta natychmiast do nowego szczytu, opada z prędkością niezależną od
            // FPS (proporcjonalnie do deltaSeconds), żeby zachowanie było identyczne przy
            // różnych częstotliwościach odświeżania pipeline'u.
            float PeakFallPerSecond = Math.Clamp(settings.BarPeakFallPerSecond, 0.05f, 3f);
            if (level > barPeakLevel)
            {
                barPeakLevel = level;
            }
            else
            {
                barPeakLevel = Math.Max(0f, barPeakLevel - (float)(PeakFallPerSecond * deltaSeconds));
            }

            var backgroundColor = ScaleColor(SecondaryColor(settings), 0.12f);
            Array.Fill(frame, backgroundColor);

            int filledCount = (int)(level * ledCount);
            for (int led = 0; led < filledCount && led < ledCount; led++)
            {
                frame[led] = PrimaryColor(settings);
            }

            int peakLed = Math.Clamp((int)(barPeakLevel * ledCount), 0, ledCount - 1);
            frame[peakLed] = ScaleColor(new RgbColor(255, 255, 255), 0.9f);

            return frame;
        }

        // Odpowiednik LedFx "Scroll" - przy każdym wykrytym beacie tworzony jest nowy "pakiet"
        // koloru (kolor zależny od tego, które pasmo - bas/mid/treble - jest w danej chwili
        // dominujące), który następnie przesuwa się wzdłuż paska ze stałą prędkością w czasie
        // rzeczywistym. W przeciwieństwie do Wave (jeden ruszający się blok, pozycja zmienia
        // się tylko na beacie), tu wiele pakietów może być w ruchu jednocześnie, tworząc ciąg
        // przesuwających się impulsów - bliżej rzeczywistego zachowania efektu "Scroll".
        private RgbColor[] GenerateScrollFrame(AudioSpectrumFrame audioFrame, AudioReactiveSettings settings, double deltaSeconds)
        {
            var frame = new RgbColor[ledCount];
            var backgroundColor = ScaleColor(SecondaryColor(settings), 0.10f);
            Array.Fill(frame, backgroundColor);

            if (audioFrame.BeatDetected && scrollPulses.Count < MaxScrollPulses)
            {
                var dominantColor = DominantBandColor(audioFrame, settings);
                scrollPulses.Add(new ScrollPulse(0f, dominantColor));
            }

            // Prędkość przewijania w diodach/sekundę - wystarczająco szybka, żeby impulsy
            // zdążyły przejść cały pasek w ciągu kilku sekund, ale nie tak szybka, że oko
            // nie zdąży ich śledzić.
            float ScrollSpeedLedsPerSecond = Math.Clamp(settings.ScrollSpeed, 2f, 80f);
            float advance = (float)(ScrollSpeedLedsPerSecond * deltaSeconds);

            for (int i = scrollPulses.Count - 1; i >= 0; i--)
            {
                var pulse = scrollPulses[i];
                float newPosition = pulse.Position + advance;

                if (newPosition >= ledCount)
                {
                    scrollPulses.RemoveAt(i);
                    continue;
                }

                scrollPulses[i] = pulse with { Position = newPosition };
            }

            // Renderujemy w kolejności od najstarszego do najnowszego, żeby nowsze impulsy
            // (bliżej startu paska) nie były przesłonięte przez starsze w razie nakładania.
            foreach (var pulse in scrollPulses)
            {
                int led = Math.Clamp((int)pulse.Position, 0, ledCount - 1);
                frame[led] = pulse.Color;

                // Krótki "ogon" za impulsem - dwie diody z zanikającą jasnością, żeby ruch
                // był bardziej widoczny niż pojedynczy punkt.
                int tailLength = Math.Clamp(settings.ScrollTailLength, 0, 12);

                for (int tail = 1; tail <= tailLength; tail++)
                {
                    int tailLed = led - tail;
                    if (tailLed < 0) break;

                    float tailFade = 1f - (tail / (tailLength + 1f));
                    frame[tailLed] = ScaleColor(pulse.Color, tailFade);
                }
            }

            return frame;
        }

        // Odpowiednik LedFx "Fade" - w przeciwieństwie do Energy (reaguje na surowy RMS
        // klatka-po-klatce), tu głośność jest wygładzana wykładniczo (EMA) zgodnie z
        // FadeSmoothing z ustawień, dając miękkie, powolne "oddychanie" jasnością i barwą
        // gradientu Primary->Secondary, bez ostrych skoków przy pojedynczych uderzeniach.
        private RgbColor[] GenerateFadeFrame(AudioSpectrumFrame audioFrame, AudioReactiveSettings settings)
        {
            var frame = new RgbColor[ledCount];

            float rawRms = Math.Clamp(audioFrame.Rms * 1.6f, 0f, 1f);
            float smoothing = Math.Clamp(settings.FadeSmoothing, 0f, 0.99f);

            fadeSmoothedRms = (fadeSmoothedRms * smoothing) + (rawRms * (1f - smoothing));

            var gradientColor = LerpColor(SecondaryColor(settings), PrimaryColor(settings), fadeSmoothedRms);
            var color = ScaleColor(gradientColor, Math.Max(Math.Clamp(settings.FadeMinBrightness, 0f, 0.6f), fadeSmoothedRms));

            Array.Fill(frame, color);
            return frame;
        }

        // Odpowiednik LedFx "Blocks" - pasek dzielony na BlocksCount losowych segmentów,
        // każdy w losowo wybranym kolorze (z palety Primary/Secondary/Bass/Mid/Treble).
        // Wzorzec jest przelosowywany WYŁĄCZNIE na wykrytym beacie - między beatami pozostaje
        // całkowicie stabilny, żeby efekt nie migotał losowo na szumie FFT (tylko na realnym
        // rytmie muzyki).
        private RgbColor[] GenerateBlocksFrame(AudioSpectrumFrame audioFrame, AudioReactiveSettings settings)
        {
            int blocksCount = Math.Clamp(settings.BlocksCount, 1, Math.Max(1, ledCount));

            bool needsRebuild = blocksPattern == null
                || blocksPatternLedCount != ledCount
                || lastBlocksCount != blocksCount;

            if (audioFrame.BeatDetected || needsRebuild)
            {
                blocksPattern = BuildBlocksPattern(settings, blocksCount);
                blocksPatternLedCount = ledCount;
                lastBlocksCount = blocksCount;
            }

            // blocksPattern jest zawsze zainicjalizowany powyżej (needsRebuild jest true przy
            // pierwszym wywołaniu, gdy pole jest null) - klon chroni przed edycją współdzielonej
            // tablicy przez wywołującego.
            return (RgbColor[])blocksPattern!.Clone();
        }

        private RgbColor[] BuildBlocksPattern(AudioReactiveSettings settings, int blocksCount)
        {
            var frame = new RgbColor[ledCount];
            var palette = new[]
            {
                PrimaryColor(settings),
                SecondaryColor(settings),
                BassColor(settings),
                MidColor(settings),
                TrebleColor(settings)
            };

            // Granice bloków losowane proporcjonalnie do ledCount, z minimalną szerokością
            // 1 diody, żeby uniknąć zdegenerowanych (zerowej długości) segmentów przy dużej
            // liczbie bloków na krótkim pasku.
            int baseWidth = Math.Max(1, ledCount / blocksCount);
            int led = 0;

            for (int block = 0; block < blocksCount && led < ledCount; block++)
            {
                var blockColor = palette[random.Next(palette.Length)];
                int width = block == blocksCount - 1 ? ledCount - led : baseWidth;

                for (int i = 0; i < width && led < ledCount; i++, led++)
                {
                    frame[led] = blockColor;
                }
            }

            return frame;
        }

        // Odpowiednik LedFx "Wavelength" - pełny gradient tęczowy (HSV, odcień 0-360°)
        // rozciągnięty na całej długości paska, przesuwający się w czasie z prędkością bazową
        // (WavelengthSpeed z ustawień) dodatkowo zwiększaną przez chwilową głośność - im
        // głośniej, tym szybszy, bardziej "energetyczny" przepływ barw wzdłuż paska.
        private RgbColor[] GenerateWavelengthFrame(AudioSpectrumFrame audioFrame, AudioReactiveSettings settings, double deltaSeconds)
        {
            var frame = new RgbColor[ledCount];

            float rms = Math.Clamp(audioFrame.Rms * 1.6f, 0f, 1f);
            float speedCyclesPerSecond = Math.Max(0f, settings.WavelengthSpeed) * (1f + rms * 2f);

            wavelengthPhase += (float)(speedCyclesPerSecond * deltaSeconds);
            wavelengthPhase %= 1f;

            for (int led = 0; led < ledCount; led++)
            {
                double position = (double)led / ledCount;
                double hue = ((position + wavelengthPhase) % 1.0) * 360.0;

                // Jasność lekko modulowana głośnością (nigdy poniżej 0.35, żeby gradient był
                // zawsze widoczny nawet w ciszy) - subtelny dodatek "oddychania" na wierzchu
                // ruchu głównego.
                double minValue = Math.Clamp(settings.WavelengthMinValue, 0f, 0.9f);
                double value = Math.Clamp(minValue + rms * (1.0 - minValue), 0.0, 1.0);
                frame[led] = HsvToRgb(hue, 1.0, value);
            }

            return frame;
        }

        // Faza przepływu gradientu (0.0..1.0) dla trybu Wavelength - osobne pole, bo nazwa
        // wavePosition jest już zajęta przez tryb Wave (inna semantyka: tam to pozycja skokowa
        // na beacie, tu płynny, ciągły przepływ w czasie).
        private float wavelengthPhase;

        // Wybiera kolor odpowiadający aktualnie dominującemu pasmu częstotliwości (bas/mid/
        // treble) - używane przez Scroll, żeby kolor nowego impulsu odzwierciedlał charakter
        // dźwięku, który go wywołał, zamiast być zawsze tym samym stałym kolorem.
        private static RgbColor DominantBandColor(AudioSpectrumFrame audioFrame, AudioReactiveSettings settings)
        {
            if (audioFrame.Bass >= audioFrame.Mid && audioFrame.Bass >= audioFrame.Treble)
            {
                return BassColor(settings);
            }

            return audioFrame.Mid >= audioFrame.Treble ? MidColor(settings) : TrebleColor(settings);
        }

        // Decay w AudioReactiveSettings jest wyrażony jako wartość 0.0..1.0 ustawiana przez
        // użytkownika w UI (slider) - używana bezpośrednio jako współczynnik zgaszania na
        // klatkę, tak jak wcześniejsza stała BeatPulseDecayPerFrame (domyślna wartość 0.90f
        // w AudioReactiveSettings zachowuje to samo zachowanie sprzed wprowadzenia tego pola).
        private static float EffectiveDecay(AudioReactiveSettings settings) =>
            Math.Clamp(settings.Decay, 0.5f, 0.995f);

        private RgbColor[] GenerateCenterPulseFrame(AudioSpectrumFrame audioFrame, AudioReactiveSettings settings, double deltaSeconds)
        {
            var frame = new RgbColor[ledCount];
            if (audioFrame.BeatDetected)
            {
                centerPulseRadius = 0f;
                centerPulseEnergy = 1f;
            }
            else
            {
                centerPulseRadius += (float)(deltaSeconds * (1.3 + audioFrame.Bass * 1.4));
                centerPulseEnergy *= Math.Clamp(settings.Decay, 0.70f, 0.98f);
            }

            RgbColor primary = PrimaryColor(settings);
            RgbColor secondary = SecondaryColor(settings);

            for (int led = 0; led < ledCount; led++)
            {
                float dist = led / (float)Math.Max(1, ledCount - 1);
                float ring = MathF.Exp(-MathF.Pow((dist - Math.Clamp(centerPulseRadius, 0f, 1.15f)) * 5.5f, 2f));
                float level = Math.Clamp(ring * centerPulseEnergy + audioFrame.Bass * 0.25f, 0f, 1f);
                frame[led] = LerpColor(ScaleColor(secondary, 0.2f), primary, level);
            }

            return frame;
        }

        private RgbColor[] GenerateVuRainbowFrame(AudioSpectrumFrame audioFrame, AudioReactiveSettings settings, double deltaSeconds)
        {
            var frame = new RgbColor[ledCount];
            float level = Math.Clamp(audioFrame.Rms * 1.25f, 0f, 1f);
            barPeakLevel = level >= barPeakLevel
                ? level
                : Math.Max(0f, barPeakLevel - Math.Clamp(settings.BarPeakFallPerSecond, 0.05f, 5f) * (float)deltaSeconds);

            int litCount = (int)Math.Round(level * ledCount);
            int peakIdx = Math.Clamp((int)Math.Round(barPeakLevel * (ledCount - 1)), 0, Math.Max(0, ledCount - 1));
            double timeShift = clock.Elapsed.TotalSeconds * 40.0;

            for (int led = 0; led < ledCount; led++)
            {
                if (led < litCount)
                {
                    double hue = ((led / (double)Math.Max(1, ledCount - 1)) * 280.0 + timeShift) % 360.0;
                    frame[led] = HsvToRgb(hue, 1.0, 1.0);
                }
                else
                {
                    frame[led] = new RgbColor(0, 0, 0);
                }
            }

            if (barPeakLevel > 0.02f && ledCount > 0)
            {
                frame[peakIdx] = new RgbColor(255, 255, 255);
            }

            return frame;
        }

        private RgbColor[] GenerateFireBeatsFrame(AudioSpectrumFrame audioFrame, AudioReactiveSettings settings)
        {
            var frame = new RgbColor[ledCount];
            if (fireHeat is null || fireHeat.Length != ledCount)
            {
                fireHeat = new float[ledCount];
            }

            float intensity = Math.Clamp(audioFrame.Bass * 0.95f + audioFrame.Rms * 0.55f + (audioFrame.BeatDetected ? 0.35f : 0f), 0.05f, 1.2f);
            RgbColor primary = PrimaryColor(settings);
            RgbColor secondary = SecondaryColor(settings);
            var peakColor = new RgbColor(settings.VuPeakColorR, settings.VuPeakColorG, settings.VuPeakColorB);

            for (int led = 0; led < ledCount; led++)
            {
                float pos = led / (float)Math.Max(1, ledCount - 1);
                float target = Math.Clamp((1f - pos * 0.65f) * intensity * (0.65f + (float)random.NextDouble() * 0.45f), 0f, 1f);
                fireHeat[led] = fireHeat[led] * 0.65f + target * 0.35f;

                float h = fireHeat[led];
                RgbColor flame = h < 0.55f
                    ? LerpColor(secondary, primary, h / 0.55f)
                    : LerpColor(primary, peakColor, (h - 0.55f) / 0.45f);
                frame[led] = ScaleColor(flame, Math.Clamp(h * 1.25f, 0f, 1f));
            }

            return frame;
        }

        private RgbColor[] GenerateSparkleAudioFrame(AudioSpectrumFrame audioFrame, AudioReactiveSettings settings)
        {
            var frame = new RgbColor[ledCount];
            RgbColor primary = PrimaryColor(settings);
            RgbColor treble = TrebleColor(settings);
            RgbColor secondary = SecondaryColor(settings);

            float sparkleChance = Math.Clamp(0.05f + audioFrame.Treble * 0.38f + audioFrame.Rms * 0.25f + (audioFrame.BeatDetected ? 0.22f : 0f), 0.03f, 0.75f);
            for (int led = 0; led < ledCount; led++)
            {
                if (random.NextDouble() < sparkleChance)
                {
                    float mix = (float)random.NextDouble();
                    frame[led] = ScaleColor(LerpColor(primary, treble, mix), Math.Clamp(0.55f + audioFrame.Rms * 0.7f, 0.35f, 1f));
                }
                else
                {
                    frame[led] = ScaleColor(secondary, 0.14f);
                }
            }

            return frame;
        }

        private RgbColor[] GenerateEqualizerBandsFrame(AudioSpectrumFrame audioFrame, AudioReactiveSettings settings, double deltaSeconds)
        {
            var frame = new RgbColor[ledCount];
            const int bandCount = 8;
            if (eqBandLevels is null || eqBandLevels.Length != bandCount)
            {
                eqBandLevels = new float[bandCount];
            }

            float[] spec = audioFrame.Spectrum ?? Array.Empty<float>();
            for (int b = 0; b < bandCount; b++)
            {
                float target = 0f;
                if (spec.Length > 0)
                {
                    int startBin = (int)(Math.Pow(b / (double)bandCount, 1.6) * spec.Length);
                    int endBin = Math.Max(startBin + 1, (int)(Math.Pow((b + 1) / (double)bandCount, 1.6) * spec.Length));
                    endBin = Math.Min(spec.Length, endBin);
                    float sum = 0f;
                    for (int k = startBin; k < endBin; k++) sum += spec[k];
                    target = Math.Clamp(sum / Math.Max(1, endBin - startBin) * (1.8f + b * 0.25f), 0f, 1f);
                }

                eqBandLevels[b] = target > eqBandLevels[b]
                    ? target
                    : Math.Max(0f, eqBandLevels[b] - (float)deltaSeconds * 2.2f);
            }

            RgbColor bassCol = BassColor(settings);
            RgbColor midCol = MidColor(settings);
            RgbColor trebleCol = TrebleColor(settings);

            for (int led = 0; led < ledCount; led++)
            {
                int bandIdx = Math.Clamp((int)(led / (double)Math.Max(1, ledCount) * bandCount), 0, bandCount - 1);
                float level = eqBandLevels[bandIdx];
                float t = bandIdx / (float)(bandCount - 1);
                RgbColor bandCol = t < 0.5f
                    ? LerpColor(bassCol, midCol, t * 2f)
                    : LerpColor(midCol, trebleCol, (t - 0.5f) * 2f);
                frame[led] = ScaleColor(bandCol, Math.Clamp(level, 0.04f, 1f));
            }

            return frame;
        }

        private RgbColor[] GenerateMeteorAudioFrame(AudioSpectrumFrame audioFrame, AudioReactiveSettings settings, double deltaSeconds)
        {
            var frame = new RgbColor[ledCount];
            float speed = 12f + audioFrame.Rms * 38f + (audioFrame.BeatDetected ? 24f : 0f);
            meteorPos = (meteorPos + speed * (float)deltaSeconds) % Math.Max(1, ledCount);

            RgbColor primary = PrimaryColor(settings);
            RgbColor secondary = SecondaryColor(settings);
            int tailLen = Math.Clamp(ledCount / 4, 4, 18);

            for (int led = 0; led < ledCount; led++)
            {
                float dist = ((meteorPos - led) % ledCount + ledCount) % ledCount;
                if (dist <= tailLen)
                {
                    float tailFade = MathF.Pow(1f - dist / tailLen, 2.1f);
                    frame[led] = ScaleColor(LerpColor(secondary, primary, tailFade), Math.Clamp(0.35f + audioFrame.Rms * 0.85f, 0.2f, 1f) * tailFade);
                }
                else
                {
                    frame[led] = ScaleColor(secondary, 0.08f);
                }
            }

            return frame;
        }

        private RgbColor[] GenerateDualBandClashFrame(AudioSpectrumFrame audioFrame, AudioReactiveSettings settings)
        {
            var frame = new RgbColor[ledCount];
            RgbColor bassCol = BassColor(settings);
            RgbColor trebleCol = TrebleColor(settings);
            float bassFill = Math.Clamp(audioFrame.Bass * 1.45f, 0f, 1f);
            float trebleFill = Math.Clamp(audioFrame.Treble * 1.45f, 0f, 1f);

            for (int led = 0; led < ledCount; led++)
            {
                float pos = led / (float)Math.Max(1, ledCount - 1);
                float bassWeight = Math.Clamp(1f - pos / Math.Max(0.15f, bassFill), 0f, 1f);
                float trebleWeight = Math.Clamp(1f - (1f - pos) / Math.Max(0.15f, trebleFill), 0f, 1f);

                byte r = (byte)Math.Clamp(bassCol.R * bassWeight + trebleCol.R * trebleWeight, 0f, 255f);
                byte g = (byte)Math.Clamp(bassCol.G * bassWeight + trebleCol.G * trebleWeight, 0f, 255f);
                byte b = (byte)Math.Clamp(bassCol.B * bassWeight + trebleCol.B * trebleWeight, 0f, 255f);
                frame[led] = new RgbColor(r, g, b);
            }

            return frame;
        }

        private RgbColor[] GeneratePlasmaAudioFrame(AudioSpectrumFrame audioFrame, AudioReactiveSettings settings, double deltaSeconds)
        {
            var frame = new RgbColor[ledCount];
            plasmaPhase += deltaSeconds * (1.2 + audioFrame.Rms * 5.0 + (audioFrame.BeatDetected ? 1.5 : 0.0));
            RgbColor primary = PrimaryColor(settings);
            RgbColor secondary = SecondaryColor(settings);
            float brightness = Math.Clamp(0.28f + audioFrame.Rms * 0.95f, 0.15f, 1f);

            for (int led = 0; led < ledCount; led++)
            {
                double x = led / (double)Math.Max(1, ledCount - 1) * Math.PI * 3.0;
                double v = 0.5 + 0.5 * Math.Sin(x + plasmaPhase) * Math.Cos(x * 0.6 - plasmaPhase * 0.7);
                frame[led] = ScaleColor(LerpColor(secondary, primary, (float)v), brightness);
            }

            return frame;
        }

        private RgbColor[] GenerateClassicVuFrame(AudioSpectrumFrame audioFrame, AudioReactiveSettings settings, double deltaSeconds)
        {
            var frame = new RgbColor[ledCount];
            float level = Math.Clamp(audioFrame.Rms * 1.25f, 0f, 1f);
            barPeakLevel = level >= barPeakLevel
                ? level
                : Math.Max(0f, barPeakLevel - Math.Clamp(settings.BarPeakFallPerSecond, 0.05f, 5f) * (float)deltaSeconds);

            int litCount = (int)Math.Round(level * ledCount);
            int peakIdx = Math.Clamp((int)Math.Round(barPeakLevel * (ledCount - 1)), 0, Math.Max(0, ledCount - 1));

            var vuStart = new RgbColor(settings.VuStartColorR, settings.VuStartColorG, settings.VuStartColorB);
            var vuMid = new RgbColor(settings.VuMidColorR, settings.VuMidColorG, settings.VuMidColorB);
            var vuPeak = new RgbColor(settings.VuPeakColorR, settings.VuPeakColorG, settings.VuPeakColorB);

            for (int led = 0; led < ledCount; led++)
            {
                if (led < litCount)
                {
                    float pos = led / (float)Math.Max(1, ledCount - 1);
                    frame[led] = pos < 0.55f
                        ? LerpColor(vuStart, vuMid, pos / 0.55f)
                        : LerpColor(vuMid, vuPeak, (pos - 0.55f) / 0.45f);
                }
                else
                {
                    frame[led] = new RgbColor(0, 0, 0);
                }
            }

            if (barPeakLevel > 0.02f && ledCount > 0)
            {
                frame[peakIdx] = vuPeak;
            }

            return frame;
        }

        private static RgbColor PrimaryColor(AudioReactiveSettings settings) =>
            new RgbColor(settings.PrimaryColorR, settings.PrimaryColorG, settings.PrimaryColorB);

        private static RgbColor SecondaryColor(AudioReactiveSettings settings) =>
            new RgbColor(settings.SecondaryColorR, settings.SecondaryColorG, settings.SecondaryColorB);

        private static RgbColor BassColor(AudioReactiveSettings settings) =>
            new RgbColor(settings.BassColorR, settings.BassColorG, settings.BassColorB);

        private static RgbColor MidColor(AudioReactiveSettings settings) =>
            new RgbColor(settings.MidColorR, settings.MidColorG, settings.MidColorB);

        private static RgbColor TrebleColor(AudioReactiveSettings settings) =>
            new RgbColor(settings.TrebleColorR, settings.TrebleColorG, settings.TrebleColorB);

        private static RgbColor ScaleColor(RgbColor color, float factor)
        {
            return new RgbColor(
                (byte)Math.Clamp(color.R * factor, 0f, 255f),
                (byte)Math.Clamp(color.G * factor, 0f, 255f),
                (byte)Math.Clamp(color.B * factor, 0f, 255f));
        }

        // Interpolacja liniowa między dwoma kolorami - używana przez Energy/BassStrobe do
        // płynnego przejścia Secondary->Primary zamiast tylko skalowania jasności jednego koloru.
        private static RgbColor LerpColor(RgbColor from, RgbColor to, float progress)
        {
            float clamped = Math.Clamp(progress, 0f, 1f);

            return new RgbColor(
                (byte)Math.Clamp(from.R + (to.R - from.R) * clamped, 0f, 255f),
                (byte)Math.Clamp(from.G + (to.G - from.G) * clamped, 0f, 255f),
                (byte)Math.Clamp(from.B + (to.B - from.B) * clamped, 0f, 255f));
        }

        // Konwertuje magnitudę pasma + pozycję w widmie na kolor HSV->RGB: odcień (hue) zmienia
        // się wzdłuż paska od czerwieni (bas) przez zieleń do fioletu (wysokie tony) - typowy,
        // czytelny układ kolorów spektrum używany też w LedFx i większości analizatorów audio.
        private static RgbColor MagnitudeToSpectrumColor(float magnitude, double spectrumPosition)
        {
            double hue = spectrumPosition * 270.0; // 0° (czerwony) .. 270° (fiolet)
            double saturation = 1.0;
            double value = Math.Clamp(magnitude, 0f, 1f);

            return HsvToRgb(hue, saturation, value);
        }

        private static RgbColor HsvToRgb(double hue, double saturation, double value)
        {
            double c = value * saturation;
            double x = c * (1 - Math.Abs((hue / 60.0) % 2 - 1));
            double m = value - c;

            double r, g, b;

            if (hue < 60) { r = c; g = x; b = 0; }
            else if (hue < 120) { r = x; g = c; b = 0; }
            else if (hue < 180) { r = 0; g = c; b = x; }
            else if (hue < 240) { r = 0; g = x; b = c; }
            else if (hue < 300) { r = x; g = 0; b = c; }
            else { r = c; g = 0; b = x; }

            return new RgbColor(
                (byte)Math.Clamp((r + m) * 255.0, 0.0, 255.0),
                (byte)Math.Clamp((g + m) * 255.0, 0.0, 255.0),
                (byte)Math.Clamp((b + m) * 255.0, 0.0, 255.0));
        }

        // Pojedynczy "pakiet" koloru w trybie Scroll - rekord (record struct byłby lekko
        // wydajniejszy, ale record class jest wystarczający dla listy o max. MaxScrollPulses
        // elementach) z wbudowanym wsparciem dla wyrażenia "with" używanego przy aktualizacji
        // pozycji bez ręcznego tworzenia nowej instancji pole-po-polu.
        private sealed record ScrollPulse(float Position, RgbColor Color);
    }
}
