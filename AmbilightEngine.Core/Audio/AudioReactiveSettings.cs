namespace AmbilightEngine.Core.Audio
{
    // Kierunek rozchodzenia się efektu audio na pasku LED (stosowany po wygenerowaniu klatki).
    public enum AudioEffectDirection
    {
        // Efekt tak, jak go generuje tryb (początek paska -> koniec).
        Normal = 0,

        // Odwrócony: początek efektu na końcu paska.
        Reverse = 1,

        // Efekt zaczyna się na obu końcach paska i schodzi się na środku.
        MirrorEdges = 2,

        // Efekt zaczyna się na środku paska i rozchodzi do obu końców.
        MirrorCenter = 3
    }

    // Kompletny zestaw parametrów konfiguracyjnych trybu Audio Reactive - niezależny od
    // AudioReactiveMode (który tylko wybiera GENERATOR efektu), bo większość tych ustawień
    // (czułość, prędkość zgaszania, próg beatu, pasma, układ) wpływa na wszystkie generatory
    // jednocześnie, a kolory i parametry specyficzne są odczytywane selektywnie w zależności
    // od aktywnego trybu.
    //
    // Klasa jest zwykłym POCO (bez logiki) - żeby System.Text.Json mógł ją zserializować
    // jako zagnieżdżoną właściwość w AmbilightSettings/SceneProfile bez dodatkowych atrybutów,
    // tak jak już robi to AmbientEffectConfig w tym samym projekcie. Wartości domyślne nowych
    // pól odpowiadają dawnym stałym z generatora, więc starszy settings.json (bez tych pól)
    // zachowuje dotychczasowy wygląd efektów.
    public sealed class AudioReactiveSettings
    {
        // Wzmocnienie sygnału audio przed analizą FFT/RMS (0.25 = bardzo ciche źródła,
        // 3.0 = bardzo głośne wzmocnienie) - kompensuje różnice głośności między systemami/
        // aplikacjami źródłowymi, zamiast wymagać od użytkownika zmiany głośności w Windows.
        public float Sensitivity { get; set; } = 1.0f;

        // Współczynnik zgaszania między kolejnymi klatkami dla efektów pulsujących
        // (BeatPulse/BassStrobe/Wave) - bliżej 1.0 = dłuższe, płynniejsze wygaszanie,
        // bliżej 0.0 = szybkie, ostre zgaszenie. Odpowiednik BeatPulseDecayPerFrame,
        // wcześniej sztywnej stałej w AudioReactiveEffectGenerator.
        public float Decay { get; set; } = 0.90f;

        // Próg wzrostu znormalizowanej energii basu wymagany do wykrycia uderzenia (beatu) -
        // niżej = czulsza detekcja (więcej wykryć, ryzyko "false positive" na szumie),
        // wyżej = tylko bardzo wyraźne uderzenia. Odpowiednik RiseThreshold, wcześniej
        // sztywnej stałej w AudioAnalyzer.DetectBeat.
        public float BeatThreshold { get; set; } = 0.22f;

        // Kolor podstawowy - używany jako jedyny kolor przez VuMeter/BeatPulse/BassStrobe,
        // i jako początek gradientu przez Energy/Wave.
        public byte PrimaryColorR { get; set; } = 255;
        public byte PrimaryColorG { get; set; } = 255;
        public byte PrimaryColorB { get; set; } = 255;

        // Kolor dodatkowy - koniec gradientu w Energy/Wave, kolor tła (poza błyskiem)
        // w BassStrobe. Domyślnie czarny (brak podświetlenia tła), zachowując dotychczasowe
        // zachowanie BeatPulse/BassStrobe sprzed wprowadzenia tego pola.
        public byte SecondaryColorR { get; set; } = 0;
        public byte SecondaryColorG { get; set; } = 0;
        public byte SecondaryColorB { get; set; } = 0;

        // Kolory per-pasmo dla MultiColorSpectrum - domyślnie czerwony/zielony/niebieski,
        // czytelny punkt startowy bez konieczności ręcznej konfiguracji przy pierwszym użyciu.
        public byte BassColorR { get; set; } = 255;
        public byte BassColorG { get; set; } = 0;
        public byte BassColorB { get; set; } = 0;

        public byte MidColorR { get; set; } = 0;
        public byte MidColorG { get; set; } = 255;
        public byte MidColorB { get; set; } = 0;

        public byte TrebleColorR { get; set; } = 0;
        public byte TrebleColorG { get; set; } = 128;
        public byte TrebleColorB { get; set; } = 255;

        // Bazowa prędkość przepływu gradientu w trybie Wavelength (obroty pełnego cyklu
        // barw na sekundę przy całkowitej ciszy) - RMS dodaje do tego dodatkowy, chwilowy
        // przyrost, więc efekt nigdy nie stoi w miejscu, ale przyspiesza w głośnych fragmentach.
        public float WavelengthSpeed { get; set; } = 0.15f;

        // Liczba bloków losowanych w trybie Blocks przy każdym wykrytym beacie - więcej
        // bloków = drobniejszy, bardziej "poszatkowany" wzorzec kolorów na pasku.
        public int BlocksCount { get; set; } = 6;

        // Współczynnik wygładzania (EMA - exponential moving average) głośności dla trybu
        // Fade - bliżej 1.0 = wolniejsze, bardziej "oddychające" przejścia; bliżej 0.0 =
        // efekt zaczyna przypominać Energy (reaguje praktycznie natychmiast).
        public float FadeSmoothing { get; set; } = 0.85f;

        // --- Pasma częstotliwości ---

        // Wzmocnienie każdego pasma osobno (1.0 = bez zmian). Działa na energię pasma i na
        // odpowiadające mu biny widma, więc wpływa na wszystkie efekty.
        public float BassGain { get; set; } = 1.0f;
        public float MidGain { get; set; } = 1.0f;
        public float TrebleGain { get; set; } = 1.0f;

        // Granice pasm w hercach: bas = 20 Hz..BassMaxHz, środek = BassMaxHz..MidMaxHz,
        // wysokie = MidMaxHz..16 kHz.
        public int BassMaxHz { get; set; } = 250;
        public int MidMaxHz { get; set; } = 2000;

        // --- Dynamika ---

        // Dodatkowe wzmocnienie poziomu głośności (RMS) po analizie, wspólne dla efektów
        // reagujących na głośność (1.0 = bez zmian).
        public float LevelGain { get; set; } = 1.0f;

        // Czas narastania i opadania sygnału w milisekundach (0 = natychmiast, bez wygładzania).
        // Attack/Release wygładzają głośność, pasma i widmo przed wygenerowaniem efektu.
        public int AttackMs { get; set; } = 0;
        public int ReleaseMs { get; set; } = 0;

        // --- Układ efektu na pasku ---

        // Kierunek rozchodzenia się efektu (patrz AudioEffectDirection).
        public AudioEffectDirection Direction { get; set; } = AudioEffectDirection.Normal;

        // Liczba segmentów: efekt jest generowany raz i powielany na tyle odcinków paska.
        public int SegmentCount { get; set; } = 1;

        // Ręczne przesunięcie punktu początkowego / środka symetrii na obwodzie paska (0..100%).
        // 0% odpowiada domyślnemu środkowi u dołu ekranu (bazowe 16% obwodu).
        public int StripOffsetPercent { get; set; } = 0;

        // Kolory skali dla klasycznego VU i trybów gradientowych (domyślnie Zielony -> Żółty -> Czerwony).
        public byte VuStartColorR { get; set; } = 0;
        public byte VuStartColorG { get; set; } = 235;
        public byte VuStartColorB { get; set; } = 60;

        public byte VuMidColorR { get; set; } = 255;
        public byte VuMidColorG { get; set; } = 215;
        public byte VuMidColorB { get; set; } = 0;

        public byte VuPeakColorR { get; set; } = 255;
        public byte VuPeakColorG { get; set; } = 25;
        public byte VuPeakColorB { get; set; } = 25;

        // Ograniczenia jasności końcowej w procentach. Minimum tworzy stałe delikatne
        // podświetlenie (kolorem podstawowym) tam, gdzie efekt jest czarny, maksimum ogranicza
        // szczytową jasność.
        public int MinBrightnessPercent { get; set; } = 0;
        public int MaxBrightnessPercent { get; set; } = 100;

        // --- Parametry specyficzne dla efektów (domyślnie = dawne stałe generatora) ---

        // SpectrumBar: wykładnik krzywej mapowania pozycji diody na widmo (1 = liniowo,
        // 2 = logarytmiczne, więcej basu na początku paska).
        public float SpectrumCurve { get; set; } = 2.0f;

        // Energy: minimalna jasność przy ciszy.
        public float EnergyMinBrightness { get; set; } = 0.15f;

        // Wave: krok animacji na każde uderzenie rytmu i szerokość fali jako ułamek paska.
        public float WaveStepPerBeat { get; set; } = 0.12f;
        public float WaveWidthPercent { get; set; } = 0.1667f;

        // MultiColorSpectrum: wzmocnienie jasności każdego pasma.
        public float MultiColorBoost { get; set; } = 1.4f;

        // Bar: prędkość opadania znacznika szczytu (część paska na sekundę).
        public float BarPeakFallPerSecond { get; set; } = 0.6f;

        // Scroll: prędkość (diody na sekundę) i długość ogona za impulsem (w diodach).
        public float ScrollSpeed { get; set; } = 18f;
        public int ScrollTailLength { get; set; } = 2;

        // Fade: minimalna jasność przy ciszy.
        public float FadeMinBrightness { get; set; } = 0.2f;

        // Wavelength: minimalna jasność (wartość V w HSV) przy ciszy.
        public float WavelengthMinValue { get; set; } = 0.35f;

        // Tworzy niezależną kopię ustawień (wszystkie pola to typy wartościowe), używaną
        // przez UI i presety, żeby zmiana kopii nie modyfikowała ustawień działającego silnika.
        public AudioReactiveSettings Clone() => (AudioReactiveSettings)MemberwiseClone();
    }
}
