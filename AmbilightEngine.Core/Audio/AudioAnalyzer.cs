using System;
using System.Numerics;
using NAudio.Wave;

namespace AmbilightEngine.Core.Audio
{
    // Przetwarza surowe próbki PCM (float) z AudioCaptureService na gotowe do użycia dane
    // dla generatorów efektów: głośność RMS, energię w trzech pasmach (bas/mid/treble),
    // pełne znormalizowane widmo FFT oraz detekcję uderzeń rytmu (beat) w paśmie basowym.
    //
    // Auto-gain: WLED/reszta systemu nie zna z góry głośności, z jaką użytkownik odtwarza
    // muzykę czy film (zależy od ustawień systemowych, aplikacji, głośności mastera).
    // Żeby efekty świetlne wyglądały podobnie niezależnie od tego, śledzimy ruchomy szczyt
    // energii w każdym paśmie (z wolnym opadaniem - decay) i normalizujemy względem niego,
    // zamiast względem sztywnej stałej.
    public sealed class AudioAnalyzer
    {
        private const int FftSize = 2048;
        private const int HopSize = FftSize / 2;

        public const int SpectrumBinCount = FftSize / 2;

        private const float PeakDecayFactor = 0.992f;
        private const float DefaultBeatThreshold = 0.22f;
        private const float MinPeakFloor = 0.02f;

        private const double BassLowerHz = 20;
        private const double TrebleUpperHz = 16000;
        private const int DefaultBassMaxHz = 250;
        private const int DefaultMidMaxHz = 2000;

        private const int BassHistorySize = 16;
        private readonly float[] bassHistory = new float[BassHistorySize];
        private int bassHistoryFill;
        private int bassHistoryCount;
        private float bassHistorySum;

        private readonly float[] fluxHistory = new float[BassHistorySize];
        private int fluxHistoryFill;
        private int fluxHistoryCount;
        private float fluxHistorySum;
        private readonly float[] prevKickMagnitudes = new float[SpectrumBinCount];
        private float prevNormalizedBass;

        private readonly object stateLock = new object();
        private readonly float[] monoBuffer = new float[FftSize];
        private int monoBufferFill;

        private float bassPeak = MinPeakFloor;
        private float midPeak = MinPeakFloor;
        private float treblePeak = MinPeakFloor;
        private float spectrumPeak = MinPeakFloor;
        private float rmsPeak = 0.06f;

        private DateTime lastBeatAt = DateTime.MinValue;

        // Wzmocnienie sygnału audio przed analizą RMS/FFT i próg detekcji beatu - ustawiane
        // "na żywo" z UI (AudioReactiveSettings.Sensitivity/BeatThreshold) bez restartu capture
        // WASAPI/analizatora. UWAGA: 'volatile' NIE jest dozwolone na float/double w C# (CS0677),
        // dlatego te pola są chronione tym samym stateLock co reszta stanu analizatora - patrz
        // SetLiveParameters oraz początek OnSamplesAvailable/AnalyzeFilledBuffer.
        private float sensitivity = 1.0f;
        private float beatThreshold = DefaultBeatThreshold;

        // Wzmocnienia i granice pasm ustawiane na żywo z UI - chronione tym samym stateLock.
        private float bassGain = 1.0f;
        private float midGain = 1.0f;
        private float trebleGain = 1.0f;
        private int bassMaxHz = DefaultBassMaxHz;
        private int midMaxHz = DefaultMidMaxHz;

        // Jedyny bezpieczny wątkowo sposób aktualizacji Sensitivity/BeatThreshold z zewnątrz -
        // wywoływane z PipelineManager.UpdateAudioReactiveParameters (wątek UI) równolegle do
        // OnSamplesAvailable (wątek NAudio), dlatego wymaga tego samego locka.
        public void SetLiveParameters(float newSensitivity, float newBeatThreshold)
        {
            lock (stateLock)
            {
                sensitivity = newSensitivity > 0f ? newSensitivity : 0.01f;
                beatThreshold = Math.Clamp(newBeatThreshold, 0.01f, 1.0f);
            }
        }

        // Pełna aktualizacja parametrów analizy z ustawień użytkownika: czułość, próg beatu,
        // wzmocnienia pasm oraz granice pasm. Granice są normalizowane tak, żeby pasmo środkowe
        // zawsze miało dodatnią szerokość.
        public void SetLiveParameters(AudioReactiveSettings audioSettings)
        {
            ArgumentNullException.ThrowIfNull(audioSettings);

            lock (stateLock)
            {
                sensitivity = audioSettings.Sensitivity > 0f ? audioSettings.Sensitivity : 0.01f;
                beatThreshold = Math.Clamp(audioSettings.BeatThreshold, 0.01f, 1.0f);

                bassGain = Math.Clamp(audioSettings.BassGain, 0f, 4f);
                midGain = Math.Clamp(audioSettings.MidGain, 0f, 4f);
                trebleGain = Math.Clamp(audioSettings.TrebleGain, 0f, 4f);

                bassMaxHz = Math.Clamp(audioSettings.BassMaxHz, 60, 1000);
                midMaxHz = Math.Clamp(audioSettings.MidMaxHz, bassMaxHz + 100, 10000);
            }
        }

        // Minimalny odstęp między wykrytymi beatami - zapobiega "podwójnym" wykryciom na tym
        // samym uderzeniu basu przy typowym tempie muzyki (nawet bardzo szybkie utwory rzadko
        // przekraczają ~300 BPM, czyli beat co ~200ms).
        private static readonly TimeSpan MinBeatInterval = TimeSpan.FromMilliseconds(150);

        public event Action<AudioSpectrumFrame>? FrameAnalyzed;

        // Podłączane bezpośrednio jako handler AudioCaptureService.SamplesAvailable.
        public void OnSamplesAvailable(float[] samples, int sampleCount, WaveFormat format)
        {
            if (format.Channels <= 0) return;

            lock (stateLock)
            {
                int channels = format.Channels;
                int frameCount = sampleCount / channels;

                for (int frame = 0; frame < frameCount; frame++)
                {
                    // Miksujemy wszystkie kanały do mono - efekty świetlne reagują na ogólną
                    // charakterystykę dźwięku, nie na rozkład stereo.
                    float sum = 0f;
                    int baseIndex = frame * channels;
                    for (int channel = 0; channel < channels; channel++)
                    {
                        sum += samples[baseIndex + channel];
                    }

                    monoBuffer[monoBufferFill++] = sum / channels;

                    if (monoBufferFill == FftSize)
                    {
                        AnalyzeFilledBuffer(format.SampleRate);
                        // 50% overlap (hop = 1024 próbek): przesuwamy drugą połowę bufora na początek,
                        // żeby każdy atak stopy trafił w środek okna Hanna i był wykrywany co ~21 ms.
                        Array.Copy(monoBuffer, HopSize, monoBuffer, 0, HopSize);
                        monoBufferFill = HopSize;
                    }
                }
            }
        }

        private void AnalyzeFilledBuffer(int sampleRate)
        {
            var complexBuffer = new Complex[FftSize];

            // Odczyt Sensitivity POD tym samym stateLock, który już obejmuje całą tę metodę
            // (wywoływaną wyłącznie z OnSamplesAvailable) - zapewnia konsystentny odczyt bez
            // dodatkowego zagnieżdzonego locka.
            float sensitivityGain = sensitivity;

            // Okno Hanna redukuje przeciek widmowy (spectral leakage) wynikający z analizy
            // skończonego, nieokresowego wycinka sygnału - bez niego granice bloku FFT
            // wprowadzałyby sztuczne, szerokopasmowe "szumy" w widmie.
            double rmsAccumulator = 0.0;
            for (int i = 0; i < FftSize; i++)
            {
                // Wzmocnienie (Sensitivity) stosowane PRZED oknem Hanna i FFT - wpływa
                // równomiernie na RMS i wszystkie biny widma, dokładnie jak regulacja "gain"
                // we wzmacniaczu analogowym, zamiast późniejszego przeskalowania wyników.
                float sample = monoBuffer[i] * sensitivityGain;
                rmsAccumulator += sample * sample;

                double window = 0.5 * (1.0 - Math.Cos(2.0 * Math.PI * i / (FftSize - 1)));
                complexBuffer[i] = new Complex(sample * window, 0.0);
            }

            float rms = (float)Math.Sqrt(rmsAccumulator / FftSize);

            FastFourierTransform.Transform(complexBuffer);

            int usableBins = SpectrumBinCount;
            var magnitudes = new float[usableBins];
            float rawSpectrumPeak = MinPeakFloor;

            for (int bin = 0; bin < usableBins; bin++)
            {
                float magnitude = (float)complexBuffer[bin].Magnitude;
                magnitudes[bin] = magnitude;
                if (magnitude > rawSpectrumPeak) rawSpectrumPeak = magnitude;
            }

            double hzPerBin = (double)sampleRate / FftSize;

            // Granice pasm: bas obejmuje sub-bas i bas (od 20 Hz do bassMaxHz), mid obejmuje
            // wokale i większość instrumentów (do midMaxHz), treble to wysokie częstotliwości
            // (talerze, syczące spółgłoski) powyżej tego. Domyślnie 250 Hz i 2 kHz - zgodnie z
            // wcześniejszymi, sztywnymi wartościami; użytkownik może je przesunąć w UI.
            float rawBass = SumMagnitudeRange(magnitudes, hzPerBin, BassLowerHz, bassMaxHz);
            float rawMid = SumMagnitudeRange(magnitudes, hzPerBin, bassMaxHz, midMaxHz);
            float rawTreble = SumMagnitudeRange(magnitudes, hzPerBin, midMaxHz, TrebleUpperHz);

            bassPeak = Math.Max(rawBass, bassPeak * PeakDecayFactor);
            midPeak = Math.Max(rawMid, midPeak * PeakDecayFactor);
            treblePeak = Math.Max(rawTreble, treblePeak * PeakDecayFactor);
            spectrumPeak = Math.Max(rawSpectrumPeak, spectrumPeak * PeakDecayFactor);
            rmsPeak = Math.Max(rms, rmsPeak * PeakDecayFactor);

            // Wzmocnienie pasm (BassGain/MidGain/TrebleGain) stosujemy PO normalizacji
            // auto-gain, żeby suwak działał jak zwykła korekcja barwy, a nie zmieniał skalowania.
            float normalizedRms = Clamp01(rms / Math.Max(0.06f, rmsPeak));
            float normalizedBass = Clamp01(rawBass / bassPeak * bassGain);
            float normalizedMid = Clamp01(rawMid / midPeak * midGain);
            float normalizedTreble = Clamp01(rawTreble / treblePeak * trebleGain);

            var normalizedSpectrum = new float[usableBins];
            for (int bin = 0; bin < usableBins; bin++)
            {
                double binFrequency = bin * hzPerBin;

                float bandGain = binFrequency < bassMaxHz
                    ? bassGain
                    : binFrequency < midMaxHz
                        ? midGain
                        : trebleGain;

                normalizedSpectrum[bin] = Clamp01(magnitudes[bin] / spectrumPeak * bandGain);
            }

            // Spectral flux w paśmie stopy / niskiego basu (30..250 Hz): mierzy wyłącznie nagły
            // przyrost energii ataku między kolejnymi oknami (odporne na ciągłe buczenie basu).
            int kickFromBin = Math.Max(1, (int)(30.0 / hzPerBin));
            int kickToBin = Math.Min(usableBins - 1, (int)(Math.Max(160, bassMaxHz) / hzPerBin));
            float kickFlux = 0f;
            for (int bin = kickFromBin; bin <= kickToBin; bin++)
            {
                float normMag = magnitudes[bin] / spectrumPeak;
                float diff = normMag - prevKickMagnitudes[bin];
                if (diff > 0f) kickFlux += diff;
                prevKickMagnitudes[bin] = normMag;
            }

            bool beatDetected = DetectBeat(normalizedBass, kickFlux, normalizedRms);
            PushBassHistory(normalizedBass, kickFlux);
            prevNormalizedBass = normalizedBass;

            var frame = new AudioSpectrumFrame(
                normalizedRms,
                normalizedBass,
                normalizedMid,
                normalizedTreble,
                normalizedSpectrum,
                beatDetected);

            FrameAnalyzed?.Invoke(frame);
        }

        private void PushBassHistory(float normalizedBass, float kickFlux)
        {
            bassHistorySum -= bassHistory[bassHistoryFill];
            bassHistory[bassHistoryFill] = normalizedBass;
            bassHistorySum += normalizedBass;
            bassHistoryFill = (bassHistoryFill + 1) % BassHistorySize;
            if (bassHistoryCount < BassHistorySize) bassHistoryCount++;

            fluxHistorySum -= fluxHistory[fluxHistoryFill];
            fluxHistory[fluxHistoryFill] = kickFlux;
            fluxHistorySum += kickFlux;
            fluxHistoryFill = (fluxHistoryFill + 1) % BassHistorySize;
            if (fluxHistoryCount < BassHistorySize) fluxHistoryCount++;
        }

        private bool DetectBeat(float normalizedBass, float kickFlux, float normalizedRms)
        {
            // Bramka ciszy: ignorujemy szum tła przy bardzo niskim sygnale.
            if (normalizedRms < 0.015f || normalizedBass < 0.16f) return false;
            if (bassHistoryCount < 6 || fluxHistoryCount < 6) return false;

            float avgBass = bassHistorySum / bassHistoryCount;
            float avgFlux = fluxHistorySum / fluxHistoryCount;

            // Odchylenie standardowe energii basu — pozwala adaptować czułość do dynamiki utworu.
            float varSum = 0f;
            for (int i = 0; i < bassHistoryCount; i++)
            {
                float d = bassHistory[i] - avgBass;
                varSum += d * d;
            }
            float stdBass = MathF.Sqrt(varSum / bassHistoryCount);

            // Próg sterowany przez BeatThreshold (0.22 domyślnie): niższy w cichszych utworach,
            // wyższy przy dużej zmienności, ale bez ślepoty przy gęstym ciągłym basie.
            float scale = Math.Clamp(beatThreshold / DefaultBeatThreshold, 0.35f, 2.5f);
            bool energyOnset = normalizedBass >= prevNormalizedBass * 0.96f &&
                               (normalizedBass - avgBass) >= Math.Max(0.06f, beatThreshold * 0.55f + stdBass * 0.55f * scale);
            bool fluxOnset = kickFlux > Math.Max(0.10f, avgFlux * (1.45f + 0.55f * scale));

            if (!energyOnset && !fluxOnset) return false;

            var now = DateTime.UtcNow;
            if (now - lastBeatAt < MinBeatInterval) return false;

            lastBeatAt = now;
            return true;
        }

        private static float SumMagnitudeRange(float[] magnitudes, double hzPerBin, double fromHz, double toHz)
        {
            int fromBin = Math.Max(0, (int)(fromHz / hzPerBin));
            int toBin = Math.Min(magnitudes.Length - 1, (int)(toHz / hzPerBin));

            float sum = 0f;
            for (int bin = fromBin; bin <= toBin; bin++)
            {
                sum += magnitudes[bin];
            }

            return sum;
        }

        private static float Clamp01(float value) => Math.Clamp(value, 0f, 1f);
    }
}
